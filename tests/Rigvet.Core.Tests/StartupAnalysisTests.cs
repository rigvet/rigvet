using Rigvet.Core.Startup;

namespace Rigvet.Core.Tests;

public class StartupAnalysisTests
{
    [Theory]
    [InlineData(new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0x06, 0, 0 }, true)]
    [InlineData(new byte[] { 0x03, 0x1F, 0x22 }, false)]
    [InlineData(new byte[] { 0x01 }, false)]
    [InlineData(new byte[0], null)]
    public void ParseApproved(byte[] value, bool? expected) => Assert.Equal(expected, StartupAnalysis.ParseApproved(value));

    [Theory]
    [InlineData(@"""C:\Program Files\App\app.exe"" --minimized", @"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Program Files\App\app.exe -silent", @"C:\Program Files\App\app.exe")]
    [InlineData(@"%windir%\system32\SecurityHealthSystray.exe", @"%windir%\system32\SecurityHealthSystray.exe")]
    [InlineData("rundll32.exe shell32.dll,Control_RunDLL", "rundll32.exe")]
    [InlineData(@"C:\tools\run.cmd /x", @"C:\tools\run.cmd")]
    [InlineData("  ", null)]
    [InlineData("\"\"", null)]
    public void ExecutablePath(string command, string? expected) => Assert.Equal(expected, StartupAnalysis.ExecutablePath(command));

    [Fact]
    public void Rank_ComputesCpuShareAndSorts()
    {
        ProcessSample S(int pid, string name, double cpuMs, long mem) => new(pid, name, TimeSpan.FromMilliseconds(cpuMs), mem, mem);
        List<ProcessSample> first = [S(0, "Idle", 0, 0), S(10, "a", 0, 100), S(20, "b", 1000, 500), S(30, "c", 0, 50), S(40, "old", 0, 1)];
        List<ProcessSample> second =
        [
            new(0, "Idle", null, 8, 0),
            S(10, "a", 2000, 100),            // 2000 ms of 4 cpus × 1000 ms = 50 %
            S(20, "b", 1400, 500),            // 10 %
            new(30, "c", null, 50, 50),       // unreadable
            S(40, "new", 500, 2),             // PID reused: no CPU value
            S(50, "started", 100, 3),         // not in first sample
        ];

        var snap = StartupAnalysis.Rank(first, second, TimeSpan.FromSeconds(1), 4, top: 3);

        Assert.Equal(5, snap.ProcessCount); // idle excluded
        Assert.Equal(1, snap.CpuUnreadableCount);
        Assert.Equal(1000, snap.SampleMilliseconds);
        Assert.Equal(["a", "b"], snap.TopByCpu.Select(p => p.Name));
        Assert.Equal(50, snap.TopByCpu[0].CpuPercent!.Value, 3);
        Assert.Equal(10, snap.TopByCpu[1].CpuPercent!.Value, 3);
        Assert.Equal(["b", "a", "c"], snap.TopByMemory.Select(p => p.Name));
    }

    [Fact]
    public void Rank_ClampsAndHandlesZeroInterval()
    {
        List<ProcessSample> first = [new(1, "x", TimeSpan.Zero, 1, 1)];
        List<ProcessSample> second = [new(1, "x", TimeSpan.FromSeconds(10), 1, 1)];
        Assert.Equal(100, StartupAnalysis.Rank(first, second, TimeSpan.FromSeconds(1), 1).TopByCpu[0].CpuPercent);
        Assert.Empty(StartupAnalysis.Rank(first, second, TimeSpan.Zero, 1).TopByCpu);
    }
}
