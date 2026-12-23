using System.Diagnostics;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Models;
using Rigvet.Core.OsTools;
using Rigvet.Core.Reports;

namespace Rigvet.App.ViewModels;

/// <summary>
/// Base for the OS tools pages: one read-only probe shown as cards, plus buttons that open the OS's own settings pages.
/// Opening a settings page is the only thing these pages "do"; any change there is the user's own action.
/// </summary>
public abstract class OsToolsPageViewModel<T>(AppServices services, PageKind kind, Func<Core.Abstractions.IProbe<T>> probe, string schema)
    : ProbeCardsPageViewModel<T>(services, kind, probe, schema) where T : class
{
    /// <summary>Settings pages exist on Windows only; other OSes get no buttons.</summary>
    protected bool CanOpenSettings => OperatingSystem.IsWindows() && Services.Backend.OsName == "Windows";

    protected PageAction Open(string labelKey, string target, string? arguments = null) =>
        new(L[labelKey], new RelayCommand(() => Launch(target, arguments)));

    private void Launch(string target, string? arguments)
    {
        try
        {
            var info = arguments is null
                ? new ProcessStartInfo(target) { UseShellExecute = true }
                : new ProcessStartInfo(target, arguments) { UseShellExecute = true };
            using var process = Process.Start(info);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            ShowNotice(L.Format("OsTools_OpenFailed", ex.Message), isError: true);
        }
    }

    protected static string Join(params string?[] parts) =>
        string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } s ? s : Fmt.Missing;
}

/// <summary>Operating system: edition, version, security-update end date, activation, uptime, antivirus.</summary>
public sealed class OsInfoViewModel(AppServices services)
    : OsToolsPageViewModel<OsInfoReport>(services, PageKind.OsInfo, () => services.Backend.OsInfo, ReportSchemas.OsInfo)
{
    protected override string TitleKey => "Nav_OsInfo";

    public override string? Subtitle => L["OsInfo_Subtitle"];

    public override IReadOnlyList<PageAction> Actions => CanOpenSettings
        ? [Open("OsInfo_OpenAbout", "ms-settings:about"), Open("OsInfo_OpenActivation", "ms-settings:activation")]
        : [];

    protected override IReadOnlyList<ReportCard> BuildCards(OsInfoReport data)
    {
        var (supportText, supportTone) = Support(data.Support);
        var (activationText, activationTone) = Activation(data.Activation);
        var cards = new List<ReportCard>
        {
            new(Fmt.Text(data.ProductName),
            [
                F("OsInfo_Edition", Fmt.Text(data.EditionId)),
                F("OsInfo_Release", Fmt.Text(data.DisplayVersion)),
                F("OsInfo_Version", Fmt.Text(data.Version)),
                F("OsInfo_Architecture", Fmt.Text(data.Architecture)),
                F("OsInfo_Installed", Fmt.Date(data.InstallDate)),
                F("OsInfo_SecurityUpdates", supportText, supportTone),
                F("OsInfo_Activation", activationText, activationTone),
            ],
            [new Badge(L[SupportBadgeKey(data.Support.State)], supportTone)],
            Note: SupportNote(data.Support)),
        };

        var uptime = data.LastBootTime is { } boot && boot <= DateTimeOffset.Now ? Fmt.Duration(DateTimeOffset.Now - boot) : Fmt.Missing;
        cards.Add(new ReportCard(L["OsInfo_ThisPc"],
        [
            F("OsInfo_ComputerName", Fmt.Text(data.ComputerName)),
            data.Domain is not null ? F("OsInfo_Domain", data.Domain) : F("OsInfo_Workgroup", Fmt.Text(data.Workgroup)),
            F("OsInfo_LastBoot", data.LastBootTime is { } b ? b.LocalDateTime.ToString("g", L.Culture) : Fmt.Missing),
            F("OsInfo_Uptime", uptime, data.LastBootTime is { } lb && DateTimeOffset.Now - lb > TimeSpan.FromDays(14) ? Tone.Warning : Tone.Normal),
            F("OsInfo_Language", Fmt.Text(data.UiLanguage)),
            F("OsInfo_TimeZone", Fmt.Text(data.TimeZone)),
        ], Note: L["OsInfo_UptimeNote"]));

        var av = data.Antivirus.Count == 0
            ? [F("OsInfo_Antivirus", L["OsInfo_NoAntivirus"], Tone.Muted)]
            : data.Antivirus.Select(a =>
            {
                var on = a.Enabled == true;
                var current = a.UpToDate != false;
                var text = Join(
                    a.Enabled is null ? null : L[on ? "OsInfo_AvOn" : "OsInfo_AvOff"],
                    a.UpToDate is null ? null : L[a.UpToDate == true ? "OsInfo_AvCurrent" : "OsInfo_AvOutdated"]);
                return new ReportField(a.Name, text, on && current ? Tone.Success : a.Enabled is null ? Tone.Normal : Tone.Warning);
            }).ToList();
        cards.Add(new ReportCard(L["OsInfo_Antivirus"], av, Note: data.Antivirus.Count > 1 ? L["OsInfo_SeveralAvNote"] : null));
        return cards;
    }

    private static (string Text, Tone Tone) Support(WindowsSupport s)
    {
        var date = s.EndOfServicing is { } d ? d.ToString("d", L.Culture) : null;
        return s.State switch
        {
            WindowsSupportState.Supported when date is not null => (L.Format("OsInfo_SupportedUntil", date), Tone.Success),
            WindowsSupportState.EndingSoon when date is not null => (L.Format("OsInfo_EndingSoon", date), Tone.Warning),
            WindowsSupportState.Ended when date is not null => (L.Format("OsInfo_Ended", date), Tone.Danger),
            WindowsSupportState.Ended => (L["OsInfo_EndedNoDate"], Tone.Danger),
            _ => (L["OsInfo_SupportUnknown"], Tone.Muted),
        };
    }

    private static string SupportBadgeKey(WindowsSupportState state) => state switch
    {
        WindowsSupportState.Supported => "OsInfo_BadgeSupported",
        WindowsSupportState.EndingSoon => "OsInfo_BadgeEndingSoon",
        WindowsSupportState.Ended => "OsInfo_BadgeEnded",
        _ => "OsInfo_BadgeUnknown",
    };

    private static string? SupportNote(WindowsSupport s)
    {
        if (s.ExtendedSecurityUpdates && s.State == WindowsSupportState.Ended)
        {
            return L["OsInfo_EsuNote"];
        }

        return s.State switch
        {
            WindowsSupportState.Ended or WindowsSupportState.EndingSoon => L["OsInfo_UpgradeNote"],
            WindowsSupportState.Unknown => L["OsInfo_UnknownNote"],
            _ => s.Channel == WindowsServicingChannel.Ltsc ? L["OsInfo_LtscNote"] : null,
        };
    }

    private static (string Text, Tone Tone) Activation(WindowsActivation a) => a switch
    {
        WindowsActivation.Licensed => (L["OsInfo_Activated"], Tone.Success),
        WindowsActivation.Unlicensed => (L["OsInfo_NotActivated"], Tone.Danger),
        WindowsActivation.GracePeriod => (L["OsInfo_GracePeriod"], Tone.Warning),
        WindowsActivation.Notification => (L["OsInfo_NotificationMode"], Tone.Danger),
        _ => (L["Common_Unknown"], Tone.Muted),
    };
}

