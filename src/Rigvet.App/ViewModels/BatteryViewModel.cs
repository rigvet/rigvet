using CommunityToolkit.Mvvm.ComponentModel;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Models;
using Rigvet.Core.Reports;

namespace Rigvet.App.ViewModels;

/// <summary>Battery page: the battery cards plus capacity history and recent drain from the Windows battery report.</summary>
public sealed partial class BatteryViewModel : ProbeCardsPageViewModel<BatteryReport>
{
    public BatteryViewModel(AppServices services)
        : base(services, PageKind.Battery, () => services.Backend.Battery, ReportSchemas.Battery)
    {
        HistorySection = new ProbeSection(services);
    }

    protected override string TitleKey => "Battery_Title";

    public ProbeSection HistorySection { get; }

    private BatteryHistoryReport? _history;

    [ObservableProperty]
    public partial IReadOnlyList<CapacityBar> CapacityBars { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDrain))]
    public partial string? DrainRate { get; set; }

    [ObservableProperty]
    public partial string? DrainDetail { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCapacityBars))]
    public partial string? HistoryNote { get; set; }

    public bool HasDrain => DrainRate is not null;
    public bool HasCapacityBars => CapacityBars.Count > 0;

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        // powercfg takes a few seconds: run it alongside the battery cards.
        var history = RunProbeAsync(HistorySection, ct => Services.Backend.BatteryHistory.GetAsync(ct), cancellationToken);
        await base.LoadAsync(cancellationToken);
        _history = await history;
        BuildHistory();
    }

    protected override void Rebuild()
    {
        base.Rebuild();
        BuildHistory();
    }

    private void BuildHistory()
    {
        var h = _history;
        if (h is null)
        {
            CapacityBars = [];
            DrainRate = DrainDetail = HistoryNote = null;
            OnPropertyChanged(nameof(HasCapacityBars));
            return;
        }

        var c = Localizer.Instance.Culture;
        CapacityBars = h.CapacityHistory
            .OrderByDescending(p => p.Start)
            .Select(p =>
            {
                var pct = p.HealthPercent;
                return new CapacityBar(
                    $"{p.Start.LocalDateTime.ToString("d", c)} - {p.End.LocalDateTime.ToString("d", c)}",
                    Math.Clamp(pct ?? 0, 0, 100),
                    $"{Fmt.MWh(p.FullChargeCapacityMWh)} ({Fmt.Percent(pct, 0)})",
                    pct is < 80);
            })
            .ToList();
        OnPropertyChanged(nameof(HasCapacityBars));
        HistoryNote = h.CapacityHistory.Count == 0 ? L["BatHist_NoHistory"] : L["BatHist_CapacityNote"];

        if (h.Drain is { } d)
        {
            var watts = (d.AverageMilliwatts / 1000).ToString("N1", c);
            DrainRate = d.PercentPerHour is { } pph
                ? L.Format("BatHist_DrainRate", watts, pph.ToString("N1", c))
                : L.Format("BatHist_DrainRateNoPercent", watts);
            DrainDetail = L.Format("BatHist_DrainDetail", Fmt.Duration(TimeSpan.FromHours(d.Hours)), Fmt.Date(d.Since), Fmt.MWh(d.EnergyUsedMWh));
        }
        else
        {
            DrainRate = null;
            DrainDetail = L["BatHist_NoDrain"];
        }
    }

    protected override IReadOnlyList<ReportCard> BuildCards(BatteryReport data)
    {
        if (data.Batteries.Count == 0)
        {
            return [new ReportCard(L["Battery_NoneTitle"], [], Note: L["Battery_NoneText"])];
        }

        return data.Batteries.Select(b =>
        {
            var health = b.HealthPercent;
            var healthTone = health switch
            {
                null => Tone.Normal,
                >= 80 => Tone.Success,
                >= 60 => Tone.Warning,
                _ => Tone.Danger,
            };

            var badges = new List<Badge>();
            if (b.IsOnAcPower == true)
            {
                badges.Add(new Badge(L["Battery_OnAc"]));
            }

            if (b.IsCharging == true)
            {
                badges.Add(new Badge(L["Battery_Charging"], Tone.Success));
            }

            return new ReportCard(Fmt.Text(b.Name),
            [
                F("Battery_Charge", Fmt.Percent(b.ChargePercent)),
                F("Battery_Health", Fmt.Percent(health, 1), healthTone),
                F("Battery_DesignCapacity", Fmt.MWh(b.DesignCapacityMWh)),
                F("Battery_FullChargeCapacity", Fmt.MWh(b.FullChargeCapacityMWh)),
                F("Battery_CycleCount", Fmt.Number(b.CycleCount)),
                F("Battery_Chemistry", Fmt.Text(b.Chemistry)),
                F("Common_Manufacturer", Fmt.Text(b.Manufacturer)),
                F("Common_SerialNumber", Fmt.Text(b.SerialNumber)),
                F("Battery_PowerSource", b.IsOnAcPower switch { true => L["Battery_OnAc"], false => L["Battery_OnBattery"], null => Fmt.Missing }),
            ], badges, Note: L["Battery_HealthNote"]);
        }).ToList();
    }
}

/// <summary>One history period: full-charge capacity as a share of design capacity.</summary>
public sealed record CapacityBar(string Period, double Percent, string Value, bool IsLow);
