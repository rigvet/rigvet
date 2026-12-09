using System.Runtime.Versioning;
using Rigvet.Core.Helper;
using Rigvet.Core.Models;
using Rigvet.Core.Safety;
using Rigvet.Platform.Windows.Probes;

namespace Rigvet.Platform.Windows.DiskAccess;

/// <summary>
/// The helper's own copy of the target checks. Every disk-writing handler calls <see cref="Verify"/> on a fresh disk list
/// before it touches the disk, and again right before the first write: the app is not trusted.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal static class TargetGuard
{
    /// <returns>The disk as it is now.</returns>
    /// <exception cref="HelperCommandException">The disk is gone, changed, is the system disk, or isn't allowed.</exception>
    public static DiskInfo Verify(DiskIdentity expected, bool advanced, CancellationToken cancellationToken) =>
        Verify(expected, advanced, DiskProbe.Read(cancellationToken), Environment.GetEnvironmentVariable("SystemDrive"));

    /// <summary>Pure part, for tests.</summary>
    internal static DiskInfo Verify(DiskIdentity expected, bool advanced, IReadOnlyList<DiskInfo> disks, string? systemDrive)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var current = disks.FirstOrDefault(d => d.Number == expected.Number);
        var mismatches = IdentityCheck.Compare(expected, current);
        if (mismatches.Count > 0)
        {
            throw new HelperCommandException(mismatches.Contains(IdentityCheck.Mismatch.NotFound)
                ? $"Disk {expected.Number} is no longer connected. Nothing was written."
                : $"Disk {expected.Number} is not the disk you selected any more ({string.Join(", ", mismatches)} changed). Nothing was written.");
        }

        var verdict = TargetPolicy.Evaluate(current!, new TargetPolicyOptions(advanced), systemDrive);
        if (verdict.IsHidden)
        {
            throw new HelperCommandException("That is the system disk. Rigvet never writes to it.");
        }

        if (!verdict.IsAllowed)
        {
            throw new HelperCommandException($"Disk {expected.Number} can't be used: {string.Join(", ", verdict.Blocks)}. Nothing was written.");
        }

        return current!;
    }
}
