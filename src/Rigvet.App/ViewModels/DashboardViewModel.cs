using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Rigvet.Core.Reports;

namespace Rigvet.App.ViewModels;

/// <summary>A live metric tile. All strings are display-ready.</summary>
public sealed partial class LiveTile : ObservableObject
{
    public LiveTile(string titleKey) => TitleKey = titleKey;

    public string TitleKey { get; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Value { get; set; } = Fmt.Missing;

    [ObservableProperty]
    public partial string Caption { get; set; } = string.Empty;

    /// <summary>0–100 for the bar, or null to hide it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBar))]
    public partial double? Bar { get; set; }

    public bool HasBar => Bar is not null;
}

/// <summary>
/// Live tiles polled every 2 s (only while the dashboard is visible and the window is not minimized)
/// plus a one-shot summary of the other reports.
/// </summary>
public sealed partial class DashboardViewModel : PageViewModel
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private readonly DispatcherTimer _timer;
    private bool _sampling;
    private LiveMetrics? _last;

    private CpuReport? _cpu;
    private GpuReport? _gpu;
    private MemoryReport? _memory;
    private DiskReport? _disks;
    private BatteryReport? _battery;
    private bool _summaryLoaded;

    public DashboardViewModel(AppServices services) : base(services, PageKind.Dashboard)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = PollInterval };
        _timer.Tick += OnTick;
        Tiles = [CpuTile, MemoryTile, BatteryTile, UptimeTile];
        RelocalizeTiles();
        UpdateElevationText();
    }

    protected override string TitleKey => "Dashboard_Title";

    public LiveTile CpuTile { get; } = new("Dashboard_CpuLoad");
    public LiveTile MemoryTile { get; } = new("Dashboard_Memory");
    public LiveTile BatteryTile { get; } = new("Dashboard_Battery");
    public LiveTile UptimeTile { get; } = new("Dashboard_Uptime");
    public IReadOnlyList<LiveTile> Tiles { get; }

    /// <summary>Whether the live timer is running (for tests and diagnostics).</summary>
    public bool IsPolling => _timer.IsEnabled;

    [ObservableProperty]
    public partial IReadOnlyList<ReportCard> SummaryCards { get; set; } = [];

    [ObservableProperty]
    public partial bool IsSummaryLoading { get; set; }

    public bool IsElevated => Services.Backend.Elevation.IsElevated;
    /// <summary>The store edition never elevates, so it doesn't point at administrator rights.</summary>
    public bool ShowElevationBanner => !IsElevated && Services.Edition.AllowsElevation();
    public bool CanRestartElevated => !IsElevated && Services.Backend.Elevation.CanRestartElevated;

    [ObservableProperty]
    public partial string ElevationText { get; set; } = string.Empty;

    public string SystemLine => $"{Services.Backend.OsName} · {Services.Backend.OsVersion} · Rigvet {AppServices.AppVersion}";

    public override IReadOnlyList<ExportOption> ExportOptions =>
    [
        new(L.Format("Dashboard_ExportFull", "HTML"), () => ExportFullAsync(ExportFormat.Html)),
        new(L.Format("Dashboard_ExportFull", "JSON"), () => ExportFullAsync(ExportFormat.Json)),
    ];

    [RelayCommand]
    private void RestartElevated() => Services.RestartElevated();

    private async Task ExportFullAsync(ExportFormat format)
    {
        FullSystemReport? report = null;
        IsBusy = true;
        try
        {
            report = await ReportExporter.CollectAsync(Services.Backend, AppServices.AppVersion);
        }
        catch (Exception ex)
        {
            ShowNotice(L.Format("Export_Failed", ex.Message), isError: true);
        }
        finally
        {
            IsBusy = false;
        }

        if (report is not null)
        {
            await SaveAsync("system", format, () =>
                format == ExportFormat.Json ? ReportExporter.ToJson(report) : ReportExporter.ToHtml(report, Services.ReportOptions()));
        }
    }

    protected override void OnActiveChanged(bool active)
    {
        if (active)
        {
            if (!_timer.IsEnabled)
            {
                _timer.Start();
                _ = SampleAsync();
            }
        }
        else
        {
            _timer.Stop();
        }

        OnPropertyChanged(nameof(IsPolling));
    }

    private void OnTick(object? sender, EventArgs e) => _ = SampleAsync();

    private async Task SampleAsync()
    {
        if (_sampling)
        {
            return;
        }

        _sampling = true;
        try
        {
            _last = await Services.Backend.Live.SampleAsync();
            ApplyLive();
        }
        catch (Exception)
        {
            // A failed sample keeps the previous values; the next tick tries again.
        }
        finally
        {
            _sampling = false;
        }
    }

    private void ApplyLive()
    {
        var m = _last;
        if (m is null)
        {
            return;
        }

        CpuTile.Value = Fmt.Percent(m.CpuLoadPercent);
        CpuTile.Bar = m.CpuLoadPercent is { } cpu ? Math.Clamp(cpu, 0, 100) : null;
        CpuTile.Caption = _cpu?.Processors.FirstOrDefault()?.Name ?? string.Empty;

        if (m.MemoryUsedBytes is { } used && m.MemoryTotalBytes is { } total && total > 0)
        {
            MemoryTile.Value = Fmt.Percent(used * 100.0 / total);
            MemoryTile.Bar = Math.Clamp(used * 100.0 / total, 0, 100);
            MemoryTile.Caption = L.Format("Dashboard_MemoryCaption", Fmt.Bytes(used), Fmt.Bytes(total));
        }
        else
        {
            MemoryTile.Value = Fmt.Missing;
            MemoryTile.Bar = null;
            MemoryTile.Caption = string.Empty;
        }

        if (m.BatteryChargePercent is { } charge)
        {
            BatteryTile.Value = Fmt.Percent(charge);
            BatteryTile.Bar = Math.Clamp(charge, 0, 100);
            BatteryTile.Caption = m.IsOnAcPower switch
            {
                true => L["Battery_OnAc"],
                false => L["Battery_OnBattery"],
                null => string.Empty,
            };
        }
        else
        {
            BatteryTile.Value = Fmt.Missing;
            BatteryTile.Bar = null;
            BatteryTile.Caption = m.IsOnAcPower == true ? L["Dashboard_NoBatteryAc"] : L["Dashboard_NoBattery"];
        }

        UptimeTile.Value = Fmt.Duration(m.Uptime);
        UptimeTile.Caption = L["Dashboard_UptimeCaption"];
    }

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        IsSummaryLoading = !_summaryLoaded;
        var backend = Services.Backend;
        var cpu = Safe(backend.Cpu.GetAsync(cancellationToken));
        var gpu = Safe(backend.Gpu.GetAsync(cancellationToken));
        var mem = Safe(backend.Memory.GetAsync(cancellationToken));
        var disks = Safe(backend.Disks.GetAsync(cancellationToken));
        var battery = Safe(backend.Battery.GetAsync(cancellationToken));

        _cpu = (await cpu)?.Data;
        _gpu = (await gpu)?.Data;
        _memory = (await mem)?.Data;
        _disks = (await disks)?.Data;
        _battery = (await battery)?.Data;
        cancellationToken.ThrowIfCancellationRequested();

        _summaryLoaded = true;
        IsSummaryLoading = false;
        BuildSummary();
        ApplyLive();
    }

    private static async Task<ProbeResult<T>?> Safe<T>(Task<ProbeResult<T>> task) where T : class
    {
        try
        {
            var r = await task;
            return r.IsOk ? r : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void BuildSummary()
    {
        static ReportField F(string key, string value, Tone tone = Tone.Normal) => new(L[key], value, tone);
        var na = L["Dashboard_NotAvailable"];

        var cards = new List<ReportCard>();

        var cpu = _cpu?.Processors.FirstOrDefault();
        cards.Add(new ReportCard(L["Dashboard_CpuCard"],
        [
            F("Dashboard_Model", cpu is null ? na : Fmt.Text(cpu.Name)),
            F("Cpu_Cores", cpu is null ? Fmt.Missing : $"{Fmt.Number(cpu.PhysicalCores)} / {Fmt.Number(cpu.LogicalProcessors)}"),
        ]));

        var gpus = _gpu?.Adapters ?? [];
        cards.Add(new ReportCard(L["Dashboard_GpuCard"],
            gpus.Count == 0
                ? [F("Dashboard_Model", na)]
                : gpus.Select(g => new ReportField(L["Dashboard_Model"], $"{Fmt.Text(g.Name)}{(g.VramBytes is { } v ? $" · {Fmt.Bytes(v)}" : string.Empty)}")).ToList()));

        cards.Add(new ReportCard(L["Dashboard_MemoryCard"],
        [
            F("Memory_Total", _memory is null ? na : Fmt.Bytes(_memory.TotalBytes)),
            F("Memory_Slots", _memory is null ? Fmt.Missing : L.Format("Memory_ModulesFormat", _memory.Modules.Count)),
        ]));

        var disks = _disks?.Disks ?? [];
        var unhealthy = disks.Where(d => d.HealthStatus is { } s && !s.Equals("Healthy", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(s)).ToList();
        cards.Add(new ReportCard(L["Dashboard_StorageCard"],
        [
            F("Dashboard_Disks", _disks is null ? na : L.Format("Storage_DiskCount", disks.Count)),
            F("Dashboard_TotalCapacity", _disks is null ? Fmt.Missing : Fmt.Bytes(disks.Sum(d => d.SizeBytes))),
            F("Dashboard_DiskHealth",
                _disks is null ? Fmt.Missing : unhealthy.Count == 0 ? L["Dashboard_AllDisksOk"] : string.Join(", ", unhealthy.Select(d => $"{d.Model} ({d.HealthStatus})")),
                _disks is null ? Tone.Normal : unhealthy.Count == 0 ? Tone.Success : Tone.Danger),
        ]));

        var bat = _battery?.Batteries.FirstOrDefault();
        var health = bat?.HealthPercent;
        cards.Add(new ReportCard(L["Dashboard_BatteryCard"],
        [
            F("Battery_Health", bat is null ? L["Dashboard_NoBattery"] : Fmt.Percent(health, 1),
                health switch { null => Tone.Normal, >= 80 => Tone.Success, >= 60 => Tone.Warning, _ => Tone.Danger }),
            F("Battery_CycleCount", Fmt.Number(bat?.CycleCount)),
        ]));

        SummaryCards = cards;
    }

    private void RelocalizeTiles()
    {
        foreach (var t in Tiles)
        {
            t.Title = L[t.TitleKey];
        }
    }

    private void UpdateElevationText() =>
        ElevationText = IsElevated ? L["Dashboard_Elevated"] : L["Dashboard_NotElevated"];

    protected override void Relocalize()
    {
        RelocalizeTiles();
        UpdateElevationText();
        OnPropertyChanged(nameof(ExportOptions));
        if (_summaryLoaded)
        {
            BuildSummary();
        }

        ApplyLive();
    }

    protected override void DisposeCore()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}
