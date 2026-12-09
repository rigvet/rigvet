using CommunityToolkit.Mvvm.ComponentModel;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Models;
using Rigvet.Core.Reports;

namespace Rigvet.App.ViewModels;

public sealed record VolumeItem(string Name, string FileSystem, string Usage, double UsedPercent, bool HasUsage, bool IsNearlyFull);

public sealed record DiskItem(string Title, IReadOnlyList<Badge> Badges, IReadOnlyList<ReportField> Fields, IReadOnlyList<VolumeItem> Volumes)
{
    public bool HasVolumes => Volumes.Count > 0;
    public bool HasBadges => Badges.Count > 0;
}

public sealed record SmartAttributeItem(string Id, string Name, string Value, string Worst, string Threshold, string Raw, bool FailingNow);

public sealed record HealthItem(
    string Title,
    string Verdict,
    Tone VerdictTone,
    IReadOnlyList<ReportField> Fields,
    string? Note,
    IReadOnlyList<SmartAttributeItem> Attributes,
    string AttributesHeader)
{
    public bool IsHealthy => VerdictTone == Tone.Success;
    public bool IsWarning => VerdictTone == Tone.Warning;
    public bool IsDanger => VerdictTone == Tone.Danger;
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);
    public bool HasAttributes => Attributes.Count > 0;
    public bool HasFields => Fields.Count > 0;
}

/// <summary>Disk inventory (<c>IDiskProbe</c>) plus storage health (<c>ISmartProbe</c>).</summary>
public sealed partial class StorageViewModel : PageViewModel
{
    private DiskReport? _disks;
    private SmartReport? _smart;

    public StorageViewModel(AppServices services) : base(services, PageKind.Storage)
    {
        DisksSection = new ProbeSection(services);
        HealthSection = new ProbeSection(services);
    }

    protected override string TitleKey => "Storage_Title";

    public ProbeSection DisksSection { get; }
    public ProbeSection HealthSection { get; }

    [ObservableProperty]
    public partial IReadOnlyList<DiskItem> Disks { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<HealthItem> Health { get; set; } = [];

    [ObservableProperty]
    public partial string DisksHeader { get; set; } = string.Empty;

    public override IReadOnlyList<ExportOption> ExportOptions =>
    [
        new(L.Format("Storage_ExportDisks", "JSON"), () => ExportReportAsync(ReportSchemas.Disks, _disks, ExportFormat.Json)),
        new(L.Format("Storage_ExportDisks", "HTML"), () => ExportReportAsync(ReportSchemas.Disks, _disks, ExportFormat.Html)),
        new(L.Format("Storage_ExportSmart", "JSON"), () => ExportReportAsync(ReportSchemas.Smart, _smart, ExportFormat.Json)),
        new(L.Format("Storage_ExportSmart", "HTML"), () => ExportReportAsync(ReportSchemas.Smart, _smart, ExportFormat.Html)),
    ];

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        // Inventory is fast; SMART may take a few seconds (smartctl), so show disks as soon as they arrive.
        var disksTask = RunProbeAsync(DisksSection, ct => Services.Backend.Disks.GetAsync(ct), cancellationToken);
        var smartTask = RunProbeAsync(HealthSection, ct => Services.Backend.Smart.GetAsync(ct), cancellationToken);

        _disks = await disksTask;
        RebuildDisks();
        _smart = await smartTask;
        RebuildHealth();
    }

    protected override void Relocalize()
    {
        DisksSection.Relocalize();
        HealthSection.Relocalize();
        OnPropertyChanged(nameof(ExportOptions));
        RebuildDisks();
        RebuildHealth();
    }

    private static ReportField F(string key, string value, Tone tone = Tone.Normal) => new(L[key], value, tone);

    private void RebuildDisks()
    {
        var disks = _disks?.Disks ?? [];
        DisksHeader = L.Format("Storage_DiskCount", disks.Count);
        Disks = disks.OrderBy(d => d.Number).Select(BuildDisk).ToList();
    }

