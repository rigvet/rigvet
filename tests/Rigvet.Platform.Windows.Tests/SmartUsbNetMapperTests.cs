using Microsoft.Management.Infrastructure;
using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Cim;
using Rigvet.Platform.Windows.Native;
using Rigvet.Platform.Windows.Probes;
using static Rigvet.Platform.Windows.Tests.Fixture;

namespace Rigvet.Platform.Windows.Tests;

public class SmartMapperTests
{
    [Theory]
    [InlineData(0, null, HealthVerdict.Healthy)]
    [InlineData(1, null, HealthVerdict.Warning)]
    [InlineData(2, null, HealthVerdict.Failing)]
    [InlineData(5, null, HealthVerdict.Unknown)]
    [InlineData(0, 89, HealthVerdict.Healthy)]
    [InlineData(0, 90, HealthVerdict.Warning)]
    [InlineData(2, 95, HealthVerdict.Failing)]
    public void VerdictFromHealthStatus(int status, int? wear, HealthVerdict expected) =>
        Assert.Equal(expected, SmartMapper.VerdictFromHealthStatus(status, wear));

    [Fact]
    public void ReliabilityCounter_Maps()
    {
        var pd = Row(("DeviceId", "1"), ("FriendlyName", "WD Blue"), ("SerialNumber", "WD-123 "), ("HealthStatus", (ushort)0));
        var counter = Row(("Temperature", (byte)38), ("Wear", (byte)3), ("PowerOnHours", 1234u), ("ReadErrorsTotal", 0UL), ("WriteErrorsTotal", 2UL), ("StartStopCycleCount", 99u));

        var h = SmartMapper.FromReliabilityCounter(pd, counter);

        Assert.Equal(1, h.DiskNumber);
        Assert.Equal("WD-123", h.SerialNumber);
        Assert.Equal(SmartSource.NativeReliabilityCounter, h.Source);
        Assert.Equal(HealthVerdict.Healthy, h.Verdict);
        Assert.Equal(38, h.TemperatureCelsius);
        Assert.Equal(3, h.PercentageUsed);
        Assert.Equal(1234, h.PowerOnHours);
        Assert.Equal(99, h.PowerCycles);
        Assert.Equal(2, h.WriteErrorsTotal);
        Assert.True(SmartProbe.HasDetail(h));
    }

    [Fact]
    public void EmptyCounter_HasNoDetail()
    {
        var h = SmartMapper.FromReliabilityCounter(Row(("DeviceId", "0"), ("HealthStatus", (ushort)0)), Row(("Temperature", (byte)0)));
        Assert.False(SmartProbe.HasDetail(h));
    }

    private static byte[] HealthLog(byte warning, ushort kelvin, byte used, ulong powerCycles, ulong hours, ulong mediaErrors)
    {
        var log = new byte[512];
        log[0] = warning;
        BitConverter.GetBytes(kelvin).CopyTo(log, 1);
        log[3] = 100;
        log[4] = 10;
        log[5] = used;
        BitConverter.GetBytes(powerCycles).CopyTo(log, 112);
        BitConverter.GetBytes(hours).CopyTo(log, 128);
        BitConverter.GetBytes(mediaErrors).CopyTo(log, 160);
        return log;
    }

    [Fact]
    public void NvmeHealthLog_Parses()
    {
        var log = SmartMapper.ParseNvmeHealthLog(HealthLog(0, 313, 7, 500, 4321, 0))!;
        Assert.Equal(40, log.TemperatureCelsius);
        Assert.Equal(7, log.PercentageUsed);
        Assert.Equal(500, log.PowerCycles);
        Assert.Equal(4321, log.PowerOnHours);
        Assert.Equal(100, log.AvailableSpare);

        var h = SmartMapper.FromNvmeLog(0, "NVMe", null, log);
        Assert.Equal(HealthVerdict.Healthy, h.Verdict);
        Assert.Equal(SmartSource.NativeNvmeLog, h.Source);
        Assert.Null(SmartMapper.ParseNvmeHealthLog(new byte[10]));
    }

    [Theory]
    [InlineData(0x00, 5, 0UL, HealthVerdict.Healthy)]
    [InlineData(0x02, 5, 0UL, HealthVerdict.Warning)]   // temperature
    [InlineData(0x00, 95, 0UL, HealthVerdict.Warning)]  // worn
    [InlineData(0x00, 5, 3UL, HealthVerdict.Warning)]   // media errors
    [InlineData(0x04, 5, 0UL, HealthVerdict.Failing)]   // reliability degraded
    [InlineData(0x08, 5, 0UL, HealthVerdict.Failing)]   // read-only
    [InlineData(0x01, 5, 0UL, HealthVerdict.Failing)]   // spare below threshold
    public void NvmeVerdict(byte warning, byte used, ulong mediaErrors, HealthVerdict expected) =>
        Assert.Equal(expected, SmartMapper.VerdictFromNvme(SmartMapper.ParseNvmeHealthLog(HealthLog(warning, 300, used, 0, 0, mediaErrors))!));

