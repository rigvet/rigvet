using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rigvet.App.Localization;
using Rigvet.App.ViewModels;
using Rigvet.App.Views;
using Rigvet.Core.DeviceCheck;
using Xunit;

namespace Rigvet.App.Tests;

public sealed class DeviceCheckPageTests
{
    private sealed class CapturingSaver : Rigvet.App.Services.IFileSaver
    {
        public string? Content { get; private set; }

        public Task<string?> SaveAsync(string suggestedFileName, Rigvet.App.Services.ExportFormat format, string content)
        {
            Content = content;
            return Task.FromResult<string?>(Path.Combine(Path.GetTempPath(), suggestedFileName));
        }
    }

    private static (MainWindow Window, MainViewModel Vm) Open()
    {
        var vm = new MainViewModel(TestAppBuilder.Services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 780 };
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

    private static void PumpUntil(Func<bool> condition, int timeoutMs = 30_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < deadline, "Timed out waiting for the device check.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Pump();
    }

    private static List<string> AllText(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? string.Empty)];

    [Fact]
    public void Every_check_name_and_reason_has_a_resource_in_every_language()
    {
        Ui.Run(() =>
        {
            var l = Localizer.Instance;
            try
            {
                foreach (var lang in Localizer.SupportedLanguages)
                {
                    l.SetLanguage(lang);
                    var keys = DeviceCheckText.Names.Keys.Select(k => "Check_N_" + k)
                        .Concat(DeviceCheckText.Reasons.Keys.Select(k => "Check_R_" + k))
                        .Concat(Enum.GetNames<CheckVerdict>().Select(v => "Check_V_" + v))
                        .Concat(Enum.GetNames<CheckCategory>().Select(c => "Check_Cat_" + c))
                        .Concat(Enum.GetNames<DeviceCheckStep>().Select(s => "Check_Step_" + s))
                        .Concat(Enum.GetNames<ManualResult>().Select(r => "Check_Manual_" + r));
                    Assert.All(keys, k => Assert.False(l[k].StartsWith('['), $"{lang}: {k}"));
                }

                l.SetLanguage("en");
                Assert.All(DeviceCheckText.Reasons, kv => Assert.Equal(kv.Value, l["Check_R_" + kv.Key]));
            }
            finally
            {
                l.SetLanguage("en");
            }
        });
    }

    [Fact]
    public void Runs_to_results_keeps_running_when_left_and_records_checks_by_hand()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("en");
            var (window, vm) = Open();
            try
            {
                vm.Navigate(PageKind.DeviceCheck);
                Pump();
                var page = Assert.IsType<DeviceCheckViewModel>(vm.CurrentPage);
                page.NewCheckCommand.Execute(null); // drop a result another test left behind
                Pump();
                Assert.True(page.ShowStart);
                var texts = AllText(window);
                Assert.Contains("Start check", texts);
                Assert.Contains(texts, t => t.StartsWith("Takes about", StringComparison.Ordinal));
                Assert.DoesNotContain(texts, t => t.StartsWith('[') && t.EndsWith(']'));

                page.SelectThoroughCommand.Execute(null);
                Assert.True(page.IncludeCpuLoad);
                page.IncludeDiskSpeed = false;
                page.CpuLoadDuration = TimeSpan.FromMilliseconds(600);
                page.CpuSampleInterval = TimeSpan.FromMilliseconds(150);
                page.CpuThreads = 1;
                page.Keyboard.FailCommand.Execute(null);
                _ = page.StartCommand.ExecuteAsync(null);
                Pump();
                Assert.True(page.IsRunning);

                // Leaving the page doesn't cancel the check; coming back shows it again.
                vm.Navigate(PageKind.Dashboard);
                Pump();
                vm.Navigate(PageKind.DeviceCheck);
                Pump();
                page = Assert.IsType<DeviceCheckViewModel>(vm.CurrentPage);
                Assert.Equal(ManualResult.Fail, page.Keyboard.Result);
                PumpUntil(() => page.ShowResults);

                Assert.False(page.HasError, page.Error);
                Assert.Equal(100, page.Progress);
                Assert.NotEmpty(page.Categories);
                Assert.Contains(page.Categories, c => c.Title == "Battery");
                Assert.True(page.ProblemCount >= 1);
                Assert.Contains(page.TopIssues, t => t.StartsWith("Keyboard:", StringComparison.Ordinal));
                var report = Assert.IsType<DeviceCheckReport>(page.Report);
                Assert.NotNull(report.CpuLoad);
                Assert.Equal(CheckVerdict.Problem, report.Items.Single(i => i.Id == "Keyboard").Verdict);

                page.Keyboard.PassCommand.Execute(null);
                Assert.Equal(CheckVerdict.Good, page.Report!.Items.Single(i => i.Id == "Keyboard").Verdict);
                Assert.DoesNotContain(page.TopIssues, t => t.StartsWith("Keyboard:", StringComparison.Ordinal));

                // Keyboard test lights keys by physical position.
                page.ToggleKeyboardTestCommand.Execute(null);
                Assert.True(page.KeyPressed(PhysicalKey.A));
                Assert.False(page.KeyPressed(PhysicalKey.F24));
                Assert.StartsWith("Keys pressed: 1 of ", page.KeyCountText, StringComparison.Ordinal);

                // Export without serial numbers by default.
                var saver = new CapturingSaver();
                var previous = TestAppBuilder.Services.FileSaver;
                TestAppBuilder.Services.FileSaver = saver;
                try
                {
                    Assert.True(page.HasExport);
                    var export = page.ExportOptions[0].Execute();
                    PumpUntil(() => export.IsCompleted);
                    Assert.Contains("\"schema\": \"device-check\"", saver.Content, StringComparison.Ordinal);
                    Assert.Contains("\"serialNumbersHidden\": true", saver.Content, StringComparison.Ordinal);
                }
                finally
                {
                    TestAppBuilder.Services.FileSaver = previous;
                }
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Dead_pixel_window_cycles_colours_and_closes()
    {
        Ui.Run(() =>
        {
            var w = new DeadPixelWindow();
            w.Show();
            for (var i = 1; i < DeadPixelWindow.TestColors.Count; i++)
            {
                w.Next();
                Assert.Equal(i, w.ColorIndex);
            }

            w.Next();
            Pump();
            Assert.False(w.IsVisible);
        });
    }
}
