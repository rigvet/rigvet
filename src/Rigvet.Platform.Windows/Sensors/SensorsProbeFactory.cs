using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Sensors;

internal static class SensorsProbeFactory
{
    public static IProbe<SensorReport> Create() =>
        OperatingSystem.IsWindowsVersionAtLeast(6, 0, 6000) ? new SensorsProbe() : UnsupportedProbe<SensorReport>.Instance;
}
