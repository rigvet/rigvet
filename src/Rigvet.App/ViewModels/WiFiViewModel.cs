using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Models;
using Rigvet.Core.Wifi;

namespace Rigvet.App.ViewModels;

public sealed record WifiNetworkItem(string Ssid, string Bssid, string Signal, string Channel, string Band, string Standard, bool IsCurrent);

public sealed record ChannelLoadItem(string Channel, int Networks, int Maximum, bool IsCurrent)
{
    public string Count => Networks.ToString(CultureInfo.CurrentCulture);
}

/// <summary>
/// Wi-Fi connection, nearby networks and channel congestion from the adapter's cached data. Sends no traffic;
/// "Scan" (the user's action) asks the adapter to listen again, which is a local radio operation.
/// </summary>
public sealed partial class WiFiViewModel : PageViewModel
{
    /// <summary>Windows needs a few seconds after a scan request before the cached list is updated.</summary>
    internal static TimeSpan ScanSettleTime { get; set; } = TimeSpan.FromSeconds(4);

    private WifiReport? _report;
    private CancellationTokenSource? _scanCts;

    public WiFiViewModel(AppServices services) : base(services, PageKind.WiFi)
    {
        Section = new ProbeSection(services);
    }

    protected override string TitleKey => "Nav_WiFi";

    public override string? Subtitle => L["Wifi_Subtitle"];

    public ProbeSection Section { get; }

    public bool CanScan => Services.Backend.Wifi is IWifiScanner;

    public bool CanOpenSettings => OperatingSystem.IsWindows();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial string AdapterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasConnection { get; set; }

    [ObservableProperty]
    public partial bool ShowNotConnected { get; set; }

    [ObservableProperty]
    public partial string ConnectionTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<ReportField> ConnectionFields { get; set; } = [];

