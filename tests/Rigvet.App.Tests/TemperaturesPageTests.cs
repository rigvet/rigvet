using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Rigvet.App.ViewModels;
using Rigvet.App.Views;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Xunit;

namespace Rigvet.App.Tests;

internal static class PageHost
{
    /// <summary>Shows a page view in a window, activates it and pumps until <paramref name="ready"/>.</summary>
    public static Window Show(Control view, PageViewModel vm, Func<bool> ready)
    {
        view.DataContext = vm;
        var window = new Window { Content = view, Width = 1000, Height = 700 };
        window.Show();
        vm.SetActive(true);
        var deadline = Environment.TickCount64 + 10_000;
        while (!ready())
        {
            Assert.True(Environment.TickCount64 < deadline, "Timed out waiting for the page.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        return window;
    }
}

public sealed class TemperaturesPageTests
{
    [Fact]
    public void Shows_readings_badges_and_honest_gaps_and_polls_only_while_active() => Ui.Run(() =>
    {
        var report = new SensorReport(
            [
                new TemperatureReading(SensorKind.ThermalZone, "CPUZ", SensorSource.ThermalZoneCounter, 81.0),
                new TemperatureReading(SensorKind.Gpu, "NVIDIA GeForce RTX 4070", SensorSource.GpuDriver, 92.5),
            ],
            [new FanReading("CPU Fan", 1200, "OK")],
            [new SensorGap(SensorKind.Cpu, SensorGapReason.NotExposed)]);
        var probe = new FixedProbe<SensorReport>(ProbeResult<SensorReport>.Ok(report));
        TestAppBuilder.Backend.Sensors = probe;
        try
        {
            using var vm = new TemperaturesViewModel(TestAppBuilder.Services);
            var window = PageHost.Show(new TemperaturesView(), vm, () => vm.Section.IsOk && vm.Groups.Count > 0);

            Assert.True(vm.IsPolling);
            var all = vm.Groups.SelectMany(g => g.Items).ToList();
            var gpu = Assert.Single(all, i => i.Name.Contains("RTX", StringComparison.Ordinal));
            Assert.Equal(Tone.Danger, gpu.Level!.Tone);
            Assert.Equal(Tone.Warning, Assert.Single(all, i => i.Name.Contains("CPUZ", StringComparison.Ordinal)).Level!.Tone);
            Assert.Contains(all, i => i.Name == "CPU Fan" && i.Level is null);
            Assert.Contains(all, i => i.Source.Length > 0 && i.Value.EndsWith("°C", StringComparison.Ordinal));
            // Drive temperatures come from the fake SMART probe (one NVMe disk with a temperature).
            Assert.Contains(vm.Groups, g => g.Items.Any(i => i.Name.Contains("990 PRO", StringComparison.Ordinal)));
            Assert.Contains(vm.Notes, n => !n.NeedsElevation);

            vm.SetActive(false);
            Assert.False(vm.IsPolling);
            window.Close();
        }
        finally
        {
            TestAppBuilder.Backend.Sensors = UnsupportedProbe<SensorReport>.Instance;
        }
    });

    [Fact]
    public void Unsupported_backend_shows_status_card_without_errors() => Ui.Run(() =>
    {
        using var vm = new TemperaturesViewModel(TestAppBuilder.Services);
        var window = PageHost.Show(new TemperaturesView(), vm, () => vm.Section.Status is not null);
        Assert.Equal(ProbeStatus.Unsupported, vm.Section.Status);
        Assert.Empty(vm.Groups);
        Assert.False(vm.HasNotes);
        window.Close();
    });
}
