using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Rigvet.App.Services;
using Rigvet.Core.Models;

namespace Rigvet.App.ViewModels;

/// <summary>One sensor row: name, where the value comes from, the value and a normal/warm/hot badge.</summary>
public sealed record SensorItem(string Name, string Source, string Value, Badge? Level, string? LevelHint)
{
    public bool HasLevel => Level is not null;
}

public sealed record SensorGroup(string Title, IReadOnlyList<SensorItem> Items);

/// <summary>An honest "not available" line for a sensor group (CPU package, GPU, fans, ...).</summary>
public sealed record SensorNote(string Text, bool NeedsElevation);

/// <summary>
/// Temperatures and fans where Windows exposes them. The sensor probe is polled every 2 s while the page is visible;
/// drive temperatures (SMART) are read on load, on Refresh and every 30 s.
/// </summary>
public sealed partial class TemperaturesViewModel : PageViewModel
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private const int DriveEveryTicks = 15;

    private readonly DispatcherTimer _timer;
    private SensorReport? _sensors;
    private IReadOnlyList<TemperatureReading> _drives = [];
    private SensorGap? _driveGap;
    private bool _sampling;
    private int _ticks;

    public TemperaturesViewModel(AppServices services) : base(services, PageKind.Temperatures)
    {
        Section = new ProbeSection(services);
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = PollInterval };
        _timer.Tick += OnTick;
    }

    protected override string TitleKey => "Nav_Temperatures";

    public override string? Subtitle => L["Temp_Subtitle"];

    public ProbeSection Section { get; }

    public bool IsPolling => _timer.IsEnabled;

    [ObservableProperty]
    public partial IReadOnlyList<SensorGroup> Groups { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<SensorNote> Notes { get; set; } = [];

    [ObservableProperty]
    public partial bool HasNotes { get; set; }

    [ObservableProperty]
    public partial bool HasZones { get; set; }

    [ObservableProperty]
    public partial bool ShowRestartElevated { get; set; }

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        await Task.WhenAll(LoadDrivesAsync(cancellationToken), SampleAsync(cancellationToken, showLoading: true));
    }

    protected override void OnActiveChanged(bool active)
    {
        if (active)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }

        OnPropertyChanged(nameof(IsPolling));
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (++_ticks % DriveEveryTicks == 0)
        {
            _ = LoadDrivesAsync(CancellationToken.None);
        }

        _ = SampleAsync(CancellationToken.None, showLoading: false);
    }

    private async Task SampleAsync(CancellationToken ct, bool showLoading)
    {
        if (_sampling && !showLoading)
        {
            return;
        }

        _sampling = true;
        try
        {
            if (showLoading)
            {
                _sensors = await RunProbeAsync(Section, c => Services.Backend.Sensors.GetAsync(c), ct);
            }
            else
            {
                // Background ticks keep the last good values on a transient failure.
                var r = await Services.Backend.Sensors.GetAsync(ct);
                if (r.IsOk && r.Data is not null)
                {
                    _sensors = r.Data;
                    Section.Set(r);
                }
            }

            Rebuild();
        }
        catch (Exception) when (!showLoading)
        {
            // A failed tick keeps the previous values; the next one tries again.
        }
        finally
        {
            _sampling = false;
        }
    }

    private async Task LoadDrivesAsync(CancellationToken ct)
    {
        try
        {
            var r = await Services.Backend.Smart.GetAsync(ct);
            _drives = r.IsOk ? SensorMath.FromSmart(r.Data) : [];
            _driveGap = r.Status == ProbeStatus.NeedsElevation
                ? new SensorGap(SensorKind.Drive, SensorGapReason.NeedsElevation, r.Message)
                : new SensorGap(SensorKind.Drive, SensorGapReason.NotExposed, r.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _drives = [];
            _driveGap = new SensorGap(SensorKind.Drive, SensorGapReason.NotExposed, ex.Message);
        }

        Rebuild();
    }

    protected override void Relocalize()
    {
        Section.Relocalize();
        Rebuild();
    }

    protected override void DisposeCore()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
    }

    private void Rebuild()
    {
        if (_sensors is null)
        {
            Groups = [];
            Notes = [];
            HasNotes = false;
            HasZones = false;
            ShowRestartElevated = false;
            return;
        }

        var report = SensorMath.WithDrives(_sensors, _drives, _driveGap);
        var groups = new List<SensorGroup>();
        AddGroup(groups, "Temp_GroupGpu", report.Temperatures.Where(t => t.Kind == SensorKind.Gpu));
        AddGroup(groups, "Temp_GroupDrives", report.Temperatures.Where(t => t.Kind == SensorKind.Drive));
        AddGroup(groups, "Temp_GroupZones", report.Temperatures.Where(t => t.Kind == SensorKind.ThermalZone));
        AddGroup(groups, "Temp_GroupCpu", report.Temperatures.Where(t => t.Kind == SensorKind.Cpu));
        if (report.Fans.Count > 0)
        {
            groups.Add(new SensorGroup(L["Temp_GroupFans"], report.Fans.Select(FanItem).ToList()));
        }

        Groups = groups;
        HasZones = report.Temperatures.Any(t => t.Kind == SensorKind.ThermalZone);
        Notes = report.Gaps
            .OrderBy(g => g.Kind)
            .Select(g => new SensorNote(GapText(g), g.Reason == SensorGapReason.NeedsElevation))
            .ToList();
        HasNotes = Notes.Count > 0;
        ShowRestartElevated = Notes.Any(n => n.NeedsElevation)
            && !Services.Backend.Elevation.IsElevated && Services.Backend.Elevation.CanRestartElevated;
    }

    private static void AddGroup(List<SensorGroup> groups, string titleKey, IEnumerable<TemperatureReading> readings)
    {
        var items = readings.Select(TempItem).ToList();
        if (items.Count > 0)
        {
            groups.Add(new SensorGroup(L[titleKey], items));
        }
    }

    private static SensorItem TempItem(TemperatureReading t)
    {
        var name = t.Kind == SensorKind.ThermalZone ? L.Format("Temp_ZoneName", t.Name) : t.Name;
        var (warm, hot) = TemperatureThresholds.For(t.Kind);
        var badge = t.Level switch
        {
            TemperatureLevel.Hot => new Badge(L["Temp_LevelHot"], Tone.Danger),
            TemperatureLevel.Warm => new Badge(L["Temp_LevelWarm"], Tone.Warning),
            _ => new Badge(L["Temp_LevelNormal"], Tone.Success),
        };
        var hint = L.Format("Temp_Thresholds", Deg(warm), Deg(hot));
        return new SensorItem(name, SourceText(t.Source), Deg(t.Celsius) + " °C", badge, hint);
    }

    private static SensorItem FanItem(FanReading f) =>
        new(f.Name,
            SourceText(SensorSource.Win32Fan),
            f.TargetRpm is { } rpm ? L.Format("Temp_FanTarget", rpm.ToString("N0", L.Culture)) : L["Temp_FanNoSpeed"],
            null,
            null);

    private static string Deg(double value) => value.ToString("0.0", L.Culture);

    private static string SourceText(SensorSource source) => source switch
    {
        SensorSource.ThermalZoneCounter => L["Temp_SourceZoneCounter"],
        SensorSource.AcpiThermalZone => L["Temp_SourceAcpi"],
        SensorSource.Smart => L["Temp_SourceSmart"],
        SensorSource.GpuDriver => L["Temp_SourceGpu"],
        SensorSource.Win32Fan => "Win32_Fan",
        _ => source.ToString(),
    };

    private static string GapText(SensorGap gap) => (gap.Kind, gap.Reason) switch
    {
        (SensorKind.Cpu, _) => L["Temp_GapCpu"],
        (SensorKind.Gpu, _) => L["Temp_GapGpu"],
        (SensorKind.Fan, _) => L["Temp_GapFan"],
        (SensorKind.ThermalZone, SensorGapReason.NeedsElevation) => L["Temp_GapZoneElevated"],
        (SensorKind.ThermalZone, _) => L["Temp_GapZone"],
        (SensorKind.Drive, SensorGapReason.NeedsElevation) => L["Temp_GapDriveElevated"],
        (SensorKind.Drive, _) => L["Temp_GapDrive"],
        _ => gap.Kind.ToString(),
    };
}
