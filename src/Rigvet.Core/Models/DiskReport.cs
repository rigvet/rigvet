namespace Rigvet.Core.Models;

public enum DiskBusType { Unknown, Sata, Sas, Nvme, Usb, Sd, Mmc, Scsi, Raid, Virtual, Other }

public enum DiskMediaType { Unknown, Hdd, Ssd, Scm }

public sealed record DiskReport(IReadOnlyList<DiskInfo> Disks);

/// <summary>
/// A physical disk. Destructive tools identify a disk by <see cref="Number"/> + <see cref="SerialNumber"/> + <see cref="SizeBytes"/>,
/// because disk numbers change when drives are replugged.
/// </summary>
public sealed record DiskInfo(
    int Number,
    string Model,
    string? SerialNumber,
    string? FirmwareVersion,
    long SizeBytes,
    DiskBusType BusType,
    DiskMediaType MediaType,
    string? PartitionStyle,
    bool IsSystem,
    bool IsBoot,
    bool IsRemovable,
    bool IsOffline,
    bool IsReadOnly,
    string? HealthStatus,
    IReadOnlyList<VolumeInfo> Volumes);

public sealed record VolumeInfo(
    string? DriveLetter,
    string? Label,
    string? FileSystem,
    long? SizeBytes,
    long? FreeBytes,
    string? HealthStatus);
