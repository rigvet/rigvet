using Rigvet.Core.Models;
using Rigvet.Core.OsTools;
using Rigvet.Core.Reports;
using Rigvet.Core.Tests.Fakes;

namespace Rigvet.Core.Tests;

public sealed class WindowsLifecycleTests
{
    private static readonly DateOnly Today = new(2026, 12, 23);

    [Theory]
    [InlineData("Core", WindowsServicingChannel.HomePro)]
    [InlineData("Professional", WindowsServicingChannel.HomePro)]
    [InlineData("ProfessionalEducation", WindowsServicingChannel.HomePro)]
    [InlineData("ProfessionalWorkstation", WindowsServicingChannel.HomePro)]
    [InlineData("Enterprise", WindowsServicingChannel.EnterpriseEducation)]
    [InlineData("Education", WindowsServicingChannel.EnterpriseEducation)]
    [InlineData("IoTEnterprise", WindowsServicingChannel.EnterpriseEducation)]
    [InlineData("EnterpriseS", WindowsServicingChannel.Ltsc)]
    [InlineData("IoTEnterpriseS", WindowsServicingChannel.Ltsc)]
    [InlineData("ServerStandard", WindowsServicingChannel.Unknown)]
    [InlineData(null, WindowsServicingChannel.Unknown)]
    public void Channel_from_edition(string? edition, WindowsServicingChannel expected) =>
        Assert.Equal(expected, WindowsLifecycle.Channel(edition));

    [Fact]
    public void Windows11_24H2_Pro_ended_in_October_2026_but_Enterprise_is_supported()
    {
        var pro = WindowsLifecycle.Evaluate(26100, "Professional", Today);
        Assert.Equal(WindowsSupportState.Ended, pro.State);
        Assert.Equal("24H2", pro.Release);
        Assert.Equal(new DateOnly(2026, 10, 13), pro.EndOfServicing);

        var ent = WindowsLifecycle.Evaluate(26100, "Enterprise", Today);
        Assert.Equal(WindowsSupportState.Supported, ent.State);
        Assert.Equal(new DateOnly(2027, 10, 12), ent.EndOfServicing);
    }

    [Fact]
    public void Windows11_25H2_Home_is_supported()
    {
        var s = WindowsLifecycle.Evaluate(26200, "Core", Today);
        Assert.Equal(WindowsSupportState.Supported, s.State);
        Assert.Equal(new DateOnly(2027, 10, 12), s.EndOfServicing);
    }

    [Fact]
    public void Ending_within_90_days_is_EndingSoon()
    {
        var s = WindowsLifecycle.Evaluate(22631, "Enterprise", new DateOnly(2026, 9, 1));
        Assert.Equal(WindowsSupportState.EndingSoon, s.State);
        Assert.Equal(WindowsSupportState.Supported, WindowsLifecycle.Evaluate(22631, "Enterprise", new DateOnly(2026, 8, 1)).State);
        Assert.Equal(WindowsSupportState.EndingSoon, WindowsLifecycle.Evaluate(22631, "Enterprise", new DateOnly(2026, 11, 10)).State);
        Assert.Equal(WindowsSupportState.Ended, WindowsLifecycle.Evaluate(22631, "Enterprise", new DateOnly(2026, 11, 11)).State);
    }

    [Fact]
    public void Windows10_22H2_ended_and_offers_ESU()
    {
        var s = WindowsLifecycle.Evaluate(19045, "Professional", Today);
        Assert.Equal(WindowsSupportState.Ended, s.State);
        Assert.True(s.ExtendedSecurityUpdates);
    }

    [Fact]
    public void Ltsc_uses_its_own_dates_and_IoT_gets_longer()
    {
        var ltsc = WindowsLifecycle.Evaluate(19044, "EnterpriseS", Today);
        Assert.Equal("LTSC 2021", ltsc.Release);
        Assert.Equal(new DateOnly(2027, 1, 12), ltsc.EndOfServicing);
        Assert.Equal(WindowsSupportState.EndingSoon, ltsc.State);

        var iot = WindowsLifecycle.Evaluate(19044, "IoTEnterpriseS", Today);
        Assert.Equal(new DateOnly(2032, 1, 13), iot.EndOfServicing);
        Assert.Equal(WindowsSupportState.Supported, iot.State);
    }

