using Rigvet.App.Localization;
using Rigvet.App.ViewModels;
using Rigvet.App.Views;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Xunit;
using static Rigvet.App.Tests.PageTestHelpers;

namespace Rigvet.App.Tests;

public sealed class OsToolsPageTests
{
    private static readonly DateTimeOffset Boot = DateTimeOffset.Now.AddDays(-20);

    private static OsInfoReport OsInfo(WindowsSupport support) => new(
        "Windows 11 Pro", "Professional", "24H2", "10.0.26100.2605", 26100, "64-bit",
        new DateTimeOffset(2024, 11, 2, 10, 15, 0, TimeSpan.Zero), Boot, "DESKTOP-7Q2K", "WORKGROUP", null, "en-US", "W. Europe Standard Time",
        WindowsActivation.Licensed, support,
        [new AntivirusProduct("Microsoft Defender Antivirus", true, true)]);

    private static UpdateReport Updates(int newestDaysAgo) => new(
        [
            new InstalledUpdate("KB5048667", "Security Update", DateTimeOffset.Now.AddDays(-newestDaysAgo)),
            new InstalledUpdate("KB5043080", "Update", null),
        ],
        [RebootReason.WindowsUpdate],
        null, false, null, null, null, null, null, "Manual", "Running");

    private static DevToolsReport DevTools() => new(
        [
            new DevTool("git", "Git", "2.47.1.windows.1", @"C:\Program Files\Git\cmd\git.exe", false),
            new DevTool("python", "Python", null, @"C:\Users\u\AppData\Local\Microsoft\WindowsApps\python.exe", true),
            new DevTool("go", "Go", null, null, false),
        ],
        ["9.0.101"], ["9.0.0"], [new WslDistro("Ubuntu", 2, true)], [],
        new DevSettings(true, false, "RemoteSigned", null, true, true),
        [
            new PathEntry(@"%SystemRoot%\system32", PathScope.Machine, PathProblem.None),
            new PathEntry(@"C:\old\tool", PathScope.User, PathProblem.Missing),
        ],
        2100,
        [new HostsEntry("127.0.0.1", ["dev.local"])]);

    [Fact]
    public void Operating_system_page_shows_support_activation_uptime_and_settings_buttons() => Ui.Run(() =>
    {
        TestAppBuilder.Backend.OsInfo = new FixedProbe<OsInfoReport>(ProbeResult<OsInfoReport>.Ok(
            OsInfo(new WindowsSupport(WindowsSupportState.Ended, WindowsServicingChannel.HomePro, "24H2", new DateOnly(2026, 10, 13), false))));
        try
        {
            using var vm = new OsInfoViewModel(TestAppBuilder.Services);
            var window = PageHost.Show(new CardsPageView(), vm, () => vm.Section.IsOk && vm.Cards.Count > 0);

            var main = vm.Cards[0];
            Assert.Equal("Windows 11 Pro", main.Title);
            Assert.Equal(Tone.Danger, Assert.Single(main.BadgeList).Tone);
            var support = Assert.Single(main.Fields, f => f.Label == Localizer.Instance["OsInfo_SecurityUpdates"]);
            Assert.Equal(Tone.Danger, support.Tone);
            Assert.Contains("2026", support.Value, StringComparison.Ordinal);
            Assert.Equal(Localizer.Instance["OsInfo_UpgradeNote"], main.Note);
            Assert.Equal(Tone.Success, Assert.Single(main.Fields, f => f.Label == Localizer.Instance["OsInfo_Activation"]).Tone);

            // 20 days without a full restart is worth a hint.
            Assert.Equal(Tone.Warning, Assert.Single(vm.Cards[1].Fields, f => f.Label == Localizer.Instance["OsInfo_Uptime"]).Tone);
            Assert.Equal(Tone.Success, Assert.Single(vm.Cards[2].Fields).Tone);

            Assert.Equal(OperatingSystem.IsWindows() ? 2 : 0, vm.Actions.Count);
            Assert.True(vm.HasExport);
            var texts = AllText(window);
            AssertNoMissingKeys(texts);
            Assert.Contains("DESKTOP-7Q2K", texts);
            window.Close();
        }
        finally
        {
            TestAppBuilder.Backend.OsInfo = UnsupportedProbe<OsInfoReport>.Instance;
        }
    });

