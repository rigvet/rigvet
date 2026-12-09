using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Cim;

/// <summary>Maps <c>Win32_Processor</c> + the <c>Processor Information</c> perf counters to <see cref="CpuInfo"/>.</summary>
internal static class CpuMapper
{
    /// <param name="processors">Win32_Processor rows.</param>
    /// <param name="perfTotal">Win32_PerfFormattedData_Counters_ProcessorInformation for "_Total" (may be null).</param>
    /// <param name="hypervisorPresent">Win32_ComputerSystem.HypervisorPresent; when true, VT-x/AMD-V is on and in use.</param>
    public static IReadOnlyList<CpuInfo> Map(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> processors,
        IReadOnlyDictionary<string, object?>? perfTotal,
        bool? hypervisorPresent)
    {
        var load = perfTotal.Double("PercentProcessorTime") is { } l ? Math.Clamp(l, 0, 100) : (double?)null;
        var perf = perfTotal.Double("PercentProcessorPerformance") is { } p and > 0 ? p : (double?)null;

        return processors.Select(row =>
        {
            var baseMhz = row.Int("MaxClockSpeed") is > 0 and var b ? (int?)b : null;
            var current = baseMhz is { } bm && perf is { } pp
                ? (int)Math.Round(bm * pp / 100.0)
                : row.Int("CurrentClockSpeed") is > 0 and var c ? (int?)c : null;

            var fw = row.Bool("VirtualizationFirmwareEnabled");
            bool? virt = hypervisorPresent == true ? true : fw;

            return new CpuInfo(
                Name: CollapseSpaces(row.Str("Name")) ?? "Processor",
                Manufacturer: VendorName(row.Str("Manufacturer")),
                Architecture: ArchitectureName(row.Int("Architecture")),
                PhysicalCores: row.Int("NumberOfCores"),
                LogicalProcessors: row.Int("NumberOfLogicalProcessors"),
                BaseClockMHz: baseMhz,
                CurrentClockMHz: current,
                L2CacheBytes: row.Long("L2CacheSize") is > 0 and var l2 ? l2 * 1024 : null,
                L3CacheBytes: row.Long("L3CacheSize") is > 0 and var l3 ? l3 * 1024 : null,
                Socket: row.Str("SocketDesignation"),
                VirtualizationEnabled: virt,
                LoadPercent: load,
                PerformancePercent: perf);
        }).ToList();
    }

    internal static string? ArchitectureName(int? code) => code switch
    {
        0 => "x86",
        1 => "MIPS",
        2 => "Alpha",
        3 => "PowerPC",
        5 => "ARM",
        6 => "ia64",
        9 => "x64",
        12 => "ARM64",
        _ => null,
    };

    internal static string? VendorName(string? manufacturer) => manufacturer switch
    {
        "GenuineIntel" => "Intel",
        "AuthenticAMD" => "AMD",
        null => null,
        _ => manufacturer,
    };

    private static string? CollapseSpaces(string? s) =>
        s is null ? null : string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