    [Fact]
    public void NvmeVerdict_NeverBetterThanWindows()
    {
        var log = SmartMapper.ParseNvmeHealthLog(HealthLog(0, 300, 1, 0, 0, 0))!;
        Assert.Equal(HealthVerdict.Warning, SmartMapper.FromNvmeLog(0, "x", null, log, HealthVerdict.Warning).Verdict);
    }

    [Fact]
    public void UsbDisk_IsNotAvailableThroughAdapter_NeverHealthy()
    {
        var h = SmartMapper.NotAvailableThroughAdapter(3, "USB SSD", null);
        Assert.Equal(HealthVerdict.NotAvailableThroughAdapter, h.Verdict);
        Assert.NotNull(h.Note);
    }

    [Theory]
    [InlineData(HealthVerdict.Healthy, HealthVerdict.Warning, HealthVerdict.Warning)]
    [InlineData(HealthVerdict.Unknown, HealthVerdict.Healthy, HealthVerdict.Healthy)]
    [InlineData(HealthVerdict.Failing, HealthVerdict.Healthy, HealthVerdict.Failing)]
    [InlineData(HealthVerdict.NotAvailableThroughAdapter, HealthVerdict.Healthy, HealthVerdict.Healthy)]
    [InlineData(HealthVerdict.Unknown, HealthVerdict.Unknown, HealthVerdict.Unknown)]
    public void WorstVerdict(HealthVerdict a, HealthVerdict b, HealthVerdict expected) =>
        Assert.Equal(expected, SmartMapper.WorstVerdict(a, b));

    [Theory]
    [InlineData("/dev/sda", 0)]
    [InlineData("/dev/sdc", 2)]
    [InlineData("/dev/sdaa", 26)]
    [InlineData("/dev/nvme0", null)]
    [InlineData(null, null)]
    public void SmartctlDeviceNames(string? name, int? expected) => Assert.Equal(expected, SmartProbe.SmartctlDiskNumber(name));

    [Fact]
    public void SmartctlEntries_ReplaceNativeOnes_BySerial()
    {
        var native = new[]
        {
            SmartMapper.NotAvailableThroughAdapter(0, "Disk0", "S/N 1"),
            SmartMapper.NotAvailableThroughAdapter(1, "Disk1", "SN2"),
        };
        var smartctl = SmartMapper.NotAvailableThroughAdapter(-1, "Disk0", "SN1") with { DiskNumber = null, Source = SmartSource.Smartctl, Verdict = HealthVerdict.Healthy };

        var merged = SmartProbe.MergeSmartctl([smartctl], native);

        Assert.Equal(2, merged.Count);
        Assert.Equal(SmartSource.Smartctl, merged[0].Source);
        Assert.Equal(0, merged[0].DiskNumber);
        Assert.Equal(HealthVerdict.NotAvailableThroughAdapter, merged[1].Verdict);
    }
}

public class UsbMapperTests
{
    [Theory]
    [InlineData((byte)0, null, UsbSpeed.Low, null)]
    [InlineData((byte)1, null, UsbSpeed.Full, null)]
    [InlineData((byte)2, null, UsbSpeed.High, UsbSpeed.High)]
    [InlineData((byte)3, null, UsbSpeed.Super, UsbSpeed.Super)]
    // V2: operating at SS (0x1) + SS capable (0x2)
    [InlineData((byte)3, 0x3u, UsbSpeed.Super, UsbSpeed.Super)]
    // V2: operating at SS+ (0x1|0x4) + SS+ capable (0x2|0x8)
    [InlineData((byte)3, 0xFu, UsbSpeed.SuperPlus, UsbSpeed.SuperPlus)]
    // 10 Gb/s device linked at 480 Mb/s: SS+ capable but operating at high speed
    [InlineData((byte)2, 0xAu, UsbSpeed.High, UsbSpeed.SuperPlus)]
    // 5 Gb/s device on a USB 2 port
    [InlineData((byte)2, 0x2u, UsbSpeed.High, UsbSpeed.Super)]
    // USB 2 device, V2 available
    [InlineData((byte)2, 0x0u, UsbSpeed.High, UsbSpeed.High)]
    [InlineData((byte)1, 0x0u, UsbSpeed.Full, null)]
    [InlineData((byte)9, null, UsbSpeed.Unknown, null)]
    public void SpeedFlags(byte exSpeed, uint? flags, UsbSpeed link, UsbSpeed? max)
    {
        var (l, m) = UsbMapper.ResolveSpeeds(exSpeed, flags);
        Assert.Equal(link, l);
        Assert.Equal(max, m);
    }

