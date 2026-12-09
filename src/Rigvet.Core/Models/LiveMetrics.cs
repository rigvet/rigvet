namespace Rigvet.Core.Models;

/// <summary>Cheap snapshot polled by the dashboard while it is visible.</summary>
public sealed record LiveMetrics(
    DateTimeOffset Timestamp,
    double? CpuLoadPercent,
    long? MemoryUsedBytes,
    long? MemoryTotalBytes,
    int? BatteryChargePercent,
    bool? IsOnAcPower,
    TimeSpan Uptime);
