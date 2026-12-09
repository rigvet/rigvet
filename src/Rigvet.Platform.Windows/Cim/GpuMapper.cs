using System.Globalization;
using System.Text.RegularExpressions;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Cim;

/// <summary>Registry values of the display adapter's driver key (Control\Class\{4d36e968-...}\NNNN).</summary>
internal sealed record GpuRegistryInfo(object? QwMemorySize, object? MemorySize);

/// <summary>Maps <c>Win32_VideoController</c> + registry VRAM + GPU Engine perf counters to <see cref="GpuInfo"/>.</summary>
internal static partial class GpuMapper
{
    public static IReadOnlyList<GpuInfo> Map(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> controllers,
        Func<string?, GpuRegistryInfo?> registryLookup,
        double? overallLoadPercent,
        int? driverResetsLast30Days)
    {
        // Engine counters are keyed by adapter LUID, which Win32_VideoController doesn't expose.
        // With a single adapter the mapping is unambiguous; otherwise leave load unknown rather than guess.
        var assignLoad = controllers.Count == 1;

        return controllers.Select(row =>
        {
            var pnp = row.Str("PNPDeviceID");
            var reg = registryLookup(pnp);
            return new GpuInfo(
                Name: row.Str("Name") ?? "Display adapter",
                Vendor: row.Str("AdapterCompatibility") ?? VendorFromPnpId(pnp),
                DriverVersion: row.Str("DriverVersion"),
                DriverDate: row.Date("DriverDate"),
                VramBytes: SelectVramBytes(reg?.QwMemorySize, reg?.MemorySize, row.Long("AdapterRAM")),
                HorizontalResolution: row.Int("CurrentHorizontalResolution") is > 0 and var h ? (int?)h : null,
                VerticalResolution: row.Int("CurrentVerticalResolution") is > 0 and var v ? (int?)v : null,
                RefreshRateHz: row.Int("CurrentRefreshRate") is > 1 and var r ? (int?)r : null,
                LoadPercent: assignLoad ? overallLoadPercent : null,
                DriverResetsLast30Days: driverResetsLast30Days,
                Status: row.Str("Status"));
        }).ToList();
    }

    /// <summary>
    /// Real VRAM: <c>HardwareInformation.qwMemorySize</c> (QWORD, not capped), then <c>HardwareInformation.MemorySize</c>
    /// (DWORD or 4/8-byte binary), then <c>AdapterRAM</c> (a uint32, so it is capped at 4 GB).
    /// </summary>
    internal static long? SelectVramBytes(object? qwMemorySize, object? memorySize, long? adapterRam)
    {
        if (RegistryNumber(qwMemorySize) is > 0 and var qw)
        {
            return qw;
        }

        if (RegistryNumber(memorySize) is > 0 and var dw)
        {
            return dw;
        }

        return adapterRam is > 0 ? adapterRam : null;
    }

    /// <summary>Registry values come back as long (QWORD), int (DWORD, may be negative when ≥ 2 GB), or byte[] (BINARY).</summary>
    internal static long? RegistryNumber(object? value) => value switch
    {
        null => null,
        long l => l,
        ulong ul => ul <= long.MaxValue ? (long)ul : null,
        int i => (uint)i,
        uint u => u,
        byte[] { Length: >= 8 } b => BitConverter.ToInt64(b, 0),
        byte[] { Length: >= 4 } b => BitConverter.ToUInt32(b, 0),
        _ => Props.ToLong(value),
    };

    /// <summary>
    /// Sums <c>UtilizationPercentage</c> of the 3D engines per adapter LUID (instances look like
    /// <c>pid_123_luid_0x00000000_0x0000D1E6_phys_0_eng_0_engtype_3D</c>) and caps each adapter at 100.
    /// </summary>
    internal static IReadOnlyDictionary<string, double> LoadByAdapter(IEnumerable<(string? Name, double? Utilization)> engines)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, util) in engines)
        {
            if (name is null || util is null || !name.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var m = LuidRegex().Match(name);
            if (!m.Success)
            {
                continue;
            }

            var luid = m.Groups[1].Value;
            result[luid] = Math.Min(100, result.GetValueOrDefault(luid) + Math.Max(0, util.Value));
        }

        return result;
    }

    /// <summary>Overall load = the busiest adapter, or null if there were no 3D engine counters.</summary>
    internal static double? OverallLoad(IReadOnlyDictionary<string, double> byAdapter) =>
        byAdapter.Count == 0 ? null : byAdapter.Values.Max();

    internal static string? VendorFromPnpId(string? pnpDeviceId)
    {
        if (pnpDeviceId is null)
        {
            return null;
        }

        var m = VenRegex().Match(pnpDeviceId);
        if (!m.Success)
        {
            return null;
        }

        return int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) switch
        {
            0x10DE => "NVIDIA",
            0x1002 or 0x1022 => "AMD",
            0x8086 => "Intel",
            0x1414 => "Microsoft",
            0x5143 => "Qualcomm",
            0x1AB8 => "Parallels",
            0x15AD => "VMware",
            0x80EE => "VirtualBox",
            _ => null,
        };
    }

    [GeneratedRegex(@"luid_(0x[0-9a-f]+_0x[0-9a-f]+)", RegexOptions.IgnoreCase)]
    private static partial Regex LuidRegex();

    [GeneratedRegex(@"VEN_([0-9a-f]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VenRegex();
}
