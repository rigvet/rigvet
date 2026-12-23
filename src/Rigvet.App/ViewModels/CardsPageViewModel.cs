using CommunityToolkit.Mvvm.ComponentModel;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Rigvet.Core.Reports;

namespace Rigvet.App.ViewModels;

/// <summary>A page that shows one probe's report as a grid of cards (Battery, CPU, GPU, Memory).</summary>
public abstract partial class CardsPageViewModel : PageViewModel
{
    protected CardsPageViewModel(AppServices services, PageKind kind) : base(services, kind)
    {
        Section = new ProbeSection(services);
    }

    public ProbeSection Section { get; }

    [ObservableProperty]
    public partial IReadOnlyList<ReportCard> Cards { get; set; } = [];

    /// <summary>Buttons above the cards that open the OS's own tools (Settings pages); empty hides the row.</summary>
    public virtual IReadOnlyList<PageAction> Actions => [];

    public bool HasActions => Actions.Count > 0;

    /// <summary>Optional informational note shown under the cards (e.g. "temperatures not available").</summary>
    public virtual string? InfoNote => null;

    public bool HasInfoNote => !string.IsNullOrWhiteSpace(InfoNote);

    protected override void Relocalize()
    {
        Section.Relocalize();
        OnPropertyChanged(nameof(InfoNote));
        OnPropertyChanged(nameof(ExportOptions));
        OnPropertyChanged(nameof(Actions));
        Rebuild();
    }

    protected abstract void Rebuild();
}

/// <summary>Cards page backed by a single <see cref="IProbe{T}"/>.</summary>
public abstract class ProbeCardsPageViewModel<T> : CardsPageViewModel where T : class
{
    private readonly Func<IProbe<T>> _probe;
    private readonly string _schema;

    protected ProbeCardsPageViewModel(AppServices services, PageKind kind, Func<IProbe<T>> probe, string schema) : base(services, kind)
    {
        _probe = probe;
        _schema = schema;
    }

    protected T? Data { get; private set; }

    public override IReadOnlyList<ExportOption> ExportOptions =>
    [
        JsonOption("Export_AsFormat", () => ExportReportAsync(_schema, Data, ExportFormat.Json)),
        HtmlOption("Export_AsFormat", () => ExportReportAsync(_schema, Data, ExportFormat.Html)),
    ];

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        Data = await RunProbeAsync(Section, ct => _probe().GetAsync(ct), cancellationToken);
        Rebuild();
    }

    protected override void Rebuild() => Cards = Data is null ? [] : BuildCards(Data);

    protected abstract IReadOnlyList<ReportCard> BuildCards(T data);

    protected static ReportField F(string labelKey, string value, Tone tone = Tone.Normal) => new(L[labelKey], value, tone);
}

public sealed class CpuViewModel(AppServices services)
    : ProbeCardsPageViewModel<CpuReport>(services, PageKind.Cpu, () => services.Backend.Cpu, ReportSchemas.Cpu)
{
    protected override string TitleKey => "Cpu_Title";

    public override string? InfoNote => Services.Backend.OsName == "Windows" ? L["Common_NoTemperatures"] : null;

    protected override IReadOnlyList<ReportCard> BuildCards(CpuReport data) =>
        data.Processors.Select(p =>
        {
            var perfTone = p.PerformancePercent is { } perf && p.LoadPercent is > 50 && perf < 70 ? Tone.Warning : Tone.Normal;
            return new ReportCard(Fmt.Text(p.Name),
            [
                F("Common_Manufacturer", Fmt.Text(p.Manufacturer)),
                F("Cpu_Architecture", Fmt.Text(p.Architecture)),
                F("Cpu_Cores", Fmt.Number(p.PhysicalCores)),
                F("Cpu_LogicalProcessors", Fmt.Number(p.LogicalProcessors)),
                F("Cpu_BaseClock", Fmt.MHz(p.BaseClockMHz)),
                F("Cpu_CurrentClock", Fmt.MHz(p.CurrentClockMHz)),
                F("Cpu_Load", Fmt.Percent(p.LoadPercent)),
                F("Cpu_Performance", Fmt.Percent(p.PerformancePercent), perfTone),
                F("Cpu_L2Cache", Fmt.Bytes(p.L2CacheBytes)),
                F("Cpu_L3Cache", Fmt.Bytes(p.L3CacheBytes)),
                F("Cpu_Socket", Fmt.Text(p.Socket)),
                F("Cpu_Virtualization", p.VirtualizationEnabled switch { true => L["Common_Enabled"], false => L["Common_Disabled"], null => Fmt.Missing }),
            ], Note: L["Cpu_PerformanceNote"]);
        }).ToList();
}

