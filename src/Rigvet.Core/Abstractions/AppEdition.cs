using Rigvet.Core.Benchmark;
using Rigvet.Core.Cleanup;
using Rigvet.Core.Helper;
using Rigvet.Core.Models;

namespace Rigvet.Core.Abstractions;

/// <summary>
/// Which build of Rigvet this is, fixed at build time (<c>-p:RigvetEdition=Limited</c>). See docs/limited-edition.md.
/// </summary>
public enum AppEdition
{
    /// <summary>Portable exe and installer: everything, with the elevated helper for Format, Flash and system cleanup.</summary>
    Full,

    /// <summary>
    /// Store builds (Microsoft Store MSIX today; later Mac App Store, Flatpak): never asks for administrator rights and does not
    /// update itself. The backend is wrapped in <see cref="LimitedPlatformBackend"/>.
    /// </summary>
    Limited,
}

public static class AppEditionExtensions
{
    /// <summary>Whether the edition may start an elevated helper or restart elevated.</summary>
    public static bool AllowsElevation(this AppEdition edition) => edition == AppEdition.Full;

    /// <summary>Whether the app may download and run its own installer (store builds are updated by the store).</summary>
    public static bool AllowsSelfUpdate(this AppEdition edition) => edition == AppEdition.Full;

    /// <summary>Parses the build-time value; anything but "Limited" (case-insensitive) is <see cref="AppEdition.Full"/>.</summary>
    public static AppEdition Parse(string? value) =>
        string.Equals(value?.Trim(), nameof(AppEdition.Limited), StringComparison.OrdinalIgnoreCase) ? AppEdition.Limited : AppEdition.Full;
}

/// <summary>
/// The backend of the <see cref="AppEdition.Limited"/> edition: every probe and tool of the OS backend, but no way to get
/// administrator rights. <see cref="Elevation"/> never restarts elevated and <see cref="Helper"/> is never supported, so no
/// page can reach the elevated helper, whatever it checks itself. OS-independent: a macOS or Linux limited build reuses it.
/// </summary>
public sealed class LimitedPlatformBackend(IPlatformBackend inner) : IPlatformBackend
{
    private readonly NoElevation _elevation = new(inner.Elevation);

    public IPlatformBackend Inner { get; } = inner;

    public string OsName => Inner.OsName;
    public string OsVersion => Inner.OsVersion;
    public IBatteryProbe Battery => Inner.Battery;
    public ICpuProbe Cpu => Inner.Cpu;
    public IGpuProbe Gpu => Inner.Gpu;
    public IMemoryProbe Memory => Inner.Memory;
    public IDiskProbe Disks => Inner.Disks;
    public ISmartProbe Smart => Inner.Smart;
    public IUsbProbe Usb => Inner.Usb;
    public INetPortProbe NetPorts => Inner.NetPorts;
    public ILiveMetricsProbe Live => Inner.Live;
    public IElevation Elevation => _elevation;
    public IProbe<SensorReport> Sensors => Inner.Sensors;
    public IProbe<DisplayReport> Displays => Inner.Displays;
    public IProbe<StartupReport> Startup => Inner.Startup;
    public IProbe<WifiReport> Wifi => Inner.Wifi;
    public IProbe<CrashReport> Crashes => Inner.Crashes;
    public IProbe<BatteryHistoryReport> BatteryHistory => Inner.BatteryHistory;
    public IProbe<SystemIdentityReport> SystemIdentity => Inner.SystemIdentity;
    public IProbe<SecurityReport> Security => Inner.Security;
    public IProbe<OsInfoReport> OsInfo => Inner.OsInfo;
    public IProbe<UpdateReport> Updates => Inner.Updates;
    public IProbe<DevToolsReport> DevTools => Inner.DevTools;
    public ISoundOutput Sound => Inner.Sound;
    public IHelperLauncher Helper => LimitedEditionHelperLauncher.Instance;
    public IBenchmarkIo BenchmarkIo => Inner.BenchmarkIo;
    public ICleanupPlatform Cleanup => Inner.Cleanup;

    /// <summary>Reports the real state (someone may start the app elevated) but never elevates.</summary>
    private sealed class NoElevation(IElevation inner) : IElevation
    {
        public bool IsElevated => inner.IsElevated;
        public bool CanRestartElevated => false;
        public bool TryRestartElevated() => false;
    }
}

/// <summary>The helper of the <see cref="AppEdition.Limited"/> edition: there is none.</summary>
public sealed class LimitedEditionHelperLauncher : IHelperLauncher
{
    public static LimitedEditionHelperLauncher Instance { get; } = new();

    public bool IsSupported => false;

    public Task<HelperClient> StartAsync(CancellationToken cancellationToken = default) =>
        throw new HelperLaunchException(HelperLaunchFailure.NotSupported, "This edition of Rigvet does not use administrator rights.");
}
