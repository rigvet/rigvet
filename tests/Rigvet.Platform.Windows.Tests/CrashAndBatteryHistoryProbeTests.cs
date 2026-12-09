using Rigvet.Core.Models;
using Rigvet.Platform.Windows.BatteryHistory;
using Rigvet.Platform.Windows.Crashes;

namespace Rigvet.Platform.Windows.Tests;

/// <summary>Mapper tests on fake event records / report XML, plus smoke tests against this machine.</summary>
public class CrashAndBatteryHistoryProbeTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Event(string provider, int id, string time, string data) =>
        $"<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='{provider}'/><EventID>{id}</EventID>" +
        $"<TimeCreated SystemTime='{time}'/></System><EventData>{data}</EventData></Event>";

    [Fact]
    public void Crash_map_combines_both_logs()
    {
        var system = new EventLogXmlReader.Batch(
        [
            Event("Microsoft-Windows-WER-SystemErrorReporting", 1001, "2026-11-01T00:55:00Z", "<Data Name='param1'>0x00000133 (0x1)</Data>"),
            Event("Microsoft-Windows-Kernel-Power", 41, "2026-11-01T00:50:00Z", "<Data Name='BugcheckCode'>307</Data>"),
            Event("Some-Other-Provider", 1, "2026-11-01T00:50:00Z", ""),
        ], Truncated: false);
        var app = new EventLogXmlReader.Batch(
        [
            Event("Application Error", 1000, "2026-11-02T10:00:00Z", "<Data Name='AppName'>a.exe</Data><Data Name='ModuleName'>b.dll</Data>"),
        ], Truncated: true);

        var r = CrashesProbe.Map(system, app, 30);

        Assert.True(r.Truncated);
        Assert.Equal(2, r.EventCount);
        var bsod = Assert.Single(r.Groups, g => g.Kind == CrashKind.BlueScreen);
        Assert.Equal(("DPC_WATCHDOG_VIOLATION", 0x133u), (bsod.BugCheckName, bsod.BugCheckCode!.Value));
        Assert.Single(r.Groups, g => g.Kind == CrashKind.AppCrash && g.Name == "a.exe");

        var none = CrashesProbe.Map(null, null, 30);
        Assert.Empty(none.Groups);
    }

    [Fact]
    public void Battery_history_map_handles_missing_battery_and_bad_xml()
    {
        Assert.Equal(ProbeStatus.Unavailable, BatteryHistoryProbe.Map("<BatteryReport><Batteries/></BatteryReport>").Status);
        Assert.Equal(ProbeStatus.Error, BatteryHistoryProbe.Map("not xml").Status);
        var ok = BatteryHistoryProbe.Map("<BatteryReport><Batteries><Battery><DesignCapacity>1000</DesignCapacity><FullChargeCapacity>900</FullChargeCapacity></Battery></Batteries></BatteryReport>");
        Assert.Equal(900, ok.Data!.FullChargeCapacityMWh);
    }

    [Fact]
    public async Task Crashes_probe_reads_the_event_logs()
    {
        var r = await new WindowsPlatformBackend().Crashes.GetAsync(Ct);
        output.WriteLine($"{r.Status} {r.Message}");
        Assert.Equal(ProbeStatus.Ok, r.Status);
        foreach (var g in r.Data!.Groups)
        {
            output.WriteLine($"{g.Kind} {g.Name} x{g.Count} last {g.LastSeen:u} {g.BugCheckName}");
        }
    }

    [Fact]
    public async Task Battery_history_probe_runs_powercfg()
    {
        var r = await new WindowsPlatformBackend().BatteryHistory.GetAsync(Ct);
        output.WriteLine($"{r.Status} {r.Message}");
        Assert.Contains(r.Status, new[] { ProbeStatus.Ok, ProbeStatus.Unavailable });
        if (r.Data is { } d)
        {
            output.WriteLine($"design {d.DesignCapacityMWh} full {d.FullChargeCapacityMWh} points {d.CapacityHistory.Count} drain {d.Drain}");
        }

        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "rigvet-batteryreport-*.xml"));
    }
}