/// <summary>Windows Update from local data: restart needed, pauses and policies, the service, installed updates.</summary>
public sealed class OsUpdatesViewModel(AppServices services)
    : OsToolsPageViewModel<UpdateReport>(services, PageKind.OsUpdates, () => services.Backend.Updates, ReportSchemas.Updates)
{
    /// <summary>Windows ships security updates monthly; nothing installed for longer than this is worth a look.</summary>
    internal const int StaleDays = 45;

    private const int ShownUpdates = 12;

    protected override string TitleKey => "Nav_OsUpdates";

    public override string? Subtitle => L["OsUpdates_Subtitle"];

    public override IReadOnlyList<PageAction> Actions => CanOpenSettings
        ? [Open("OsUpdates_OpenWindowsUpdate", "ms-settings:windowsupdate"), Open("OsUpdates_OpenHistory", "ms-settings:windowsupdate-history")]
        : [];

    protected override IReadOnlyList<ReportCard> BuildCards(UpdateReport data)
    {
        var newest = data.Updates.Select(u => u.InstalledOn).FirstOrDefault(d => d is not null);
        var age = newest is { } n ? (int)Math.Floor((DateTimeOffset.Now - n).TotalDays) : (int?)null;
        var paused = data.PausedUntil is { } p && p > DateTimeOffset.Now ? p : (DateTimeOffset?)null;
        var service = Join(ServiceState(data.ServiceState), ServiceStart(data.ServiceStartMode));

        var status = new List<ReportField>
        {
            F("OsUpdates_Restart", data.RebootPending ? Join(L["Common_Yes"], string.Join(", ", data.RebootReasons.Select(Reason))) : L["Common_No"],
                data.RebootPending ? Tone.Warning : Tone.Success),
            F("OsUpdates_LastInstalled", newest is null ? Fmt.Missing : Join(Fmt.Date(newest), L.Format("OsUpdates_DaysAgo", Math.Max(0, age ?? 0))),
                age > StaleDays ? Tone.Warning : Tone.Normal),
            F("OsUpdates_Paused", paused is { } until ? L.Format("OsUpdates_PausedUntil", Fmt.Date(until)) : L["Common_No"],
                paused is null ? Tone.Normal : Tone.Warning),
            F("OsUpdates_Service", service, string.Equals(data.ServiceStartMode, "Disabled", StringComparison.OrdinalIgnoreCase) ? Tone.Danger : Tone.Normal),
            F("OsUpdates_Managed", Fmt.YesNo(data.ManagedByPolicy)),
        };
        if (data.ManagedByPolicy)
        {
            if (data.AutomaticUpdatesDisabled == true)
            {
                status.Add(F("OsUpdates_AutoUpdates", L["OsUpdates_AutoOff"], Tone.Warning));
            }

            if (data.UpdateServer is not null)
            {
                status.Add(F("OsUpdates_Server", data.UpdateServer));
            }

            if (data.TargetReleaseVersion is not null)
            {
                status.Add(F("OsUpdates_TargetRelease", data.TargetReleaseVersion));
            }

            if (data.QualityDeferralDays > 0)
            {
                status.Add(F("OsUpdates_QualityDeferral", L.Format("OsUpdates_Days", data.QualityDeferralDays)));
            }

            if (data.FeatureDeferralDays > 0)
            {
                status.Add(F("OsUpdates_FeatureDeferral", L.Format("OsUpdates_Days", data.FeatureDeferralDays)));
            }
        }

        string? statusNote = data.RebootPending ? L["OsUpdates_RestartNote"]
            : age > StaleDays ? L.Format("OsUpdates_StaleNote", age) : null;
        var cards = new List<ReportCard> { new(L["OsUpdates_Status"], status, Note: statusNote) };

        var shown = data.Updates.Take(ShownUpdates)
            .Select(u => new ReportField(Join(u.Id, u.Description), Fmt.Date(u.InstalledOn)))
            .ToList();
        if (shown.Count == 0)
        {
            shown.Add(new ReportField(L["OsUpdates_NoneListed"], Fmt.Missing, Tone.Muted));
        }

        var more = data.Updates.Count - ShownUpdates;
        var note = (more > 0 ? L.Format("OsUpdates_MoreInExport", more) + " " : "") + L["OsUpdates_ListNote"];
        cards.Add(new ReportCard(L.Format("OsUpdates_InstalledHeader", data.Updates.Count), shown, Note: note, Wide: true));
        return cards;
    }

    private static string Reason(RebootReason r) => L[r switch
    {
        RebootReason.WindowsUpdate => "OsUpdates_ReasonWindowsUpdate",
        RebootReason.ComponentServicing => "OsUpdates_ReasonServicing",
        _ => "OsUpdates_ReasonRename",
    }];

    private static string? ServiceState(string? state) => state?.ToUpperInvariant() switch
    {
        null => null,
        "RUNNING" => L["OsUpdates_ServiceRunning"],
        "STOPPED" => L["OsUpdates_ServiceStopped"],
        _ => state,
    };

    private static string? ServiceStart(string? mode) => mode?.ToUpperInvariant() switch
    {
        null => null,
        "AUTO" => L["OsUpdates_StartAuto"],
        "MANUAL" => L["OsUpdates_StartManual"],
        "DISABLED" => L["OsUpdates_StartDisabled"],
        _ => mode,
    };
}

