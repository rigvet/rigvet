using System.Globalization;
using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.Sensors;

/// <summary>Maps CIM rows (thermal zones, fans) to sensor readings. Pure; unit-tested with fixture rows.</summary>
internal static class SensorMapper
{
    /// <summary>Unused zones report exactly 0 °C (2732); real readings inside a running PC are above that.</summary>
    private static bool IsReal(double? celsius) => celsius is { } c && c > 0 && TemperatureThresholds.IsPlausible(c);

    /// <summary>
    /// <c>Win32_PerfFormattedData_Counters_ThermalZoneInformation</c>: <c>HighPrecisionTemperature</c> in tenths of a kelvin,
    /// <c>Temperature</c> in whole kelvin. Names look like <c>\_TZ.THM0</c>.
    /// </summary>
    public static List<TemperatureReading> ThermalZones(IEnumerable<IReadOnlyDictionary<string, object?>> rows) =>
        rows.Select(r => (Name: ZoneName(r.Str("Name")), Celsius: SensorMath.DeciKelvinToCelsius(r.Long("HighPrecisionTemperature"))
                ?? SensorMath.KelvinToCelsius(r.Long("Temperature"))))
            .Where(z => IsReal(z.Celsius))
            .Select(z => new TemperatureReading(SensorKind.ThermalZone, z.Name, SensorSource.ThermalZoneCounter, z.Celsius!.Value))
            .ToList();

    /// <summary><c>MSAcpi_ThermalZoneTemperature</c>: <c>CurrentTemperature</c> in tenths of a kelvin; <c>InstanceName</c> like <c>ACPI\ThermalZone\THM0_0</c>.</summary>
    public static List<TemperatureReading> AcpiZones(IEnumerable<IReadOnlyDictionary<string, object?>> rows) =>
        rows.Select(r => (Name: ZoneName(r.Str("InstanceName")), Celsius: SensorMath.DeciKelvinToCelsius(r.Long("CurrentTemperature"))))
            .Where(z => IsReal(z.Celsius))
            .Select(z => new TemperatureReading(SensorKind.ThermalZone, z.Name, SensorSource.AcpiThermalZone, z.Celsius!.Value))
            .ToList();

    /// <summary><c>Win32_Fan</c>: <c>DesiredSpeed</c> is the requested speed in RPM (Windows has no measured fan speed).</summary>
    public static List<FanReading> Fans(IEnumerable<IReadOnlyDictionary<string, object?>> rows) =>
        rows.Select((r, i) => new FanReading(
                r.Str("Name") ?? r.Str("Caption") ?? r.Str("DeviceID") ?? "Fan " + (i + 1).ToString(CultureInfo.InvariantCulture),
                r.Long("DesiredSpeed") is { } rpm and > 0 ? rpm : null,
                r.Str("Status")))
            .ToList();

    /// <summary><c>\_TZ.THM0</c> / <c>ACPI\ThermalZone\THM0_0</c> → <c>THM0</c>.</summary>
    internal static string ZoneName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "?";
        }

        var s = raw.Trim();
        var cut = Math.Max(s.LastIndexOf('\\'), s.LastIndexOf('.'));
        if (cut >= 0 && cut < s.Length - 1)
        {
            s = s[(cut + 1)..];
        }

        if (s.EndsWith("_0", StringComparison.Ordinal) && s.Length > 2)
        {
            s = s[..^2];
        }

        return s;
    }
}