    [Fact]
    public void Unknown_release_is_shown_as_unknown_not_as_supported() => Ui.Run(() =>
    {
        TestAppBuilder.Backend.OsInfo = new FixedProbe<OsInfoReport>(ProbeResult<OsInfoReport>.Ok(
            OsInfo(new WindowsSupport(WindowsSupportState.Unknown, WindowsServicingChannel.HomePro, null, null, false))));
        try
        {
            using var vm = new OsInfoViewModel(TestAppBuilder.Services);
            var window = PageHost.Show(new CardsPageView(), vm, () => vm.Section.IsOk && vm.Cards.Count > 0);
            Assert.Equal(Tone.Muted, Assert.Single(vm.Cards[0].BadgeList).Tone);
            Assert.Equal(Localizer.Instance["OsInfo_UnknownNote"], vm.Cards[0].Note);
            window.Close();
        }
        finally
        {
            TestAppBuilder.Backend.OsInfo = UnsupportedProbe<OsInfoReport>.Instance;
        }
    });

    [Fact]
    public void Updates_page_flags_restart_and_stale_updates() => Ui.Run(() =>
    {
        TestAppBuilder.Backend.Updates = new FixedProbe<UpdateReport>(ProbeResult<UpdateReport>.Ok(Updates(OsUpdatesViewModel.StaleDays + 10)));
        try
        {
            using var vm = new OsUpdatesViewModel(TestAppBuilder.Services);
            var window = PageHost.Show(new CardsPageView(), vm, () => vm.Section.IsOk && vm.Cards.Count > 0);

            var status = vm.Cards[0];
            Assert.Equal(Tone.Warning, Assert.Single(status.Fields, f => f.Label == Localizer.Instance["OsUpdates_Restart"]).Tone);
            Assert.Equal(Tone.Warning, Assert.Single(status.Fields, f => f.Label == Localizer.Instance["OsUpdates_LastInstalled"]).Tone);
            Assert.Equal(Localizer.Instance["OsUpdates_RestartNote"], status.Note);

            var list = vm.Cards[1];
            Assert.True(list.Wide);
            Assert.Equal(2, list.Fields.Count);
            Assert.StartsWith("KB5048667", list.Fields[0].Label, StringComparison.Ordinal);
            AssertNoMissingKeys(AllText(window));
            window.Close();
        }
        finally
        {
            TestAppBuilder.Backend.Updates = UnsupportedProbe<UpdateReport>.Instance;
        }
    });

    [Fact]
    public void Developer_tools_page_lists_tools_missing_ones_and_path_problems() => Ui.Run(() =>
    {
        TestAppBuilder.Backend.DevTools = new FixedProbe<DevToolsReport>(ProbeResult<DevToolsReport>.Ok(DevTools()));
        try
        {
            using var vm = new DevToolsViewModel(TestAppBuilder.Services);
            var window = PageHost.Show(new CardsPageView(), vm, () => vm.Section.IsOk && vm.Cards.Count > 0);

            var tools = vm.Cards[0];
            Assert.Equal(2, tools.Fields.Count);
            Assert.Contains("2.47.1.windows.1", tools.Fields[0].Value, StringComparison.Ordinal);
            Assert.Equal(Tone.Warning, tools.Fields[1].Tone); // python.exe Store alias
            Assert.Contains("Go", tools.Note, StringComparison.Ordinal);

            var path = Assert.Single(vm.Cards, c => c.Title == "PATH");
            Assert.Equal(Tone.Warning, path.Fields[0].Tone); // longer than 2047 characters
            Assert.Equal(Tone.Warning, Assert.Single(path.Fields, f => f.Label == @"C:\old\tool").Tone);
            Assert.Contains(vm.Cards, c => c.Title == ".NET");
            Assert.DoesNotContain(vm.Cards, c => c.Title == "Visual Studio"); // none installed: no empty card

            var texts = AllText(window);
            AssertNoMissingKeys(texts);
            Assert.Contains("dev.local", texts);
            window.Close();
        }
        finally
        {
            TestAppBuilder.Backend.DevTools = UnsupportedProbe<DevToolsReport>.Instance;
        }
    });

    [Fact]
    public void Os_tools_pages_open_from_the_sidebar_in_every_language_and_in_the_store_edition() => Ui.Run(() =>
    {
        var (window, vm) = Open();
        try
        {
            foreach (var language in Localizer.SupportedLanguages)
            {
                Localizer.Instance.SetLanguage(language);
                foreach (var kind in new[] { PageKind.OsInfo, PageKind.OsUpdates, PageKind.DevTools })
                {
                    vm.Navigate(kind);
                    Pump();
                    Assert.Equal(kind, vm.CurrentPage!.Kind);
                    Assert.IsAssignableFrom<CardsPageViewModel>(vm.CurrentPage);
                    AssertNoMissingKeys(AllText(window));
                }
            }

            // Read-only pages: the store edition (no admin rights) keeps all three.
            Assert.All(new[] { PageKind.OsInfo, PageKind.OsUpdates, PageKind.DevTools },
                k => Assert.True(Services.EditionFeatures.IsPageAvailable(AppEdition.Limited, k)));
        }
        finally
        {
            Localizer.Instance.SetLanguage("en");
            window.Close();
        }
    });
}
