using System.Globalization;
using Rigvet.Core.Models;

namespace Rigvet.Core.Safety;

/// <summary>
/// Which disk a destructive tool may write to. Identified by number <b>and</b> serial <b>and</b> size (plus model),
/// because disk numbers change when drives are replugged. Re-checked with <see cref="IdentityCheck"/> right before the first write.
/// </summary>
public sealed record DiskIdentity(int Number, string? SerialNumber, long SizeBytes, string Model)
{
    public static DiskIdentity From(DiskInfo disk) => new(disk.Number, Normalize(disk.SerialNumber), disk.SizeBytes, disk.Model.Trim());

    /// <summary>Serial numbers come padded or with odd whitespace from some bridges; compare them trimmed.</summary>
    internal static string? Normalize(string? serial) => string.IsNullOrWhiteSpace(serial) ? null : serial.Trim();

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"disk {Number} \"{Model}\" serial {SerialNumber ?? "(none)"} {SizeBytes} bytes");
}

/// <summary>Why a disk can't be used, or needs the advanced toggle.</summary>
public enum TargetBlock
{
    /// <summary>System or boot disk, or the disk holding %SystemDrive%. Always hidden; there is no override.</summary>
    SystemDisk,

    /// <summary>The disk is offline; bring it online in Disk Management first.</summary>
    Offline,

    /// <summary>The disk is write-protected.</summary>
    ReadOnly,

    /// <summary>The OS reports no size; nothing can be checked, so nothing is written.</summary>
    UnknownSize,

    /// <summary>An internal (non-removable) disk: allowed only with the advanced toggle.</summary>
    Internal,

    /// <summary>Larger than <see cref="TargetPolicy.LargeDiskBytes"/>: allowed only with the advanced toggle.</summary>
    Large,
}

public sealed record TargetPolicyOptions(bool Advanced = false);

/// <param name="Disk">The disk as last read.</param>
/// <param name="IsHidden">Never shown to the user (system/boot disk).</param>
/// <param name="IsAllowed">May be selected with the given options.</param>
/// <param name="Blocks">Every reason that applies, including ones the advanced toggle lifted (shown as warnings).</param>
public sealed record TargetVerdict(DiskInfo Disk, bool IsHidden, bool IsAllowed, IReadOnlyList<TargetBlock> Blocks)
{
    /// <summary>Reasons the advanced toggle lifts; shown as a warning on the disk when advanced mode is on.</summary>
    public bool NeedsAdvanced => Blocks.Contains(TargetBlock.Internal) || Blocks.Contains(TargetBlock.Large);
}

/// <summary>
/// The target rules of the safety design. Pure: callers pass the disk list and the system drive, so the helper can run
/// exactly the same checks again on its own fresh disk list.
/// </summary>
public static class TargetPolicy
{
    /// <summary>2 TiB. A "2 TB" drive (2.0 × 10¹² bytes) is below this; anything bigger needs the advanced toggle.</summary>
    public const long LargeDiskBytes = 2L * 1024 * 1024 * 1024 * 1024;

    /// <summary>Removable media by bus: USB sticks and enclosures, SD and MMC cards.</summary>
    public static bool IsRemovableMedia(DiskInfo disk) =>
        disk.IsRemovable || disk.BusType is DiskBusType.Usb or DiskBusType.Sd or DiskBusType.Mmc;

    /// <param name="systemDrive">The system drive, e.g. "C:" or "C" (Windows <c>%SystemDrive%</c>); null if unknown.</param>
    public static TargetVerdict Evaluate(DiskInfo disk, TargetPolicyOptions options, string? systemDrive)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(options);

        if (IsSystemDisk(disk, systemDrive))
        {
            return new TargetVerdict(disk, IsHidden: true, IsAllowed: false, [TargetBlock.SystemDisk]);
        }

        var blocks = new List<TargetBlock>();
        if (disk.IsOffline)
        {
            blocks.Add(TargetBlock.Offline);
        }

        if (disk.IsReadOnly)
        {
            blocks.Add(TargetBlock.ReadOnly);
        }

        if (disk.SizeBytes <= 0)
        {
            blocks.Add(TargetBlock.UnknownSize);
        }

        if (!IsRemovableMedia(disk))
        {
            blocks.Add(TargetBlock.Internal);
        }