public sealed class GpuViewModel(AppServices services)
    : ProbeCardsPageViewModel<GpuReport>(services, PageKind.Gpu, () => services.Backend.Gpu, ReportSchemas.Gpu)
{
    protected override string TitleKey => "Gpu_Title";

    public override string? Subtitle => L["Gpu_Subtitle"];

    public override string? InfoNote => Services.Backend.OsName == "Windows" ? L["Common_NoTemperatures"] : null;

    protected override IReadOnlyList<ReportCard> BuildCards(GpuReport data) =>
        data.Adapters.Select(g =>
        {
            var resetsTone = g.DriverResetsLast30Days switch
            {
                null or 0 => Tone.Normal,
                < 3 => Tone.Warning,
                _ => Tone.Danger,
            };
            return new ReportCard(Fmt.Text(g.Name),
            [
                F("Gpu_Vendor", Fmt.Text(g.Vendor)),
                F("Gpu_Vram", Fmt.Bytes(g.VramBytes)),
                F("Gpu_DriverVersion", Fmt.Text(g.DriverVersion)),
                F("Gpu_DriverDate", Fmt.Date(g.DriverDate)),
                F("Gpu_Resolution", Fmt.Resolution(g.HorizontalResolution, g.VerticalResolution, g.RefreshRateHz)),
                F("Gpu_Load", Fmt.Percent(g.LoadPercent)),
                F("Gpu_DriverResets", Fmt.Number(g.DriverResetsLast30Days), resetsTone),
                F("Common_Status", Fmt.Text(g.Status)),
            ], Note: L["Gpu_ResetsNote"]);
        }).ToList();
}

public sealed class MemoryViewModel(AppServices services)
    : ProbeCardsPageViewModel<MemoryReport>(services, PageKind.Memory, () => services.Backend.Memory, ReportSchemas.Memory)
{
    protected override string TitleKey => "Memory_Title";

    protected override IReadOnlyList<ReportCard> BuildCards(MemoryReport data)
    {
        var used = data.AvailableBytes is { } avail ? data.TotalBytes - avail : (long?)null;
        var cards = new List<ReportCard>
        {
            new(L["Memory_Summary"],
            [
                F("Memory_Total", Fmt.Bytes(data.TotalBytes)),
                F("Memory_Available", Fmt.Bytes(data.AvailableBytes)),
                F("Memory_InUse", used is { } u && data.TotalBytes > 0 ? $"{Fmt.Bytes(u)} ({Fmt.Percent(u * 100.0 / data.TotalBytes)})" : Fmt.Missing),
                F("Memory_Slots", data.SlotsTotal is { } slots
                    ? L.Format("Memory_SlotsUsedFormat", data.Modules.Count, slots)
                    : L.Format("Memory_ModulesFormat", data.Modules.Count)),
            ]),
        };

        foreach (var m in data.Modules)
        {
            var slowTone = m.SpeedMTs is { } rated && m.ConfiguredSpeedMTs is { } actual && actual < rated ? Tone.Warning : Tone.Normal;
            cards.Add(new ReportCard(
                $"{Fmt.Text(m.Slot ?? m.BankLabel)} · {Fmt.Bytes(m.CapacityBytes)}",
                [
                    F("Common_Manufacturer", Fmt.Text(m.Manufacturer)),
                    F("Memory_PartNumber", Fmt.Text(m.PartNumber)),
                    F("Common_SerialNumber", Fmt.Text(m.SerialNumber)),
                    F("Memory_Type", Fmt.Text(m.MemoryType)),
                    F("Memory_FormFactor", Fmt.Text(m.FormFactor)),
                    F("Memory_RatedSpeed", Fmt.MTs(m.SpeedMTs)),
                    F("Memory_ConfiguredSpeed", Fmt.MTs(m.ConfiguredSpeedMTs), slowTone),
                    F("Memory_Bank", Fmt.Text(m.BankLabel)),
                ],
                Note: slowTone == Tone.Warning ? L["Memory_SlowerNote"] : null));
        }

        return cards;
    }
}
