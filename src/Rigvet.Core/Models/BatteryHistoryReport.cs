namespace Rigvet.Core.Models;

/// <summary>
/// Battery capacity over time and recent drain, from the Windows battery report (<c>powercfg /batteryreport /xml</c>).
/// Capacities are in mWh. Values the report doesn't contain are null.
/// </summary>
public sealed record BatteryHistoryReport(
    long? DesignCapacityMWh,
    long? FullChargeCapacityMWh,
    int? CycleCount,
    IReadOnlyList<BatteryCapacityPoint> CapacityHistory,
    BatteryDrainSummary? Drain);

/// <summary>Full-charge capacity during one history period (a day or a week, as Windows recorded it).</summary>
public sealed record BatteryCapacityPoint(DateTimeOffset Start, DateTimeOffset End, long DesignCapacityMWh, long FullChargeCapacityMWh, int? CycleCount)
{
    /// <summary>Full-charge capacity as a percentage of the design capacity, or null when the design capacity is unknown.</summary>
    public double? HealthPercent => DesignCapacityMWh > 0 ? FullChargeCapacityMWh * 100.0 / DesignCapacityMWh : null;
}

/// <summary>Average discharge while on battery over the report window (usually the last 7 days).</summary>
/// <param name="Hours">Time on battery covered by the drain records.</param>
/// <param name="EnergyUsedMWh">Energy drawn from the battery in that time.</param>
/// <param name="AverageMilliwatts">Average discharge power.</param>
/// <param name="PercentPerHour">Average discharge in percent of the full-charge capacity per hour, if known.</param>
/// <param name="Periods">Number of discharge periods the average is based on.</param>
/// <param name="Since">Start of the earliest period.</param>
public sealed record BatteryDrainSummary(double Hours, long EnergyUsedMWh, double AverageMilliwatts, double? PercentPerHour, int Periods, DateTimeOffset Since);
