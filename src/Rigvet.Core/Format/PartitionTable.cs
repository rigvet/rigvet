using System.Buffers.Binary;
using System.Text;

namespace Rigvet.Core.Format;

/// <summary>Why a disk can't be laid out with the chosen options.</summary>
public enum FormatPlanProblem
{
    /// <summary>Only 512- and 4096-byte logical sectors are supported.</summary>
    UnsupportedSectorSize,

    /// <summary>Smaller than <see cref="PartitionLayout.MinDiskBytes"/>.</summary>
    DiskTooSmall,

    /// <summary>MBR addresses at most 2³² sectors (2 TiB with 512-byte sectors); use GPT.</summary>
    MbrTooLarge,

    /// <summary>Fewer than 65525 clusters: not a valid FAT32 volume. Use exFAT.</summary>
    Fat32TooSmall,

    /// <summary>More sectors or clusters than FAT32 can address. Use exFAT or NTFS.</summary>
    Fat32TooLarge,
}

public sealed class FormatPlanException(FormatPlanProblem problem, string message) : Exception(message)
{
    public FormatPlanProblem Problem { get; } = problem;
}

/// <summary>
/// Where the single partition goes: 1 MiB aligned, filling the disk (MBR) or the GPT usable area.
/// LBAs are in logical sectors of <see cref="SectorSize"/> bytes.
/// </summary>
public sealed record PartitionLayout(PartitionScheme Scheme, int SectorSize, long DiskSectors, long StartLba, long SectorCount)
{
    public const long Alignment = 1024 * 1024;
    public const long MinDiskBytes = 8 * 1024 * 1024;

    /// <summary>128 entries of 128 bytes.</summary>
    public const int GptEntryCount = 128;

    public const int GptEntrySize = 128;

    public long OffsetBytes => StartLba * SectorSize;
    public long SizeBytes => SectorCount * SectorSize;
    public long EndLba => StartLba + SectorCount - 1;
    public long DiskBytes => DiskSectors * SectorSize;

    public int GptEntrySectors => GptEntryCount * GptEntrySize / SectorSize;
    public long GptFirstUsableLba => 2 + GptEntrySectors;
    public long GptLastUsableLba => DiskSectors - 2 - GptEntrySectors;
    public long GptBackupEntriesLba => DiskSectors - 1 - GptEntrySectors;
    public long GptBackupHeaderLba => DiskSectors - 1;

    /// <exception cref="FormatPlanException">Unsupported sector size, too small, or too big for MBR.</exception>
    public static PartitionLayout Create(PartitionScheme scheme, long diskBytes, int sectorSize)
    {
        if (sectorSize is not (512 or 4096))
        {
            throw new FormatPlanException(FormatPlanProblem.UnsupportedSectorSize, $"Sector size {sectorSize} is not supported (only 512 and 4096).");
        }

        if (diskBytes < MinDiskBytes)
        {
            throw new FormatPlanException(FormatPlanProblem.DiskTooSmall, "The disk is too small to format (less than 8 MiB).");
        }

        var sectors = diskBytes / sectorSize;
        var start = Alignment / sectorSize;
        if (scheme == PartitionScheme.Mbr)
        {
            if (sectors > uint.MaxValue)
            {
                throw new FormatPlanException(FormatPlanProblem.MbrTooLarge,
                    "The disk is too big for an MBR partition table (more than 2^32 sectors). Choose GPT.");
            }

            return new PartitionLayout(scheme, sectorSize, sectors, start, sectors - start);
        }

        var layout = new PartitionLayout(scheme, sectorSize, sectors, start, 0);
        return layout with { SectorCount = layout.GptLastUsableLba - start + 1 };
    }
}

/// <summary>Builds and parses MBR and GPT sectors. Pure byte math; nothing here touches a disk.</summary>
public static class PartitionTables
{
    public const byte MbrTypeFat32Lba = 0x0C;
    public const byte MbrTypeNtfsExFat = 0x07;
    public const byte MbrTypeProtective = 0xEE;

