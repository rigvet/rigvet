using System.Globalization;
using System.Text;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Tests;

/// <summary>Calls every probe on the machine running the tests. Asserts only that each returns a sensible status without throwing.</summary>
public class SmokeTests(ITestOutputHelper output)
{
    private static readonly WindowsPlatformBackend Backend = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void AssertSensible<T>(ProbeResult<T> r, params ProbeStatus[] allowed)
        where T : class
    {
        Assert.NotEqual(ProbeStatus.Error, r.Status);
        Assert.Contains(r.Status, allowed);
        Assert.Equal(r.Status == ProbeStatus.Ok, r.Data is not null);
    }

    [Fact]
    public async Task Battery()
    {
        var r = await Backend.Battery.GetAsync(Ct);
        AssertSensible(r, ProbeStatus.Ok, ProbeStatus.Unavailable);
        output.WriteLine($"{r.Status} {r.Message}");
        foreach (var b in r.Data?.Batteries ?? [])
        {
            output.WriteLine(b.ToString());
            output.WriteLine($"  health {b.HealthPercent}%");
        }
    }

    [Fact]
    public void BatteryIoctl_DoesNotThrow()
    {
        foreach (var b in Native.BatteryIoctl.ReadAll(Ct))
        {
            output.WriteLine((b with { SerialNumber = "<redacted>" }).ToString());
        }
    }

    [Fact]
    public async Task Cpu()
    {
        var r = await Backend.Cpu.GetAsync(Ct);
        AssertSensible(r, ProbeStatus.Ok);
        var cpu = r.Data!.Processors[0];
        Assert.True(cpu.LogicalProcessors > 0);
        output.WriteLine(cpu.ToString());
    }

    [Fact]
    public async Task Gpu()
    {
        var r = await Backend.Gpu.GetAsync(Ct);
        AssertSensible(r, ProbeStatus.Ok, ProbeStatus.Unavailable);
        foreach (var g in r.Data?.Adapters ?? [])
        {
            output.WriteLine(g.ToString());
        }
    }

    [Fact]
    public async Task Memory()
    {
        var r = await Backend.Memory.GetAsync(Ct);
        AssertSensible(r, ProbeStatus.Ok);
        Assert.True(r.Data!.TotalBytes > 0);
        output.WriteLine($"Total {r.Data.TotalBytes / (1L << 30)} GiB, available {r.Data.AvailableBytes / (1L << 20)} MiB, slots {r.Data.SlotsTotal}");
        foreach (var m in r.Data.Modules)
        {
            output.WriteLine("  " + (m with { SerialNumber = "<redacted>" }));
        }
    }

    [Fact]
    public async Task Disks()
    {
        var r = await Backend.Disks.GetAsync(Ct);
        AssertSensible(r, ProbeStatus.Ok);
        Assert.NotEmpty(r.Data!.Disks);
        Assert.Contains(r.Data.Disks, d => d.IsSystem || d.IsBoot);
        foreach (var d in r.Data.Disks)
        {
            output.WriteLine($"Disk {d.Number}: {d.Model} {d.SizeBytes / 1_000_000_000} GB {d.BusType}/{d.MediaType} {d.PartitionStyle} system={d.IsSystem} removable={d.IsRemovable} health={d.HealthStatus}");
            foreach (var v in d.Volumes)
            {
                output.WriteLine("  " + v);
            }
        }
    }

    [Fact]
    public async Task Smart()
    {
        var r = await Backend.Smart.GetAsync(Ct);
        AssertSensible(r, ProbeStatus.Ok, ProbeStatus.NeedsElevation, ProbeStatus.Unavailable);
        output.WriteLine($"{r.Status} {r.Message} (elevated={Backend.Elevation.IsElevated})");
        foreach (var d in r.Data?.Disks ?? [])
        {
            output.WriteLine((d with { SerialNumber = "<redacted>" }).ToString());
            Assert.False(d.Verdict == HealthVerdict.Healthy && d.Note == Cim.SmartMapper.UsbNote);
        }
    }

    [Fact]
    public async Task Usb()
    {
        var r = await Backend.Usb.GetAsync(Ct);
        AssertSensible(r, ProbeStatus.Ok);
        foreach (var c in r.Data!.Controllers)
        {
            output.WriteLine("Controller: " + c.Name);
        }

        foreach (var d in r.Data.Devices)
        {
            output.WriteLine($"  {d.Name} [{d.VendorProductId}] class={d.DeviceClass} hub={d.HubName} port={d.PortNumber} link={d.LinkSpeed} max={d.MaxSupportedSpeed} {d.Status}");
        }

        output.WriteLine($"{r.Data.Devices.Count(d => d.LinkSpeed != UsbSpeed.Unknown)}/{r.Data.Devices.Count} devices with a known link speed");
    }

    [Fact]
    public async Task NetPorts()
    {
        var r = await Backend.NetPorts.GetAsync(Ct);
        AssertSensible(r, ProbeStatus.Ok);
        Assert.NotEmpty(r.Data!.Endpoints);
        var eps = r.Data.Endpoints;
        output.WriteLine($"{eps.Count} endpoints ({eps.Count(e => e.Protocol == NetProtocol.Tcp)} TCP, {eps.Count(e => e.Protocol == NetProtocol.Udp)} UDP), " +
                         $"{eps.Count(e => e.State == "Listen")} listening, {eps.Count(e => e.ProcessName is not null)} with process name, allUsers={r.Data.IncludesAllUsersProcesses}");
        foreach (var e in eps.Where(e => e.State == "Listen").Take(8))
        {
            output.WriteLine("  " + e);
        }
    }

    [Fact]
    public void ElevationAndOs()
    {
        Assert.Equal("Windows", Backend.OsName);
        Assert.False(string.IsNullOrEmpty(Backend.OsVersion));
        Assert.True(Backend.Elevation.CanRestartElevated);
        output.WriteLine($"{Backend.OsName} {Backend.OsVersion}, elevated={Backend.Elevation.IsElevated}");
    }

    [Fact]
    public async Task Cancellation_IsHonoured()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Backend.Disks.GetAsync(cts.Token));
    }

    [Fact]
    public async Task AllProbes_InParallel()
    {
        var sb = new StringBuilder();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var tasks = new Task<string>[]
        {
            Status(Backend.Battery.GetAsync(Ct)), Status(Backend.Cpu.GetAsync(Ct)), Status(Backend.Gpu.GetAsync(Ct)),
            Status(Backend.Memory.GetAsync(Ct)), Status(Backend.Disks.GetAsync(Ct)), Status(Backend.Smart.GetAsync(Ct)),
            Status(Backend.Usb.GetAsync(Ct)), Status(Backend.NetPorts.GetAsync(Ct)),
        };
        foreach (var s in await Task.WhenAll(tasks))
        {
            sb.AppendLine(s);
        }

        output.WriteLine(sb.ToString() + $"all probes: {sw.ElapsedMilliseconds} ms");
    }

    private static async Task<string> Status<T>(Task<ProbeResult<T>> task)
        where T : class
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await task;
        Assert.NotEqual(ProbeStatus.Error, r.Status);
        return $"{typeof(T).Name}: {r.Status} in {sw.ElapsedMilliseconds} ms {r.Message}";
    }
}