    [Fact]
    public void Usb3HubUsb2Half_IsNotFlaggedAsSlowLink()
    {
        Assert.Equal((UsbSpeed.High, UsbSpeed.High), UsbMapper.ResolveSpeeds(2, 0x2u, isHub: true));
        Assert.Equal((UsbSpeed.Super, UsbSpeed.Super), UsbMapper.ResolveSpeeds(3, 0x3u, isHub: true));
    }

    [Theory]
    [InlineData(@"USB\VID_046d&PID_C52B&MI_00\7&1&0&0000", "VID_046D&PID_C52B")]
    [InlineData(@"USB\VID_0BDA&PID_8153\43B2EF000000", "VID_0BDA&PID_8153")]
    [InlineData(@"USB\ROOT_HUB30\4&4A4B731&0&0", null)]
    [InlineData(null, null)]
    public void VidPid(string? id, string? expected) => Assert.Equal(expected, UsbMapper.ParseVidPid(id));

    [Fact]
    public void Devices_SkipRootHubs_TagHubs_AndInheritInterfaceSpeed()
    {
        const string root = @"USB\ROOT_HUB30\4&AAA&0&0";
        const string hub = @"USB\VID_04B4&PID_6504\5&BBB&0&4";
        const string composite = @"USB\VID_0BDA&PID_482A\20140528";
        const string iface = @"USB\VID_0BDA&PID_482A&MI_00\8&CCC&0&0000";
        const string loose = @"USB\VID_1234&PID_0001\X";
        var rows = new[]
        {
            Row(("Name", "USB Root Hub (USB 3.0)"), ("PNPDeviceID", root), ("PNPClass", "USB"), ("Service", "USBHUB3")),
            Row(("Name", "Generic SuperSpeed USB Hub"), ("PNPDeviceID", hub), ("PNPClass", "USB"), ("Service", "USBHUB3"), ("Status", "OK")),
            Row(("Name", "USB Composite Device"), ("PNPDeviceID", composite), ("PNPClass", "USB"), ("Service", "usbccgp")),
            Row(("Name", "HP USB Media Audio"), ("PNPDeviceID", iface), ("PNPClass", "MEDIA")),
            Row(("Name", "Mystery"), ("PNPDeviceID", loose), ("PNPClass", "HIDClass")),
        };
        var ports = new Dictionary<string, UsbPortInfo>(StringComparer.OrdinalIgnoreCase)
        {
            [hub.ToUpperInvariant()] = new(root.ToUpperInvariant(), 4, UsbSpeed.SuperPlus, UsbSpeed.SuperPlus),
            [composite.ToUpperInvariant()] = new(hub.ToUpperInvariant(), 2, UsbSpeed.High, UsbSpeed.High),
        };

        var devices = UsbMapper.MapDevices(rows, ports, id => id == iface ? composite : null);

        Assert.Equal(4, devices.Count);
        Assert.DoesNotContain(devices, d => d.DeviceId == root);
        var hubDev = devices.Single(d => d.DeviceId == hub);
        Assert.Equal("USB hub", hubDev.DeviceClass);
        Assert.Equal("USB Root Hub (USB 3.0)", hubDev.HubName);
        Assert.Equal(4, hubDev.PortNumber);
        Assert.Equal(UsbSpeed.SuperPlus, hubDev.LinkSpeed);
        var audio = devices.Single(d => d.DeviceId == iface);
        Assert.Equal(UsbSpeed.High, audio.LinkSpeed);
        Assert.Equal("Generic SuperSpeed USB Hub", audio.HubName);
        Assert.Equal("MEDIA", audio.DeviceClass);
        var mystery = devices.Single(d => d.DeviceId == loose);
        Assert.Equal(UsbSpeed.Unknown, mystery.LinkSpeed);
        Assert.Null(mystery.PortNumber);
    }

