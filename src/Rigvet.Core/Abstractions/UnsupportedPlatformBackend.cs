using System.Runtime.InteropServices;
using Rigvet.Core.Benchmark;
using Rigvet.Core.Cleanup;
using Rigvet.Core.Models;

namespace Rigvet.Core.Abstractions;

/// <summary>Backend for OSes without an implementation yet (macOS/Linux before M4/M5). Every probe returns Unsupported.</summary>
public sealed class UnsupportedPlatformBackend : IPlatformBackend,
    IBatteryProbe, ICpuProbe, IGpuProbe, IMemoryProbe, IDiskProbe, ISmartProbe, IUsbProbe, INetPortProbe,
    ILiveMetricsProbe, IElevation
{
    private const string Message = "This operating system is not supported yet in this version of Rigvet.";

    public string OsName => OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsLinux() ? "Linux" : OperatingSystem.IsWindows() ? "Windows" : "Unknown";
    public string OsVersion => RuntimeInformation.OSDescription;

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
    public IProbe<SensorReport> Sensors => UnsupportedProbe<SensorReport>.Instance;
    public IProbe<DisplayReport> Displays => UnsupportedProbe<DisplayReport>.Instance;
    public IProbe<StartupReport> Startup => UnsupportedProbe<StartupReport>.Instance;
    public IProbe<WifiReport> Wifi => UnsupportedProbe<WifiReport>.Instance;
    public IProbe<CrashReport> Crashes => UnsupportedProbe<CrashReport>.Instance;
    public IProbe<BatteryHistoryReport> BatteryHistory => UnsupportedProbe<BatteryHistoryReport>.Instance;
    public IProbe<SystemIdentityReport> SystemIdentity => UnsupportedProbe<SystemIdentityReport>.Instance;
    public IProbe<SecurityReport> Security => UnsupportedProbe<SecurityReport>.Instance;
    public IProbe<OsInfoReport> OsInfo => UnsupportedProbe<OsInfoReport>.Instance;
    public IProbe<UpdateReport> Updates => UnsupportedProbe<UpdateReport>.Instance;
    public IProbe<DevToolsReport> DevTools => UnsupportedProbe<DevToolsReport>.Instance;
    public ISoundOutput Sound => UnsupportedSoundOutput.Instance;
    public IHelperLauncher Helper => UnsupportedHelperLauncher.Instance;
    public IBenchmarkIo BenchmarkIo => UnsupportedBenchmarkIo.Instance;
    public ICleanupPlatform Cleanup => UnsupportedCleanupPlatform.Instance;

    public bool IsElevated => false;
    public bool CanRestartElevated => false;
    public bool TryRestartElevated() => false;

    Task<ProbeResult<BatteryReport>> IProbe<BatteryReport>.GetAsync(CancellationToken ct) => Task.FromResult(ProbeResult<BatteryReport>.Unsupported(Message));
    Task<ProbeResult<CpuReport>> IProbe<CpuReport>.GetAsync(CancellationToken ct) => Task.FromResult(ProbeResult<CpuReport>.Unsupported(Message));
    Task<ProbeResult<GpuReport>> IProbe<GpuReport>.GetAsync(CancellationToken ct) => Task.FromResult(ProbeResult<GpuReport>.Unsupported(Message));
    Task<ProbeResult<MemoryReport>> IProbe<MemoryReport>.GetAsync(CancellationToken ct) => Task.FromResult(ProbeResult<MemoryReport>.Unsupported(Message));
    Task<ProbeResult<DiskReport>> IProbe<DiskReport>.GetAsync(CancellationToken ct) => Task.FromResult(ProbeResult<DiskReport>.Unsupported(Message));
    Task<ProbeResult<SmartReport>> IProbe<SmartReport>.GetAsync(CancellationToken ct) => Task.FromResult(ProbeResult<SmartReport>.Unsupported(Message));
    Task<ProbeResult<UsbReport>> IProbe<UsbReport>.GetAsync(CancellationToken ct) => Task.FromResult(ProbeResult<UsbReport>.Unsupported(Message));
    Task<ProbeResult<NetPortReport>> IProbe<NetPortReport>.GetAsync(CancellationToken ct) => Task.FromResult(ProbeResult<NetPortReport>.Unsupported(Message));

    public Task<LiveMetrics> SampleAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new LiveMetrics(DateTimeOffset.Now, null, null, null, null, null, TimeSpan.FromMilliseconds(Environment.TickCount64)));
}
