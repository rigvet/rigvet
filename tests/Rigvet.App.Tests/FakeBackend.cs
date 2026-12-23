using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;

namespace Rigvet.App.Tests;

/// <summary>A deterministic backend with realistic sample data, for headless UI tests and screenshots.</summary>
internal sealed class FakeBackend : IPlatformBackend,
    IBatteryProbe, ICpuProbe, IGpuProbe, IMemoryProbe, IDiskProbe, ISmartProbe, IUsbProbe, INetPortProbe,
    ILiveMetricsProbe, IElevation
{
    public string OsName => "Windows";
    public string OsVersion => "10.0.26100";

    public IBatteryProbe Battery => this;
    public ICpuProbe Cpu => this;
    public IGpuProbe Gpu => this;
    public IMemoryProbe Memory => this;
    public IDiskProbe Disks => this;
    public ISmartProbe Smart => this;
    public IUsbProbe Usb => this;
    public INetPortProbe NetPorts => this;
    public ILiveMetricsProbe Live => this;
    public IElevation Elevation => this;

    // Storage tools: unsupported unless a test swaps in a fake.
    public IHelperLauncher Helper { get; set; } = UnsupportedHelperLauncher.Instance;
    public Rigvet.Core.Benchmark.IBenchmarkIo BenchmarkIo { get; set; } = Rigvet.Core.Benchmark.UnsupportedBenchmarkIo.Instance;
    public Rigvet.Core.Cleanup.ICleanupPlatform Cleanup { get; set; } = Rigvet.Core.Cleanup.UnsupportedCleanupPlatform.Instance;
    public IProbe<Rigvet.Core.Models.SensorReport> Sensors { get; set; } = UnsupportedProbe<Rigvet.Core.Models.SensorReport>.Instance;
    public IProbe<Rigvet.Core.Models.DisplayReport> Displays { get; set; } = UnsupportedProbe<Rigvet.Core.Models.DisplayReport>.Instance;
    public IProbe<Rigvet.Core.Models.StartupReport> Startup { get; set; } = UnsupportedProbe<Rigvet.Core.Models.StartupReport>.Instance;
    public IProbe<Rigvet.Core.Models.WifiReport> Wifi { get; set; } = UnsupportedProbe<Rigvet.Core.Models.WifiReport>.Instance;
    public IProbe<Rigvet.Core.Models.CrashReport> Crashes { get; set; } = UnsupportedProbe<Rigvet.Core.Models.CrashReport>.Instance;
    public IProbe<Rigvet.Core.Models.BatteryHistoryReport> BatteryHistory { get; set; } = UnsupportedProbe<Rigvet.Core.Models.BatteryHistoryReport>.Instance;
    public IProbe<Rigvet.Core.Models.SystemIdentityReport> SystemIdentity { get; set; } = UnsupportedProbe<Rigvet.Core.Models.SystemIdentityReport>.Instance;
    public IProbe<Rigvet.Core.Models.SecurityReport> Security { get; set; } = UnsupportedProbe<Rigvet.Core.Models.SecurityReport>.Instance;
    public IProbe<Rigvet.Core.Models.OsInfoReport> OsInfo { get; set; } = UnsupportedProbe<Rigvet.Core.Models.OsInfoReport>.Instance;
    public IProbe<Rigvet.Core.Models.UpdateReport> Updates { get; set; } = UnsupportedProbe<Rigvet.Core.Models.UpdateReport>.Instance;
    public IProbe<Rigvet.Core.Models.DevToolsReport> DevTools { get; set; } = UnsupportedProbe<Rigvet.Core.Models.DevToolsReport>.Instance;
    public ISoundOutput Sound { get; set; } = UnsupportedSoundOutput.Instance;

    public bool IsElevated { get; set; }
    public bool CanRestartElevated => true;
    public int RestartRequests { get; private set; }

    public bool TryRestartElevated()
    {
        RestartRequests++;
        return false;
    }

    public ProbeStatus SmartStatus { get; set; } = ProbeStatus.Ok;
    public ProbeStatus BatteryStatus { get; set; } = ProbeStatus.Ok;
    public int LiveSamples { get; private set; }

    Task<ProbeResult<BatteryReport>> IProbe<BatteryReport>.GetAsync(CancellationToken ct) =>
        Task.FromResult(BatteryStatus switch
        {
            ProbeStatus.Ok => ProbeResult<BatteryReport>.Ok(new BatteryReport(
            [
                new BatteryInfo("DELL 7FHHV", "SMP", "1234", "LiP", 54_000, 46_170, 312, 87, true, true),
            ])),
            ProbeStatus.Unavailable => ProbeResult<BatteryReport>.Unavailable("No battery present."),
            _ => ProbeResult<BatteryReport>.Error("Simulated failure."),
        });

    Task<ProbeResult<CpuReport>> IProbe<CpuReport>.GetAsync(CancellationToken ct) =>
        Task.FromResult(ProbeResult<CpuReport>.Ok(new CpuReport(
        [
            new CpuInfo("AMD Ryzen 7 7840U w/ Radeon 780M Graphics", "AuthenticAMD", "x64", 8, 16, 3300, 4100,
                8L * 1024 * 1024, 16L * 1024 * 1024, "FP7", true, 12.5, 124.2),
        ])));

    Task<ProbeResult<GpuReport>> IProbe<GpuReport>.GetAsync(CancellationToken ct) =>
        Task.FromResult(ProbeResult<GpuReport>.Ok(new GpuReport(
        [
            new GpuInfo("AMD Radeon 780M Graphics", "AMD", "31.0.24027.1012", new DateTimeOffset(2025, 3, 14, 0, 0, 0, TimeSpan.Zero),
                512L * 1024 * 1024, 2560, 1600, 120, 4.0, 1, "OK"),
        ])));

    Task<ProbeResult<MemoryReport>> IProbe<MemoryReport>.GetAsync(CancellationToken ct) =>
        Task.FromResult(ProbeResult<MemoryReport>.Ok(new MemoryReport(
            32L * 1024 * 1024 * 1024, 19L * 1024 * 1024 * 1024, 2,
            [
                new MemoryModule("DIMM 0", "BANK 0", "Samsung", "M425R2GA3BB0-CWMOD", "0x1A2B3C4D", 16L * 1024 * 1024 * 1024, 5600, 5600, "DDR5", "SODIMM"),
                new MemoryModule("DIMM 1", "BANK 1", "Samsung", "M425R2GA3BB0-CWMOD", "0x1A2B3C4E", 16L * 1024 * 1024 * 1024, 5600, 4800, "DDR5", "SODIMM"),
            ])));

    Task<ProbeResult<DiskReport>> IProbe<DiskReport>.GetAsync(CancellationToken ct) =>
        Task.FromResult(ProbeResult<DiskReport>.Ok(new DiskReport(
        [
            new DiskInfo(0, "Samsung SSD 990 PRO 1TB", "S6Z1NJ0W123456", "4B2QJXD7", 1_000_204_886_016, DiskBusType.Nvme, DiskMediaType.Ssd,
                "GPT", true, true, false, false, false, "Healthy",
                [
                    new VolumeInfo("C", "Windows", "NTFS", 998_000_000_000, 312_000_000_000, "Healthy"),
                    new VolumeInfo(null, "Recovery", "NTFS", 750_000_000, 120_000_000, "Healthy"),
                ]),
            new DiskInfo(1, "SanDisk Extreme 55AE", "323130", "1012", 2_000_365_289_472, DiskBusType.Usb, DiskMediaType.Ssd,
                "GPT", false, false, true, false, false, "Healthy",
                [
                    new VolumeInfo("E", "Backup", "exFAT", 2_000_000_000_000, 120_000_000_000, "Healthy"),
                ]),
        ])));

    Task<ProbeResult<SmartReport>> IProbe<SmartReport>.GetAsync(CancellationToken ct) =>
        Task.FromResult(SmartStatus switch
        {
            ProbeStatus.Ok => ProbeResult<SmartReport>.Ok(new SmartReport(
            [
                new SmartDiskHealth(0, "Samsung SSD 990 PRO 1TB", "S6Z1NJ0W123456", SmartSource.NativeNvmeLog, HealthVerdict.Healthy,
                    41, 5_312, 1_204, 3, 0, null, null, null, null, [], null),
                new SmartDiskHealth(1, "SanDisk Extreme 55AE", "323130", SmartSource.Smartctl, HealthVerdict.NotAvailableThroughAdapter,
                    null, null, null, null, null, null, null, null, null, [], "smartctl: Unknown USB bridge [0x0781:0x55ae]"),
            ])),
            ProbeStatus.NeedsElevation => ProbeResult<SmartReport>.NeedsElevation("SMART data needs administrator rights."),
            _ => ProbeResult<SmartReport>.Error("Simulated failure."),
        });

    Task<ProbeResult<UsbReport>> IProbe<UsbReport>.GetAsync(CancellationToken ct) =>
        Task.FromResult(ProbeResult<UsbReport>.Ok(new UsbReport(
            [
                new UsbController("AMD USB 3.10 eXtensible Host Controller - 1.10 (Microsoft)", "AMD", @"PCI\VEN_1022&DEV_15B9"),
                new UsbController("USB4 Host Router", "AMD", @"PCI\VEN_1022&DEV_1668"),
            ],
            [
                new UsbDevice("SanDisk Extreme 55AE", "SanDisk", "VID_0781&PID_55AE", "Mass storage", "Root hub 1", 2, UsbSpeed.High, UsbSpeed.SuperPlus, null, "OK"),
                new UsbDevice("Logitech USB Receiver", "Logitech", "VID_046D&PID_C52B", "HID", "Root hub 1", 1, UsbSpeed.Full, UsbSpeed.Full, null, "OK"),
                new UsbDevice("Realtek USB GbE Family Controller", "Realtek", "VID_0BDA&PID_8153", "Network", "Root hub 2", 3, UsbSpeed.Super, UsbSpeed.Super, null, "OK"),
            ])));

    Task<ProbeResult<NetPortReport>> IProbe<NetPortReport>.GetAsync(CancellationToken ct)
    {
        var list = new List<NetEndpoint>
        {
            new(NetProtocol.Tcp, "0.0.0.0", 135, "0.0.0.0", 0, "Listen", 1180, "svchost"),
            new(NetProtocol.Tcp, "0.0.0.0", 445, "0.0.0.0", 0, "Listen", 4, "System"),
            new(NetProtocol.Tcp, "127.0.0.1", 5939, "0.0.0.0", 0, "Listen", 5012, "TeamViewer_Service"),
            new(NetProtocol.Tcp, "192.168.1.23", 51544, "140.82.112.25", 443, "Established", 9120, "firefox"),
            new(NetProtocol.Tcp, "::", 49664, "::", 0, "Listen", 1004, "lsass"),
            new(NetProtocol.Udp, "0.0.0.0", 5353, null, null, null, 2412, "svchost"),
            new(NetProtocol.Udp, "fe80::1c2a:3bff:fe4d:5e6f%12", 1900, null, null, null, null, null),
        };
        return Task.FromResult(ProbeResult<NetPortReport>.Ok(new NetPortReport(list, IsElevated)));
    }

    public Task<LiveMetrics> SampleAsync(CancellationToken cancellationToken = default)
    {
        LiveSamples++;
        return Task.FromResult(new LiveMetrics(DateTimeOffset.Now, 23.4, 13L * 1024 * 1024 * 1024 + 512L * 1024 * 1024, 32L * 1024 * 1024 * 1024, 87, true,
            new TimeSpan(3, 4, 12, 0)));
    }
}
