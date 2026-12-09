using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Startup;

internal static class StartupProbeFactory
{
    public static IProbe<StartupReport> Create() =>
        OperatingSystem.IsWindows() ? new StartupProbe() : UnsupportedProbe<StartupReport>.Instance;
}