/// <summary>Developer tools: toolchains on PATH (never run), .NET, WSL, Visual Studio, settings, the PATH check, hosts.</summary>
public sealed class DevToolsViewModel(AppServices services)
    : OsToolsPageViewModel<DevToolsReport>(services, PageKind.DevTools, () => services.Backend.DevTools, ReportSchemas.DevTools)
{
    protected override string TitleKey => "Nav_DevTools";

    public override string? Subtitle => L["DevTools_Subtitle"];

    public override IReadOnlyList<PageAction> Actions => CanOpenSettings
        ?
        [
            Open("DevTools_OpenDeveloperSettings", "ms-settings:developers"),
            Open("DevTools_OpenEnvironment", "rundll32.exe", "sysdm.cpl,EditEnvironmentVariables"),
        ]
        : [];

    protected override IReadOnlyList<ReportCard> BuildCards(DevToolsReport data)
    {
        var cards = new List<ReportCard>();

        var found = data.Tools.Where(t => t.Found).ToList();
        var toolFields = found
            .Select(t => new ReportField(t.Name, Join(t.Version ?? (t.IsAppAlias ? L["DevTools_AppAlias"] : null), t.Path),
                t.Id == "python" && t.IsAppAlias ? Tone.Warning : Tone.Normal))
            .ToList();
        if (toolFields.Count == 0)
        {
            toolFields.Add(new ReportField(L["DevTools_NoTools"], Fmt.Missing, Tone.Muted));
        }

        var missing = data.Tools.Where(t => !t.Found).Select(t => t.Name).ToList();
        var toolsNote = (missing.Count > 0 ? L.Format("DevTools_NotFound", string.Join(", ", missing)) + " " : "") + L["DevTools_NeverRun"];
        if (found.Any(t => t.Id == "python" && t.IsAppAlias))
        {
            toolsNote = L["DevTools_PythonAliasNote"] + " " + toolsNote;
        }

        cards.Add(new ReportCard(L.Format("DevTools_ToolsHeader", found.Count), toolFields, Note: toolsNote, Wide: true));

        var s = data.Settings;
        cards.Add(new ReportCard(L["DevTools_Settings"],
        [
            F("DevTools_DeveloperMode", OnOff(s.DeveloperMode)),
            F("DevTools_LongPaths", OnOff(s.LongPathsEnabled), s.LongPathsEnabled == false ? Tone.Warning : Tone.Normal),
            F("DevTools_ExecutionPolicy", Fmt.Text(s.ExecutionPolicy)),
            F("DevTools_Sudo", Sudo(s.SudoMode)),
            F("DevTools_Hypervisor", Fmt.YesNo(s.HypervisorPresent)),
            F("DevTools_Virtualization", OnOff(s.VirtualizationFirmwareEnabled), s.VirtualizationFirmwareEnabled == false ? Tone.Warning : Tone.Normal),
        ], Note: s.LongPathsEnabled == false ? L["DevTools_LongPathsNote"] : null));

        cards.Add(new ReportCard(".NET",
        [
            F("DevTools_Sdks", data.DotnetSdks.Count == 0 ? L["DevTools_None"] : string.Join("\n", data.DotnetSdks)),
            F("DevTools_Runtimes", data.DotnetRuntimes.Count == 0 ? L["DevTools_None"] : string.Join("\n", data.DotnetRuntimes)),
        ]));

        var wsl = data.Wsl.Count == 0
            ? [new ReportField(L["DevTools_NoWsl"], Fmt.Missing, Tone.Muted)]
            : data.Wsl.Select(d => new ReportField(d.Name, Join(d.Version is { } v ? "WSL " + v : null, d.IsDefault ? L["DevTools_Default"] : null))).ToList();
        cards.Add(new ReportCard(L["DevTools_Wsl"], wsl));

        if (data.VisualStudio.Count > 0)
        {
            cards.Add(new ReportCard("Visual Studio", [.. data.VisualStudio.Select(v => new ReportField(v.Name, Join(v.Version, v.Path)))]));
        }

        var problems = data.Path.Count(e => e.Problem != PathProblem.None);
        var tooLong = data.PathLength > DevToolsAnalysis.LegacyPathLimit;
        var pathFields = new List<ReportField>
        {
            F("DevTools_PathSummary", L.Format("DevTools_PathCounts", data.Path.Count, data.PathLength), tooLong ? Tone.Warning : Tone.Normal),
        };
        pathFields.AddRange(data.Path.Select(e => new ReportField(e.Value, Join(
            L[e.Scope == PathScope.Machine ? "DevTools_ScopeSystem" : "DevTools_ScopeUser"],
            e.Problem switch
            {
                PathProblem.Missing => L["DevTools_PathMissing"],
                PathProblem.Duplicate => L["DevTools_PathDuplicate"],
                PathProblem.Relative => L["DevTools_PathRelative"],
                _ => null,
            }), e.Problem is PathProblem.Missing or PathProblem.Relative ? Tone.Warning : e.Problem == PathProblem.Duplicate ? Tone.Muted : Tone.Normal)));
        var pathNote = string.Join(" ", new[]
        {
            problems == 0 ? L["DevTools_PathOk"] : L.Format("DevTools_PathProblems", problems),
            tooLong ? L["DevTools_PathTooLong"] : null,
        }.Where(n => n is not null));
        cards.Add(new ReportCard("PATH", pathFields, Note: pathNote, Wide: true));

        var hosts = data.Hosts.Count == 0
            ? [new ReportField(L["DevTools_HostsEmpty"], Fmt.Missing, Tone.Muted)]
            : data.Hosts.Select(h => new ReportField(h.Address, string.Join(" ", h.Names))).ToList();
        cards.Add(new ReportCard(L["DevTools_Hosts"], hosts, Note: L["DevTools_HostsNote"], Wide: true));
        return cards;
    }

    private static string OnOff(bool? value) => value switch
    {
        true => L["Common_Enabled"],
        false => L["Common_Disabled"],
        null => Fmt.Missing,
    };

    private static string Sudo(int? mode) => mode switch
    {
        null => L["DevTools_SudoMissing"],
        0 => L["Common_Disabled"],
        1 => L["DevTools_SudoNewWindow"],
        2 => L["DevTools_SudoNoInput"],
        3 => L["DevTools_SudoInline"],
        { } other => other.ToString(L.Culture),
    };
}
