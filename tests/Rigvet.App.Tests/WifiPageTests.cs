using Rigvet.App.ViewModels;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Xunit;

namespace Rigvet.App.Tests;

public sealed class WifiPageTests
{
    private static WifiReport Sample(bool denied = false) => new(
        "Intel(R) Wi-Fi 6E AX211 160MHz",
        "Connected",
        denied ? null : new WifiConnection("home", "02:00:00:00:00:01", 70, -69, 6, WifiBand.Band2_4GHz, "802.11ax (Wi-Fi 6/6E)", 432, 408, "WPA3-Personal"),
        denied ? [] :
        [
            new WifiNetwork("home", "02:00:00:00:00:01", 70, -69, 6, WifiBand.Band2_4GHz, "802.11ax (Wi-Fi 6/6E)"),
            new WifiNetwork("neighbour", "02:00:00:00:00:02", 40, -80, 6, WifiBand.Band2_4GHz, "802.11n (Wi-Fi 4)"),
            new WifiNetwork("cafe", "02:00:00:00:00:03", 30, -85, 7, WifiBand.Band2_4GHz, null),
            new WifiNetwork("", "02:00:00:00:00:04", 20, -88, 5, WifiBand.Band2_4GHz, null),
            new WifiNetwork("office", "02:00:00:00:00:05", 60, -72, 36, WifiBand.Band5GHz, "802.11ac (Wi-Fi 5)"),
        ],
        denied);

    [Fact]
    public void Page_shows_connection_networks_and_congestion()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("en");
            var probe = new FixedProbe<WifiReport>(ProbeResult<WifiReport>.Ok(Sample()));
            TestAppBuilder.Backend.Wifi = probe;
            var (window, vm) = PageTestHelpers.Open();
            try
            {
                vm.Navigate(PageKind.WiFi);
                var page = Assert.IsType<WiFiViewModel>(vm.CurrentPage);
                PageTestHelpers.PumpUntil(() => page.Section.IsOk);

                Assert.True(page.HasConnection);
                Assert.False(page.ShowLocationNote);
                Assert.Equal("home", page.ConnectionTitle);
                Assert.Contains(page.ConnectionFields, f => f.Label == "Band" && f.Value == "2.4 GHz");
                Assert.Contains(page.ConnectionFields, f => f.Value == "432 Mbit/s");
                Assert.Equal("5 access points nearby", page.NetworksHeader);
                Assert.True(page.Networks[0].IsCurrent);
                Assert.Contains(page.Networks, n => n.Ssid == "(hidden network)");
                Assert.Equal(["5", "6", "7"], page.Channels.Select(c => c.Channel)); // 2.4 GHz only
                Assert.True(page.AdviceIsBetter); // 3 others overlap channel 6; channels 1 and 11 have 1 each
                Assert.Contains("channel 1 has 1", page.AdviceText, StringComparison.Ordinal);

                var texts = PageTestHelpers.AllText(window);
                Assert.Contains("neighbour", texts);
                Assert.Contains("WPA3-Personal", texts);
                PageTestHelpers.AssertNoMissingKeys(texts);

                WiFiViewModel.ScanSettleTime = TimeSpan.Zero;
                page.ScanCommand.Execute(null);
                PageTestHelpers.PumpUntil(() => !page.IsScanning);
                Assert.Equal(1, probe.Scans);
            }
            finally
            {
                WiFiViewModel.ScanSettleTime = TimeSpan.FromSeconds(4);
                TestAppBuilder.Backend.Wifi = UnsupportedProbe<WifiReport>.Instance;
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Page_shows_location_note_when_access_is_denied()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("de");
            TestAppBuilder.Backend.Wifi = new FixedProbe<WifiReport>(ProbeResult<WifiReport>.Ok(Sample(denied: true)));
            var (window, vm) = PageTestHelpers.Open();
            try
            {
                vm.Navigate(PageKind.WiFi);
                var page = Assert.IsType<WiFiViewModel>(vm.CurrentPage);
                PageTestHelpers.PumpUntil(() => page.Section.IsOk);
                Assert.True(page.ShowLocationNote);
                Assert.False(page.HasConnection);
                Assert.False(page.ShowNotConnected);
                var texts = PageTestHelpers.AllText(window);
                Assert.Contains(texts, t => t.Contains("Ortungsdienste", StringComparison.Ordinal));
                PageTestHelpers.AssertNoMissingKeys(texts);
            }
            finally
            {
                TestAppBuilder.Services.SetLanguage("en");
                TestAppBuilder.Backend.Wifi = UnsupportedProbe<WifiReport>.Instance;
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Page_shows_unavailable_state()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("en");
            TestAppBuilder.Backend.Wifi = new FixedProbe<WifiReport>(ProbeResult<WifiReport>.Unavailable("No Wi-Fi adapter found."));
            var (window, vm) = PageTestHelpers.Open();
            try
            {
                vm.Navigate(PageKind.WiFi);
                var page = Assert.IsType<WiFiViewModel>(vm.CurrentPage);
                PageTestHelpers.PumpUntil(() => page.Section.Status is not null);
                Assert.Equal(ProbeStatus.Unavailable, page.Section.Status);
                var texts = PageTestHelpers.AllText(window);
                Assert.Contains(page.Section.ProblemTitle, texts);
                PageTestHelpers.AssertNoMissingKeys(texts);
            }
            finally
            {
                TestAppBuilder.Backend.Wifi = UnsupportedProbe<WifiReport>.Instance;
                window.Close();
                vm.Dispose();
            }
        });
    }
}
