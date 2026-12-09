using System.Globalization;
using System.Security.Cryptography;

namespace Rigvet.Core.Format;

public enum DiskOpKind
{
    /// <summary>Write <see cref="DiskOp.Length"/> zero bytes.</summary>
    Zero,

    /// <summary>Write <see cref="DiskOp.Data"/>.</summary>
    Write,
}

/// <summary>One raw write. <see cref="Offset"/> and <see cref="Length"/> are multiples of the sector size.</summary>
public sealed record DiskOp(DiskOpKind Kind, long Offset, long Length, byte[]? Data, string Description)
{
    public static DiskOp Zero(long offset, long length, string description) => new(DiskOpKind.Zero, offset, length, null, description);

    public static DiskOp Write(long offset, byte[] data, string description) => new(DiskOpKind.Write, offset, data.Length, data, description);
}

/// <summary>Identifiers written into the new layout. Random in production, fixed in tests.</summary>
public sealed record FormatIds(uint DiskSignature, Guid DiskGuid, Guid PartitionGuid, uint VolumeSerial, DateTime Timestamp)
{
    public static FormatIds NewRandom()
    {
        Span<byte> r = stackalloc byte[8];
        RandomNumberGenerator.Fill(r);
        var signature = BitConverter.ToUInt32(r);
        return new FormatIds(signature == 0 ? 1u : signature, Guid.NewGuid(), Guid.NewGuid(), BitConverter.ToUInt32(r[4..]), DateTime.Now);
    }
}