    /// <summary>Microsoft basic data partition.</summary>
    public static readonly Guid BasicDataType = new("EBD0A0A2-B9E5-4433-87C0-68B6B72699C7");

    private const int EntryOffset = 446;

    /// <summary>A classic MBR with one primary partition (type <paramref name="type"/>), not marked active.</summary>
    public static byte[] BuildMbr(PartitionLayout layout, byte type, uint diskSignature)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var s = new byte[layout.SectorSize];
        BinaryPrimitives.WriteUInt32LittleEndian(s.AsSpan(440), diskSignature);
        WriteEntry(s.AsSpan(EntryOffset, 16), 0x00, type, layout.StartLba, layout.SectorCount);
        s[510] = 0x55;
        s[511] = 0xAA;
        return s;
    }

    /// <summary>The protective MBR in front of a GPT: one 0xEE entry covering the disk (capped at 2³²−1 sectors).</summary>
    public static byte[] BuildProtectiveMbr(PartitionLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var s = new byte[layout.SectorSize];
        var e = s.AsSpan(EntryOffset, 16);
        e[0] = 0x00;
        e[1] = 0x00; // CHS 0/0/2
        e[2] = 0x02;
        e[3] = 0x00;
        e[4] = MbrTypeProtective;
        e[5] = 0xFF;
        e[6] = 0xFF;
        e[7] = 0xFF;
        BinaryPrimitives.WriteUInt32LittleEndian(e[8..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(e[12..], (uint)Math.Min(layout.DiskSectors - 1, uint.MaxValue));
        s[510] = 0x55;
        s[511] = 0xAA;
        return s;
    }

    /// <summary>The partition entry array (128 × 128 bytes): one basic data partition named "Basic data partition".</summary>
    public static byte[] BuildGptEntries(PartitionLayout layout, Guid partitionGuid)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var a = new byte[PartitionLayout.GptEntryCount * PartitionLayout.GptEntrySize];
        var e = a.AsSpan(0, PartitionLayout.GptEntrySize);
        BasicDataType.TryWriteBytes(e);
        partitionGuid.TryWriteBytes(e[16..]);
        BinaryPrimitives.WriteInt64LittleEndian(e[32..], layout.StartLba);
        BinaryPrimitives.WriteInt64LittleEndian(e[40..], layout.EndLba);
        BinaryPrimitives.WriteUInt64LittleEndian(e[48..], 0);
        Encoding.Unicode.GetBytes("Basic data partition", e[56..128]);
        return a;
    }

    /// <summary>A GPT header sector (primary at LBA 1, or the backup at the last LBA).</summary>
    public static byte[] BuildGptHeader(PartitionLayout layout, Guid diskGuid, uint entriesCrc, bool backup)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var s = new byte[layout.SectorSize];
        var h = s.AsSpan();
        "EFI PART"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h[8..], 0x00010000);
        BinaryPrimitives.WriteUInt32LittleEndian(h[12..], 92);
        var my = backup ? layout.GptBackupHeaderLba : 1;
        var alternate = backup ? 1 : layout.GptBackupHeaderLba;
        BinaryPrimitives.WriteInt64LittleEndian(h[24..], my);
        BinaryPrimitives.WriteInt64LittleEndian(h[32..], alternate);
        BinaryPrimitives.WriteInt64LittleEndian(h[40..], layout.GptFirstUsableLba);
        BinaryPrimitives.WriteInt64LittleEndian(h[48..], layout.GptLastUsableLba);
        diskGuid.TryWriteBytes(h[56..]);
        BinaryPrimitives.WriteInt64LittleEndian(h[72..], backup ? layout.GptBackupEntriesLba : 2);
        BinaryPrimitives.WriteUInt32LittleEndian(h[80..], PartitionLayout.GptEntryCount);
        BinaryPrimitives.WriteUInt32LittleEndian(h[84..], PartitionLayout.GptEntrySize);
        BinaryPrimitives.WriteUInt32LittleEndian(h[88..], entriesCrc);
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], Crc32.Compute(h[..92]));
        return s;
    }

    /// <summary>CHS for an LBA with the usual 255 heads / 63 sectors geometry; beyond 1023 cylinders it is FE FF FF.</summary>
    internal static void WriteChs(Span<byte> target, long lba)
    {
        const long heads = 255, spt = 63;
        var cyl = lba / (heads * spt);
        if (cyl > 1023)
        {
            target[0] = 0xFE;
            target[1] = 0xFF;
            target[2] = 0xFF;
            return;
        }

        var rest = lba % (heads * spt);
        var head = rest / spt;
        var sector = (rest % spt) + 1;
        target[0] = (byte)head;
        target[1] = (byte)((sector & 0x3F) | ((cyl >> 2) & 0xC0));
        target[2] = (byte)(cyl & 0xFF);
    }

    private static void WriteEntry(Span<byte> e, byte status, byte type, long start, long count)
    {
        e[0] = status;
        WriteChs(e[1..4], start);
        e[4] = type;
        WriteChs(e[5..8], start + count - 1);
        BinaryPrimitives.WriteUInt32LittleEndian(e[8..], (uint)start);
        BinaryPrimitives.WriteUInt32LittleEndian(e[12..], (uint)count);
    }
}

