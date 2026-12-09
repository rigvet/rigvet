using System.Runtime.Versioning;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.Sensors;

/// <summary>
/// Thermal zones, GPU temperatures and fans where Windows exposes them without a kernel driver. Drive temperatures come from the
/// SMART probe (the page merges them). CPU package temperature needs a driver and is always reported as a gap.
/// Cheap enough to poll every 2 s while the Temperatures page is visible.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed class SensorsProbe : IProbe<SensorReport>
{
    public Task<ProbeResult<SensorReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Sensors", ct =>
        {
            using var cim = new CimQuery(ct);
            var temps = new List<TemperatureReading>();
            var gaps = new List<SensorGap>();

            var zones = SensorMapper.ThermalZones(cim.TryQuery(CimQuery.Cimv2,
                "SELECT Name, Temperature, HighPrecisionTemperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation"));
            if (zones.Count == 0)
            {
                // The ACPI class covers the same zones; it is usually admin only.
                var acpiRows = cim.TryQuery(CimQuery.Wmi, "SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature", out var error);
                zones = SensorMapper.AcpiZones(acpiRows);
                if (zones.Count == 0)
                {
                    var denied = error is not null && ProbeRunner.Classify(error.NativeErrorCode) == ProbeStatus.NeedsElevation;
                    gaps.Add(new SensorGap(SensorKind.ThermalZone, denied ? SensorGapReason.NeedsElevation : SensorGapReason.NotExposed, error?.Message.Trim()));
                }
            }

            temps.AddRange(zones);

            var gpus = GpuTemperatureReader.Read();
            temps.AddRange(gpus);
            if (gpus.Count == 0)
            {
                gaps.Add(new SensorGap(SensorKind.Gpu, SensorGapReason.NotExposed));
            }

            // Windows has no driver-free interface for CPU package/core temperatures (they need MSR access).
            gaps.Add(new SensorGap(SensorKind.Cpu, SensorGapReason.NotExposed));

            var fans = SensorMapper.Fans(cim.TryQuery(CimQuery.Cimv2, "SELECT Name, Caption, DeviceID, DesiredSpeed, Status FROM Win32_Fan"));
            if (fans.Count == 0)
            {
                gaps.Add(new SensorGap(SensorKind.Fan, SensorGapReason.NotExposed));
            }

            return ProbeResult<SensorReport>.Ok(new SensorReport(temps, fans, gaps));
        }, cancellationToken);
}
