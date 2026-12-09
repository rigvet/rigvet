using Rigvet.Core.Models;
using Rigvet.Core.Wifi;

namespace Rigvet.Core.Tests;

public class WifiChannelsTests
{
    [Theory]
    [InlineData(2_412_000, 1, WifiBand.Band2_4GHz)]
    [InlineData(2_437_000, 6, WifiBand.Band2_4GHz)]
    [InlineData(2_472_000, 13, WifiBand.Band2_4GHz)]
    [InlineData(2_484_000, 14, WifiBand.Band2_4GHz)]
    [InlineData(5_180_000, 36, WifiBand.Band5GHz)]
    [InlineData(5_220_000, 44, WifiBand.Band5GHz)]
    [InlineData(5_825_000, 165, WifiBand.Band5GHz)]
    [InlineData(5_955_000, 1, WifiBand.Band6GHz)]
    [InlineData(5_935_000, 2, WifiBand.Band6GHz)]
    [InlineData(6_115_000, 33, WifiBand.Band6GHz)]
    [InlineData(7_115_000, 233, WifiBand.Band6GHz)]
    [InlineData(5_182_000, null, WifiBand.Band5GHz)]
    [InlineData(60_480_000, null, WifiBand.Unknown)]
    public void FromFrequency(long khz, int? channel, WifiBand band) =>
        Assert.Equal((channel, band), WifiChannels.FromFrequencyKhz(khz));

    [Theory]
    [InlineData(6, WifiBand.Band2_4GHz)]
    [InlineData(149, WifiBand.Band5GHz)]
    [InlineData(229, WifiBand.Unknown)]
    public void BandFromChannel(int channel, WifiBand band) => Assert.Equal(band, WifiChannels.BandFromChannel(channel));

    [Fact]
    public void Psc6_HasFifteenChannels() => Assert.Equal([5, 21, 37, 53, 69, 85, 101, 117, 133, 149, 165, 181, 197, 213, 229], WifiChannels.Psc6);

    private static int _bssid;

    private static WifiNetwork Net(string ssid, int channel, WifiBand band = WifiBand.Band2_4GHz) =>
        new(ssid, $"02:00:00:00:00:{Interlocked.Increment(ref _bssid):x2}", 50, -75, channel, band, null);

    [Fact]
    public void Analyze_24_RecommendsLeastCrowdedNonOverlapping()
    {
        List<WifiNetwork> nets =
        [
            Net("home", 6), Net("home", 6), // own APs do not count
            Net("a", 6), Net("b", 6), Net("c", 7), Net("d", 4),
            Net("e", 1), Net("f", 11), Net("g", 11),
            Net("x5", 36, WifiBand.Band5GHz),
        ];

        var s = WifiChannels.Analyze(nets, WifiBand.Band2_4GHz, 6, "home");

        Assert.Equal(CongestionAdvice.BetterChannelAvailable, s.Advice);
        Assert.Equal(4, s.CurrentLoad); // a, b, c (ch 7), d (ch 4) overlap ch 6
        Assert.Equal(1, s.RecommendedChannel);
        Assert.Equal(2, s.RecommendedLoad); // e and d (ch 4 overlaps ch 1)
        Assert.Equal([1, 4, 6, 7, 11], s.Channels.Select(c => c.Channel));
        Assert.Equal(4, s.Channels.Single(c => c.IsCurrent).Networks); // all on ch 6, including own
    }

    [Fact]
    public void Analyze_5_KeepsCurrentWhenDifferenceIsSmall()
    {
        List<WifiNetwork> nets = [Net("a", 44, WifiBand.Band5GHz), Net("b", 36, WifiBand.Band5GHz)];
        var s = WifiChannels.Analyze(nets, WifiBand.Band5GHz, 44, "home");
        Assert.Equal(CongestionAdvice.CurrentIsGood, s.Advice);
        Assert.Equal(1, s.CurrentLoad);
        Assert.Equal(0, s.RecommendedLoad);
    }

    [Fact]
    public void Analyze_NoConnection_GivesCountsOnly()
    {
        var s = WifiChannels.Analyze([Net("a", 1), Net("b", 1)], WifiBand.Band2_4GHz, null, null);
        Assert.Equal(CongestionAdvice.NoData, s.Advice);
        Assert.Equal(2, Assert.Single(s.Channels).Networks);
    }

    [Fact]
    public void Analyze_CurrentChannelEmpty_IsListedAndGood()
    {
        var s = WifiChannels.Analyze([], WifiBand.Band6GHz, 37, "home");
        Assert.Equal(CongestionAdvice.CurrentIsGood, s.Advice);
        Assert.True(Assert.Single(s.Channels).IsCurrent);
        Assert.Equal(37, s.RecommendedChannel);
    }
}
