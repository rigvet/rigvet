namespace Rigvet.Core.Models;

public sealed record CpuReport(IReadOnlyList<CpuInfo> Processors);

public sealed record CpuInfo(
    string Name,
    string? Manufacturer,
    string? Architecture,
    int? PhysicalCores,
    int? LogicalProcessors,
    int? BaseClockMHz,
    int? CurrentClockMHz,
    long? L2CacheBytes,
    long? L3CacheBytes,
    string? Socket,
    bool? VirtualizationEnabled,
    /// <summary>Total load 0–100, sampled at report time.</summary>
    double? LoadPercent,
    /// <summary>Current performance vs base clock in percent (&gt;100 = boost, well below 100 under load = throttling).</summary>
    double? PerformancePercent);
