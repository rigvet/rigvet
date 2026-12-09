using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using global::Windows.Win32;
using global::Windows.Win32.System.SystemInformation;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Native;

/// <summary>
/// Dashboard metrics from three cheap kernel32 calls (no CIM, no allocation beyond the result):
/// CPU load from the <c>GetSystemTimes</c> delta since the previous sample, memory from <c>GlobalMemoryStatusEx</c>,
/// battery from <c>GetSystemPowerStatus</c>.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed class LiveMetricsProbe : ILiveMetricsProbe
{
    private readonly Lock _lock = new();
    private ulong _prevIdle;
    private ulong _prevTotal;

    public LiveMetricsProbe()
    {
        // Baseline so that the first SampleAsync already has a delta.
        if (TryGetTimes(out var idle, out var total))
        {
            _prevIdle = idle;
            _prevTotal = total;
        }
    }

    public Task<LiveMetrics> SampleAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Sample());
    }

    internal LiveMetrics Sample()
    {
        double? cpu = null;
        if (TryGetTimes(out var idle, out var total))
        {
            lock (_lock)
            {
                cpu = CpuLoad(_prevIdle, _prevTotal, idle, total);
                _prevIdle = idle;
                _prevTotal = total;
            }
        }

        long? used = null, totalMem = null;
        var mem = new MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (PInvoke.GlobalMemoryStatusEx(ref mem))
        {
            totalMem = (long)mem.ullTotalPhys;
            used = (long)(mem.ullTotalPhys - mem.ullAvailPhys);
        }

        int? battery = null;
        bool? onAc = null;
        if (PInvoke.GetSystemPowerStatus(out var ps))
        {
            onAc = ps.ACLineStatus switch { 0 => false, 1 => true, _ => null };
            var noBattery = (ps.BatteryFlag & 128) != 0 || ps.BatteryFlag == 255;
            battery = !noBattery && ps.BatteryLifePercent <= 100 ? ps.BatteryLifePercent : null;
        }

        return new LiveMetrics(DateTimeOffset.Now, cpu, used, totalMem, battery, onAc, TimeSpan.FromMilliseconds(Environment.TickCount64));
    }

    /// <summary>Busy share of the elapsed CPU time. Kernel time from GetSystemTimes includes idle time.</summary>
    internal static double? CpuLoad(ulong prevIdle, ulong prevTotal, ulong idle, ulong total)
    {
        if (total <= prevTotal || idle < prevIdle)
        {
            return null;
        }

        var dTotal = total - prevTotal;
        var dIdle = Math.Min(idle - prevIdle, dTotal);
        return Math.Round((dTotal - dIdle) * 100.0 / dTotal, 1);
    }

    private static bool TryGetTimes(out ulong idle, out ulong total)
    {
        if (PInvoke.GetSystemTimes(out var i, out var k, out var u))
        {
            idle = ToUlong(i);
            total = ToUlong(k) + ToUlong(u);
            return true;
        }

        idle = total = 0;
        return false;
    }

    private static ulong ToUlong(FILETIME ft) => ((ulong)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
}
