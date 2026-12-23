using Rigvet.Core.Benchmark;
using Rigvet.Core.Cleanup;
using Rigvet.Core.Models;

namespace Rigvet.Core.Abstractions;

/// <summary>One per OS. The UI only talks to this interface, never to OS APIs directly.</summary>
public interface IPlatformBackend
{
    /// <summary>"Windows", "macOS" or "Linux".</summary>
    string OsName { get; }
    string OsVersion { get; }

    IBatteryProbe Battery { get; }
    ICpuProbe Cpu { get; }
    IGpuProbe Gpu { get; }
    IMemoryProbe Memory { get; }
    IDiskProbe Disks { get; }
    ISmartProbe Smart { get; }
    IUsbProbe Usb { get; }
    INetPortProbe NetPorts { get; }
    ILiveMetricsProbe Live { get; }
    IElevation Elevation { get; }

    // v0.3.1 diagnostics (read-only, no admin rights needed).
    IProbe<SensorReport> Sensors { get; }
    IProbe<DisplayReport> Displays { get; }
    IProbe<StartupReport> Startup { get; }
    IProbe<WifiReport> Wifi { get; }
    IProbe<CrashReport> Crashes { get; }
    IProbe<BatteryHistoryReport> BatteryHistory { get; }

    // v0.3.2 device check (read-only, no admin rights needed).
    IProbe<SystemIdentityReport> SystemIdentity { get; }
    IProbe<SecurityReport> Security { get; }

    // v0.4.3 OS tools (read-only, no admin rights, no network).
    IProbe<OsInfoReport> OsInfo { get; }
    IProbe<UpdateReport> Updates { get; }
    IProbe<DevToolsReport> DevTools { get; }

    /// <summary>Plays the device check's speaker test tones.</summary>
    ISoundOutput Sound { get; }

    /// <summary>Starts the elevated helper for Format, Flash and system-folder cleanup.</summary>
    IHelperLauncher Helper { get; }

    /// <summary>Cache-bypassing file I/O for the disk benchmark.</summary>
    IBenchmarkIo BenchmarkIo { get; }

    /// <summary>Known folders, Recycle Bin and in-use checks for cache cleanup.</summary>
    ICleanupPlatform Cleanup { get; }
}
