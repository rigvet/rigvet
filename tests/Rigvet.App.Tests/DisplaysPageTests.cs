using Rigvet.App.ViewModels;
using Rigvet.App.Views;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Xunit;

namespace Rigvet.App.Tests;

public sealed class DisplaysPageTests
{
    [Fact]
    public void Shows_one_card_per_display() => Ui.Run(() =>
    {
        var report = new DisplayReport(
        [
            new DisplayInfo("DELL U2720Q", "DEL", "Dell", "A0F4", 2021, @"\.\DISPLAY1", 3840, 2160, 59.95, 60, 34, 27.2,
                DisplayConnection.DisplayPort, true, true, true, 150),
            new DisplayInfo(null, "BOE", "BOE", "0A05", null, @"\.\DISPLAY2", 1920, 1200, 60, 0, 0, null,
                DisplayConnection.Internal, null, null, false, 100),
        ]);
        TestAppBuilder.Backend.Displays = new FixedProbe<DisplayReport>(ProbeResult<DisplayReport>.Ok(report));
        try
        {
            using var vm = new DisplaysViewModel(TestAppBuilder.Services);
            var window = PageHost.Show(new DisplaysView(), vm, () => vm.Cards.Count == 2);

            var dell = vm.Cards[0];
            Assert.Equal("DELL U2720Q", dell.Title);
            Assert.Equal(2, dell.BadgeList.Count); // primary + HDR on
            Assert.Contains(dell.Fields, f => f.Value == "DisplayPort");
            Assert.Contains(dell.Fields, f => f.Value.Contains("27.2", StringComparison.Ordinal) || f.Value.Contains("27,2", StringComparison.Ordinal));
            Assert.Contains(dell.Fields, f => f.Value.Contains("150", StringComparison.Ordinal));
            Assert.NotEqual("DELL U2720Q", vm.Cards[1].Title); // built-in panel without an EDID name gets a generic title
            window.Close();
        }
        finally
        {
            TestAppBuilder.Backend.Displays = UnsupportedProbe<DisplayReport>.Instance;
        }
    });

    [Fact]
    public void Unavailable_shows_status_card() => Ui.Run(() =>
    {
        TestAppBuilder.Backend.Displays = new FixedProbe<DisplayReport>(ProbeResult<DisplayReport>.Unavailable("none"));
        try
        {
            using var vm = new DisplaysViewModel(TestAppBuilder.Services);
            var window = PageHost.Show(new DisplaysView(), vm, () => vm.Section.Status is not null);
            Assert.Equal(ProbeStatus.Unavailable, vm.Section.Status);
            Assert.Empty(vm.Cards);
            window.Close();
        }
        finally
        {
            TestAppBuilder.Backend.Displays = UnsupportedProbe<DisplayReport>.Instance;
        }
    });
}
