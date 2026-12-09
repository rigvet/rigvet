using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Rigvet.Core.Format;

/// <summary>
/// The on-disk geometry of a FAT32 volume, per Microsoft's FAT specification (fatgen103). Sector numbers are relative to
/// the start of the partition unless they say otherwise. Used for FAT32 above 32 GiB, which Windows refuses to create.
/// </summary>
/// <param name="BytesPerSector">Logical sector size of the disk (512 or 4096).</param>
/// <param name="ReservedSectors">At least 32; padded so the data region starts on a 1 MiB boundary of the disk.</param>
/// <param name="FatSectors">Sectors per FAT (BPB_FATSz32).</param>
/// <param name="TotalSectors">Sectors in the volume (BPB_TotSec32).</param>
/// <param name="ClusterCount">Data clusters (numbered 2 .. ClusterCount + 1).</param>
/// <param name="PartitionStartLba">Absolute LBA of the partition (BPB_HiddSec).</param>
public sealed record Fat32Layout(
    int BytesPerSector,
    int SectorsPerCluster,
    int ReservedSectors,
    int NumberOfFats,
    uint FatSectors,
    uint TotalSectors,
    uint ClusterCount,
    long PartitionStartLba)
{
    public const int MinReservedSectors = 32;
    public const int FsInfoSector = 1;
    public const int BackupBootSector = 6;
    public const uint RootCluster = 2;

    /// <summary>A volume with fewer clusters is FAT16 by definition (fatgen103).</summary>
    public const uint MinClusters = 65525;

    /// <summary>Highest count with valid cluster numbers (0x0FFFFFF6 and up are reserved / bad / EOC).</summary>
    public const uint MaxClusters = 0x0FFFFFF5;

    public const uint EndOfChain = 0x0FFFFFFF;
    public const byte Media = 0xF8;

    public int ClusterBytes => SectorsPerCluster * BytesPerSector;

    public long FatStartSector(int index) => ReservedSectors + ((long)index * FatSectors);

    /// <summary>First sector of the data region (cluster 2).</summary>
    public long DataStartSector => ReservedSectors + ((long)NumberOfFats * FatSectors);

    public long ClusterSector(uint cluster) => DataStartSector + ((long)(cluster - 2) * SectorsPerCluster);

    /// <summary>FAT entries per FAT (4 bytes each).</summary>
    public long FatEntries => (long)FatSectors * BytesPerSector / 4;

    /// <summary>
    /// Cluster size: Microsoft's FAT32 table (fatgen103), extended for big volumes: 512 B up to 260 MiB, 4 KiB up to 8 GiB,
    /// 8 KiB up to 16 GiB, 16 KiB up to 32 GiB, 32 KiB above. Never smaller than one sector.
    /// </summary>
    public static int ClusterBytesFor(long volumeBytes, int sectorSize)
    {
        const long mib = 1024 * 1024, gib = 1024 * mib;
        var bytes = volumeBytes switch
        {
            <= 260 * mib => 512,
            <= 8 * gib => 4096,
            <= 16 * gib => 8192,
            <= 32 * gib => 16384,
            _ => 32768,
        };
        return Math.Max(bytes, sectorSize);
    }

    /// <exception cref="FormatPlanException">Too few clusters for FAT32, or more sectors/clusters than FAT32 can address.</exception>
    public static Fat32Layout Create(long partitionStartLba, long partitionSectors, int sectorSize)
    {
        if (sectorSize is not (512 or 4096))
        {
            throw new FormatPlanException(FormatPlanProblem.UnsupportedSectorSize, $"Sector size {sectorSize} is not supported.");
        }

        if (partitionSectors > uint.MaxValue)
        {
            throw new FormatPlanException(FormatPlanProblem.Fat32TooLarge,
                "The partition has more sectors than FAT32 can address (2 TiB with 512-byte sectors). Choose exFAT or NTFS.");
        }

        var spc = ClusterBytesFor(partitionSectors * sectorSize, sectorSize) / sectorSize;
        const int fats = 2;
        long entriesPerSector = sectorSize / 4;
        long d = partitionSectors;
        long r = MinReservedSectors;

        // Smallest FAT that can hold an entry for every cluster plus the two reserved entries:
        //   clusters = (D - R - 2F) / S  and  clusters + 2 <= F * E   =>   F >= (D - R + 2S) / (E*S + 2).
        // This never exceeds fatgen103's (more conservative) FATSz formula.
        var f = CeilDiv(d - r + (2L * spc), (entriesPerSector * spc) + fats);

        // Pad the reserved area so the data region (and so every cluster) starts on a 1 MiB boundary of the disk.
        var align = PartitionLayout.Alignment / sectorSize;
        var dataStartAbs = partitionStartLba + r + (fats * f);
        r += (align - (dataStartAbs % align)) % align;

        var clusters = (d - r - (fats * f)) / spc;
        if (clusters < MinClusters)
        {
            throw new FormatPlanException(FormatPlanProblem.Fat32TooSmall, "The drive is too small for FAT32. Choose exFAT.");
        }

        if (clusters > MaxClusters)
        {
            throw new FormatPlanException(FormatPlanProblem.Fat32TooLarge, "The drive has more clusters than FAT32 allows. Choose exFAT or NTFS.");
        }

        return new Fat32Layout(sectorSize, spc, (int)r, fats, (uint)f, (uint)d, (uint)clusters, partitionStartLba);
    }

    /// <summary>fatgen103's FATSz computation (for tests: ours must never be larger).</summary>
    internal static long FatGen103FatSize(long diskSectors, int reserved, int sectorsPerCluster, int bytesPerSector)
    {
        var tmp1 = diskSectors - reserved;
        var tmp2 = (((long)bytesPerSector / 2 * sectorsPerCluster) + 2) / 2;
        return (tmp1 + (tmp2 - 1)) / tmp2;
    }

    private static long CeilDiv(long a, long b) => (a + b - 1) / b;

    /// <summary>11-byte label field: upper-case ASCII padded with spaces, or "NO NAME".</summary>
    public static byte[] LabelBytes(string? label)
    {
        var text = string.IsNullOrEmpty(label) ? "NO NAME" : label;
        var b = Encoding.ASCII.GetBytes(text.PadRight(11)[..11]);
        return b;
    }

    /// <summary>Boot sector (BPB + extended BPB), also written as the backup at sector 6.</summary>
    public byte[] BuildBootSector(uint volumeSerial, string? label)
    {
        var s = new byte[BytesPerSector];
        var b = s.AsSpan();
        b[0] = 0xEB; // JMP short 0x5A; NOP
        b[1] = 0x58;
        b[2] = 0x90;
        "MSWIN4.1"u8.CopyTo(b[3..]);
        BinaryPrimitives.WriteUInt16LittleEndian(b[11..], (ushort)BytesPerSector);
        b[13] = (byte)SectorsPerCluster;
        BinaryPrimitives.WriteUInt16LittleEndian(b[14..], (ushort)ReservedSectors);
        b[16] = (byte)NumberOfFats;
        BinaryPrimitives.WriteUInt16LittleEndian(b[17..], 0); // RootEntCnt: 0 on FAT32
        BinaryPrimitives.WriteUInt16LittleEndian(b[19..], 0); // TotSec16
        b[21] = Media;
        BinaryPrimitives.WriteUInt16LittleEndian(b[22..], 0); // FATSz16
        BinaryPrimitives.WriteUInt16LittleEndian(b[24..], 63); // SecPerTrk
        BinaryPrimitives.WriteUInt16LittleEndian(b[26..], 255); // NumHeads
        BinaryPrimitives.WriteUInt32LittleEndian(b[28..], (uint)PartitionStartLba); // HiddSec
        BinaryPrimitives.WriteUInt32LittleEndian(b[32..], TotalSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(b[36..], FatSectors);
        BinaryPrimitives.WriteUInt16LittleEndian(b[40..], 0); // ExtFlags: FATs mirrored
        BinaryPrimitives.WriteUInt16LittleEndian(b[42..], 0); // FSVer 0.0
        BinaryPrimitives.WriteUInt32LittleEndian(b[44..], RootCluster);
        BinaryPrimitives.WriteUInt16LittleEndian(b[48..], FsInfoSector);
        BinaryPrimitives.WriteUInt16LittleEndian(b[50..], BackupBootSector);
        b[64] = 0x80; // DrvNum
        b[66] = 0x29; // BootSig: the next three fields are present
        BinaryPrimitives.WriteUInt32LittleEndian(b[67..], volumeSerial);
        LabelBytes(label).CopyTo(b[71..]);
        "FAT32   "u8.CopyTo(b[82..]);

        // Not bootable: INT 18h hands control back to the BIOS (next boot device), then halt.
        b[0x5A] = 0xCD;
        b[0x5B] = 0x18;
        b[0x5C] = 0xEB;
        b[0x5D] = 0xFE;
        b[510] = 0x55;
        b[511] = 0xAA;
        return s;
    }

    /// <summary>FSInfo sector (sector 1, backup at 7): free count and next-free hint.</summary>
    public byte[] BuildFsInfo()
    {
        var s = new byte[BytesPerSector];
        var b = s.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(b, 0x41615252);
        BinaryPrimitives.WriteUInt32LittleEndian(b[484..], 0x61417272);
        BinaryPrimitives.WriteUInt32LittleEndian(b[488..], ClusterCount - 1); // the root directory uses one cluster
        BinaryPrimitives.WriteUInt32LittleEndian(b[492..], RootCluster + 1);
        BinaryPrimitives.WriteUInt32LittleEndian(b[508..], 0xAA550000);
        return s;
    }

    /// <summary>First sector of each FAT: entry 0 = media, entry 1 = EOC, entry 2 (root directory) = EOC. The rest is zero.</summary>
    public byte[] BuildFirstFatSector()
    {
        var s = new byte[BytesPerSector];
        BinaryPrimitives.WriteUInt32LittleEndian(s.AsSpan(0), 0x0FFFFF00u | Media);
        BinaryPrimitives.WriteUInt32LittleEndian(s.AsSpan(4), EndOfChain);
        BinaryPrimitives.WriteUInt32LittleEndian(s.AsSpan(8), EndOfChain);
        return s;
    }

    /// <summary>First sector of the root directory: a volume-label entry if there is a label, otherwise all zero.</summary>
    public byte[] BuildRootDirectorySector(string? label, DateTime timestamp)
    {
        var s = new byte[BytesPerSector];
        if (string.IsNullOrEmpty(label))
        {
            return s;
        }

        var e = s.AsSpan(0, 32);
        LabelBytes(label).CopyTo(e);
        e[11] = 0x08; // ATTR_VOLUME_ID
        var time = (ushort)((timestamp.Hour << 11) | (timestamp.Minute << 5) | (timestamp.Second / 2));
        var date = (ushort)((Math.Clamp(timestamp.Year - 1980, 0, 127) << 9) | (timestamp.Month << 5) | timestamp.Day);
        BinaryPrimitives.WriteUInt16LittleEndian(e[22..], time);
        BinaryPrimitives.WriteUInt16LittleEndian(e[24..], date);
        return s;
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{ClusterBytes / 1024.0:0.#} KiB clusters, {ReservedSectors} reserved sectors, {NumberOfFats} FATs of {FatSectors} sectors, {ClusterCount} clusters, data at sector {DataStartSector}");
}

/// <summary>A FAT32 boot sector as read back (for verification and tests).</summary>
public sealed record Fat32BootSector(
    int BytesPerSector,
    int SectorsPerCluster,
    int ReservedSectors,
    int NumberOfFats,
    byte Media,
    uint HiddenSectors,
    uint TotalSectors,
    uint FatSectors,
    uint RootCluster,
    int FsInfoSector,
    int BackupBootSector,
    uint VolumeSerial,
    string Label,
    string FileSystemType)
{
    /// <summary>Data clusters this BPB describes (fatgen103 CountofClusters).</summary>
    public long ClusterCount => (TotalSectors - ReservedSectors - ((long)NumberOfFats * FatSectors)) / Math.Max(1, SectorsPerCluster);

    /// <returns>Null unless the sector has a FAT32 BPB with the 55 AA signature.</returns>
    public static Fat32BootSector? Parse(ReadOnlySpan<byte> s)
    {
        if (s.Length < 512 || s[510] != 0x55 || s[511] != 0xAA || s[66] != 0x29)
        {
            return null;
        }

        var bps = BinaryPrimitives.ReadUInt16LittleEndian(s[11..]);
        var fatsz32 = BinaryPrimitives.ReadUInt32LittleEndian(s[36..]);
        if (bps is not (512 or 1024 or 2048 or 4096) || BinaryPrimitives.ReadUInt16LittleEndian(s[22..]) != 0 || fatsz32 == 0)
        {
            return null;
        }

        return new Fat32BootSector(
            bps,
            s[13],
            BinaryPrimitives.ReadUInt16LittleEndian(s[14..]),
            s[16],
            s[21],
            BinaryPrimitives.ReadUInt32LittleEndian(s[28..]),
            BinaryPrimitives.ReadUInt32LittleEndian(s[32..]),
            fatsz32,
            BinaryPrimitives.ReadUInt32LittleEndian(s[44..]),
            BinaryPrimitives.ReadUInt16LittleEndian(s[48..]),
            BinaryPrimitives.ReadUInt16LittleEndian(s[50..]),
            BinaryPrimitives.ReadUInt32LittleEndian(s[67..]),
            Encoding.ASCII.GetString(s.Slice(71, 11)).TrimEnd(),
            Encoding.ASCII.GetString(s.Slice(82, 8)));
    }
}
