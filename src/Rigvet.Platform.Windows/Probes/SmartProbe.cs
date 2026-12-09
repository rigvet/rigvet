using System.Runtime.Versioning;
using Microsoft.Management.Infrastructure;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Rigvet.Core.Smart;
using Rigvet.Platform.Windows.Cim;
using Rigvet.Platform.Windows.Native;

namespace Rigvet.Platform.Windows.Probes;

/// <summary>
/// Storage health. With admin rights and a local smartctl: smartctl. Otherwise the native sources —
/// the NVMe health log (often readable without admin) and <c>MSFT_StorageReliabilityCounter</c> (admin only).
/// USB-bridged disks that return nothing are reported as "not available through this adapter", never as healthy.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed class SmartProbe(IElevation elevation) : ISmartProbe
{
    internal const string ElevationNote = "Detailed health counters need administrator rights.";

    public async Task<ProbeResult<SmartReport>> GetAsync(CancellationToken cancellationToken = default)
    {
        var elevated = elevation.IsElevated;
        IReadOnlyList<SmartDiskHealth> fromSmartctl = elevated ? await TrySmartctlAsync(cancellationToken).ConfigureAwait(false) : [];

        return await ProbeRunner.RunAsync("Storage health", ct =>
        {
            var native = ReadNative(elevated, ct);
            var merged = MergeSmartctl(fromSmartctl, native);
            if (merged.Count == 0)
            {
                return ProbeResult<SmartReport>.Unavailable("No physical disks found.");
            }

            var anyDetail = merged.Any(HasDetail);
            if (!elevated && !anyDetail)
            {
                return ProbeResult<SmartReport>.NeedsElevation(
                    "Reading storage health needs administrator rights. Restart Rigvet as administrator to see temperature, wear and error counters.");
            }

            return ProbeResult<SmartReport>.Ok(new SmartReport(merged));
        }, cancellationToken).ConfigureAwait(false);
    }

    internal static bool HasDetail(SmartDiskHealth d) =>
        d.TemperatureCelsius is not null || d.PowerOnHours is not null || d.PercentageUsed is not null
        || d.ReadErrorsTotal is not null || d.MediaErrors is not null || d.Attributes.Count > 0;

    private static async Task<IReadOnlyList<SmartDiskHealth>> TrySmartctlAsync(CancellationToken ct)
    {
        try
        {
            var runner = new SmartctlRunner();
            if (!runner.IsAvailable)
            {
                return [];
            }

            var list = new List<SmartDiskHealth>();
            foreach (var device in await runner.ScanAsync(ct).ConfigureAwait(false))
            {
                var health = await runner.ReadAsync(device, SmartctlDiskNumber(device.Name), ct).ConfigureAwait(false);
                if (health is not null)
                {
                    list.Add(health);
                }
            }

            return list;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return []; // smartctl missing, failing, or not implemented yet: native fallback
        }
    }

    /// <summary>smartctl on Windows names <c>\\.\PhysicalDriveN</c> as <c>/dev/sdX</c> (a = 0). NVMe names (<c>/dev/nvme0</c>) don't map.</summary>
    internal static int? SmartctlDiskNumber(string? name)
    {
        if (name is null || !name.StartsWith("/dev/sd", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var letters = name[7..];
        if (letters.Length is 0 or > 2 || !letters.All(char.IsAsciiLetterLower))
        {
            return null;
        }

        return letters.Length == 1 ? letters[0] - 'a' : ((letters[0] - 'a' + 1) * 26) + (letters[1] - 'a');
    }

    /// <summary>smartctl entries win; native entries fill disks smartctl didn't cover (matched by number or serial).</summary>
    internal static IReadOnlyList<SmartDiskHealth> MergeSmartctl(IReadOnlyList<SmartDiskHealth> smartctl, IReadOnlyList<SmartDiskHealth> native)
    {
        if (smartctl.Count == 0)
        {
            return native;
        }

        var result = new List<SmartDiskHealth>();
        var usedNative = new HashSet<SmartDiskHealth>(ReferenceEqualityComparer.Instance);
        foreach (var s in smartctl)
        {
            var match = native.FirstOrDefault(n => !usedNative.Contains(n) && (
                (s.DiskNumber is not null && n.DiskNumber == s.DiskNumber)
                || (s.SerialNumber is not null && n.SerialNumber is not null && SerialsMatch(s.SerialNumber, n.SerialNumber))));
            if (match is not null)
            {
                usedNative.Add(match);
                result.Add(s with { DiskNumber = s.DiskNumber ?? match.DiskNumber });
            }
            else
            {
                result.Add(s);
            }
        }

        result.AddRange(native.Where(n => !usedNative.Contains(n)));
        return result.OrderBy(d => d.DiskNumber ?? int.MaxValue).ToList();
    }

    private static bool SerialsMatch(string a, string b)
    {
        static string Norm(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return Norm(a) == Norm(b);
    }

    private static List<SmartDiskHealth> ReadNative(bool elevated, CancellationToken ct)
    {
        using var cim = new CimQuery(ct);
        using var options = cim.Options();
        var physical = cim.Session.QueryInstances(CimQuery.Storage, "WQL", "SELECT * FROM MSFT_PhysicalDisk", options).ToList();
        try
        {
            var result = new List<SmartDiskHealth>();
            foreach (var instance in physical)
            {
                ct.ThrowIfCancellationRequested();
                var pd = CimQuery.ToRow(instance);
                if (pd.Int("DeviceId") is not { } number)
                {
                    continue;
                }

                var model = pd.Str("FriendlyName") ?? pd.Str("Model") ?? $"Disk {number}";
                var serial = pd.Str("SerialNumber");
                var bus = DiskMapper.MapBusType(pd.Int("BusType"));
                var osVerdict = SmartMapper.VerdictFromHealthStatus(pd.Int("HealthStatus"), null);

                SmartDiskHealth? fromCounter = null;
                string? counterNote = null;
                if (elevated)
                {
                    try
                    {
                        using var counterOptions = cim.Options();
                        var counter = cim.Session.EnumerateAssociatedInstances(
                            CimQuery.Storage, instance, "MSFT_PhysicalDiskToStorageReliabilityCounter", "MSFT_StorageReliabilityCounter",
                            null, null, counterOptions).FirstOrDefault();
                        using (counter)
                        {
                            var candidate = SmartMapper.FromReliabilityCounter(pd, counter is null ? null : CimQuery.ToRow(counter));
                            fromCounter = HasDetail(candidate) ? candidate : null;
                        }
                    }
                    catch (CimException ex)
                    {
                        counterNote = $"Reliability counters unavailable: {ex.Message.Trim()}";
                    }
                }

                SmartDiskHealth? fromNvme = null;
                if (bus == DiskBusType.Nvme && NvmeHealthReader.TryRead(number, out _) is { } log)
                {
                    fromNvme = SmartMapper.FromNvmeLog(number, model, serial, log, osVerdict);
                }

                SmartDiskHealth entry;
                if (fromNvme is not null)
                {
                    entry = fromCounter is null ? fromNvme : SmartMapper.Merge(fromNvme, fromCounter);
                }
                else if (fromCounter is not null)
                {
                    entry = fromCounter;
                }
                else if (bus == DiskBusType.Usb)
                {
                    entry = SmartMapper.NotAvailableThroughAdapter(number, model, serial);
                }
                else
                {
                    // Only Windows' own health status is known.
                    entry = SmartMapper.FromReliabilityCounter(pd, null) with
                    {
                        Verdict = osVerdict,
                        Note = elevated ? counterNote ?? "Windows returned no health counters for this disk." : ElevationNote,
                    };
                }

                result.Add(entry);
            }

            return result.OrderBy(d => d.DiskNumber).ToList();
        }
        finally
        {
            foreach (var i in physical)
            {
                i.Dispose();
            }
        }
    }
}
