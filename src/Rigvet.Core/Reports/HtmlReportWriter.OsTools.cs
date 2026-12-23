using Rigvet.Core.Models;

namespace Rigvet.Core.Reports;

/// <summary>Renderers for the OS tools reports (operating system, Windows Update, developer tools).</summary>
internal sealed partial class HtmlReportWriter
{
    private void OsInfo(OsInfoReport r)
    {
        var version = string.Join(" · ", new[] { r.DisplayVersion, r.Version }.Where(v => !string.IsNullOrWhiteSpace(v)));
        Card(r.ProductName ?? T("Title_OsInfo"), SupportBadge(r.Support),
        [
            (T("Os_Edition"), E(r.EditionId)),
            (T("Os_Version"), E(string.IsNullOrEmpty(version) ? null : version)),
            (T("Os_Architecture"), E(r.Architecture)),
            (T("Os_Support"), E(SupportText(r.Support))),
            (T("Os_Activation"), ActivationBadge(r.Activation)),
            (T("Os_Installed"), E(r.InstallDate?.ToString("d", _culture))),
            (T("Os_LastBoot"), E(r.LastBootTime?.ToString("g", _culture))),
            (T("Os_ComputerName"), E(r.ComputerName)),
            (r.Domain is not null ? T("Os_Domain") : T("Os_Workgroup"), E(r.Domain ?? r.Workgroup)),
            (T("Os_Language"), E(r.UiLanguage)),
            (T("Os_TimeZone"), E(r.TimeZone)),
        ], note: r.Support.ExtendedSecurityUpdates ? T("Os_Esu") : null);

        _sb.Append("<h3>").Append(E(T("Os_Antivirus"))).Append("</h3>");
        if (r.Antivirus.Count == 0)
        {
            Empty("Os_AvNone");
            return;
        }

        Table([T("Dev_ColName"), T("Os_AvRealtime"), T("Os_AvUpToDate")],
            r.Antivirus.Select(a => new[] { E(a.Name), YesNoBadge(a.Enabled, goodWhen: true), YesNoBadge(a.UpToDate, goodWhen: true) }));
    }

    private void Updates(UpdateReport r)
    {
        var reasons = r.RebootReasons.Count == 0 ? null : string.Join(", ", r.RebootReasons.Select(RebootText));
        KeyValues(
        [
            (T("Upd_Restart"), YesNoBadge(r.RebootPending, goodWhen: false) + (reasons is null ? "" : " " + E(reasons))),
            (T("Upd_PausedUntil"), E(r.PausedUntil is { } p && p > DateTimeOffset.Now ? p.ToString("d", _culture) : null)),
            (T("Upd_Managed"), E(YesNo(r.ManagedByPolicy))),
            (T("Upd_Server"), E(r.UpdateServer)),
            (T("Upd_TargetRelease"), E(r.TargetReleaseVersion)),
            (T("Upd_QualityDeferral"), E(Num(r.QualityDeferralDays))),
            (T("Upd_FeatureDeferral"), E(Num(r.FeatureDeferralDays))),
            (T("Upd_AutoDisabled"), r.AutomaticUpdatesDisabled == true ? Badge(T("Common_Yes"), "warn") : E(YesNo(r.AutomaticUpdatesDisabled))),
            (T("Upd_Service"), E(string.Join(" · ", new[] { r.ServiceState, r.ServiceStartMode }.Where(s => s is not null)) is { Length: > 0 } svc ? svc : null)),
        ]);

        _sb.Append("<h3>").Append(E(T("Upd_Installed"))).Append("</h3>");
        if (r.Updates.Count == 0)
        {
            Empty("Upd_None");
        }
        else
        {
            Table([T("Upd_ColId"), T("Upd_ColType"), T("Upd_ColDate")],
                r.Updates.Select(u => new[] { Mono(u.Id), E(u.Description), E(u.InstalledOn?.ToString("d", _culture)) }));
        }

        _sb.Append("<p class=\"note\">").Append(E(T("Upd_Note"))).Append("</p>");
    }

