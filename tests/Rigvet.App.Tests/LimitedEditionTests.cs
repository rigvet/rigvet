using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rigvet.App.Services;
using Rigvet.App.Settings;
using Rigvet.App.ViewModels;
using Rigvet.App.Views;
using Rigvet.Core.Abstractions;
using Xunit;

namespace Rigvet.App.Tests;

/// <summary>The store (limited) edition: no administrator pages, no update check, a note on Home, no elevation anywhere.</summary>
public sealed class LimitedEditionTests
{
    private static void Pump()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static AppServices Services(AppEdition edition, FakeBackend? backend = null) =>
        new(backend ?? new FakeBackend(), new SettingsStore(TestAppBuilder.SettingsPath), new AppSettings(), edition);

    private static T Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [Fact]
    public void Limited_edition_wraps_the_backend_so_nothing_can_elevate()
    {
        var backend = new FakeBackend(); // its elevation says it can restart elevated
        Assert.True(backend.Elevation.CanRestartElevated);

        var services = Services(AppEdition.Limited, backend);

        Assert.IsType<LimitedPlatformBackend>(services.Backend);
        Assert.False(services.Backend.Elevation.CanRestartElevated);
        Assert.False(services.Backend.Helper.IsSupported);
        Assert.False(services.RestartElevated());
        Assert.Same(backend, Services(AppEdition.Full, backend).Backend);
    }

    [Fact]
    public void Limited_edition_has_no_administrator_pages()
    {
        Ui.Run(() =>
        {
            using var full = new MainViewModel(Services(AppEdition.Full));
            using var limited = new MainViewModel(Services(AppEdition.Limited));

            PageKind[] adminPages = [PageKind.Format, PageKind.Flash, PageKind.AuditLog];
            Assert.All(adminPages, k => Assert.Contains(full.Tabs, t => t.Kind == k));
            Assert.All(adminPages, k => Assert.DoesNotContain(limited.Tabs, t => t.Kind == k));
            Assert.Equal(full.Tabs.Count - adminPages.Length, limited.Tabs.Count);
            Assert.Contains(limited.Tabs, t => t.Kind == PageKind.CleanupComputer);
            Assert.Contains(limited.Tabs, t => t.Kind == PageKind.Benchmark);

            // Links from other pages (History -> Audit log) can't open them either.
            limited.Navigate(PageKind.AuditLog);
            Assert.NotEqual(PageKind.AuditLog, limited.CurrentPage?.Kind);
        });
    }

    [Theory]
    [InlineData(AppEdition.Full)]
    [InlineData(AppEdition.Limited)]
    public void Home_shows_the_store_note_instead_of_the_update_check(AppEdition edition)
    {
        Ui.Run(() =>
        {
            var services = Services(edition);
            services.SetLanguage("en");
            using var main = new MainViewModel(services);
            var vm = new HomeViewModel(services, main.NavGroups, _ => { });
            var view = new HomeView { DataContext = vm };
            var window = new Window { Content = view, Width = 1000, Height = 900 };
            window.Show();
            vm.SetActive(true);
            Pump();
            try
            {
                var limited = edition == AppEdition.Limited;
                Assert.Equal(limited, Named<Border>(view, "EditionNote").IsEffectivelyVisible);
                Assert.Equal(!limited, Named<Button>(view, "CheckUpdatesButton").IsEffectivelyVisible);
                Assert.Equal(limited, vm.Highlights.Any(h => h.Contains("store", StringComparison.Ordinal)));

                // The feature tree comes from the sidebar, so it has no Format or Flash either.
                var features = view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
                Assert.Equal(!limited, features.Contains("Format"));
                Assert.Equal(!limited, features.Contains("Flash image"));
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Limited_edition_hides_the_audit_log_link_and_the_elevation_banner()
    {
        Ui.Run(() =>
        {
            using var history = new HistoryViewModel(Services(AppEdition.Limited));
            using var dashboard = new DashboardViewModel(Services(AppEdition.Limited));
            using var fullHistory = new HistoryViewModel(Services(AppEdition.Full));
            using var fullDashboard = new DashboardViewModel(Services(AppEdition.Full));

            Assert.False(history.ShowAuditLogLink);
            Assert.False(dashboard.ShowElevationBanner);
            Assert.False(dashboard.CanRestartElevated);
            Assert.True(fullHistory.ShowAuditLogLink);
            Assert.True(fullDashboard.ShowElevationBanner);
        });
    }
}
