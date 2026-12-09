using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.BatteryHistory;

internal static class BatteryHistoryProbeFactory
{
    public static IProbe<BatteryHistoryReport> Create() =>
        OperatingSystem.IsWindows() ? new BatteryHistoryProbe() : UnsupportedProbe<BatteryHistoryReport>.Instance;
}
