using System.Buffers.Binary;
using Rigvet.Core.Models;
using Rigvet.Core.Startup;
using Rigvet.Platform.Windows.Startup;
using Rigvet.Platform.Windows.Wifi;

namespace Rigvet.Platform.Windows.Tests;

public class WifiMapperTests
{
    [Fact]
    public void Ssid_UsesLengthAndUtf8()
    {
        var buf = new byte[32];
        "Café-5G"u8.CopyTo(buf);
        Assert.Equal("Café-5G", WifiMapper.Ssid(buf, 8));
        Assert.Equal(string.Empty, WifiMapper.Ssid(buf, 0));
        Assert.Equal("Caf", WifiMapper.Ssid(buf, 3));
    }

    [Fact]
    public void Bssid_FormatsAndHidesZero()
    {
        Assert.Equal("00:1a:2b:3c:4d:ef", WifiMapper.FormatBssid([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0xEF]));
        Assert.Null(WifiMapper.FormatBssid(new byte[6]));
    }

    [Theory]
    [InlineData(7, "802.11n (Wi-Fi 4)")]
    [InlineData(8, "802.11ac (Wi-Fi 5)")]
    [InlineData(10, "802.11ax (Wi-Fi 6/6E)")]
    [InlineData(11, "802.11be (Wi-Fi 7)")]
    [InlineData(99, null)]
    public void PhyName(int phy, string? expected) => Assert.Equal(expected, WifiMapper.PhyName(phy));

    [Theory]
    [InlineData(7, true, "WPA2-Personal")]
    [InlineData(9, true, "WPA3-Personal")]
    [InlineData(6, true, "WPA2-Enterprise")]
    [InlineData(1, false, "Open")]
    [InlineData(1, true, "WEP")]
    public void Security(int auth, bool enabled, string expected) => Assert.Equal(expected, WifiMapper.SecurityName(auth, enabled));
}

public class SystemProcessSamplerTests
{
    [Fact]
    public void Parse_WalksTheChain()
    {
        var data = new byte[208 * 2];
        static void Entry(Span<byte> e, int next, long pid, ushort nameBytes, long namePtr, long user, long kernel, long ws, long priv)
        {
            BinaryPrimitives.WriteInt32LittleEndian(e, next);
            BinaryPrimitives.WriteInt64LittleEndian(e[8..], ws);
            BinaryPrimitives.WriteInt64LittleEndian(e[40..], user);
            BinaryPrimitives.WriteInt64LittleEndian(e[48..], kernel);
            BinaryPrimitives.WriteUInt16LittleEndian(e[56..], nameBytes);
            BinaryPrimitives.WriteInt64LittleEndian(e[64..], namePtr);
            BinaryPrimitives.WriteInt64LittleEndian(e[80..], pid);
            BinaryPrimitives.WriteInt64LittleEndian(e[200..], priv);
        }

        Entry(data, 208, 0, 0, 0, 0, 999, 8192, 0);
        Entry(data.AsSpan(208), 0, 1234, 24, 0x1000, 3_000_000, 1_000_000, 50L << 20, 80L << 20);

        var samples = SystemProcessSampler.Parse(data, (ptr, chars) => ptr == 0x1000 && chars == 12 ? "Explorer.EXE" : null);

        Assert.Equal(2, samples.Count);
        Assert.Equal(new ProcessSample(0, "Idle", null, 8192, 0), samples[0]);
        Assert.Equal(new ProcessSample(1234, "Explorer", TimeSpan.FromTicks(4_000_000), 50L << 20, 80L << 20), samples[1]);
    }
}

/// <summary>Runs the real probes on this machine; asserts only sensible statuses.</summary>
public class StartupWifiSmokeTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Startup()
    {
        var r = await StartupProbeFactory.Create().GetAsync(Ct);
        Assert.Equal(ProbeStatus.Ok, r.Status);
        var data = r.Data!;
        output.WriteLine($"{data.Entries.Count} entries, {data.Processes.ProcessCount} processes, {data.Processes.CpuUnreadableCount} CPU unreadable");
        foreach (var e in data.Entries)
        {
            output.WriteLine($"{e.Location} {e.Name} enabled={e.Enabled} publisher={e.Publisher}");
        }

        foreach (var p in data.Processes.TopByMemory.Take(3).Concat(data.Processes.TopByCpu.Take(3)))
        {
            output.WriteLine($"  {p.Name} ({p.Pid}) cpu {p.CpuPercent:0.0}% mem {p.MemoryBytes / 1048576} MB private {p.PrivateBytes / 1048576} MB");
        }

        Assert.NotEmpty(data.Processes.TopByMemory);
        Assert.All(data.Processes.TopByCpu, p => Assert.InRange(p.CpuPercent!.Value, 0, 100));
    }

    [Fact]
    public async Task Wifi()
    {
        var r = await WifiProbeFactory.Create().GetAsync(Ct);
        Assert.NotEqual(ProbeStatus.Error, r.Status);
        output.WriteLine($"{r.Status} {r.Message}");
        if (r.Data is { } d)
        {
            output.WriteLine($"{d.AdapterName} {d.State} denied={d.LocationAccessDenied} networks={d.Networks.Count}");
            output.WriteLine(d.Connection is { } c
                ? $"ch {c.Channel} {c.Band} {c.PhyType} {c.SignalQuality}% {c.RssiDbm} dBm rx {c.RxRateMbps} tx {c.TxRateMbps} {c.Security}"
                : "not connected");
            foreach (var n in d.Networks.Take(5))
            {
                output.WriteLine($"  ch {n.Channel} {n.Band} {n.SignalQuality}% {n.RssiDbm} dBm {n.PhyType}");
            }
        }
    }
}
