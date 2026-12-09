namespace Rigvet.Core.Models;

public sealed record BatteryReport(IReadOnlyList<BatteryInfo> Batteries);

/// <summary>One battery. Capacities are in milliwatt-hours. Any field may be null when the OS does not report it.</summary>
public sealed record BatteryInfo(
    string Name,
    string? Manufacturer,
    string? SerialNumber,
    string? Chemistry,
    long? DesignCapacityMWh,
    long? FullChargeCapacityMWh,
    int? CycleCount,
    int? ChargePercent,
    bool? IsCharging,
    bool? IsOnAcPower)
{
    /// <summary>Full-charge capacity as a percentage of design capacity (wear indicator), or null if unknown.</summary>
    public double? HealthPercent =>
        DesignCapacityMWh is > 0 && FullChargeCapacityMWh is >= 0
            ? Math.Round(FullChargeCapacityMWh.Value * 100.0 / DesignCapacityMWh.Value, 1)
            : null;
}
