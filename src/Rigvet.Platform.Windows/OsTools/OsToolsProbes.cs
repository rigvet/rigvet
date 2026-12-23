using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Rigvet.Core.OsTools;
using Rigvet.Platform.Windows.Cim;
using Rigvet.Platform.Windows.DeviceCheck;

namespace Rigvet.Platform.Windows.OsTools;

internal static class OsToolsProbeFactory
{
    public static IProbe<OsInfoReport> CreateOsInfo() =>
        OperatingSystem.IsWindowsVersionAtLeast(6, 0, 6000) ? new OsInfoProbe() : UnsupportedProbe<OsInfoReport>.Instance;

    public static IProbe<UpdateReport> CreateUpdates() =>
        OperatingSystem.IsWindows() ? new UpdateProbe() : UnsupportedProbe<UpdateReport>.Instance;

    public static IProbe<DevToolsReport> CreateDevTools() =>
        OperatingSystem.IsWindows() ? new DevToolsProbe() : UnsupportedProbe<DevToolsReport>.Instance;
}

/// <summary>Small read-only registry helpers: every read returns null instead of throwing.</summary>
[SupportedOSPlatform("windows")]
internal static class Reg
{
    public static object? Value(RegistryKey hive, string path, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(path, writable: false);
            return key?.GetValue(name);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    public static string? String(RegistryKey hive, string path, string name) =>
        Value(hive, path, name) is string s && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    public static int? Int(RegistryKey hive, string path, string name) => Value(hive, path, name) switch
    {
        int i => i,
        long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
        string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) => p,
        _ => null,
    };

