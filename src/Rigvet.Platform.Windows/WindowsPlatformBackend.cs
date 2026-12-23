using System.Runtime.InteropServices;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Benchmark;
using Rigvet.Core.Cleanup;
using Rigvet.Platform.Windows.Benchmark;
using Rigvet.Platform.Windows.Cleanup;
using Rigvet.Platform.Windows.Elevation;
using Rigvet.Platform.Windows.Helper;
using Rigvet.Platform.Windows.Native;
using Rigvet.Platform.Windows.Probes;

namespace Rigvet.Platform.Windows;

/// <summary>
/// Windows implementation of every Core probe: CIM through Microsoft.Management.Infrastructure (in-process, no PowerShell),
/// plus a few CsWin32 P/Invokes for USB link speed, battery IOCTLs, the NVMe health log and the dashboard metrics.
/// Construct only on Windows 10 or later; elsewhere the constructor throws <see cref="PlatformNotSupportedException"/>.
/// </summary>
public sealed class WindowsPlatformBackend : IPlatformBackend
{
    public WindowsPlatformBackend()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10))
        {
            throw new PlatformNotSupportedException("WindowsPlatformBackend requires Windows 10 or later.");
        }

        var elevation = new WindowsElevation();
        Elevation = elevation;
        Battery = new BatteryProbe();
        Cpu = new CpuProbe();
        Gpu = new GpuProbe();
        Memory = new MemoryProbe();
        Disks = new DiskProbe();
        Smart = new SmartProbe(elevation);
        Usb = new UsbProbe();
        NetPorts = new NetPortProbe(elevation);
        Live = new LiveMetricsProbe();
        Helper = new WindowsHelperLauncher();
        BenchmarkIo = new WindowsBenchmarkIo();
        Cleanup = new WindowsCleanupPlatform();
        Sensors = Rigvet.Platform.Windows.Sensors.SensorsProbeFactory.Create();
        Displays = Rigvet.Platform.Windows.Displays.DisplaysProbeFactory.Create();
        Startup = Rigvet.Platform.Windows.Startup.StartupProbeFactory.Create();
        Wifi = Rigvet.Platform.Windows.Wifi.WifiProbeFactory.Create();
        Crashes = Rigvet.Platform.Windows.Crashes.CrashesProbeFactory.Create();
        BatteryHistory = Rigvet.Platform.Windows.BatteryHistory.BatteryHistoryProbeFactory.Create();
        SystemIdentity = OperatingSystem.IsWindowsVersionAtLeast(6, 0, 6000)
            ? new Rigvet.Platform.Windows.DeviceCheck.SystemIdentityProbe()
            : UnsupportedProbe<Rigvet.Core.Models.SystemIdentityReport>.Instance;
        Security = OperatingSystem.IsWindowsVersionAtLeast(8)
            ? new Rigvet.Platform.Windows.DeviceCheck.SecurityProbe()
            : UnsupportedProbe<Rigvet.Core.Models.SecurityReport>.Instance;
        Sound = new Rigvet.Platform.Windows.DeviceCheck.WindowsSoundOutput();
        OsInfo = Rigvet.Platform.Windows.OsTools.OsToolsProbeFactory.CreateOsInfo();
        Updates = Rigvet.Platform.Windows.OsTools.OsToolsProbeFactory.CreateUpdates();
        DevTools = Rigvet.Platform.Windows.OsTools.OsToolsProbeFactory.CreateDevTools();
    }

    public string OsName => "Windows";

    /// <summary>e.g. "10.0.26100" (build number; Windows 11 is 10.0.22000+).</summary>
    public string OsVersion => Environment.OSVersion.Version.ToString(3) is var v && !string.IsNullOrEmpty(v) ? v : RuntimeInformation.OSDescription;

    public IBatteryProbe Battery { get; }
    public ICpuProbe Cpu { get; }
    public IGpuProbe Gpu { get; }
    public IMemoryProbe Memory { get; }
    public IDiskProbe Disks { get; }
    public ISmartProbe Smart { get; }
    public IUsbProbe Usb { get; }
    public INetPortProbe NetPorts { get; }
    public ILiveMetricsProbe Live { get; }
    public IElevation Elevation { get; }
    public IHelperLauncher Helper { get; }
    public IBenchmarkIo BenchmarkIo { get; }
    public ICleanupPlatform Cleanup { get; }
    public IProbe<Rigvet.Core.Models.SensorReport> Sensors { get; }
    public IProbe<Rigvet.Core.Models.DisplayReport> Displays { get; }
    public IProbe<Rigvet.Core.Models.StartupReport> Startup { get; }
    public IProbe<Rigvet.Core.Models.WifiReport> Wifi { get; }
    public IProbe<Rigvet.Core.Models.CrashReport> Crashes { get; }
    public IProbe<Rigvet.Core.Models.BatteryHistoryReport> BatteryHistory { get; }
    public IProbe<Rigvet.Core.Models.SystemIdentityReport> SystemIdentity { get; }
    public IProbe<Rigvet.Core.Models.SecurityReport> Security { get; }
    public ISoundOutput Sound { get; }
    public IProbe<Rigvet.Core.Models.OsInfoReport> OsInfo { get; }
    public IProbe<Rigvet.Core.Models.UpdateReport> Updates { get; }
    public IProbe<Rigvet.Core.Models.DevToolsReport> DevTools { get; }
}
