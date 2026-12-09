namespace Rigvet.Core.Models;

/// <summary>What a temperature sensor measures. Thresholds differ per kind.</summary>
public enum SensorKind { ThermalZone, Drive, Gpu, Cpu, Fan }

/// <summary>Where a reading came from (shown next to the value so the user can judge it).</summary>
public enum SensorSource
{
    /// <summary><c>Win32_PerfFormattedData_Counters_ThermalZoneInformation</c> (no admin).</summary>
    ThermalZoneCounter,

    /// <summary><c>root\wmi MSAcpi_ThermalZoneTemperature</c> (usually admin only).</summary>
    AcpiThermalZone,

    /// <summary>Drive temperature from the storage health (SMART) probe.</summary>
    Smart,

    /// <summary>GPU driver performance data (D3DKMT adapter perf data, WDDM 2.4+).</summary>
    GpuDriver,

    /// <summary><c>Win32_Fan</c>.</summary>
    Win32Fan,
}

public enum TemperatureLevel { Normal, Warm, Hot }

/// <summary>Why a sensor group has no readings.</summary>
public enum SensorGapReason
{
    /// <summary>Windows has the data but only gives it to administrators.</summary>
    NeedsElevation,

    /// <summary>Windows does not expose it on this PC (without a kernel driver).</summary>
    NotExposed,
}

/// <summary>
/// Temperatures and fans where Windows exposes them without a kernel driver. Groups without readings are listed in
/// <see cref="Gaps"/> so the UI can say so honestly instead of showing a made-up value.
/// </summary>
public sealed record SensorReport(
    IReadOnlyList<TemperatureReading> Temperatures,
    IReadOnlyList<FanReading> Fans,
    IReadOnlyList<SensorGap> Gaps);

public sealed record TemperatureReading(SensorKind Kind, string Name, SensorSource Source, double Celsius)
{
    public TemperatureLevel Level => TemperatureThresholds.Classify(Kind, Celsius);
}

/// <summary>A fan from <c>Win32_Fan</c>. Most PCs report none; it reports the target speed, not a measured one.</summary>
public sealed record FanReading(string Name, long? TargetRpm, string? Status);

public sealed record SensorGap(SensorKind Kind, SensorGapReason Reason, string? Detail = null);

/// <summary>Normal / warm / hot bands per sensor kind (conservative, typical for consumer hardware).</summary>
public static class TemperatureThresholds
{
    /// <summary>(warm from, hot from) in °C.</summary>
    public static (double Warm, double Hot) For(SensorKind kind) => kind switch
    {
        // NVMe controllers start throttling around 70–80 °C; HDDs prefer to stay below 50 °C.
        SensorKind.Drive => (55, 70),
        SensorKind.Gpu => (80, 90),
        SensorKind.Cpu => (85, 95),
        _ => (70, 85),
    };

    public static TemperatureLevel Classify(SensorKind kind, double celsius)
    {
        var (warm, hot) = For(kind);
        return celsius >= hot ? TemperatureLevel.Hot : celsius >= warm ? TemperatureLevel.Warm : TemperatureLevel.Normal;
    }

    /// <summary>Values outside this range are sensor glitches or placeholders (0 K, 255 °C) and are dropped.</summary>
    public static bool IsPlausible(double celsius) => celsius is > -40 and < 150;
}

/// <summary>Unit conversions and merging for sensor readings.</summary>
public static class SensorMath
{
    /// <summary>
    /// Tenths of a kelvin (ACPI, and the thermal zone counter's HighPrecisionTemperature) to °C. ACPI firmware uses 2732 for 0 °C,
    /// so that offset gives the value the firmware meant (3232 → 50.0 °C, not 50.05).
    /// </summary>
    public static double? DeciKelvinToCelsius(long? deciKelvin) =>
        deciKelvin is { } dk and > 0 ? (dk - 2732) / 10.0 : null;

    /// <summary>Whole kelvin (the thermal zone counter's Temperature) to °C, with the same 273.2 offset.</summary>
    public static double? KelvinToCelsius(long? kelvin) => kelvin is { } k and > 0 ? DeciKelvinToCelsius(k * 10) : null;

    /// <summary>Tenths of a degree Celsius (GPU driver perf data); 0 means "not reported".</summary>
    public static double? DeciCelsiusToCelsius(long? deciCelsius) => deciCelsius is { } dc and > 0 ? Math.Round(dc / 10.0, 1) : null;

    /// <summary>Drive temperatures from the SMART report, one per disk with a plausible value.</summary>
    public static IReadOnlyList<TemperatureReading> FromSmart(SmartReport? smart) =>
        smart is null
            ? []
            : smart.Disks
                .Where(d => d.TemperatureCelsius is { } t && TemperatureThresholds.IsPlausible(t))
                .Select(d => new TemperatureReading(SensorKind.Drive, d.Model, SensorSource.Smart, d.TemperatureCelsius!.Value))
                .ToList();

    /// <summary>Replaces the drive readings and drive gap of a report (drives are read less often than the rest).</summary>
    public static SensorReport WithDrives(SensorReport report, IReadOnlyList<TemperatureReading> drives, SensorGap? driveGap)
    {
        var gaps = report.Gaps.Where(g => g.Kind != SensorKind.Drive).ToList();
        if (drives.Count == 0 && driveGap is not null)
        {
            gaps.Add(driveGap);
        }

        var temps = report.Temperatures.Where(t => t.Kind != SensorKind.Drive).Concat(drives).ToList();
        return report with { Temperatures = temps, Gaps = gaps };
    }
}
