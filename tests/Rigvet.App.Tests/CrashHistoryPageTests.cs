using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rigvet.App.ViewModels;
using Rigvet.App.Views;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Xunit;

namespace Rigvet.App.Tests;

/// <summary>Headless tests for the Crashes page and the battery history section of the Battery page.</summary>
public sealed class CrashHistoryPageTests
{
    private sealed class StubProbe<T>(ProbeResult<T> result) : IProbe<T> where T : class
    {
        public Task<ProbeResult<T>> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(result);
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    internal static CrashReport SampleCrashes() => new(30, 9, false,
    [
        new CrashGroup(CrashKind.BlueScreen, "0x9F", 0x9F, "DRIVER_POWER_STATE_FAILURE", "x", 2, Now, []),
        new CrashGroup(CrashKind.BlueScreen, "0x1234", 0x1234, null, null, 1, Now.AddDays(-3), []),
        new CrashGroup(CrashKind.UnexpectedShutdown, null, null, null, null, 1, Now.AddDays(-5), []),
        new CrashGroup(CrashKind.AppCrash, "contoso.exe", null, null, null, 4, Now.AddDays(-1), ["ntdll.dll"]),
        new CrashGroup(CrashKind.AppHang, "editor.exe", null, null, null, 1, Now.AddDays(-2), []),
    ]);

    internal static BatteryHistoryReport SampleHistory() => new(50_000, 40_000, 300,
    [
        new BatteryCapacityPoint(Now.AddDays(-14), Now.AddDays(-7), 50_000, 42_000, 290),
        new BatteryCapacityPoint(Now.AddDays(-7), Now, 50_000, 38_000, 300),
    ], new BatteryDrainSummary(10, 50_000, 5_000, 12.5, 6, Now.AddDays(-7)));

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var deadline = Environment.TickCount64 + 10_000;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < deadline, "Timed out waiting for the page.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Pump();
    }

    private static List<string> AllText(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? string.Empty)];

    private static void WithPage<TPage>(PageKind kind, Action<MainWindow, TPage> check) where TPage : PageViewModel
    {
        TestAppBuilder.Services.SetLanguage("en");
        var vm = new MainViewModel(TestAppBuilder.Services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        try
        {
            vm.Navigate(kind);
            var page = Assert.IsType<TPage>(vm.CurrentPage);
            PumpUntil(() => !page.IsBusy);
            check(window, page);
            var texts = AllText(window);
            Assert.DoesNotContain(texts, t => t.StartsWith('[') && t.EndsWith(']')); // no missing resource keys
        }
        finally
        {
            window.Close();
            vm.Dispose();
        }
    }

    [Fact]
    public void Crashes_page_groups_system_and_app_events()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Backend.Crashes = new StubProbe<CrashReport>(ProbeResult<CrashReport>.Ok(SampleCrashes()));
            try
            {
                WithPage<CrashesViewModel>(PageKind.Crashes, (window, page) =>
                {
                    Assert.Equal(3, page.SystemGroups.Count);
                    Assert.Equal(2, page.AppGroups.Count);
                    var texts = AllText(window);
                    Assert.Contains("DRIVER_POWER_STATE_FAILURE (0x9F)", texts);
                    Assert.Contains("Blue screen 0x1234", texts);
                    Assert.Contains("contoso.exe", texts);
                    Assert.Contains(texts, t => t.Contains("sleep, wake or power", StringComparison.Ordinal));
                    Assert.Contains(texts, t => t.Contains("ntdll.dll", StringComparison.Ordinal));
                    Assert.Contains(texts, t => t.StartsWith("3 blue screens, 1 unexpected shutdown and 5 app problems", StringComparison.Ordinal));
                });
            }
            finally
            {
                TestAppBuilder.Backend.Crashes = UnsupportedProbe<CrashReport>.Instance;
            }
        });
    }

    [Fact]
    public void Crashes_page_shows_status_card_when_unsupported_and_empty_state()
    {
        Ui.Run(() =>
        {
            WithPage<CrashesViewModel>(PageKind.Crashes, (_, page) =>
            {
                Assert.Equal(ProbeStatus.Unsupported, page.Section.Status);
                Assert.Empty(page.SystemGroups);
            });

            TestAppBuilder.Backend.Crashes = new StubProbe<CrashReport>(ProbeResult<CrashReport>.Ok(new CrashReport(30, 0, false, [])));
            try
            {
                WithPage<CrashesViewModel>(PageKind.Crashes, (window, page) =>
                {
                    Assert.True(page.IsEmpty);
                    Assert.Contains(AllText(window), t => t.StartsWith("No blue screens", StringComparison.Ordinal));
                });
            }
            finally
            {
                TestAppBuilder.Backend.Crashes = UnsupportedProbe<CrashReport>.Instance;
            }
        });
    }

    [Fact]
    public void Battery_page_shows_capacity_history_and_drain()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Backend.BatteryHistory = new StubProbe<BatteryHistoryReport>(ProbeResult<BatteryHistoryReport>.Ok(SampleHistory()));
            try
            {
                WithPage<BatteryViewModel>(PageKind.Battery, (window, page) =>
                {
                    Assert.NotEmpty(page.Cards);
                    Assert.Equal(2, page.CapacityBars.Count);
                    Assert.True(page.CapacityBars[0].IsLow); // newest first: 76 %
                    Assert.Equal(76, page.CapacityBars[0].Percent, 3);
                    var texts = AllText(window);
                    Assert.Contains("5.0 W average · 12.5 % per hour", texts);
                    Assert.Contains("Battery history", texts);
                    Assert.Single(window.GetVisualDescendants().OfType<BatteryView>());
                });
            }
            finally
            {
                TestAppBuilder.Backend.BatteryHistory = UnsupportedProbe<BatteryHistoryReport>.Instance;
            }
        });
    }

    [Fact]
    public void Battery_page_history_unavailable_keeps_cards()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Backend.BatteryHistory = new StubProbe<BatteryHistoryReport>(ProbeResult<BatteryHistoryReport>.Unavailable("No battery found."));
            try
            {
                WithPage<BatteryViewModel>(PageKind.Battery, (_, page) =>
                {
                    Assert.NotEmpty(page.Cards);
                    Assert.Equal(ProbeStatus.Unavailable, page.HistorySection.Status);
                    Assert.Empty(page.CapacityBars);
                });
            }
            finally
            {
                TestAppBuilder.Backend.BatteryHistory = UnsupportedProbe<BatteryHistoryReport>.Instance;
            }
        });
    }
}
