using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Models;

namespace Rigvet.App.ViewModels;

/// <summary>
/// Load state of one probe on a page: loading, data available, or a friendly message for
/// Unavailable / Unsupported / Error / NeedsElevation (with a restart-as-admin action).
/// </summary>
public sealed partial class ProbeSection : ObservableObject
{
    private readonly AppServices _services;

    public ProbeSection(AppServices services) => _services = services;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    public partial bool IsLoading { get; set; }

    /// <summary>Null until the first load finished.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOk), nameof(HasProblem), nameof(NeedsElevation), nameof(CanRestartElevated),
        nameof(ProblemTitle), nameof(ProblemText), nameof(IsError), nameof(IsInfo), nameof(ShowLoading), nameof(HasDetail))]
    public partial ProbeStatus? Status { get; set; }

    /// <summary>Technical detail from the backend (English), shown muted below the friendly text.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail))]
    public partial string? Detail { get; set; }

    public bool IsOk => Status == ProbeStatus.Ok;
    public bool HasProblem => Status is { } s && s != ProbeStatus.Ok;
    public bool IsError => Status == ProbeStatus.Error;
    public bool IsInfo => Status is ProbeStatus.Unavailable or ProbeStatus.Unsupported;
    public bool NeedsElevation => Status == ProbeStatus.NeedsElevation;
    public bool CanRestartElevated => NeedsElevation && _services.Backend.Elevation.CanRestartElevated;
    public bool HasDetail => HasProblem && !string.IsNullOrWhiteSpace(Detail);

    /// <summary>Show the loading indicator only for the first load; refreshes keep the old data visible.</summary>
    public bool ShowLoading => IsLoading && Status is null;

    public string ProblemTitle => Status switch
    {
        ProbeStatus.Unavailable => Localizer.Instance["Status_UnavailableTitle"],
        ProbeStatus.Unsupported => Localizer.Instance["Status_UnsupportedTitle"],
        ProbeStatus.NeedsElevation => Localizer.Instance["Status_NeedsElevationTitle"],
        ProbeStatus.Error => Localizer.Instance["Status_ErrorTitle"],
        _ => string.Empty,
    };

    public string ProblemText => Status switch
    {
        ProbeStatus.Unavailable => Localizer.Instance["Status_UnavailableText"],
        ProbeStatus.Unsupported => Localizer.Instance["Status_UnsupportedText"],
        ProbeStatus.NeedsElevation => Localizer.Instance["Status_NeedsElevationText"],
        ProbeStatus.Error => Localizer.Instance["Status_ErrorText"],
        _ => string.Empty,
    };

    public void Begin() => IsLoading = true;

    public void Set<T>(ProbeResult<T> result) where T : class
    {
        IsLoading = false;
        // An Ok status without data is treated as an error so the UI never shows an empty "success".
        Status = result.Status == ProbeStatus.Ok && result.Data is null ? ProbeStatus.Error : result.Status;
        Detail = result.Message;
    }

    public void SetError(Exception ex)
    {
        IsLoading = false;
        Status = ProbeStatus.Error;
        Detail = ex.Message;
    }

    /// <summary>Re-reads localized texts after a language switch.</summary>
    public void Relocalize()
    {
        OnPropertyChanged(nameof(ProblemTitle));
        OnPropertyChanged(nameof(ProblemText));
    }

    [RelayCommand]
    private void RestartElevated() => _services.RestartElevated();
}