/// <summary>One of the four primary entries of an MBR, as read back from a sector.</summary>
public sealed record MbrEntry(byte Status, byte Type, uint StartLba, uint SectorCount)
{
    /// <returns>Null when the sector has no 55 AA signature.</returns>
    public static IReadOnlyList<MbrEntry>? Parse(ReadOnlySpan<byte> sector)
    {
        if (sector.Length < 512 || sector[510] != 0x55 || sector[511] != 0xAA)
        {
            return null;
        }

        var list = new List<MbrEntry>(4);
        for (var i = 0; i < 4; i++)
        {
            var e = sector.Slice(446 + (16 * i), 16);
            list.Add(new MbrEntry(e[0], e[4], BinaryPrimitives.ReadUInt32LittleEndian(e[8..]), BinaryPrimitives.ReadUInt32LittleEndian(e[12..])));
        }

        return list;
    }
}

/// <summary>A GPT header as read back, with its CRC checked.</summary>
public sealed record GptHeader(long MyLba, long AlternateLba, long FirstUsableLba, long LastUsableLba, Guid DiskGuid,
    long EntriesLba, uint EntryCount, uint EntrySize, uint EntriesCrc)
{
    /// <returns>Null if the signature, size or header CRC is wrong.</returns>
    public static GptHeader? Parse(ReadOnlySpan<byte> sector)
    {
        if (sector.Length < 92 || !sector[..8].SequenceEqual("EFI PART"u8) || BinaryPrimitives.ReadUInt32LittleEndian(sector[12..]) != 92)
        {
            return null;
        }

        Span<byte> copy = stackalloc byte[92];
        sector[..92].CopyTo(copy);
        var crc = BinaryPrimitives.ReadUInt32LittleEndian(copy[16..]);
        copy[16..20].Clear();
        if (Crc32.Compute(copy) != crc)
        {
            return null;
        }

        return new GptHeader(
            BinaryPrimitives.ReadInt64LittleEndian(sector[24..]),
            BinaryPrimitives.ReadInt64LittleEndian(sector[32..]),
            BinaryPrimitives.ReadInt64LittleEndian(sector[40..]),
            BinaryPrimitives.ReadInt64LittleEndian(sector[48..]),
            new Guid(sector.Slice(56, 16)),
            BinaryPrimitives.ReadInt64LittleEndian(sector[72..]),
            BinaryPrimitives.ReadUInt32LittleEndian(sector[80..]),
            BinaryPrimitives.ReadUInt32LittleEndian(sector[84..]),
            BinaryPrimitives.ReadUInt32LittleEndian(sector[88..]));
    }
}

/// <summary>CRC-32 (IEEE 802.3, reflected, as used by GPT and zip).</summary>
public static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (var i = 0u; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            t[i] = c;
        }

        return t;
    }
}
