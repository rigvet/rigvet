using CommunityToolkit.Mvvm.ComponentModel;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Models;

namespace Rigvet.App.ViewModels;

/// <summary>Connected monitors: name, maker, mode, size, connection, HDR, scaling. Loaded once; Refresh re-reads.</summary>
public sealed partial class DisplaysViewModel : PageViewModel
{
    private DisplayReport? _report;

    public DisplaysViewModel(AppServices services) : base(services, PageKind.Displays)
    {
        Section = new ProbeSection(services);
    }

    protected override string TitleKey => "Nav_Displays";

    public override string? Subtitle => L["Disp_Subtitle"];

    public ProbeSection Section { get; }

    [ObservableProperty]
    public partial IReadOnlyList<ReportCard> Cards { get; set; } = [];

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        _report = await RunProbeAsync(Section, c => Services.Backend.Displays.GetAsync(c), cancellationToken);
        Rebuild();
    }

    protected override void Relocalize()
    {
        Section.Relocalize();
        Rebuild();
    }

    private void Rebuild() => Cards = (_report?.Displays ?? []).Select((d, i) => Card(d, i + 1)).ToList();

    internal static ReportCard Card(DisplayInfo d, int index)
    {
        var c = L.Culture;
        var title = d.Name
            ?? (d.Connection == DisplayConnection.Internal ? L["Disp_BuiltIn"] : L.Format("Disp_Unnamed", index));

        var badges = new List<Badge>();
        if (d.IsPrimary)
        {
            badges.Add(new Badge(L["Disp_Primary"]));
        }

        if (d.HdrEnabled == true)
        {
            badges.Add(new Badge(L["Disp_HdrOn"], Tone.Success));
        }

        var manufacturer = d.Manufacturer is { } m && d.ManufacturerId is { } id ? $"{m} ({id})" : d.Manufacturer ?? d.ManufacturerId;
        var resolution = d.Width is { } w && d.Height is { } h ? $"{w.ToString(c)} × {h.ToString(c)}" : Fmt.Missing;
        var refresh = d.RefreshRateHz is { } hz ? L.Format("Unit_HzFormat", hz.ToString("0.##", c)) : Fmt.Missing;
        var size = d.DiagonalInches is { } inches
            ? L.Format("Disp_SizeFormat", inches.ToString("0.0", c), d.WidthCm, d.HeightCm)
            : L["Disp_SizeUnknown"];
        var hdr = (d.HdrSupported, d.HdrEnabled) switch
        {
            (_, true) => L["Disp_HdrSupportedOn"],
            (true, _) => L["Disp_HdrSupportedOff"],
            (false, _) => L["Disp_HdrNo"],
            _ => L["Disp_HdrUnknown"],
        };
        var scaling = d.ScalingPercent is { } pct ? $"{pct.ToString(c)} %" : Fmt.Missing;

        var fields = new List<ReportField>
        {
            new(L["Disp_Manufacturer"], Fmt.Text(manufacturer)),
            new(L["Disp_Resolution"], resolution),
            new(L["Disp_Refresh"], refresh),
            new(L["Disp_Size"], size, d.DiagonalInches is null ? Tone.Muted : Tone.Normal),
            new(L["Disp_Connection"], Connection(d.Connection)),
            new("HDR", hdr, d.HdrSupported is null ? Tone.Muted : Tone.Normal),
            new(L["Disp_Scaling"], scaling),
            new(L["Disp_DeviceName"], Fmt.Text(d.DeviceName)),
        };
        if (d.YearOfManufacture is { } year)
        {
            fields.Add(new ReportField(L["Disp_Year"], year.ToString(c)));
        }

        if (d.ProductCode is { } code)
        {
            fields.Add(new ReportField(L["Disp_ProductCode"], code));
        }

        return new ReportCard(title, fields, badges);
    }

    internal static string Connection(DisplayConnection connection) => connection switch
    {
        DisplayConnection.Vga => "VGA",
        DisplayConnection.SVideo => "S-Video",
        DisplayConnection.Composite => L["Disp_Conn_Composite"],
        DisplayConnection.Component => L["Disp_Conn_Component"],
        DisplayConnection.Dvi => "DVI",
        DisplayConnection.Hdmi => "HDMI",
        DisplayConnection.DisplayPort => "DisplayPort",
        DisplayConnection.UsbCDisplayPort => L["Disp_Conn_UsbC"],
        DisplayConnection.Internal => L["Disp_Conn_Internal"],
        DisplayConnection.Miracast => L["Disp_Conn_Wireless"],
        DisplayConnection.IndirectWired => L["Disp_Conn_Indirect"],
        DisplayConnection.Virtual => L["Disp_Conn_Virtual"],
        DisplayConnection.Other => L["Disp_Conn_Other"],
        _ => L["Disp_Conn_Unknown"],
    };
}