    [Theory]
    [InlineData(@"\\?\usb#vid_04b4&pid_6504#5&22ca591b&0&4#{f18a0e88-c30c-11d0-8815-00a0c906bed8}", @"USB\VID_04B4&PID_6504\5&22CA591B&0&4")]
    [InlineData(@"\\?\usb#root_hub30#4&4a4b731&0&0#{f18a0e88-c30c-11d0-8815-00a0c906bed8}", @"USB\ROOT_HUB30\4&4A4B731&0&0")]
    [InlineData(@"\\?\acpi#pnp0c0a#1#{72631e54-78a4-11d0-bcf7-00aa00b7b32a}", @"ACPI\PNP0C0A\1")]
    public void InterfacePathToInstanceId(string path, string expected) => Assert.Equal(expected, NativeIo.InterfacePathToInstanceId(path));

    [Fact]
    public void MultiSz() => Assert.Equal(["a", "bc"], NativeIo.SplitMultiSz("a\0bc\0\0junk".AsSpan()));
}

public class NetPortMapperTests
{
    [Theory]
    [InlineData(1, "Closed")]
    [InlineData(2, "Listen")]
    [InlineData(5, "Established")]
    [InlineData(8, "CloseWait")]
    [InlineData(11, "TimeWait")]
    [InlineData(100, "Bound")]
    [InlineData(42, "Unknown")]
    public void TcpStates(int code, string expected) => Assert.Equal(expected, NetPortMapper.TcpStateName(code));

    [Fact]
    public void MapsTcpAndUdp_WithProcessNames()
    {
        var tcp = new[]
        {
            Row(("LocalAddress", "0.0.0.0"), ("LocalPort", (ushort)445), ("RemoteAddress", "0.0.0.0"), ("RemotePort", (ushort)0), ("State", (byte)2), ("OwningProcess", 4u)),
            Row(("LocalAddress", "127.0.0.1"), ("LocalPort", (ushort)80), ("RemoteAddress", "127.0.0.1"), ("RemotePort", (ushort)5555), ("State", (byte)5), ("OwningProcess", 1234u)),
        };
        var udp = new[] { Row(("LocalAddress", "::"), ("LocalPort", (ushort)53), ("OwningProcess", 99u)) };

        var list = NetPortMapper.Map(tcp, udp, pid => pid == 1234 ? "web" : null);

        Assert.Equal(3, list.Count);
        Assert.Equal((NetProtocol.Tcp, 80, "Established", "web"), (list[0].Protocol, list[0].LocalPort, list[0].State, list[0].ProcessName));
        Assert.Equal((NetProtocol.Tcp, 445, "Listen"), (list[1].Protocol, list[1].LocalPort, list[1].State));
        Assert.Equal(NetProtocol.Udp, list[2].Protocol);
        Assert.Null(list[2].State);
        Assert.Null(list[2].RemotePort);
        Assert.Equal(99, list[2].ProcessId);
    }
}

public class CimHelperTests
{
    [Theory]
    [InlineData(NativeErrorCode.AccessDenied, ProbeStatus.NeedsElevation)]
    [InlineData(NativeErrorCode.InvalidNamespace, ProbeStatus.Unavailable)]
    [InlineData(NativeErrorCode.InvalidClass, ProbeStatus.Unavailable)]
    [InlineData(NativeErrorCode.NotSupported, ProbeStatus.Unavailable)]
    [InlineData(NativeErrorCode.Failed, ProbeStatus.Error)]
    public void CimErrorClassification(NativeErrorCode code, ProbeStatus expected) => Assert.Equal(expected, ProbeRunner.Classify(code));

    [Fact]
    public void Props_AreLenient()
    {
        var row = Row(("s", "  x  "), ("blank", "   "), ("u16", (ushort)7), ("big", ulong.MaxValue), ("c", 'D'), ("nul", '\0'), ("b", (byte)1), ("dmtf", "20260617000000.000000-000"));
        Assert.Equal("x", row.Str("s"));
        Assert.Null(row.Str("blank"));
        Assert.Null(row.Str("missing"));
        Assert.Equal(7, row.Int("u16"));
        Assert.Null(row.Long("big"));
        Assert.Equal("D", row.Str("c"));
        Assert.Null(row.Str("nul"));
        Assert.True(row.Bool("b"));
        Assert.Equal(new DateTimeOffset(2026, 6, 17, 0, 0, 0, TimeSpan.Zero), row.Date("dmtf"));
    }

    [Fact]
    public void CpuLoadFromSystemTimes()
    {
        Assert.Equal(25.0, LiveMetricsProbe.CpuLoad(0, 0, 75, 100));
        Assert.Null(LiveMetricsProbe.CpuLoad(10, 100, 10, 100)); // no time elapsed
    }

    [Fact]
    public void DriverResetQuery_HasWindowInMilliseconds() =>
        Assert.Contains("timediff(@SystemTime) <= 2592000000", EventLogCounter.DriverResetQuery(TimeSpan.FromDays(30)), StringComparison.Ordinal);
}