    [ObservableProperty]
    public partial bool ShowLocationNote { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<WifiNetworkItem> Networks { get; set; } = [];

    [ObservableProperty]
    public partial string NetworksHeader { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasNetworks { get; set; }

    [ObservableProperty]
    public partial string CongestionHeader { get; set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<ChannelLoadItem> Channels { get; set; } = [];

    [ObservableProperty]
    public partial bool HasChannels { get; set; }

    [ObservableProperty]
    public partial string AdviceText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool AdviceIsBetter { get; set; }

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        _report = await RunProbeAsync(Section, c => Services.Backend.Wifi.GetAsync(c), cancellationToken);
        Rebuild();
    }

    protected override void Relocalize()
    {
        Section.Relocalize();
        Rebuild();
    }

    protected override void DisposeCore()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = null;
    }

    private bool CanRunScan() => CanScan && !IsScanning;

    [RelayCommand(CanExecute = nameof(CanRunScan))]
    private async Task ScanAsync()
    {
        if (Services.Backend.Wifi is not IWifiScanner scanner)
        {
            return;
        }

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = _scanCts = new CancellationTokenSource();
        IsScanning = true;
        try
        {
            if (!await scanner.RequestScanAsync(cts.Token))
            {
                ShowNotice(L["Wifi_ScanFailed"], isError: true);
                return;
            }

            await Task.Delay(ScanSettleTime, cts.Token);
            await RefreshAsync();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_scanCts, cts))
            {
                IsScanning = false;
            }
        }
    }

    [RelayCommand]
    private void OpenLocationSettings()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo("ms-settings:privacy-location") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowNotice(L.Format("Wifi_SettingsFailed", ex.Message), isError: true);
        }
    }

    private void Rebuild()
    {
        var r = _report;
        AdapterText = r is null ? string.Empty : L.Format("Wifi_AdapterFormat", r.AdapterName);
        ShowLocationNote = r?.LocationAccessDenied == true;

        var c = r?.Connection;
        HasConnection = c is not null;
        ShowNotConnected = r is not null && c is null && !ShowLocationNote;
        ConnectionTitle = c is null ? string.Empty : SsidText(c.Ssid);
        ConnectionFields = c is null ? [] : ConnectionRows(c);

        var networks = r?.Networks ?? [];
        Networks = networks
            .OrderByDescending(n => n.SignalQuality)
            .Select(n => new WifiNetworkItem(
                SsidText(n.Ssid),
                n.Bssid,
                Signal(n.SignalQuality, n.RssiDbm),
                n.Channel?.ToString(CultureInfo.CurrentCulture) ?? Fmt.Missing,
                BandText(n.Band),
                Fmt.Text(n.PhyType),
                c?.Bssid is { } b && string.Equals(b, n.Bssid, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        HasNetworks = Networks.Count > 0;
        NetworksHeader = L.Format("Wifi_NearbyHeader", Networks.Count);

        // Congestion on the band in use, or on 2.4 GHz (the most crowded one) when not connected.
        var band = c is { Band: not WifiBand.Unknown } ? c.Band : WifiBand.Band2_4GHz;
        var summary = WifiChannels.Analyze(networks, band, c?.Band == band ? c.Channel : null, c?.Ssid);
        var max = summary.Channels.Count == 0 ? 1 : Math.Max(1, summary.Channels.Max(x => x.Networks));
        Channels = summary.Channels
            .Select(x => new ChannelLoadItem(x.Channel.ToString(CultureInfo.CurrentCulture), x.Networks, max, x.IsCurrent))
            .ToList();
        HasChannels = Channels.Count > 0;
        CongestionHeader = L.Format("Wifi_CongestionHeader", BandText(band));
        AdviceIsBetter = summary.Advice == CongestionAdvice.BetterChannelAvailable;
        AdviceText = summary.Advice switch
        {
            CongestionAdvice.BetterChannelAvailable => L.Format("Wifi_AdviceBetter",
                summary.CurrentChannel, summary.CurrentLoad, summary.RecommendedChannel, summary.RecommendedLoad),
            CongestionAdvice.CurrentIsGood => L.Format("Wifi_AdviceGood", summary.CurrentChannel, summary.CurrentLoad),
            _ => L["Wifi_AdviceNoData"],
        };
    }

    private static List<ReportField> ConnectionRows(WifiConnection c) =>
    [
        new("SSID", SsidText(c.Ssid)),
        new("BSSID", Fmt.Text(c.Bssid)),
        new(L["Wifi_Signal"], Signal(c.SignalQuality, c.RssiDbm), c.SignalQuality < 40 ? Tone.Warning : Tone.Normal),
        new(L["Wifi_Channel"], c.Channel?.ToString(CultureInfo.CurrentCulture) ?? Fmt.Missing),
        new(L["Wifi_Band"], BandText(c.Band)),
        new(L["Wifi_Standard"], Fmt.Text(c.PhyType)),
        new(L["Wifi_RxRate"], Rate(c.RxRateMbps)),
        new(L["Wifi_TxRate"], Rate(c.TxRateMbps)),
        new(L["Wifi_Security"], Fmt.Text(c.Security), c.Security is "Open" or "WEP" or "WEP (shared key)" ? Tone.Warning : Tone.Normal),
    ];

    private static string SsidText(string ssid) => string.IsNullOrEmpty(ssid) ? L["Wifi_HiddenSsid"] : ssid;

    private static string Signal(int quality, int? rssi) =>
        rssi is { } dbm ? $"{Fmt.Percent(quality)} · {dbm.ToString(CultureInfo.CurrentCulture)} dBm" : Fmt.Percent(quality);

    private static string Rate(double? mbps) =>
        mbps is { } v ? L.Format("Wifi_RateFormat", v.ToString("0.#", L.Culture)) : Fmt.Missing;

    internal static string BandText(WifiBand band) => band switch
    {
        WifiBand.Band2_4GHz => (2.4).ToString("0.0", L.Culture) + " GHz",
        WifiBand.Band5GHz => "5 GHz",
        WifiBand.Band6GHz => "6 GHz",
        _ => Fmt.Missing,
    };
}
