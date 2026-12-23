namespace Rigvet.Core.Models;

// ---- Operating system --------------------------------------------------------------------------------------------

/// <summary>Whether Microsoft still ships security updates for this Windows release (from <c>WindowsLifecycle</c>).</summary>
public enum WindowsSupportState
{
    /// <summary>Build or edition not in Rigvet's lifecycle table (e.g. an Insider build or a release newer than this version).</summary>
    Unknown,
    Supported,

    /// <summary>Supported, but servicing ends within 90 days.</summary>
    EndingSoon,
    Ended,
}

/// <summary>The servicing channel that decides the end date: Home/Pro get 24 months, Enterprise/Education 36, LTSC longer.</summary>
public enum WindowsServicingChannel { Unknown, HomePro, EnterpriseEducation, Ltsc }

/// <param name="Release">"24H2", "22H2", "LTSC 2021"; null when the build isn't in the table.</param>
/// <param name="EndOfServicing">Last day of security updates for this release and channel.</param>
/// <param name="ExtendedSecurityUpdates">Microsoft sells (or gives away) Extended Security Updates past that date (Windows 10 22H2).</param>
public sealed record WindowsSupport(
    WindowsSupportState State,
    WindowsServicingChannel Channel,
    string? Release,
    DateOnly? EndOfServicing,
    bool ExtendedSecurityUpdates);

/// <summary>An antivirus product registered with Windows Security Center (client Windows only).</summary>
/// <param name="Enabled">Real-time protection on; null when the product state couldn't be decoded.</param>
/// <param name="UpToDate">Signatures up to date, as the product reports it to Windows.</param>
public sealed record AntivirusProduct(string Name, bool? Enabled, bool? UpToDate);

/// <summary>
/// The installed operating system: edition, version, support status, activation, uptime and antivirus. Read-only, no admin
/// rights. Any field may be null when Windows doesn't report it.
/// </summary>
/// <param name="ProductName">"Windows 11 Pro" (from Win32_OperatingSystem; the registry still says "Windows 10" on 11).</param>
/// <param name="EditionId">"Professional", "Core", "Enterprise", "EnterpriseS" (LTSC), ...</param>
/// <param name="DisplayVersion">"24H2".</param>
/// <param name="Version">"10.0.26100.2605": build plus update revision (UBR).</param>
/// <param name="Build">26100.</param>
/// <param name="Architecture">"64-bit" or "ARM 64-bit Processor".</param>
/// <param name="LastBootTime">Last full start. Shutting down with Fast Startup doesn't reset it; Restart does.</param>
/// <param name="Workgroup">Workgroup name when the PC isn't in a domain.</param>
/// <param name="Domain">Active Directory domain when the PC is joined to one.</param>
/// <param name="UiLanguage">Windows display language, e.g. "en-US".</param>
/// <param name="TimeZone">Windows time zone id, e.g. "W. Europe Standard Time".</param>
public sealed record OsInfoReport(
    string? ProductName,
    string? EditionId,
    string? DisplayVersion,
    string? Version,
    int? Build,
    string? Architecture,
    DateTimeOffset? InstallDate,
    DateTimeOffset? LastBootTime,
    string? ComputerName,
    string? Workgroup,
    string? Domain,
    string? UiLanguage,
    string? TimeZone,
    WindowsActivation Activation,
    WindowsSupport Support,
    IReadOnlyList<AntivirusProduct> Antivirus);

// ---- Updates -------------------------------------------------------------------------------------------------------

/// <summary>Why Windows waits for a restart (read from the registry markers Windows itself sets).</summary>
public enum RebootReason
{
    /// <summary>Windows Update installed updates that finish on restart.</summary>
    WindowsUpdate,

    /// <summary>Component servicing (CBS): an update, feature or language pack.</summary>
    ComponentServicing,

    /// <summary>Files an installer will replace on restart (PendingFileRenameOperations).</summary>
    PendingFileRename,
}

/// <param name="Id">"KB5048667".</param>
/// <param name="Description">"Security Update", "Update", "Hotfix".</param>
public sealed record InstalledUpdate(string Id, string? Description, DateTimeOffset? InstalledOn);

