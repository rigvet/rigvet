using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Displays;

internal static class DisplaysProbeFactory
{
    public static IProbe<DisplayReport> Create() =>
        OperatingSystem.IsWindowsVersionAtLeast(10) ? new DisplaysProbe() : UnsupportedProbe<DisplayReport>.Instance;
}
