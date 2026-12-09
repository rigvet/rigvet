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

/// <summary>Returns a fixed result; shared by the page tests.</summary>
internal sealed class FixedProbe<T>(ProbeResult<T> result) : IProbe<T>, IWifiScanner
    where T : class
{
    public int Scans { get; private set; }

    public int Calls { get; private set; }

    public Task<ProbeResult<T>> GetAsync(CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(result);
    }

    public Task<bool> RequestScanAsync(CancellationToken cancellationToken = default)
    {
        Scans++;
        return Task.FromResult(true);
    }
}

internal static class PageTestHelpers
{
    public static (MainWindow Window, MainViewModel Vm) Open()
    {
        var vm = new MainViewModel(TestAppBuilder.Services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 780 };
        window.Show();
        Pump();
        return (window, vm);
    }

    public static void Pump()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    public static void PumpUntil(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < deadline, "Timed out waiting for the page.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Pump();
    }

    public static List<string> AllText(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)
            .Select(t => t.Text ?? string.Concat(t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text) ?? []))];

    public static void AssertNoMissingKeys(List<string> texts) =>
        Assert.DoesNotContain(texts, t => t.Contains('[') && t.Contains(']') && t.Contains('_'));
}

public sealed class StartupPageTests
{
    private static StartupReport Sample() => new(
        [
            new StartupEntry("OneDrive", "\"C:\\Users\\u\\AppData\\Local\\Microsoft\\OneDrive\\OneDrive.exe\" /background",
                StartupLocation.RunUser, "Microsoft Corporation", true),
            new StartupEntry("Steam", "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent", StartupLocation.RunUser, "Valve Corporation", false),
            new StartupEntry("SecurityHealth", "%windir%\\system32\\SecurityHealthSystray.exe", StartupLocation.RunMachine, "Microsoft Corporation", null),
        ],
        new ProcessSnapshot(
            [new ProcessUsage(9276, "MsMpEng", 14.04, 389L << 20, 563L << 20), new ProcessUsage(7544, "SearchIndexer", 4.0, 45L << 20, 60L << 20)],
            [new ProcessUsage(4252, "Memory Compression", 0, 2475L << 20, 7L << 20)],
            425, 3, 1000));

    [Fact]
    public void Page_shows_entries_and_processes()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("en");
            TestAppBuilder.Backend.Startup = new FixedProbe<StartupReport>(ProbeResult<StartupReport>.Ok(Sample()));
            var (window, vm) = PageTestHelpers.Open();
            try
            {
                vm.Navigate(PageKind.Startup);
                var page = Assert.IsType<StartupViewModel>(vm.CurrentPage);
                PageTestHelpers.PumpUntil(() => page.Section.IsOk);

                Assert.Equal(["OneDrive", "SecurityHealth", "Steam"], page.Entries.Select(e => e.Name)); // disabled last
                Assert.True(page.Entries[2].IsDisabled);
                Assert.Equal("3 startup programs", page.EntriesHeader);
                Assert.Equal("2 enabled · 1 disabled", page.EntriesSummary);
                Assert.Equal("MsMpEng", page.TopByCpu[0].Name);
                Assert.Contains("425 processes", page.ProcessesNote, StringComparison.Ordinal);
                Assert.Contains("3 processes could not be read", page.ProcessesNote, StringComparison.Ordinal);

                var texts = PageTestHelpers.AllText(window);
                Assert.Contains("Memory Compression", texts);
                Assert.Contains(texts, t => t.Contains("Task Manager", StringComparison.Ordinal));
                Assert.Contains(texts, t => t.Contains("Registry · all users", StringComparison.Ordinal));
                PageTestHelpers.AssertNoMissingKeys(texts);

                TestAppBuilder.Services.SetLanguage("ru");
                PageTestHelpers.Pump();
                Assert.Equal("3 программы в автозагрузке", page.EntriesHeader);
            }
            finally
            {
                TestAppBuilder.Services.SetLanguage("en");
                TestAppBuilder.Backend.Startup = UnsupportedProbe<StartupReport>.Instance;
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Page_shows_unsupported_state()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("en");
            TestAppBuilder.Backend.Startup = UnsupportedProbe<StartupReport>.Instance;
            var (window, vm) = PageTestHelpers.Open();
            try
            {
                vm.Navigate(PageKind.Startup);
                var page = Assert.IsType<StartupViewModel>(vm.CurrentPage);
                PageTestHelpers.PumpUntil(() => page.Section.Status is not null);
                Assert.Equal(ProbeStatus.Unsupported, page.Section.Status);
                Assert.Empty(page.Entries);
                var texts = PageTestHelpers.AllText(window);
                Assert.Contains(page.Section.ProblemTitle, texts);
                PageTestHelpers.AssertNoMissingKeys(texts);
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }
}