/// <summary>
/// Windows Update state without contacting Microsoft: installed updates Windows lists (cumulative and security updates),
/// restart markers, pause settings, policies (managed PCs) and the update service. Searching for new updates is left to
/// Settings, so Rigvet itself makes no network call.
/// </summary>
/// <param name="Updates">Newest first.</param>
/// <param name="PausedUntil">Latest pause end set in Settings (may lie in the past).</param>
/// <param name="ManagedByPolicy">Group Policy or MDM sets Windows Update options.</param>
/// <param name="UpdateServer">WSUS server set by policy.</param>
/// <param name="TargetReleaseVersion">Feature update version the PC is held at by policy ("23H2").</param>
/// <param name="AutomaticUpdatesDisabled">Policy NoAutoUpdate.</param>
/// <param name="ServiceStartMode">"Auto", "Manual" or "Disabled" (wuauserv).</param>
/// <param name="ServiceState">"Running" or "Stopped".</param>
public sealed record UpdateReport(
    IReadOnlyList<InstalledUpdate> Updates,
    IReadOnlyList<RebootReason> RebootReasons,
    DateTimeOffset? PausedUntil,
    bool ManagedByPolicy,
    string? UpdateServer,
    string? TargetReleaseVersion,
    int? QualityDeferralDays,
    int? FeatureDeferralDays,
    bool? AutomaticUpdatesDisabled,
    string? ServiceStartMode,
    string? ServiceState)
{
    public bool RebootPending => RebootReasons.Count > 0;
}

// ---- Developer tools -----------------------------------------------------------------------------------------------

/// <summary>A command-line tool looked up on PATH. Found by file name only: Rigvet never runs it.</summary>
/// <param name="Id">Stable key: "git", "node", "python", ...</param>
/// <param name="Name">Display name: "Git", "Node.js".</param>
/// <param name="Version">From the executable's version resource; null when it has none (Go, Rust) or it wasn't found.</param>
/// <param name="Path">Full path of the first match on PATH; null when not found.</param>
/// <param name="IsAppAlias">
/// The match is an app execution alias in <c>WindowsApps</c> (winget, Store apps). For python.exe it may only open the
/// Microsoft Store.
/// </param>
public sealed record DevTool(string Id, string Name, string? Version, string? Path, bool IsAppAlias)
{
    public bool Found => Path is not null;
}

/// <param name="Version">1 or 2.</param>
public sealed record WslDistro(string Name, int? Version, bool IsDefault);

public sealed record VisualStudioInstance(string Name, string? Version, string? Path);

public enum PathScope { Machine, User }

public enum PathProblem
{
    None,

    /// <summary>The folder doesn't exist.</summary>
    Missing,

    /// <summary>The same folder appears earlier on PATH.</summary>
    Duplicate,

    /// <summary>Not an absolute path (relative entries depend on the current folder).</summary>
    Relative,
}

/// <param name="Value">The entry as stored (may contain %VARIABLES%).</param>
public sealed record PathEntry(string Value, PathScope Scope, PathProblem Problem);

/// <summary>Developer-relevant Windows settings (read-only).</summary>
/// <param name="ExecutionPolicy">Effective Windows PowerShell execution policy ("RemoteSigned", "Restricted", ...).</param>
/// <param name="SudoMode">Sudo for Windows: 0 off, 1 new window, 2 input disabled, 3 inline; null when this Windows has no sudo.</param>
public sealed record DevSettings(
    bool? DeveloperMode,
    bool? LongPathsEnabled,
    string? ExecutionPolicy,
    int? SudoMode,
    bool? HypervisorPresent,
    bool? VirtualizationFirmwareEnabled);

/// <param name="Address">"127.0.0.1".</param>
public sealed record HostsEntry(string Address, IReadOnlyList<string> Names);

/// <summary>
/// What a developer has installed and how Windows is set up for development: toolchains on PATH (never executed), .NET
/// SDKs and runtimes, WSL distributions, Visual Studio, developer settings, a PATH check and the active hosts file lines.
/// </summary>
/// <param name="Tools">Every tool Rigvet looks for, found or not.</param>
/// <param name="PathLength">Characters in the combined (machine + user) PATH as stored.</param>
public sealed record DevToolsReport(
    IReadOnlyList<DevTool> Tools,
    IReadOnlyList<string> DotnetSdks,
    IReadOnlyList<string> DotnetRuntimes,
    IReadOnlyList<WslDistro> Wsl,
    IReadOnlyList<VisualStudioInstance> VisualStudio,
    DevSettings Settings,
    IReadOnlyList<PathEntry> Path,
    int PathLength,
    IReadOnlyList<HostsEntry> Hosts);
