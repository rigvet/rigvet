namespace Rigvet.Core.Models;

public enum SmartSource { Smartctl, NativeReliabilityCounter, NativeNvmeLog }

public enum HealthVerdict
{
    Unknown,
    Healthy,
    Warning,
    Failing,
    /// <summary>The USB bridge/adapter blocks SMART. Never show a fake "OK" in this case.</summary>
    NotAvailableThroughAdapter,
}

public sealed record SmartReport(IReadOnlyList<SmartDiskHealth> Disks);

public sealed record SmartDiskHealth(
    int? DiskNumber,
    string Model,
    string? SerialNumber,
    SmartSource Source,
    HealthVerdict Verdict,
    int? TemperatureCelsius,
    long? PowerOnHours,
    long? PowerCycles,
    /// <summary>NVMe "percentage used" / SSD wear 0–100+ (higher = more worn).</summary>
    int? PercentageUsed,
    long? MediaErrors,
    long? ReallocatedSectors,
    long? PendingSectors,
    long? ReadErrorsTotal,
    long? WriteErrorsTotal,
    IReadOnlyList<SmartAttribute> Attributes,
    string? Note)
{
    /// <summary>Host data written over the drive's life in bytes (NVMe "data units written"); null where the drive doesn't report it reliably.</summary>
    public long? DataWrittenBytes { get; init; }
}

/// <summary>ATA SMART attribute row (empty list for NVMe).</summary>
public sealed record SmartAttribute(
    int Id,
    string Name,
    int? Value,
    int? Worst,
    int? Threshold,
    string? Raw,
    bool FailingNow);
