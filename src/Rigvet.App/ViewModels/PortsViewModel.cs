using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Models;
using Rigvet.Core.Reports;

namespace Rigvet.App.ViewModels;

public sealed record UsbControllerItem(string Name, string Details);

public sealed record UsbDeviceItem(
    string Name,
    string Details,
    string LinkSpeed,
    string? MaxSpeed,
    string? Warning,
    string? Status)
{
    public bool HasWarning => Warning is not null;
    public bool HasMaxSpeed => MaxSpeed is not null;
    public bool HasStatus => !string.IsNullOrWhiteSpace(Status);
}

public sealed record EndpointItem(string Protocol, string Local, string Remote, string State, string Pid, string Process, bool IsListening, string SearchText);

/// <summary>USB devices with negotiated link speed, and network endpoints (TCP/UDP) with owning processes.</summary>
public sealed partial class PortsViewModel : PageViewModel
{
    private UsbReport? _usb;
    private NetPortReport? _net;
    private List<EndpointItem> _allEndpoints = [];
    private bool _netLoaded;
    private CancellationTokenSource? _netCts;

    public PortsViewModel(AppServices services) : base(services, PageKind.Ports)
    {
        UsbSection = new ProbeSection(services);
        NetSection = new ProbeSection(services);
    }

    protected override string TitleKey => "Ports_Title";

    public ProbeSection UsbSection { get; }
    public ProbeSection NetSection { get; }

    /// <summary>0 = USB, 1 = Network.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUsbTab), nameof(IsNetworkTab))]
    public partial int SelectedSubTab { get; set; }

    public bool IsUsbTab => SelectedSubTab == 0;
    public bool IsNetworkTab => SelectedSubTab == 1;

