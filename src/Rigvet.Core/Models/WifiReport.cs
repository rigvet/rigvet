namespace Rigvet.Core.Models;

/// <summary>
/// Local Wi-Fi state from the adapter's cached data: the current connection and networks seen nearby.
/// Reading it sends nothing over the air; only an explicit scan makes the adapter probe.
/// </summary>
/// <param name="AdapterName">Description of the Wi-Fi adapter shown.</param>
/// <param name="State">Interface state (connected, disconnected, ...), English.</param>
/// <param name="Connection">Current connection, null when not connected or not readable.</param>
/// <param name="Networks">Nearby access points (one per BSSID) from the cached scan list.</param>
/// <param name="LocationAccessDenied">Windows refused network details (location permission off for desktop apps).</param>
public sealed record WifiReport(
    string AdapterName,
    string State,
    WifiConnection? Connection,
    IReadOnlyList<WifiNetwork> Networks,
    bool LocationAccessDenied);

public enum WifiBand
{
    Unknown,
    Band2_4GHz,
    Band5GHz,
    Band6GHz,
}

/// <param name="SignalQuality">0–100 as reported by Windows.</param>
/// <param name="RssiDbm">Received signal strength in dBm, null if not reported.</param>
/// <param name="PhyType">802.11 standard, e.g. "802.11ax (Wi-Fi 6)".</param>
/// <param name="RxRateMbps">Receive link rate.</param>
/// <param name="TxRateMbps">Transmit link rate.</param>
public sealed record WifiConnection(
    string Ssid,
    string? Bssid,
    int SignalQuality,
    int? RssiDbm,
    int? Channel,
    WifiBand Band,
    string? PhyType,
    double? RxRateMbps,
    double? TxRateMbps,
    string? Security);

/// <param name="Ssid">Empty for hidden networks.</param>
public sealed record WifiNetwork(
    string Ssid,
    string Bssid,
    int SignalQuality,
    int RssiDbm,
    int? Channel,
    WifiBand Band,
    string? PhyType);

/// <summary>Implemented by Wi-Fi probes that can ask the adapter for a fresh scan (a local radio operation, no internet traffic).</summary>
public interface IWifiScanner
{
    /// <summary>Requests a scan; results appear in the cached list a few seconds later.</summary>
    Task<bool> RequestScanAsync(CancellationToken cancellationToken = default);
}
