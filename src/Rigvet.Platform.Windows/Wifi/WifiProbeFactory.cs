using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Wifi;

internal static class WifiProbeFactory
{
    public static IProbe<WifiReport> Create() =>
        OperatingSystem.IsWindowsVersionAtLeast(6, 0, 6000) ? new WifiProbe() : UnsupportedProbe<WifiReport>.Instance;
}