    public static bool Exists(RegistryKey hive, string path)
    {
        try
        {
            using var key = hive.OpenSubKey(path, writable: false);
            return key is not null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    /// <summary>The key exists and has at least one value or subkey.</summary>
    public static bool HasContent(RegistryKey hive, string path)
    {
        try
        {
            using var key = hive.OpenSubKey(path, writable: false);
            return key is not null && (key.ValueCount > 0 || key.SubKeyCount > 0);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    public static RegistryKey Machine() =>
        RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default);
}

/// <summary>Edition, version, support end, activation, uptime and antivirus: CIM (no admin) plus the CurrentVersion key.</summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed class OsInfoProbe : IProbe<OsInfoReport>
{
    private const string CurrentVersion = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    public Task<ProbeResult<OsInfoReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Operating system", ct =>
        {
            using var cim = new CimQuery(ct);
            var os = cim.TryQuery(CimQuery.Cimv2,
                "SELECT Caption, Version, BuildNumber, OSArchitecture, InstallDate, LastBootUpTime, CSName FROM Win32_OperatingSystem").FirstOrDefault();
            if (os is null)
            {
                return ProbeResult<OsInfoReport>.Unavailable("Windows reported no operating system information.");
            }

            var cs = cim.TryQuery(CimQuery.Cimv2, "SELECT Name, Domain, Workgroup, PartOfDomain FROM Win32_ComputerSystem").FirstOrDefault();
            var licensing = cim.TryQuery(CimQuery.Cimv2,
                "SELECT LicenseStatus FROM SoftwareLicensingProduct WHERE ApplicationID = '" + DeviceCheckMappers.WindowsApplicationId +
                "' AND PartialProductKey IS NOT NULL");
            // Security Center exists on client Windows only; on Server the namespace is missing and the list stays empty.
            var antivirus = cim.TryQuery(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct");

            using var hklm = Reg.Machine();
            var report = OsToolsMappers.MapOsInfo(
                os,
                cs,
                licensing,
                antivirus,
                Reg.String(hklm, CurrentVersion, "EditionID"),
                Reg.String(hklm, CurrentVersion, "DisplayVersion") ?? Reg.String(hklm, CurrentVersion, "ReleaseId"),
                Reg.Int(hklm, CurrentVersion, "UBR"),
                CultureInfo.InstalledUICulture.Name,
                TimeZoneInfo.Local.Id,
                DateOnly.FromDateTime(DateTime.Today));
            return ProbeResult<OsInfoReport>.Ok(report);
        }, cancellationToken);
}

/// <summary>
/// Windows Update state from local data only: installed updates (Win32_QuickFixEngineering), restart markers, pause and
/// policy values, and the update service. No search against Microsoft's servers.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class UpdateProbe : IProbe<UpdateReport>
{
    private const string PolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    private const string UxSettings = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";

    public Task<ProbeResult<UpdateReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Windows Update", ct =>
        {
            using var cim = new CimQuery(ct);
            var qfe = cim.TryQuery(CimQuery.Cimv2, "SELECT HotFixID, Description, InstalledOn FROM Win32_QuickFixEngineering", out var qfeError);
            var service = cim.TryQuery(CimQuery.Cimv2, "SELECT StartMode, State FROM Win32_Service WHERE Name = 'wuauserv'").FirstOrDefault();
            if (qfeError is not null && service is null)
            {
                return ProbeRunner.FromCimException<UpdateReport>("Windows Update", qfeError);
            }

            using var hklm = Reg.Machine();
            var reasons = new List<RebootReason>();
            if (Reg.Exists(hklm, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
            {
                reasons.Add(RebootReason.WindowsUpdate);
            }

            if (Reg.Exists(hklm, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))
            {
                reasons.Add(RebootReason.ComponentServicing);
            }

            if (Reg.Value(hklm, @"SYSTEM\CurrentControlSet\Control\Session Manager", "PendingFileRenameOperations") is string[] { Length: > 0 })
            {
                reasons.Add(RebootReason.PendingFileRename);
            }

            var pausedUntil = OsToolsMappers.PausedUntil(
                Reg.String(hklm, UxSettings, "PauseUpdatesExpiryTime"),
                Reg.String(hklm, UxSettings, "PauseQualityUpdatesEndTime"),
                Reg.String(hklm, UxSettings, "PauseFeatureUpdatesEndTime"));
            var noAutoUpdate = Reg.Int(hklm, PolicyPath + @"\AU", "NoAutoUpdate");

            return ProbeResult<UpdateReport>.Ok(new UpdateReport(
                OsToolsMappers.MapUpdates(qfe),
                reasons,
                pausedUntil,
                Reg.HasContent(hklm, PolicyPath),
                Reg.String(hklm, PolicyPath, "WUServer"),
                Reg.String(hklm, PolicyPath, "TargetReleaseVersionInfo"),
                Reg.Int(hklm, PolicyPath, "DeferQualityUpdatesPeriodInDays"),
                Reg.Int(hklm, PolicyPath, "DeferFeatureUpdatesPeriodInDays"),
                noAutoUpdate is null ? null : noAutoUpdate == 1,
                service.Str("StartMode"),
                service.Str("State")));
        }, cancellationToken);
}

/// <summary>
/// Toolchains on PATH (found by file name and version resource; never executed), .NET, WSL, Visual Studio, developer
/// settings, the PATH check and the hosts file. Registry and file reads only.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DevToolsProbe : IProbe<DevToolsReport>
{
    private const string EnvironmentKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string PsShellIds = @"SOFTWARE\Microsoft\PowerShell\1\ShellIds\Microsoft.PowerShell";
    private const string PsPolicy = @"SOFTWARE\Policies\Microsoft\Windows\PowerShell";

    public Task<ProbeResult<DevToolsReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Developer tools", ct =>
        {
            using var hklm = Reg.Machine();
            using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);

            // PATH as stored (unexpanded), so a tool installed after Rigvet started still shows up on Refresh.
            var machinePath = RawString(hklm, EnvironmentKey, "Path");
            var userPath = RawString(hkcu, "Environment", "Path");
            var path = DevToolsAnalysis.AnalyzePath(machinePath, userPath, Environment.ExpandEnvironmentVariables, Directory.Exists);
            var folders = DevToolsAnalysis.SearchFolders(path, Environment.ExpandEnvironmentVariables);

            var tools = new List<DevTool>();
            foreach (var spec in DevToolsAnalysis.Catalog)
            {
                ct.ThrowIfCancellationRequested();
                var found = DevToolsAnalysis.Find(spec, folders, File.Exists);
                tools.Add(new DevTool(spec.Id, spec.Name, found is null ? null : VersionOf(spec.Id, found), found, DevToolsAnalysis.IsAppAlias(found)));
            }

            var dotnetRoot = DotnetRoot(tools);
            ct.ThrowIfCancellationRequested();

            using var cim = new CimQuery(ct);
            var cs = cim.TryQuery(CimQuery.Cimv2, "SELECT HypervisorPresent FROM Win32_ComputerSystem").FirstOrDefault();
            var cpu = cim.TryQuery(CimQuery.Cimv2, "SELECT VirtualizationFirmwareEnabled FROM Win32_Processor").FirstOrDefault();
            var installationType = Reg.String(hklm, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallationType");

            var settings = new DevSettings(
                Reg.Int(hklm, @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock", "AllowDevelopmentWithoutDevLicense") is { } dev ? dev == 1 : null,
                Reg.Int(hklm, @"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled") is { } lp ? lp == 1 : null,
                DevToolsAnalysis.EffectiveExecutionPolicy(
                    Reg.String(hklm, PsPolicy, "ExecutionPolicy"),
                    Reg.String(hkcu, PsPolicy, "ExecutionPolicy"),
                    Reg.String(hkcu, PsShellIds, "ExecutionPolicy"),
                    Reg.String(hklm, PsShellIds, "ExecutionPolicy"),
                    installationType?.Contains("Server", StringComparison.OrdinalIgnoreCase) == true),
                Reg.Int(hklm, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Sudo", "Enabled"),
                cs.Bool("HypervisorPresent"),
                cpu.Bool("VirtualizationFirmwareEnabled"));

            return ProbeResult<DevToolsReport>.Ok(new DevToolsReport(
                tools,
                dotnetRoot is null ? [] : DevToolsAnalysis.SortVersions(SubfolderNames(Path.Combine(dotnetRoot, "sdk"))),
                dotnetRoot is null ? [] : DevToolsAnalysis.SortVersions(SubfolderNames(Path.Combine(dotnetRoot, "shared", "Microsoft.NETCore.App"))),
                ReadWsl(hkcu),
                ReadVisualStudio(),
                settings,
                path,
                (machinePath?.Length ?? 0) + (userPath?.Length ?? 0) + (machinePath is null || userPath is null ? 0 : 1),
                ReadHosts()));
        }, cancellationToken);

    private static string? RawString(RegistryKey hive, string path, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(path, writable: false);
            return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    /// <summary>ProductVersion of the file, or of the real exe behind a known shim (VS Code's code.cmd).</summary>
    private static string? VersionOf(string id, string path)
    {
        var target = path;
        if (id == "code" && path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            // ...\Microsoft VS Code\bin\code.cmd -> ...\Microsoft VS Code\Code.exe
            target = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path)) ?? string.Empty, "Code.exe");
        }
        else if (id == "npm")
        {
            return null; // a batch file; its version lives in node_modules and isn't worth parsing
        }
        else if (id == "wsl")
        {
            // System32\wsl.exe is an inbox stub carrying the Windows build number. The real WSL (Store/MSI package)
            // installs to Program Files\WSL; without it, there is no meaningful version.
            target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WSL", "wsl.exe");
        }

        try
        {
            if (!File.Exists(target) || DevToolsAnalysis.IsAppAlias(target))
            {
                return null; // app aliases are reparse points without a readable version resource
            }

            var info = FileVersionInfo.GetVersionInfo(target);
            return DevToolsAnalysis.CleanVersion(info.ProductVersion) ?? DevToolsAnalysis.CleanVersion(info.FileVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string? DotnetRoot(List<DevTool> tools)
    {
        var dotnet = tools.FirstOrDefault(t => t.Id == "dotnet")?.Path;
        var root = dotnet is null ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet") : Path.GetDirectoryName(dotnet);
        return root is not null && Directory.Exists(root) ? root : null;
    }

    private static IEnumerable<string> SubfolderNames(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.EnumerateDirectories(folder).Select(Path.GetFileName).OfType<string>().ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>WSL distributions registered for this user (HKCU\...\Lxss): name, WSL 1 or 2, default.</summary>
    private static List<WslDistro> ReadWsl(RegistryKey hkcu)
    {
        var distros = new List<WslDistro>();
        try
        {
            using var lxss = hkcu.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss", writable: false);
            if (lxss is null)
            {
                return distros;
            }

            var defaultId = lxss.GetValue("DefaultDistribution") as string;
            foreach (var id in lxss.GetSubKeyNames())
            {
                using var key = lxss.OpenSubKey(id, writable: false);
                if (key?.GetValue("DistributionName") is not string name || string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                int? version = key.GetValue("Version") is int v ? v : null;
                distros.Add(new WslDistro(name, version, string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }

        return [.. distros.OrderByDescending(d => d.IsDefault).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static List<VisualStudioInstance> ReadVisualStudio()
    {
        var list = new List<VisualStudioInstance>();
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "VisualStudio", "Packages", "_Instances");
        try
        {
            if (!Directory.Exists(root))
            {
                return list;
            }

            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var state = Path.Combine(dir, "state.json");
                if (File.Exists(state) && new FileInfo(state).Length < 4 * 1024 * 1024
                    && OsToolsMappers.MapVisualStudio(File.ReadAllText(state)) is { } vs)
                {
                    list.Add(vs);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return [.. list.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static IReadOnlyList<HostsEntry> ReadHosts()
    {
        try
        {
            var path = Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");
            return File.Exists(path) && new FileInfo(path).Length < 4 * 1024 * 1024 ? DevToolsAnalysis.ParseHosts(File.ReadAllText(path)) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
