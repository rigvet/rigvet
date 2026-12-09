using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Models;
using Rigvet.Core.Safety;

namespace Rigvet.App.ViewModels.Storage;

/// <summary>One disk in the target picker, with everything people need to recognise their drive.</summary>
public sealed class DiskChoice
{
    public DiskChoice(TargetVerdict verdict) => Verdict = verdict;

    public TargetVerdict Verdict { get; }
    public DiskInfo Disk => Verdict.Disk;
    public DiskIdentity Identity => DiskIdentity.From(Disk);
    public bool IsAllowed => Verdict.IsAllowed;

    private static Localizer L => Localizer.Instance;

    public string Title => string.IsNullOrWhiteSpace(Disk.Model) ? L.Format("Picker_DiskNumber", Disk.Number) : Disk.Model.Trim();
    public string Size => Fmt.Bytes(Disk.SizeBytes);

    /// <summary>"Disk 2 · USB · serial 4C530001…"</summary>
    public string Details => string.Join(" · ", new[]
    {
        L.Format("Picker_DiskNumber", Disk.Number),
        BusName(Disk.BusType),
        string.IsNullOrWhiteSpace(Disk.SerialNumber) ? L["Picker_NoSerial"] : L.Format("Picker_Serial", Disk.SerialNumber.Trim()),
    });

    /// <summary>Technical bus names stay untranslated (USB, NVMe); only "virtual" and "unknown" are words.</summary>
    public static string BusName(DiskBusType bus) => bus switch
    {
        DiskBusType.Usb => "USB",
        DiskBusType.Sd => "SD",
        DiskBusType.Mmc => "MMC",
        DiskBusType.Sata => "SATA",
        DiskBusType.Sas => "SAS",
        DiskBusType.Nvme => "NVMe",
        DiskBusType.Scsi => "SCSI",
        DiskBusType.Raid => "RAID",
        DiskBusType.Virtual => L["Picker_BusVirtual"],
        _ => L["Picker_BusUnknown"],
    };

    /// <summary>"E: STICK (exFAT, 12 GB free)" per volume, or "No volumes".</summary>
    public string Volumes => Disk.Volumes.Count == 0
        ? L["Picker_NoVolumes"]
        : string.Join("   ", Disk.Volumes.Select(v =>
            $"{(string.IsNullOrEmpty(v.DriveLetter) ? "" : v.DriveLetter.TrimEnd(':') + ": ")}{(string.IsNullOrWhiteSpace(v.Label) ? L["Picker_NoLabel"] : v.Label)} ({v.FileSystem ?? "RAW"}{(v.FreeBytes is { } f ? ", " + L.Format("Picker_Free", Fmt.Bytes(f)) : "")})"));

    /// <summary>Why it can't be picked, or what the advanced toggle allowed; null for an ordinary removable drive.</summary>
    public string? Note
    {
        get
        {
            var notes = Verdict.Blocks.Select(b => L["Picker_Block" + b]).ToList();
            return notes.Count == 0 ? null : string.Join(" ", notes);
        }
    }

    public bool HasNote => Note is not null;
    public bool IsWarning => IsAllowed && Verdict.NeedsAdvanced;
}

/// <summary>
/// Disk list for Format and Flash. Applies <see cref="TargetPolicy"/>: the system disk never appears; internal and very large
/// disks need the Advanced toggle. The selection only counts when <see cref="DiskChoice.IsAllowed"/>.
/// </summary>
public sealed partial class DiskTargetPickerViewModel : ObservableObject
{
    private readonly AppServices _services;
    private IReadOnlyList<DiskInfo> _disks = [];

    public DiskTargetPickerViewModel(AppServices services) => _services = services;

    public ObservableCollection<DiskChoice> Choices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedAllowed), nameof(HasSelection))]
    public partial DiskChoice? Selected { get; set; }

    /// <summary>Show internal disks and disks over 2 TB. Off by default and never remembered.</summary>
    [ObservableProperty]
    public partial bool Advanced { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool HasSelection => Selected is not null;

    /// <summary>The selected disk, if it may be written to.</summary>
    public DiskChoice? SelectedAllowed => Selected is { IsAllowed: true } s ? s : null;

    public bool IsEmpty => !IsLoading && Choices.Count == 0 && !HasError;

    /// <summary>Raised when the selection or its permission changes.</summary>
    public event EventHandler? SelectionChanged;

    public static string? SystemDrive => Environment.GetEnvironmentVariable("SystemDrive");

    /// <summary>The disks as last read (all of them, including hidden ones), for callers that re-check identity.</summary>
    public IReadOnlyList<DiskInfo> LastDisks => _disks;

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        IsLoading = true;
        Error = null;
        try
        {
            var result = await _services.Backend.Disks.GetAsync(cancellationToken);
            if (result.Data is { } report)
            {
                _disks = report.Disks;
                Rebuild();
            }
            else
            {
                _disks = [];
                Rebuild();
                Error = result.Message ?? Localizer.Instance["Picker_ReadFailed"];
            }
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    partial void OnAdvancedChanged(bool value) => Rebuild();

    partial void OnSelectedChanged(DiskChoice? value) => SelectionChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>Re-reads the disk list and returns the current state of the selected disk (null if it vanished).</summary>
    public async Task<DiskInfo?> RereadSelectedAsync(CancellationToken cancellationToken)
    {
        if (Selected is not { } s)
        {
            return null;
        }

        var result = await _services.Backend.Disks.GetAsync(cancellationToken);
        return result.Data?.Disks.FirstOrDefault(d => d.Number == s.Disk.Number);
    }

    internal void SetDisksForTest(IReadOnlyList<DiskInfo> disks)
    {
        _disks = disks;
        Rebuild();
    }

    private void Rebuild()
    {
        var keep = Selected?.Identity;
        Choices.Clear();
        foreach (var v in TargetPolicy.EvaluateAll(_disks, new TargetPolicyOptions(Advanced), SystemDrive))
        {
            Choices.Add(new DiskChoice(v));
        }

        Selected = keep is null ? null : Choices.FirstOrDefault(c => c.Identity == keep);
        OnPropertyChanged(nameof(SelectedAllowed));
        OnPropertyChanged(nameof(IsEmpty));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}
