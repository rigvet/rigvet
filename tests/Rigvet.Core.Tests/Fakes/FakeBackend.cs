using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;

namespace Rigvet.Core.Tests.Fakes;

/// <summary>In-memory backend. Each probe returns its configured result or throws the configured exception.</summary>
internal sealed class FakeBackend : IPlatformBackend, IElevation, ILiveMetricsProbe
{
    public string OsName { get; init; } = "Windows";
    public string OsVersion { get; init; } = "10.0.26100";

    public FakeProbe<BatteryReport> BatteryProbe { get; } = new(ProbeResult<BatteryReport>.Ok(SampleData.Battery()));
    public FakeProbe<CpuReport> CpuProbe { get; } = new(ProbeResult<CpuReport>.Ok(SampleData.Cpu()));
    public FakeProbe<GpuReport> GpuProbe { get; } = new(ProbeResult<GpuReport>.Ok(SampleData.Gpu()));
    public FakeProbe<MemoryReport> MemoryProbe { get; } = new(ProbeResult<MemoryReport>.Ok(SampleData.Memory()));
    public FakeProbe<DiskReport> DiskProbe { get; } = new(ProbeResult<DiskReport>.Ok(SampleData.Disks()));
    public FakeProbe<SmartReport> SmartProbe { get; } = new(ProbeResult<SmartReport>.Ok(SampleData.Smart()));
    public FakeProbe<UsbReport> UsbProbe { get; } = new(ProbeResult<UsbReport>.Ok(SampleData.Usb()));
    public FakeProbe<NetPortReport> NetProbe { get; } = new(ProbeResult<NetPortReport>.Ok(SampleData.NetPorts()));

    public IBatteryProbe Battery => BatteryProbe;
    public ICpuProbe Cpu => CpuProbe;
    public IGpuProbe Gpu => GpuProbe;
    public IMemoryProbe Memory => MemoryProbe;
    public IDiskProbe Disks => DiskProbe;
    public ISmartProbe Smart => SmartProbe;
    public IUsbProbe Usb => UsbProbe;
    public INetPortProbe NetPorts => NetProbe;
    public ILiveMetricsProbe Live => this;
    public IElevation Elevation => this;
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

    public bool IsElevated => false;
    public bool CanRestartElevated => false;
    public bool TryRestartElevated() => false;

    public Task<LiveMetrics> SampleAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new LiveMetrics(DateTimeOffset.Now, null, null, null, null, null, TimeSpan.Zero));
}

internal sealed class FakeProbe<T>(ProbeResult<T> result) :
    IBatteryProbe, ICpuProbe, IGpuProbe, IMemoryProbe, IDiskProbe, ISmartProbe, IUsbProbe, INetPortProbe
    where T : class
{
    public ProbeResult<T> Result { get; set; } = result;
    public Exception? Throws { get; set; }
    public int Calls { get; private set; }

    public async Task<ProbeResult<T>> GetAsync(CancellationToken cancellationToken = default)
    {
        Calls++;
        await Task.Yield();
        if (Throws is not null)
        {
            throw Throws;
        }

        return Result;
    }

    // Explicit implementations so one class can stand in for every probe interface; only IProbe<T> is used.
    Task<ProbeResult<BatteryReport>> IProbe<BatteryReport>.GetAsync(CancellationToken ct) => Cast<BatteryReport>(ct);
    Task<ProbeResult<CpuReport>> IProbe<CpuReport>.GetAsync(CancellationToken ct) => Cast<CpuReport>(ct);
    Task<ProbeResult<GpuReport>> IProbe<GpuReport>.GetAsync(CancellationToken ct) => Cast<GpuReport>(ct);
    Task<ProbeResult<MemoryReport>> IProbe<MemoryReport>.GetAsync(CancellationToken ct) => Cast<MemoryReport>(ct);
    Task<ProbeResult<DiskReport>> IProbe<DiskReport>.GetAsync(CancellationToken ct) => Cast<DiskReport>(ct);
    Task<ProbeResult<SmartReport>> IProbe<SmartReport>.GetAsync(CancellationToken ct) => Cast<SmartReport>(ct);
    Task<ProbeResult<UsbReport>> IProbe<UsbReport>.GetAsync(CancellationToken ct) => Cast<UsbReport>(ct);
    Task<ProbeResult<NetPortReport>> IProbe<NetPortReport>.GetAsync(CancellationToken ct) => Cast<NetPortReport>(ct);

    private async Task<ProbeResult<TOther>> Cast<TOther>(CancellationToken ct) where TOther : class =>
        (ProbeResult<TOther>)(object)await GetAsync(ct);
}