    private static DiskItem BuildDisk(DiskInfo d)
    {
        var badges = new List<Badge> { new(Fmt.Bus(d.BusType)), new(Fmt.Media(d.MediaType)) };
        if (d.IsSystem)
        {
            badges.Add(new Badge(L["Storage_BadgeSystem"], Tone.Warning));
        }

        if (d.IsBoot)
        {
            badges.Add(new Badge(L["Storage_BadgeBoot"], Tone.Warning));
        }

        if (d.IsRemovable)
        {
            badges.Add(new Badge(L["Storage_BadgeRemovable"]));
        }

        if (d.IsOffline)
        {
            badges.Add(new Badge(L["Storage_BadgeOffline"], Tone.Muted));
        }

        if (d.IsReadOnly)
        {
            badges.Add(new Badge(L["Storage_BadgeReadOnly"], Tone.Muted));
        }

        var healthTone = d.HealthStatus?.Trim().ToLowerInvariant() switch
        {
            null or "" => Tone.Normal,
            "healthy" => Tone.Success,
            "warning" => Tone.Warning,
            "unhealthy" => Tone.Danger,
            _ => Tone.Normal,
        };

        var fields = new List<ReportField>
        {
            F("Storage_DiskNumber", d.Number.ToString(Localizer.Instance.Culture)),
            F("Storage_Size", Fmt.Bytes(d.SizeBytes)),
            F("Common_SerialNumber", Fmt.Text(d.SerialNumber)),
            F("Storage_Firmware", Fmt.Text(d.FirmwareVersion)),
            F("Storage_PartitionStyle", Fmt.Text(d.PartitionStyle)),
            F("Storage_OsHealthStatus", healthTone switch
            {
                Tone.Success => L["Health_Healthy"],
                Tone.Warning => L["Health_Warning"],
                Tone.Danger => L["Health_Unhealthy"],
                _ => Fmt.Text(d.HealthStatus),
            }, healthTone),
        };

        var volumes = d.Volumes.Select(v =>
        {
            var name = !string.IsNullOrWhiteSpace(v.DriveLetter)
                ? $"{v.DriveLetter.TrimEnd(':', '\\')}:" + (string.IsNullOrWhiteSpace(v.Label) ? string.Empty : $" {v.Label}")
                : Fmt.Text(v.Label is { Length: > 0 } ? v.Label : L["Storage_NoLetter"]);
            var hasUsage = v.SizeBytes is > 0 && v.FreeBytes is >= 0;
            var usedPercent = hasUsage ? Math.Clamp((v.SizeBytes!.Value - v.FreeBytes!.Value) * 100.0 / v.SizeBytes.Value, 0, 100) : 0;
            var usage = hasUsage
                ? L.Format("Storage_VolumeUsage", Fmt.Bytes(v.FreeBytes), Fmt.Bytes(v.SizeBytes))
                : Fmt.Bytes(v.SizeBytes);
            return new VolumeItem(name, Fmt.Text(v.FileSystem), usage, usedPercent, hasUsage, usedPercent >= 90);
        }).ToList();

        return new DiskItem($"{Fmt.Text(d.Model)}", badges, fields, volumes);
    }

    private void RebuildHealth()
    {
        Health = (_smart?.Disks ?? []).Select(BuildHealth).ToList();
    }

    private static HealthItem BuildHealth(SmartDiskHealth h)
    {
        var verdict = h.Verdict switch
        {
            HealthVerdict.Healthy => L["Health_Healthy"],
            HealthVerdict.Warning => L["Health_Warning"],
            HealthVerdict.Failing => L["Health_Failing"],
            HealthVerdict.NotAvailableThroughAdapter => L["Health_NotThroughAdapter"],
            _ => L["Health_Unknown"],
        };

        var source = h.Source switch
        {
            SmartSource.Smartctl => "smartctl",
            SmartSource.NativeReliabilityCounter => L["Health_SourceReliability"],
            SmartSource.NativeNvmeLog => L["Health_SourceNvmeLog"],
            _ => Fmt.Missing,
        };

        static Tone Count(long? v) => v is > 0 ? Tone.Warning : Tone.Normal;

        var fields = new List<ReportField>
        {
            F("Health_Temperature", Fmt.Celsius(h.TemperatureCelsius)),
            F("Health_PowerOnHours", Fmt.Hours(h.PowerOnHours)),
            F("Health_PowerCycles", Fmt.Number(h.PowerCycles)),
            F("Health_PercentageUsed", Fmt.Percent(h.PercentageUsed), h.PercentageUsed is >= 90 ? Tone.Danger : h.PercentageUsed is >= 70 ? Tone.Warning : Tone.Normal),
            F("Health_MediaErrors", Fmt.Number(h.MediaErrors), Count(h.MediaErrors)),
            F("Health_Reallocated", Fmt.Number(h.ReallocatedSectors), Count(h.ReallocatedSectors)),
            F("Health_Pending", Fmt.Number(h.PendingSectors), Count(h.PendingSectors)),
            F("Health_ReadErrors", Fmt.Number(h.ReadErrorsTotal)),
            F("Health_WriteErrors", Fmt.Number(h.WriteErrorsTotal)),
            F("Health_Source", source),
        };

        // Behind a blocking USB bridge there are usually no readings at all: show the explanation, not a column of dashes.
        if (h.Verdict == HealthVerdict.NotAvailableThroughAdapter && fields.TrueForAll(f => f.Value == Fmt.Missing || f.Label == L["Health_Source"]))
        {
            fields.Clear();
        }

        var note = h.Verdict == HealthVerdict.NotAvailableThroughAdapter
            ? L["Health_NotThroughAdapterText"] + (string.IsNullOrWhiteSpace(h.Note) ? string.Empty : "\n" + h.Note)
            : h.Note;

        var attributes = h.Attributes.Select(a => new SmartAttributeItem(
            a.Id.ToString(Localizer.Instance.Culture),
            a.Name,
            Fmt.Number(a.Value),
            Fmt.Number(a.Worst),
            Fmt.Number(a.Threshold),
            Fmt.Text(a.Raw),
            a.FailingNow)).ToList();

        var title = h.DiskNumber is { } n ? $"{L.Format("Storage_DiskN", n)} · {Fmt.Text(h.Model)}" : Fmt.Text(h.Model);
        return new HealthItem(title, verdict, h.Verdict.ToTone(), fields, note, attributes,
            L.Format("Health_AttributesHeader", attributes.Count));
    }
}