/// <summary>
/// Every raw write a format performs, in order. The helper executes <see cref="Operations"/> on the locked disk; when
/// <see cref="CustomFat32"/> is false, Windows then formats the new partition (exFAT, NTFS, FAT32 up to 32 GiB).
/// Order matters: wipes first, file system structures next, boot sector and partition table last, so an interrupted
/// format leaves a disk without a valid partition table rather than a half-written volume that looks valid.
/// </summary>
public sealed record FormatPlan(
    FormatFileSystem FileSystem,
    PartitionScheme Scheme,
    string Label,
    PartitionLayout Partition,
    Fat32Layout? Fat32,
    FormatIds Ids,
    IReadOnlyList<DiskOp> Operations)
{
    public bool CustomFat32 => Fat32 is not null;

    public long BytesToWrite => Operations.Sum(o => o.Length);

    /// <summary>Plain-English lines for the operation log (and the dry run).</summary>
    public IReadOnlyList<string> Describe()
    {
        var p = Partition;
        var lines = new List<string>
        {
            Inv($"Disk: {p.DiskBytes} bytes, {p.SectorSize}-byte sectors, {p.DiskSectors} sectors."),
            Inv($"Partition table: {FormatRules.Name(Scheme)}, one partition at LBA {p.StartLba} (offset {p.OffsetBytes}), {p.SectorCount} sectors ({p.SizeBytes} bytes)."),
            Fat32 is { } f
                ? Inv($"File system: FAT32 written by Rigvet (Windows does not create FAT32 above 32 GiB): {f}.")
                : Inv($"File system: {FormatRules.Name(FileSystem)}, quick format by Windows after the partition table is written."),
            string.IsNullOrEmpty(Label) ? "Label: (none)." : $"Label: {Label}.",
        };
        lines.AddRange(Operations.Select(o => o.Kind == DiskOpKind.Zero
            ? Inv($"Zero {o.Length} bytes at offset {o.Offset}: {o.Description}.")
            : Inv($"Write {o.Length} bytes at offset {o.Offset}: {o.Description}.")));
        return lines;
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Turns the user's choices and the disk's geometry into a <see cref="FormatPlan"/>. Pure; no disk access.</summary>
public static class FormatPlanner
{
    /// <summary>The first and last MiB are wiped (old MBR/GPT, backup GPT), plus the first MiB of the new partition (old boot sector).</summary>
    public const long WipeHead = 2 * PartitionLayout.Alignment;

    public const long WipeTail = PartitionLayout.Alignment;

    /// <exception cref="FormatPlanException">The options don't fit this disk (too small, MBR too large, FAT32 limits).</exception>
    public static FormatPlan Create(FormatFileSystem fileSystem, PartitionScheme scheme, string label, long diskBytes, int sectorSize, FormatIds ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var part = PartitionLayout.Create(scheme, diskBytes, sectorSize);
        var fat = FormatRules.UsesCustomFat32(fileSystem, part.SizeBytes)
            ? Fat32Layout.Create(part.StartLba, part.SectorCount, sectorSize)
            : null;

        // FAT32 that Windows formats must still be a valid FAT32 size; check with our own layout so the user hears it up front.
        if (fat is null && fileSystem == FormatFileSystem.Fat32)
        {
            _ = Fat32Layout.Create(part.StartLba, part.SectorCount, sectorSize);
        }

        var ss = sectorSize;
        var end = part.DiskBytes;
        var ops = new List<DiskOp>
        {
            DiskOp.Zero(0, WipeHead, "wipe the old partition table and the start of the old first partition"),
            DiskOp.Zero(end - WipeTail, WipeTail, "wipe the end of the disk (old backup GPT)"),
        };

        if (fat is not null)
        {
            var at = part.OffsetBytes;
            long Sector(long relative) => at + (relative * ss);
            var fatAndRootEnd = fat.DataStartSector + fat.SectorsPerCluster;
            ops.Add(DiskOp.Zero(at, (long)fat.ReservedSectors * ss, "clear the FAT32 reserved area"));
            ops.Add(DiskOp.Zero(Sector(fat.ReservedSectors), (fatAndRootEnd - fat.ReservedSectors) * ss, "clear both FATs and the root directory cluster"));
            for (var i = 0; i < fat.NumberOfFats; i++)
            {
                ops.Add(DiskOp.Write(Sector(fat.FatStartSector(i)), fat.BuildFirstFatSector(), Inv($"FAT {i + 1}: media, end-of-chain and root directory entries")));
            }

            ops.Add(DiskOp.Write(Sector(fat.DataStartSector), fat.BuildRootDirectorySector(label, ids.Timestamp), "root directory with the volume label"));
            var fsInfo = fat.BuildFsInfo();
            ops.Add(DiskOp.Write(Sector(Fat32Layout.FsInfoSector), fsInfo, "FSInfo sector"));
            ops.Add(DiskOp.Write(Sector(Fat32Layout.BackupBootSector + 1), fsInfo, "backup FSInfo sector"));
            var boot = fat.BuildBootSector(ids.VolumeSerial, label);
            ops.Add(DiskOp.Write(Sector(Fat32Layout.BackupBootSector), boot, "backup boot sector"));
            ops.Add(DiskOp.Write(at, boot, "FAT32 boot sector"));
        }

        if (scheme == PartitionScheme.Gpt)
        {
            var entries = PartitionTables.BuildGptEntries(part, ids.PartitionGuid);
            var crc = Crc32.Compute(entries);
            ops.Add(DiskOp.Write(part.GptBackupEntriesLba * ss, entries, "backup GPT partition entries"));
            ops.Add(DiskOp.Write(part.GptBackupHeaderLba * ss, PartitionTables.BuildGptHeader(part, ids.DiskGuid, crc, backup: true), "backup GPT header"));
            ops.Add(DiskOp.Write(2L * ss, entries, "GPT partition entries"));
            ops.Add(DiskOp.Write(ss, PartitionTables.BuildGptHeader(part, ids.DiskGuid, crc, backup: false), "GPT header"));
            ops.Add(DiskOp.Write(0, PartitionTables.BuildProtectiveMbr(part), "protective MBR"));
        }
        else
        {
            var type = fileSystem == FormatFileSystem.Fat32 ? PartitionTables.MbrTypeFat32Lba : PartitionTables.MbrTypeNtfsExFat;
            ops.Add(DiskOp.Write(0, PartitionTables.BuildMbr(part, type, ids.DiskSignature), Inv($"MBR with one partition of type 0x{type:X2}")));
        }

        return new FormatPlan(fileSystem, scheme, label, part, fat, ids, ops);
    }

    /// <summary>The problem the options would hit on a disk of this size, or null. Assumes 512-byte sectors (the app can't know).</summary>
    public static FormatPlanProblem? Check(FormatFileSystem fileSystem, PartitionScheme scheme, long diskBytes, int sectorSize = 512)
    {
        try
        {
            _ = Create(fileSystem, scheme, "", diskBytes, sectorSize, new FormatIds(1, Guid.Empty, Guid.Empty, 1, new DateTime(2026, 1, 1)));
            return null;
        }
        catch (FormatPlanException ex)
        {
            return ex.Problem;
        }
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
