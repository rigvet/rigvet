using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rigvet.App.Localization;
using Rigvet.App.ViewModels;
using Rigvet.App.Views;
using Rigvet.Core.Models;
using Xunit;

namespace Rigvet.App.Tests;

public sealed class MainWindowTests
{
    private static string ScreenshotDir
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("RIGVET_SCREENSHOTS")
                ?? Path.Combine(AppContext.BaseDirectory, "screenshots");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static (MainWindow Window, MainViewModel Vm) Open(double width = 1320, double height = 800)
    {
        var services = TestAppBuilder.Services;
        var vm = new MainViewModel(services);
        var window = new MainWindow { DataContext = vm, Width = width, Height = height };
        window.Show();
        Pump();
        return (window, vm);
    }

    private static void Pump()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void Snap(Window window, string name)
    {
        Pump();
        var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No frame rendered.");
        frame.Save(Path.Combine(ScreenshotDir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static IEnumerable<string> AllText(Visual root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? string.Empty);

    [Fact]
    public void Dashboard_renders_live_tiles_and_summary()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("en");
            var (window, vm) = Open();
            try
            {
                vm.Navigate(PageKind.Dashboard);
                Pump();
                var dash = Assert.IsType<DashboardViewModel>(vm.CurrentPage);
                Assert.True(dash.IsPolling);
                Assert.Equal("23%", dash.CpuTile.Value);
                Assert.Contains(dash.SummaryCards, c => c.Title == "Processor");

                var texts = AllText(window).ToList();
                Assert.Contains("Dashboard", texts);
                Assert.Contains("CPU load", texts);
                Assert.Contains(texts, t => t.Contains("Running as standard user", StringComparison.Ordinal));
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Leaving_a_page_disposes_it_and_minimizing_stops_polling()
    {
        Ui.Run(() =>
        {
            var (window, vm) = Open();
            try
            {
                vm.Navigate(PageKind.Dashboard);
                Pump();
                var dash = Assert.IsType<DashboardViewModel>(vm.CurrentPage);
                Assert.True(dash.IsPolling);

                window.WindowState = WindowState.Minimized;
                Pump();
                Assert.False(dash.IsPolling);

                window.WindowState = WindowState.Normal;
                Pump();
                Assert.True(dash.IsPolling);

                vm.Navigate(PageKind.Battery);
                Pump();
                Assert.False(dash.IsPolling);
                Assert.IsType<BatteryViewModel>(vm.CurrentPage);
                Assert.Equal(PageKind.Battery, vm.SelectedTab?.Kind);
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Fresh_start_opens_home_with_feature_tree_and_about()
    {
        Ui.Run(() =>
        {
            var (window, vm) = Open();
            try
            {
                var home = Assert.IsType<HomeViewModel>(vm.CurrentPage);
                Assert.Equal(PageKind.Home, vm.SelectedTab?.Kind);
                Assert.False(home.CanRefresh);

                // The tree mirrors the sidebar sections; the pages next to Home (Device check) get their own branch.
                Assert.Equal(vm.NavGroups.Count, home.Branches.Count);
                Assert.Equal(vm.Tabs.Count - 1, home.Branches.Sum(b => b.Entries.Count));
                var texts = AllText(window).ToList();
                Assert.Contains(texts, t => t.Contains("Michael Kochetov", StringComparison.Ordinal));

                // Clicking a tree entry opens that page.
                home.Branches.Single(b => b.Entries.Any(e => e.Title == vm.Tabs.Single(t => t.Kind == PageKind.SpeedTest).Title))
                    .Entries.First(e => e.Title == vm.Tabs.Single(t => t.Kind == PageKind.SpeedTest).Title).Open.Execute(null);
                Pump();
                Assert.IsType<SpeedTestViewModel>(vm.CurrentPage);
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Sidebar_has_home_then_diagnostics_and_tool_groups_with_one_selection()
    {
        Ui.Run(() =>
        {
            var (window, vm) = Open();
            try
            {
                Assert.Equal(
                    [null, "NavGroup_Diagnostics", "NavGroup_NetworkTools", "NavGroup_StorageTools", "NavGroup_DriverTools", "NavGroup_OsTools"],
                    vm.NavGroups.Select(g => g.TitleKey));
                var (homeGroup, diagnostics, network, tools) = (vm.NavGroups[0], vm.NavGroups[1], vm.NavGroups[2], vm.NavGroups[3]);
                Assert.False(homeGroup.HasHeader);
                Assert.Equal([PageKind.Home, PageKind.DeviceCheck], homeGroup.Items.Select(i => i.Kind));
                Assert.Equal(
                    [PageKind.SpeedTest, PageKind.Ping, PageKind.Traceroute, PageKind.DnsLookup, PageKind.PortCheck, PageKind.NetworkAdapters, PageKind.WiFi],
                    network.Items.Select(i => i.Kind));
                Assert.Equal([PageKind.DriverUpdates], vm.NavGroups[4].Items.Select(i => i.Kind));
                Assert.False(diagnostics.HasNote);
                Assert.False(network.HasNote);
                Assert.False(tools.HasNote);
                Assert.True(vm.NavGroups[4].HasNote);
                Assert.Equal([PageKind.OsInfo, PageKind.OsUpdates, PageKind.DevTools], vm.NavGroups[5].Items.Select(i => i.Kind));
                Assert.False(vm.NavGroups[5].HasNote);

                // Sections start collapsed at launch; the header-less Home link is always shown.
                Assert.True(homeGroup.IsExpanded);
                Assert.All(vm.NavGroups.Skip(1), g => Assert.False(g.IsExpanded));
                Assert.Equal(
                    [PageKind.Dashboard, PageKind.Battery, PageKind.Cpu, PageKind.Gpu, PageKind.Memory, PageKind.Storage, PageKind.Ports,
                     PageKind.Temperatures, PageKind.Displays, PageKind.Startup, PageKind.Crashes],
                    diagnostics.Items.Select(i => i.Kind));
                Assert.Equal(
                    [PageKind.Benchmark, PageKind.Format, PageKind.Flash, PageKind.CleanupComputer, PageKind.CleanupDrives, PageKind.AuditLog],
                    tools.Items.Select(i => i.Kind));
                Assert.Equal(PageKind.Home, homeGroup.Selected?.Kind);
                Assert.All(vm.NavGroups.Skip(1), g => Assert.Null(g.Selected));
                vm.Navigate(PageKind.Dashboard);
                Pump();
                Assert.Null(homeGroup.Selected);

                // Clicking a tool (the group's list sets Selected) opens it and clears the other group.
                tools.Selected = tools.Items[2];
                Pump();
                var page = Assert.IsType<Rigvet.App.ViewModels.Storage.FlashViewModel>(vm.CurrentPage);
                Assert.Equal(PageKind.Flash, page.Kind);
                Assert.False(page.CanRefresh);
                Assert.Null(diagnostics.Selected);
                Assert.Equal(PageKind.Flash, vm.SelectedTab?.Kind);

                // Collapsing hides a section; navigating into it expands it again.
                diagnostics.IsExpanded = false;
                Pump();
                Assert.DoesNotContain(vm.Tabs[2].Title, AllText(window));
                vm.Navigate(PageKind.Memory);
                Pump();
                Assert.True(diagnostics.IsExpanded);
                Assert.Equal(PageKind.Memory, diagnostics.Selected?.Kind);
                Assert.Null(tools.Selected);
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Sidebar_has_the_same_width_in_every_language()
    {
        Ui.Run(() =>
        {
            var (window, vm) = Open();
            try
            {
                foreach (var g in vm.NavGroups)
                {
                    g.IsExpanded = true;
                }

                var widths = new List<double>();
                foreach (var lang in new[] { "en", "de", "ru" })
                {
                    vm.SetLanguageCommand.Execute(lang);
                    Pump();
                    widths.Add(window.GetVisualDescendants().OfType<Rigvet.App.Controls.SideNav>().Single().Bounds.Width);
                }

                Assert.All(widths, w => Assert.Equal(230, w));
            }
            finally
            {
                vm.SetLanguageCommand.Execute("en");
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Language_switch_updates_tabs_and_page_without_restart()
    {
        Ui.Run(() =>
        {
            var (window, vm) = Open();
            try
            {
                vm.Navigate(PageKind.Storage);
                Pump();
                vm.SetLanguageCommand.Execute("de");
                Pump();
                var texts = AllText(window).ToList();
                Assert.Contains("Übersicht", texts);
                Assert.Contains("Speicher", texts);
                Assert.Contains("DE", texts);
                Assert.Contains(texts, t => t == "2 Datenträger");

                vm.SetLanguageCommand.Execute("ru");
                Pump();
                texts = AllText(window).ToList();
                Assert.Contains("Обзор", texts);
                Assert.Contains("Состояние недоступно через этот адаптер", texts);
            }
            finally
            {
                vm.SetLanguageCommand.Execute("en");
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Theme_toggle_flips_variant_and_tooltip()
    {
        Ui.Run(() =>
        {
            var (window, vm) = Open();
            try
            {
                Assert.True(vm.IsDarkTheme);
                Assert.Equal(ThemeVariant.Dark, Application.Current!.ActualThemeVariant);
                Assert.Equal("Switch to light theme", vm.ThemeToggleTip);

                vm.ToggleThemeCommand.Execute(null);
                Pump();
                Assert.Equal(ThemeVariant.Light, Application.Current.ActualThemeVariant);
                Assert.Equal("Switch to dark theme", vm.ThemeToggleTip);
            }
            finally
            {
                if (!vm.IsDarkTheme)
                {
                    vm.ToggleThemeCommand.Execute(null);
                }

                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Needs_elevation_shows_restart_button()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Backend.SmartStatus = ProbeStatus.NeedsElevation;
            var (window, vm) = Open();
            try
            {
                vm.Navigate(PageKind.Storage);
                Pump();
                var storage = Assert.IsType<StorageViewModel>(vm.CurrentPage);
                Assert.True(storage.HealthSection.NeedsElevation);
                Assert.True(storage.HealthSection.CanRestartElevated);
                Assert.Contains("Administrator rights needed", AllText(window));
                Snap(window, "storage-needs-elevation-en-dark");

                storage.HealthSection.RestartElevatedCommand.Execute(null);
                Assert.True(TestAppBuilder.Backend.RestartRequests > 0);
            }
            finally
            {
                TestAppBuilder.Backend.SmartStatus = ProbeStatus.Ok;
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Export_failure_is_shown_as_notice()
    {
        Ui.Run(() =>
        {
            var (window, vm) = Open();
            try
            {
                vm.Navigate(PageKind.Cpu);
                Pump();
                var page = vm.CurrentPage!;
                // The headless test has no file saver, and the exporter may still be a stub: either way, a notice, no crash.
                page.ExportOptions[0].Execute().GetAwaiter().GetResult();
                Pump();
                Assert.True(page.HasNotice);
                Assert.True(page.NoticeIsError);
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    public static TheoryData<string, string, PageKind> ScreenshotCases()
    {
        var data = new TheoryData<string, string, PageKind>();
        foreach (var lang in new[] { "en", "de", "ru" })
        {
            foreach (var page in Enum.GetValues<PageKind>())
            {
                data.Add(lang, "dark", page);
            }
        }

        data.Add("en", "light", PageKind.Dashboard);
        data.Add("de", "light", PageKind.Storage);
        data.Add("ru", "light", PageKind.Ports);
        return data;
    }

    /// <summary>Renders every page in every language (and some in light mode) to PNGs for visual review.</summary>
    [Theory]
    [MemberData(nameof(ScreenshotCases))]
    public void Render_page(string language, string theme, PageKind page)
    {
        Ui.Run(() =>
        {
            var services = TestAppBuilder.Services;
            services.SetLanguage(language);
            services.SetTheme(theme == "dark");
            var (window, vm) = Open(1040, 640);
            try
            {
                vm.Navigate(page);
                Pump();
                if (vm.CurrentPage is PortsViewModel ports && language == "ru")
                {
                    ports.SelectedSubTab = 1;
                    Pump();
                }

                Snap(window, $"{page.ToString().ToLowerInvariant()}-{language}-{theme}");
                Assert.DoesNotContain(AllText(window), t => t.StartsWith('[') && t.EndsWith(']'));
            }
            finally
            {
                services.SetLanguage("en");
                services.SetTheme(true);
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Theory]
    [InlineData(PageKind.Storage, "en")]
    [InlineData(PageKind.Storage, "ru")]
    [InlineData(PageKind.Memory, "de")]
    [InlineData(PageKind.Dashboard, "de")]
    [InlineData(PageKind.Home, "en")]
    [InlineData(PageKind.Format, "en")]
    [InlineData(PageKind.Flash, "ru")]
    public void Render_full_height(PageKind page, string language)
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage(language);
            var (window, vm) = Open(1200, 1500);
            try
            {
                vm.Navigate(page);
                Pump();
                Snap(window, $"{page.ToString().ToLowerInvariant()}-full-{language}");
            }
            finally
            {
                TestAppBuilder.Services.SetLanguage("en");
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Language_menu_and_flags_render()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("en");
            var (window, vm) = Open(1040, 640);
            try
            {
                var button = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "LanguageButton");
                button.Flyout!.ShowAt(button);
                Pump();
                Snap(window, "language-menu-en-dark");
                var menu = (MenuFlyout)button.Flyout;
                var items = menu.Items.OfType<MenuItem>().ToList();
                Assert.Equal(3, items.Count);
                Assert.All(items, i => Assert.Same(vm, i.DataContext));
                Assert.All(items, i => Assert.NotNull(i.Command));

                // Clicking DE switches the language.
                items[1].Command!.Execute(items[1].CommandParameter);
                Pump();
                Assert.Equal("DE", vm.LanguageCode);
                button.Flyout.Hide();
                vm.SetLanguageCommand.Execute("en");
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Fmt_duration_is_localized()
    {
        Ui.Run(() =>
        {
            try
            {
                Localizer.Instance.SetLanguage("ru");
                Assert.Equal("3 д 4 ч 12 мин", Fmt.Duration(new TimeSpan(3, 4, 12, 0)));
                Localizer.Instance.SetLanguage("de");
                Assert.Equal("5.312 Stunden", Fmt.Hours(5312));
            }
            finally
            {
                Localizer.Instance.SetLanguage("en");
            }
        });
    }
}