    [ObservableProperty]
    public partial IReadOnlyList<UsbControllerItem> Controllers { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<UsbDeviceItem> Devices { get; set; } = [];

    [ObservableProperty]
    public partial string ControllersHeader { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DevicesHeader { get; set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<EndpointItem> Endpoints { get; set; } = [];

    [ObservableProperty]
    public partial string EndpointsSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ListeningOnly { get; set; }

    public bool CanRestartElevated => !Services.Backend.Elevation.IsElevated && Services.Backend.Elevation.CanRestartElevated;

    /// <summary>True when the endpoint list may be missing other users' processes (not elevated).</summary>
    [ObservableProperty]
    public partial bool ShowLimitedNote { get; set; }

    public override IReadOnlyList<ExportOption> ExportOptions =>
    [
        new(L.Format("Ports_ExportUsb", "JSON"), () => ExportReportAsync(ReportSchemas.UsbPorts, _usb, ExportFormat.Json)),
        new(L.Format("Ports_ExportUsb", "HTML"), () => ExportReportAsync(ReportSchemas.UsbPorts, _usb, ExportFormat.Html)),
        new(L.Format("Ports_ExportNet", "JSON"), () => ExportReportAsync(ReportSchemas.NetPorts, _net, ExportFormat.Json)),
        new(L.Format("Ports_ExportNet", "HTML"), () => ExportReportAsync(ReportSchemas.NetPorts, _net, ExportFormat.Html)),
    ];

    partial void OnSelectedSubTabChanged(int value)
    {
        // The network list is loaded the first time its sub-tab is opened.
        if (value == 1 && !_netLoaded)
        {
            _ = LoadNetAsync(CancellationToken.None);
        }
    }

    partial void OnFilterChanged(string value) => ApplyFilter();

    partial void OnListeningOnlyChanged(bool value) => ApplyFilter();

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        // Refresh reloads the visible sub-tab, and the other one only if it was already loaded.
        var tasks = new List<Task> { LoadUsbAsync(cancellationToken) };
        if (IsNetworkTab || _netLoaded)
        {
            tasks.Add(LoadNetAsync(cancellationToken));
        }

        await Task.WhenAll(tasks);
    }

    private async Task LoadUsbAsync(CancellationToken ct)
    {
        _usb = await RunProbeAsync(UsbSection, c => Services.Backend.Usb.GetAsync(c), ct);
        RebuildUsb();
    }

    private async Task LoadNetAsync(CancellationToken ct)
    {
        _netLoaded = true;
        _netCts?.Cancel();
        _netCts?.Dispose();
        _netCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _netCts.Token;
        try
        {
            _net = await RunProbeAsync(NetSection, c => Services.Backend.NetPorts.GetAsync(c), token);
            RebuildNet();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    protected override void Relocalize()
    {
        UsbSection.Relocalize();
        NetSection.Relocalize();
        OnPropertyChanged(nameof(ExportOptions));
        RebuildUsb();
        RebuildNet();
    }

    protected override void DisposeCore()
    {
        _netCts?.Cancel();
        _netCts?.Dispose();
        _netCts = null;
    }

    private void RebuildUsb()
    {
        var controllers = _usb?.Controllers ?? [];
        var devices = _usb?.Devices ?? [];
        ControllersHeader = L.Format("Ports_ControllerCount", controllers.Count);
        DevicesHeader = L.Format("Ports_DeviceCount", devices.Count);

        Controllers = controllers
            .Select(c => new UsbControllerItem(Fmt.Text(c.Name), Join(c.Manufacturer, c.DeviceId)))
            .ToList();

        Devices = devices
            .OrderByDescending(d => d.IsLinkSlowerThanDevice)
            .ThenBy(d => d.HubName, StringComparer.CurrentCulture)
            .ThenBy(d => d.PortNumber)
            .Select(d =>
            {
                var location = d.HubName is null && d.PortNumber is null
                    ? null
                    : L.Format("Ports_HubPort", Fmt.Text(d.HubName), d.PortNumber?.ToString(CultureInfo.CurrentCulture) ?? Fmt.Missing);
                var details = Join(d.Manufacturer, d.DeviceClass, d.VendorProductId, location);
                var max = d.MaxSupportedSpeed is { } m && m != UsbSpeed.Unknown ? Fmt.UsbSpeed(m) : null;
                var warning = d.IsLinkSlowerThanDevice
                    ? L.Format("Ports_SlowLinkWarning", Fmt.UsbSpeed(d.MaxSupportedSpeed), Fmt.UsbSpeed(d.LinkSpeed))
                    : null;
                return new UsbDeviceItem(Fmt.Text(d.Name), details, Fmt.UsbSpeed(d.LinkSpeed), max, warning, d.Status);
            })
            .ToList();
    }

    private static string Join(params string?[] parts) =>
        string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private void RebuildNet()
    {
        ShowLimitedNote = _net is { IncludesAllUsersProcesses: false } || (_net is null && !Services.Backend.Elevation.IsElevated);
        _allEndpoints = (_net?.Endpoints ?? [])
            .OrderBy(e => e.Protocol)
            .ThenBy(e => e.LocalPort)
            .Select(e =>
            {
                var local = Endpoint(e.LocalAddress, e.LocalPort);
                var remote = e.RemoteAddress is null ? Fmt.Missing : Endpoint(e.RemoteAddress, e.RemotePort);
                var listening = e.Protocol == NetProtocol.Udp || string.Equals(e.State, "Listen", StringComparison.OrdinalIgnoreCase);
                var state = e.State ?? Fmt.Missing;
                var pid = e.ProcessId?.ToString(CultureInfo.InvariantCulture) ?? Fmt.Missing;
                var process = Fmt.Text(e.ProcessName);
                var proto = e.Protocol == NetProtocol.Tcp ? "TCP" : "UDP";
                var search = string.Join('\n', proto, local, remote, state, pid, process);
                return new EndpointItem(proto, local, remote, state, pid, process, listening, search);
            })
            .ToList();
        ApplyFilter();
    }

    private static string Endpoint(string address, int? port)
    {
        var host = address.Contains(':') && !address.StartsWith('[') ? $"[{address}]" : address;
        return port is { } p ? $"{host}:{p.ToString(CultureInfo.InvariantCulture)}" : host;
    }

    private void ApplyFilter()
    {
        IEnumerable<EndpointItem> items = _allEndpoints;
        if (ListeningOnly)
        {
            items = items.Where(e => e.IsListening);
        }

        var filter = Filter?.Trim();
        if (!string.IsNullOrEmpty(filter))
        {
            items = items.Where(e => e.SearchText.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        Endpoints = items.ToList();
        EndpointsSummary = L.Format("Ports_EndpointSummary", Endpoints.Count, _allEndpoints.Count);
    }
}