    [Fact]
    public void Unknown_builds_are_never_guessed()
    {
        Assert.Equal(WindowsSupportState.Unknown, WindowsLifecycle.Evaluate(WindowsLifecycle.NewestKnownBuild + 1, "Professional", Today).State);
        Assert.Equal(WindowsSupportState.Unknown, WindowsLifecycle.Evaluate(26100, "ServerDatacenter", Today).State);
        Assert.Equal(WindowsSupportState.Unknown, WindowsLifecycle.Evaluate(null, "Professional", Today).State);
        // Older than every listed release: all of those have ended.
        var old = WindowsLifecycle.Evaluate(18363, "Professional", Today);
        Assert.Equal(WindowsSupportState.Ended, old.State);
        Assert.Null(old.EndOfServicing);
    }
}

public sealed class DevToolsAnalysisTests
{
    private static string Expand(string s) => s.Replace("%SystemRoot%", @"C:\Windows", StringComparison.OrdinalIgnoreCase)
        .Replace("%USERPROFILE%", @"C:\Users\u", StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> Folders = new(StringComparer.OrdinalIgnoreCase)
    {
        @"C:\Windows\system32", @"C:\Windows", @"C:\Program Files\Git\cmd", @"C:\Users\u\.cargo\bin",
    };

    [Fact]
    public void Path_flags_missing_duplicate_and_relative_entries_machine_first()
    {
        var entries = DevToolsAnalysis.AnalyzePath(
            @"%SystemRoot%\system32;%SystemRoot%;;C:\Program Files\Git\cmd;C:\gone",
            @"%USERPROFILE%\.cargo\bin;C:\Windows\System32\;tools;""C:\Program Files\Git\cmd""",
            Expand, Folders.Contains);

        Assert.Equal(
            [PathProblem.None, PathProblem.None, PathProblem.None, PathProblem.Missing, PathProblem.None, PathProblem.Duplicate, PathProblem.Relative, PathProblem.Duplicate],
            entries.Select(e => e.Problem));
        Assert.Equal([PathScope.Machine, PathScope.Machine, PathScope.Machine, PathScope.Machine, PathScope.User, PathScope.User, PathScope.User, PathScope.User],
            entries.Select(e => e.Scope));
        Assert.Equal(@"%SystemRoot%\system32", entries[0].Value); // stored value, not expanded

        var folders = DevToolsAnalysis.SearchFolders(entries, Expand);
        Assert.Equal([@"C:\Windows\system32", @"C:\Windows", @"C:\Program Files\Git\cmd", @"C:\Users\u\.cargo\bin"], folders);
    }

    [Fact]
    public void Find_returns_first_folder_and_first_file_name()
    {
        string[] files = [@"C:\b\python3.exe", @"C:\a\python.exe", @"C:\b\python.exe"];
        var spec = DevToolsAnalysis.Catalog.Single(t => t.Id == "python");
        Assert.Equal(@"C:\a\python.exe", DevToolsAnalysis.Find(spec, [@"C:\a\", @"C:\b"], files.Contains));
        Assert.Equal(@"C:\b\python.exe", DevToolsAnalysis.Find(spec, [@"C:\b"], files.Contains)); // python.exe before python3.exe
        Assert.Null(DevToolsAnalysis.Find(spec, [@"C:\c"], files.Contains));
    }

    [Fact]
    public void Catalog_ids_are_unique() =>
        Assert.Equal(DevToolsAnalysis.Catalog.Count, DevToolsAnalysis.Catalog.Select(t => t.Id).Distinct().Count());

    [Theory]
    [InlineData(@"C:\Users\u\AppData\Local\Microsoft\WindowsApps\python.exe", true)]
    [InlineData(@"C:\Python312\python.exe", false)]
    [InlineData(null, false)]
    public void App_aliases_are_recognized(string? path, bool expected) => Assert.Equal(expected, DevToolsAnalysis.IsAppAlias(path));

    [Theory]
    [InlineData("2.47.1.windows.1", "2.47.1.windows.1")]
    [InlineData("8.0.404+d5e3a0b", "8.0.404")]
    [InlineData("10.0.26100.1 (WinBuild.160101.0800)", "10.0.26100.1")]
    [InlineData("  22.11.0  ", "22.11.0")]
    [InlineData("", null)]
    [InlineData("unknown", null)]
    [InlineData(null, null)]
    public void Versions_are_cleaned(string? raw, string? expected) => Assert.Equal(expected, DevToolsAnalysis.CleanVersion(raw));

    [Fact]
    public void Version_folders_sort_newest_first_and_drop_other_names() =>
        Assert.Equal(["10.0.100-preview.1", "9.0.101", "9.0.100", "8.0.404"],
            DevToolsAnalysis.SortVersions(["8.0.404", "9.0.100", "NuGetFallbackFolder", "10.0.100-preview.1", "9.0.101"]));

    [Fact]
    public void A_release_sorts_above_its_preview() =>
        Assert.Equal(["10.0.100", "10.0.100-rc.2"], DevToolsAnalysis.SortVersions(["10.0.100-rc.2", "10.0.100"]));

    [Fact]
    public void Hosts_keeps_active_lines_only()
    {
        const string text = "# Copyright (c) 1993-2009 Microsoft Corp.\r\n#\r\n#      102.54.94.97     rhino.acme.com\r\n\r\n" +
                            "127.0.0.1 dev.local api.dev.local # local\r\n\t::1\tlocalhost\r\n0.0.0.0\r\n";
        var hosts = DevToolsAnalysis.ParseHosts(text);
        Assert.Equal(2, hosts.Count);
        Assert.Equal("127.0.0.1", hosts[0].Address);
        Assert.Equal(["dev.local", "api.dev.local"], hosts[0].Names);
        Assert.Equal(["localhost"], hosts[1].Names);
        Assert.Empty(DevToolsAnalysis.ParseHosts(null));
    }

    [Theory]
    [InlineData(null, null, null, null, false, "Restricted")]
    [InlineData(null, null, null, null, true, "RemoteSigned")]
    [InlineData(null, null, "Undefined", "RemoteSigned", false, "RemoteSigned")]
    [InlineData(null, null, "Bypass", "RemoteSigned", false, "Bypass")]
    [InlineData("AllSigned", null, "Bypass", null, false, "AllSigned")]
    [InlineData(null, "Unrestricted", "Bypass", null, false, "Unrestricted")]
    public void Execution_policy_precedence(string? gpoMachine, string? gpoUser, string? user, string? machine, bool server, string expected) =>
        Assert.Equal(expected, DevToolsAnalysis.EffectiveExecutionPolicy(gpoMachine, gpoUser, user, machine, server));
}

public sealed class OsToolsHtmlTests
{
    private static readonly FakeBackend Backend = new();

    [Fact]
    public void OsInfo_html_shows_support_and_encodes_names()
    {
        var html = ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.OsInfo, SampleData.OsInfo(), Backend));
        Assert.Contains("Out of support", html, StringComparison.Ordinal);
        Assert.Contains("24H2: Ended on", html, StringComparison.Ordinal);
        Assert.Contains("Contoso AV &lt;beta&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Contoso AV <beta>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Updates_html_lists_updates_and_reasons()
    {
        var html = ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Updates, SampleData.Updates(), Backend));
        Assert.Contains("KB5048667", html, StringComparison.Ordinal);
        Assert.Contains("Files waiting to be replaced", html, StringComparison.Ordinal);
        Assert.Contains("wsus.contoso.local:8530", html, StringComparison.Ordinal);
    }

    [Fact]
    public void DevTools_html_lists_found_tools_missing_ones_and_path_problems()
    {
        var html = ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.DevTools, SampleData.DevTools(), Backend),
            new HtmlReportOptions { Culture = System.Globalization.CultureInfo.GetCultureInfo("de") });
        Assert.Contains("2.47.1.windows.1", html, StringComparison.Ordinal);
        Assert.Contains("Nicht gefunden: Go", html, StringComparison.Ordinal);
        Assert.Contains("Ordner fehlt", html, StringComparison.Ordinal);
        Assert.Contains("App-Alias", html, StringComparison.Ordinal);
        Assert.Contains("dev.local api.dev.local", html, StringComparison.Ordinal);
    }
}
