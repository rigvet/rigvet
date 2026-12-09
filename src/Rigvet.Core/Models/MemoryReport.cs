namespace Rigvet.Core.Models;

public sealed record MemoryReport(
    long TotalBytes,
    long? AvailableBytes,
    int? SlotsTotal,
    IReadOnlyList<MemoryModule> Modules);

public sealed record MemoryModule(
    string? Slot,
    string? BankLabel,
    string? Manufacturer,
    string? PartNumber,
    string? SerialNumber,
    long CapacityBytes,
    /// <summary>Rated speed in MT/s.</summary>
    int? SpeedMTs,
    /// <summary>Speed the module is actually running at, in MT/s.</summary>
    int? ConfiguredSpeedMTs,
    string? MemoryType,
    string? FormFactor);
