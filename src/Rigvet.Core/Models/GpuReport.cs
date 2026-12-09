namespace Rigvet.Core.Models;

/// <summary>"GPU report", not "GPU health": health is not a measurable thing across vendors.</summary>
public sealed record GpuReport(IReadOnlyList<GpuInfo> Adapters);

public sealed record GpuInfo(
    string Name,
    string? Vendor,
    string? DriverVersion,
    DateTimeOffset? DriverDate,
    long? VramBytes,
    int? HorizontalResolution,
    int? VerticalResolution,
    int? RefreshRateHz,
    /// <summary>3D/compute engine load 0–100, if available.</summary>
    double? LoadPercent,
    /// <summary>Number of display driver resets (Windows Event 4101) in the last 30 days, if available.</summary>
    int? DriverResetsLast30Days,
    string? Status);