    private void DevTools(DevToolsReport r)
    {
        _sb.Append("<h3>").Append(E(T("Dev_Tools"))).Append("</h3>");
        var found = r.Tools.Where(t => t.Found).ToList();
        if (found.Count > 0)
        {
            Table([T("Dev_ColTool"), T("Dev_ColVersion"), T("Dev_ColPath")],
                found.Select(t => new[] { E(t.Name), E(t.Version), Mono(t.Path) + (t.IsAppAlias ? " " + Badge(T("Dev_AppAlias"), "muted") : "") }));
        }

        var missing = r.Tools.Where(t => !t.Found).Select(t => t.Name).ToList();
        if (missing.Count > 0)
        {
            _sb.Append("<p class=\"muted\">").Append(E(F("Dev_NotFound", string.Join(", ", missing)))).Append("</p>");
        }

        KeyValues(
        [
            (T("Dev_DotnetSdks"), E(r.DotnetSdks.Count == 0 ? T("Dev_None") : string.Join(", ", r.DotnetSdks))),
            (T("Dev_DotnetRuntimes"), E(r.DotnetRuntimes.Count == 0 ? T("Dev_None") : string.Join(", ", r.DotnetRuntimes))),
        ]);

        if (r.VisualStudio.Count > 0)
        {
            _sb.Append("<h3>").Append(E(T("Dev_VisualStudio"))).Append("</h3>");
            Table([T("Dev_ColName"), T("Dev_ColVersion"), T("Dev_ColPath")],
                r.VisualStudio.Select(v => new[] { E(v.Name), E(v.Version), Mono(v.Path) }));
        }

        if (r.Wsl.Count > 0)
        {
            _sb.Append("<h3>").Append(E(T("Dev_Wsl"))).Append("</h3>");
            Table([T("Dev_ColName"), T("Dev_ColWslVersion")],
                r.Wsl.Select(d => new[] { E(d.Name) + (d.IsDefault ? " " + Badge(T("Dev_WslDefault"), "muted") : ""), E(Num(d.Version)) }));
        }

        _sb.Append("<h3>").Append(E(T("Dev_Settings"))).Append("</h3>");
        var s = r.Settings;
        KeyValues(
        [
            (T("Dev_DeveloperMode"), E(YesNo(s.DeveloperMode))),
            (T("Dev_LongPaths"), E(YesNo(s.LongPathsEnabled))),
            (T("Dev_ExecutionPolicy"), E(s.ExecutionPolicy)),
            (T("Dev_Sudo"), E(SudoText(s.SudoMode))),
            (T("Dev_Hypervisor"), E(YesNo(s.HypervisorPresent))),
            (T("Dev_VirtFirmware"), E(YesNo(s.VirtualizationFirmwareEnabled))),
        ]);

        _sb.Append("<h3>").Append(E(T("Dev_Path"))).Append("</h3><p class=\"muted\">")
           .Append(E(F("Dev_PathLength", r.PathLength.ToString("N0", _culture)))).Append("</p>");
        Table([T("Dev_ColScope"), T("Dev_ColEntry"), T("Dev_ColProblem")],
            r.Path.Select(p => new[]
            {
                E(T(p.Scope == PathScope.Machine ? "Dev_ScopeMachine" : "Dev_ScopeUser")),
                Mono(p.Value),
                p.Problem switch
                {
                    PathProblem.Missing => Badge(T("Dev_ProblemMissing"), "warn"),
                    PathProblem.Duplicate => Badge(T("Dev_ProblemDuplicate"), "muted"),
                    PathProblem.Relative => Badge(T("Dev_ProblemRelative"), "warn"),
                    _ => "",
                },
            }));

        _sb.Append("<h3>").Append(E(T("Dev_Hosts"))).Append("</h3>");
        if (r.Hosts.Count == 0)
        {
            Empty("Dev_HostsNone");
        }
        else
        {
            Table([T("Dev_ColAddress"), T("Dev_ColNames")], r.Hosts.Select(h => new[] { Mono(h.Address), E(string.Join(" ", h.Names)) }));
        }
    }

    private string SupportText(WindowsSupport s)
    {
        var date = s.EndOfServicing?.ToString("d", _culture);
        var text = s.State switch
        {
            WindowsSupportState.Supported when date is not null => F("Os_SupportUntil", date),
            WindowsSupportState.EndingSoon when date is not null => F("Os_SupportEndingSoon", date),
            WindowsSupportState.Ended when date is not null => F("Os_SupportEnded", date),
            WindowsSupportState.Ended => T("Sup_Ended"),
            _ => T("Os_SupportUnknown"),
        };
        return s.Release is null ? text : s.Release + ": " + text;
    }

    private string SupportBadge(WindowsSupport s) => s.State switch
    {
        WindowsSupportState.Supported => Badge(T("Sup_Supported"), "ok"),
        WindowsSupportState.EndingSoon => Badge(T("Sup_EndingSoon"), "warn"),
        WindowsSupportState.Ended => Badge(T("Sup_Ended"), "danger"),
        _ => Badge(T("Sup_Unknown"), "muted"),
    };

    private string ActivationBadge(WindowsActivation a) => a switch
    {
        WindowsActivation.Licensed => Badge(T("Act_Licensed"), "ok"),
        WindowsActivation.Unlicensed => Badge(T("Act_Unlicensed"), "danger"),
        WindowsActivation.GracePeriod => Badge(T("Act_GracePeriod"), "warn"),
        WindowsActivation.Notification => Badge(T("Act_Notification"), "danger"),
        _ => E(T("Act_Unknown")),
    };

    private string YesNoBadge(bool? value, bool goodWhen) => value switch
    {
        null => E(null),
        { } v => Badge(T(v ? "Common_Yes" : "Common_No"), v == goodWhen ? "ok" : "warn"),
    };

    private string RebootText(RebootReason reason) => T(reason switch
    {
        RebootReason.WindowsUpdate => "Upd_ReasonWindowsUpdate",
        RebootReason.ComponentServicing => "Upd_ReasonServicing",
        _ => "Upd_ReasonRename",
    });

    private string? SudoText(int? mode) => mode switch
    {
        null => null,
        0 => T("Dev_SudoOff"),
        1 => T("Dev_SudoNewWindow"),
        2 => T("Dev_SudoNoInput"),
        3 => T("Dev_SudoInline"),
        { } other => other.ToString(_culture),
    };
}