        if (disk.SizeBytes > LargeDiskBytes)
        {
            blocks.Add(TargetBlock.Large);
        }

        var hardBlock = blocks.Any(b => b is TargetBlock.Offline or TargetBlock.ReadOnly or TargetBlock.UnknownSize);
        var softBlock = blocks.Any(b => b is TargetBlock.Internal or TargetBlock.Large);
        return new TargetVerdict(disk, IsHidden: false, IsAllowed: !hardBlock && (!softBlock || options.Advanced), blocks);
    }

    /// <summary>Verdicts for every disk that may be shown (system disks left out), removable first, then by number.</summary>
    public static IReadOnlyList<TargetVerdict> EvaluateAll(IEnumerable<DiskInfo> disks, TargetPolicyOptions options, string? systemDrive) =>
    [
        .. disks.Select(d => Evaluate(d, options, systemDrive))
            .Where(v => !v.IsHidden)
            .OrderByDescending(v => IsRemovableMedia(v.Disk))
            .ThenBy(v => v.Disk.Number),
    ];

    internal static bool IsSystemDisk(DiskInfo disk, string? systemDrive)
    {
        if (disk.IsSystem || disk.IsBoot)
        {
            return true;
        }

        var letter = NormalizeLetter(systemDrive);
        return letter is not null && disk.Volumes.Any(v => NormalizeLetter(v.DriveLetter) == letter);
    }

    private static string? NormalizeLetter(string? drive)
    {
        var t = drive?.Trim().TrimEnd('\\', ':');
        return string.IsNullOrEmpty(t) ? null : t.ToUpperInvariant();
    }
}

/// <summary>Re-checks a disk right before writing: still there, same serial, same size, same model.</summary>
public static class IdentityCheck
{
    public enum Mismatch { NotFound, Serial, Size, Model }

    /// <param name="current">The disk with <see cref="DiskIdentity.Number"/> in a fresh disk list, or null if there is none.</param>
    /// <returns>Empty when the disk is the same one the user confirmed.</returns>
    public static IReadOnlyList<Mismatch> Compare(DiskIdentity expected, DiskInfo? current)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (current is null || current.Number != expected.Number)
        {
            return [Mismatch.NotFound];
        }

        var actual = DiskIdentity.From(current);
        var result = new List<Mismatch>();
        if (!string.Equals(actual.SerialNumber, expected.SerialNumber, StringComparison.Ordinal))
        {
            result.Add(Mismatch.Serial);
        }

        if (actual.SizeBytes != expected.SizeBytes)
        {
            result.Add(Mismatch.Size);
        }

        if (!string.Equals(actual.Model, expected.Model, StringComparison.Ordinal))
        {
            result.Add(Mismatch.Model);
        }

        return result;
    }

    /// <summary>Finds the disk by number in a fresh list and compares it.</summary>
    public static IReadOnlyList<Mismatch> Compare(DiskIdentity expected, IEnumerable<DiskInfo> currentDisks) =>
        Compare(expected, currentDisks.FirstOrDefault(d => d.Number == expected.Number));
}

/// <summary>
/// The typed confirmation: the user types the disk's size as shown (e.g. "62 GB") or one of its volume labels.
/// Comparison ignores case and spaces, so "62gb" works too.
/// </summary>
public static class Confirmation
{
    /// <summary>Seconds of the cancellable countdown between confirming and the first write.</summary>
    public const int CountdownSeconds = 3;

    /// <summary>The size text the user is asked to type: decimal gigabytes, rounded (marketing units, as printed on the drive).</summary>
    public static string SizeText(long sizeBytes)
    {
        if (sizeBytes >= 1_000_000_000_000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(sizeBytes / 1e12, 1):0.#} TB");
        }

        return sizeBytes >= 1_000_000_000
            ? string.Create(CultureInfo.InvariantCulture, $"{Math.Round(sizeBytes / 1e9):0} GB")
            : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, Math.Round(sizeBytes / 1e6)):0} MB");
    }

    public static bool Matches(string? typed, DiskInfo disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        var t = Squash(typed);
        if (t.Length == 0)
        {
            return false;
        }

        return t == Squash(SizeText(disk.SizeBytes))
            || disk.Volumes.Any(v => !string.IsNullOrWhiteSpace(v.Label) && t == Squash(v.Label));
    }

    private static string Squash(string? s) =>
        string.Concat((s ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
}
