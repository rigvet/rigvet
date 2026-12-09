using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Management.Infrastructure;
using Rigvet.Core.Format;
using Rigvet.Core.Helper;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.Format;

/// <summary>
/// The Windows Storage Management API part of a format (root\Microsoft\Windows\Storage, in-process through
/// Microsoft.Management.Infrastructure): find the partition Rigvet just wrote, quick-format it with MSFT_Volume.Format
/// when Windows does the file system, and make sure it gets a drive letter. Runs only after <c>RawDisk</c> is disposed.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal static class FormatCim
{
    private static readonly TimeSpan MountTimeout = TimeSpan.FromSeconds(45);

    /// <returns>The drive letter ("E"), or null if Windows did not assign one.</returns>
    /// <param name="from">Progress fraction already reached.</param>
    public static string? Finish(FormatPlan plan, int diskNumber, IHelperReporter reporter, double from, CancellationToken ct)
    {
        using var cim = new CimQuery(ct);
        reporter.Progress(from, "Waiting for Windows to see the new partition.");
        var volumePath = WaitForVolume(cim, plan, diskNumber, ct)
            ?? throw new HelperCommandException(string.Create(CultureInfo.InvariantCulture,
                $"The new partition table was written, but Windows did not mount the partition within {MountTimeout.TotalSeconds:0} seconds. Unplug and replug the drive, then try again."));
        reporter.Log("Windows mounted the new partition as " + volumePath + ".");

        if (!plan.CustomFat32)
        {
            reporter.Progress(from + ((1 - from) * 0.2), $"Formatting as {FormatRules.Name(plan.FileSystem)}.");
            FormatVolume(cim, volumePath, plan, ct);
            reporter.Log($"Windows quick-formatted the partition as {FormatRules.Name(plan.FileSystem)}.");
        }

        reporter.Progress(from + ((1 - from) * 0.8), "Assigning a drive letter.");
        var letter = EnsureDriveLetter(cim, plan, diskNumber, reporter, ct);

        // Read back what Windows sees. A custom FAT32 volume that does not mount as FAT32 is a failure.
        var (fs, label) = WaitForFileSystem(cim, volumePath, ct);
        reporter.Log(string.Create(CultureInfo.InvariantCulture,
            $"Windows sees a {fs ?? "RAW"} volume{(letter is null ? "" : $" on {letter}:")}{(string.IsNullOrEmpty(label) ? "" : $" labelled \"{label}\"")}."));
        if (!string.Equals(fs, FormatRules.Name(plan.FileSystem), StringComparison.OrdinalIgnoreCase))
        {
            throw new HelperCommandException($"Windows reports the new volume as {fs ?? "RAW"}, not {FormatRules.Name(plan.FileSystem)}. Try again.");
        }

        return letter;
    }

    /// <summary>
    /// Polls until the storage provider shows our partition with a volume. The provider caches layouts, so at first the disk
    /// must carry the new MBR signature / GPT disk GUID; if the provider never reports those, after a while the partition's
    /// exact offset and size are accepted instead.
    /// </summary>
    private static string? WaitForVolume(CimQuery cim, FormatPlan plan, int diskNumber, CancellationToken ct)
    {
        var start = DateTime.UtcNow;
        for (var attempt = 0; DateTime.UtcNow - start < MountTimeout; attempt++)
        {
            if (attempt % 4 == 0)
            {
                RefreshCache(cim, diskNumber);
            }

            var strict = DateTime.UtcNow - start < MountTimeout / 3;
            if (!strict || DiskMatches(cim, plan, diskNumber))
            {
                using var partition = FindPartition(cim, plan, diskNumber);
                var row = partition is null ? null : CimQuery.ToRow(partition);
                if (row is not null && (strict || row.Long("Size") == plan.Partition.SizeBytes) && VolumePathOf(row) is { } path)
                {
                    return path;
                }
            }

            ct.WaitHandle.WaitOne(500);
            ct.ThrowIfCancellationRequested();
        }

        return null;
    }

    /// <summary>The provider caches disks; make sure it is not showing the layout from before the format.</summary>
    private static bool DiskMatches(CimQuery cim, FormatPlan plan, int diskNumber)
    {
        var disk = cim.TryQuery(CimQuery.Storage, Inv($"SELECT Number, Signature, Guid, PartitionStyle FROM MSFT_Disk WHERE Number = {diskNumber}"))
            .FirstOrDefault();
        if (disk is null)
        {
            return false;
        }

        return plan.Scheme == PartitionScheme.Mbr
            ? disk.Long("Signature") == plan.Ids.DiskSignature
            : Guid.TryParse(disk.Str("Guid"), out var g) && g == plan.Ids.DiskGuid;
    }

    private static CimInstance? FindPartition(CimQuery cim, FormatPlan plan, int diskNumber)
    {
        using var options = cim.Options();
        CimInstance? found = null;
        foreach (var p in cim.Session.QueryInstances(CimQuery.Storage, "WQL", Inv($"SELECT * FROM MSFT_Partition WHERE DiskNumber = {diskNumber}"), options))
        {
            if (found is null && CimQuery.ToRow(p).Long("Offset") == plan.Partition.OffsetBytes)
            {
                found = p;
            }
            else
            {
                p.Dispose();
            }
        }

        return found;
    }

    internal static string? VolumePathOf(Row partition) =>
        partition.Strings("AccessPaths").FirstOrDefault(p => p.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase));

    private static void FormatVolume(CimQuery cim, string volumePath, FormatPlan plan, CancellationToken ct)
    {
        using var volume = FindVolume(cim, volumePath)
            ?? throw new HelperCommandException("Windows did not list the new volume, so it could not be formatted. Try again.");
        using var args = new CimMethodParametersCollection
        {
            CimMethodParameter.Create("FileSystem", FormatRules.Name(plan.FileSystem), CimType.String, CimFlags.In),
            CimMethodParameter.Create("Full", false, CimType.Boolean, CimFlags.In),
            CimMethodParameter.Create("Force", true, CimType.Boolean, CimFlags.In),
        };
        if (!string.IsNullOrEmpty(plan.Label))
        {
            args.Add(CimMethodParameter.Create("FileSystemLabel", plan.Label, CimType.String, CimFlags.In));
        }

        ct.ThrowIfCancellationRequested();
        using var options = cim.Options();
        CimMethodResult result;
        try
        {
            result = cim.Session.InvokeMethod(CimQuery.Storage, volume, "Format", args, options);
        }
        catch (CimException ex)
        {
            throw new HelperCommandException($"Windows could not format the new partition: {ex.Message.Trim()}");
        }

        using (result)
        {
            var code = Convert.ToUInt32(result.ReturnValue.Value, CultureInfo.InvariantCulture);
            if (code != 0)
            {
                throw new HelperCommandException(Inv($"Windows could not format the new partition (MSFT_Volume.Format returned {code}{ExtendedStatus(result)})."));
            }
        }
    }

    private static string ExtendedStatus(CimMethodResult result)
    {
        try
        {
            var value = result.OutParameters["ExtendedStatus"]?.Value;
            var message = value switch
            {
                CimInstance i => i.CimInstanceProperties["Message"]?.Value as string,
                string s => s,
                _ => null,
            };
            return string.IsNullOrWhiteSpace(message) ? "" : ": " + message.Trim();
        }
        catch (CimException)
        {
            return "";
        }
    }

    private static CimInstance? FindVolume(CimQuery cim, string volumePath)
    {
        using var options = cim.Options();
        CimInstance? found = null;
        foreach (var v in cim.Session.QueryInstances(CimQuery.Storage, "WQL", "SELECT * FROM MSFT_Volume", options))
        {
            if (found is null && SamePath(CimQuery.ToRow(v).Str("Path"), volumePath))
            {
                found = v;
            }
            else
            {
                v.Dispose();
            }
        }

        return found;
    }

    private static string? EnsureDriveLetter(CimQuery cim, FormatPlan plan, int diskNumber, IHelperReporter reporter, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var partition = FindPartition(cim, plan, diskNumber);
            if (partition is null)
            {
                RefreshCache(cim, diskNumber);
            }
            else if (DriveLetterOf(CimQuery.ToRow(partition)) is { } letter)
            {
                return letter;
            }
            else if (attempt is 0 or 4)
            {
                using var args = new CimMethodParametersCollection
                {
                    CimMethodParameter.Create("AssignDriveLetter", true, CimType.Boolean, CimFlags.In),
                };
                try
                {
                    using var options = cim.Options();
                    using var result = cim.Session.InvokeMethod(CimQuery.Storage, partition, "AddAccessPath", args, options);
                    var code = Convert.ToUInt32(result.ReturnValue.Value, CultureInfo.InvariantCulture);
                    if (code != 0)
                    {
                        reporter.Log(Inv($"Windows did not assign a drive letter (AddAccessPath returned {code})."));
                    }
                }
                catch (CimException ex)
                {
                    reporter.Log("Windows did not assign a drive letter: " + ex.Message.Trim());
                }

                RefreshCache(cim, diskNumber);
            }

            ct.WaitHandle.WaitOne(500);
            ct.ThrowIfCancellationRequested();
        }

        reporter.Log("The new volume has no drive letter. Assign one in Disk Management if you need it.");
        return null;
    }

    internal static string? DriveLetterOf(Row partition)
    {
        var s = partition.Str("DriveLetter");
        return s is { Length: 1 } && char.IsAsciiLetter(s[0]) ? s.ToUpperInvariant() : null;
    }

    private static (string? FileSystem, string? Label) WaitForFileSystem(CimQuery cim, string volumePath, CancellationToken ct)
    {
        Row? row = null;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            row = cim.TryQuery(CimQuery.Storage, "SELECT Path, FileSystem, FileSystemLabel FROM MSFT_Volume")
                .FirstOrDefault(r => SamePath(r.Str("Path"), volumePath));
            if (row?.Str("FileSystem") is { } fs && !fs.Equals("RAW", StringComparison.OrdinalIgnoreCase))
            {
                return (fs, row.Str("FileSystemLabel"));
            }

            ct.WaitHandle.WaitOne(500);
            ct.ThrowIfCancellationRequested();
        }

        return (row?.Str("FileSystem"), row?.Str("FileSystemLabel"));
    }

    /// <summary>Best effort: MSFT_StorageSetting.UpdateHostStorageCache and MSFT_Disk.Refresh (Update-HostStorageCache / Update-Disk).</summary>
    private static void RefreshCache(CimQuery cim, int diskNumber)
    {
        try
        {
            using var options = cim.Options();
            using var none = new CimMethodParametersCollection();
            using var r = cim.Session.InvokeMethod(CimQuery.Storage, "MSFT_StorageSetting", "UpdateHostStorageCache", none, options);
        }
        catch (CimException)
        {
        }

        try
        {
            using var options = cim.Options();
            foreach (var disk in cim.Session.QueryInstances(CimQuery.Storage, "WQL", Inv($"SELECT * FROM MSFT_Disk WHERE Number = {diskNumber}"), options))
            {
                using (disk)
                {
                    using var none = new CimMethodParametersCollection();
                    using var r = cim.Session.InvokeMethod(CimQuery.Storage, disk, "Refresh", none, options);
                }
            }
        }
        catch (CimException)
        {
        }
    }

    private static bool SamePath(string? a, string b) =>
        a is not null && string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
