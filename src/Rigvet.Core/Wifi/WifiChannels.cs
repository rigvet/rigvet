using Rigvet.Core.Models;

namespace Rigvet.Core.Wifi;

/// <summary>Number of networks heard on one channel.</summary>
public sealed record ChannelLoad(int Channel, int Networks, bool IsCurrent);

public enum CongestionAdvice
{
    /// <summary>Not connected or the band is unknown: no recommendation.</summary>
    NoData,
    CurrentIsGood,
    BetterChannelAvailable,
}

/// <param name="Channels">Channels seen on the band (exact primary channel), ascending; includes the current channel.</param>
/// <param name="CurrentLoad">Other networks that share or overlap the current channel.</param>
/// <param name="RecommendedChannel">Least crowded common channel for the band.</param>
public sealed record CongestionSummary(
    WifiBand Band,
    IReadOnlyList<ChannelLoad> Channels,
    int? CurrentChannel,
    int? CurrentLoad,
    int? RecommendedChannel,
    int? RecommendedLoad,
    CongestionAdvice Advice);

/// <summary>Channel, band and congestion math for Wi-Fi. Pure, no OS calls.</summary>
public static class WifiChannels
{
    /// <summary>2.4 GHz channels whose 20 MHz bands don't overlap.</summary>
    public static IReadOnlyList<int> NonOverlapping24 { get; } = [1, 6, 11];

    /// <summary>Common 5 GHz channels without radar detection (DFS) in most regions.</summary>
    public static IReadOnlyList<int> Common5 { get; } = [36, 40, 44, 48, 149, 153, 157, 161];

    /// <summary>6 GHz preferred scanning channels (PSC): 5, 21, 37, …, 229.</summary>
    public static IReadOnlyList<int> Psc6 { get; } = [.. Enumerable.Range(0, 15).Select(i => 5 + (16 * i))];

    /// <summary>A recommendation needs a gap of at least this many networks, so it doesn't flip on small differences.</summary>
    public const int MinImprovement = 2;

    /// <summary>Channel and band from a center frequency in kHz (as Windows reports it).</summary>
    public static (int? Channel, WifiBand Band) FromFrequencyKhz(long kHz)
    {
        var mhz = (int)(kHz / 1000);
        return mhz switch
        {
            2484 => (14, WifiBand.Band2_4GHz),
            >= 2412 and <= 2472 when (mhz - 2407) % 5 == 0 => ((mhz - 2407) / 5, WifiBand.Band2_4GHz),
            5935 => (2, WifiBand.Band6GHz),
            >= 5955 and <= 7115 when (mhz - 5950) % 5 == 0 => ((mhz - 5950) / 5, WifiBand.Band6GHz),
            >= 4910 and <= 5925 when (mhz - 5000) % 5 == 0 => (Mod((mhz - 5000) / 5, 256), WifiBand.Band5GHz),
            >= 2400 and < 2500 => (null, WifiBand.Band2_4GHz),
            >= 4900 and < 5925 => (null, WifiBand.Band5GHz),
            >= 5925 and <= 7125 => (null, WifiBand.Band6GHz),
            _ => (null, WifiBand.Unknown),
        };
    }

    /// <summary>Best guess of the band from a channel number alone (6 GHz can't be told apart: Unknown above 177).</summary>
    public static WifiBand BandFromChannel(int channel) => channel switch
    {
        >= 1 and <= 14 => WifiBand.Band2_4GHz,
        >= 32 and <= 177 => WifiBand.Band5GHz,
        _ => WifiBand.Unknown,
    };

    /// <summary>Approximate signal in dBm from Windows' 0–100 quality (linear between -100 and -50 dBm).</summary>
    public static int QualityToDbm(int quality) => (Math.Clamp(quality, 0, 100) / 2) - 100;

    /// <summary>
    /// Per-channel network counts on <paramref name="band"/> and whether another common channel is clearly less crowded.
    /// Networks with <paramref name="ownSsid"/> (your own access points) don't count as congestion.
    /// On 2.4 GHz, channels closer than 5 apart overlap, so they count against each other.
    /// </summary>
    public static CongestionSummary Analyze(IEnumerable<WifiNetwork> networks, WifiBand band, int? currentChannel, string? ownSsid)
    {
        var onBand = networks
            .Where(n => n.Band == band && n.Channel is not null)
            .DistinctBy(n => n.Bssid, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var others = onBand
            .Where(n => string.IsNullOrEmpty(ownSsid) || !string.Equals(n.Ssid, ownSsid, StringComparison.Ordinal))
            .Select(n => n.Channel!.Value)
            .ToList();

        var counts = onBand.GroupBy(n => n.Channel!.Value).ToDictionary(g => g.Key, g => g.Count());
        if (currentChannel is { } cur && band != WifiBand.Unknown)
        {
            counts.TryAdd(cur, 0);
        }

        var channels = counts.OrderBy(kv => kv.Key).Select(kv => new ChannelLoad(kv.Key, kv.Value, kv.Key == currentChannel)).ToList();

        IReadOnlyList<int>? candidates = band switch
        {
            WifiBand.Band2_4GHz => NonOverlapping24,
            WifiBand.Band5GHz => Common5,
            WifiBand.Band6GHz => Psc6,
            _ => null,
        };
        if (candidates is null || currentChannel is not { } current)
        {
            return new CongestionSummary(band, channels, currentChannel, null, null, null, CongestionAdvice.NoData);
        }

        int Load(int channel) => others.Count(c => Overlaps(band, c, channel));

        var currentLoad = Load(current);
        var best = candidates
            .Select(c => (Channel: c, Load: Load(c)))
            .OrderBy(x => x.Load)
            .ThenBy(x => x.Channel == current ? 0 : 1)
            .ThenBy(x => x.Channel)
            .First();
        var advice = currentLoad - best.Load >= MinImprovement ? CongestionAdvice.BetterChannelAvailable : CongestionAdvice.CurrentIsGood;
        return new CongestionSummary(band, channels, current, currentLoad, best.Channel, best.Load, advice);
    }

    private static bool Overlaps(WifiBand band, int a, int b) =>
        band == WifiBand.Band2_4GHz ? Math.Abs(a - b) < 5 : a == b;

    private static int Mod(int value, int m) => ((value % m) + m) % m;
}
