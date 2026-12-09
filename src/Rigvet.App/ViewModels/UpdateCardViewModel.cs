using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Updates;

namespace Rigvet.App.ViewModels;

/// <summary>
/// Home page card: the running version and a "Check for updates" button. Nothing goes over the network until the user
/// presses it (hard rule: no network calls on its own). Portable builds only report the latest release and link to the
/// website; installed builds can, after a second explicit click, download the setup, verify it against SHA256SUMS and run it.
/// </summary>
public sealed partial class UpdateCardViewModel : ObservableObject, IDisposable
{
    private readonly UpdateEnvironment _env;
    private readonly ReleaseVersion _current;
    private CancellationTokenSource? _cts;
    private Func<string>? _message;
    private UpdateCheckResult? _result;
    private long _received;
    private bool _disposed;

    public UpdateCardViewModel(UpdateEnvironment env)
    {
        _env = env;
        _current = ReleaseVersion.TryParse(AppServices.AppVersion, out var v) ? v : new ReleaseVersion(0, 0, 0);
    }

    private static Localizer L => Localizer.Instance;

    public static Uri WebsiteUri { get; } = new(HomeViewModel.WebsiteUrl);

    public bool IsInstalled => _env.IsInstalled;

    public string VersionLine =>
        L.Format(IsInstalled ? "Update_VersionInstalled" : "Update_VersionPortable", AppServices.AppVersion);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(CancelCommand))]
    public partial bool IsChecking { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsIdle), nameof(CanOfferUpdate))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(CancelCommand), nameof(UpdateNowCommand))]
    public partial bool IsDownloading { get; private set; }

    public bool IsBusy => IsChecking || IsDownloading;

    public bool IsIdle => !IsBusy;

    public string? Message => _message?.Invoke();

    public bool HasMessage => _message is not null;

    [ObservableProperty]
    public partial bool MessageIsError { get; private set; }

    /// <summary>Release page of the latest release (allow-listed); shown after a successful check on an installed build.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReleaseNotes))]
    public partial Uri? ReleaseNotesUri { get; private set; }

    public bool HasReleaseNotes => ReleaseNotesUri is not null;

    /// <summary>Portable builds get a website link after a successful check (no in-app update).</summary>
    [ObservableProperty]
    public partial bool ShowWebsite { get; private set; }

    /// <summary>Installed build, newer release with a verifiable installer: show "Update…".</summary>
    public bool CanOfferUpdate => Package is not null && !IsConfirming && !IsDownloading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOfferUpdate), nameof(ConfirmText))]
    public partial bool IsConfirming { get; private set; }

    public string ConfirmText => Package is { } p && _result?.Latest is { } latest
        ? L.Format("Update_ConfirmText", latest.Version.ToString(), Fmt.Bytes(p.Size))
        : string.Empty;

    [ObservableProperty]
    public partial double Progress { get; private set; }

    public string ProgressText => Package is { } p ? L.Format("Update_Downloading", Fmt.Bytes(_received), Fmt.Bytes(p.Size)) : string.Empty;

    private UpdatePackage? Package =>
        IsInstalled && _result is { Status: UpdateCheckStatus.UpdateAvailable, Latest.Installer: { } p } ? p : null;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task CheckAsync()
    {
        var cts = _cts = new CancellationTokenSource();
        _result = null;
        IsConfirming = false;
        ReleaseNotesUri = null;
        ShowWebsite = false;
        SetMessage(() => L["Update_Checking"], isError: false);
        IsChecking = true;
        try
        {
            using var client = _env.CreateClient();
            var result = await client.CheckAsync(_current, cts.Token);
            if (_disposed)
            {
                return;
            }

            _result = result;
            ShowResult(result);
        }
        catch (OperationCanceledException)
        {
            SetMessage(() => L["Update_Cancelled"], isError: false);
        }
        finally
        {
            IsChecking = false;
            cts.Dispose();
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
            }

            OnPropertyChanged(nameof(CanOfferUpdate));
        }
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel() => _cts?.Cancel();

    /// <summary>First click: show what will happen (version, size, app closes). Nothing is downloaded yet.</summary>
    [RelayCommand]
    private void OfferUpdate()
    {
        if (Package is not null)
        {
            IsConfirming = true;
        }
    }

    [RelayCommand]
    private void NotNow() => IsConfirming = false;

    /// <summary>Second click: download, verify, run the installer, close Rigvet.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task UpdateNowAsync()
    {
        if (Package is not { } package)
        {
            return;
        }

        var cts = _cts = new CancellationTokenSource();
        IsConfirming = false;
        _received = 0;
        Progress = 0;
        OnPropertyChanged(nameof(ProgressText));
        SetMessage(null, isError: false);
        IsDownloading = true;
        string? installer = null;
        try
        {
            using (var client = _env.CreateClient())
            {
                var progress = new Progress<UpdateDownloadProgress>(p =>
                {
                    _received = p.Received;
                    Progress = p.Total > 0 ? 100.0 * p.Received / p.Total : 0;
                    OnPropertyChanged(nameof(ProgressText));
                });
                installer = await client.DownloadInstallerAsync(package, _env.TempRoot, progress, cts.Token);
            }

            if (_disposed)
            {
                GitHubUpdateClient.TryDelete(Path.GetDirectoryName(installer)!);
                return;
            }

            SetMessage(() => L["Update_Starting"], isError: false);
            if (!_env.Installer.StartInstaller(installer, L.Language))
            {
                GitHubUpdateClient.TryDelete(Path.GetDirectoryName(installer)!);
                SetMessage(() => L["Update_LaunchFailed"], isError: true);
                return;
            }

            // The installer is running from the temp folder; it closes any remaining Rigvet window itself if needed.
            _env.Installer.ShutdownApp();
        }
        catch (OperationCanceledException)
        {
            SetMessage(() => L["Update_DownloadCancelled"], isError: false);
        }
        catch (UpdateException ex)
        {
            var error = ex.Error;
            var detail = ex.Message;
            SetMessage(() => DownloadErrorText(error, detail), isError: true);
        }
        finally
        {
            IsDownloading = false;
            cts.Dispose();
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
            }
        }
    }

    public void Relocalize()
    {
        OnPropertyChanged(nameof(VersionLine));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(ConfirmText));
        OnPropertyChanged(nameof(ProgressText));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts?.Cancel();
    }

    private void ShowResult(UpdateCheckResult r)
    {
        var latest = r.Latest;
        var current = r.Current.ToString();
        if (r.Succeeded && latest is not null)
        {
            var version = latest.Version.ToString();
            if (!IsInstalled)
            {
                // Portable: report the latest release and point to the website; no download from inside the app.
                ShowWebsite = true;
                SetMessage(
                    r.Status switch
                    {
                        UpdateCheckStatus.UpdateAvailable => () => L.Format("Update_PortableAvailable", version, current),
                        UpdateCheckStatus.NewerThanLatest => () => L.Format("Update_PortableDev", version, current),
                        _ => () => L.Format("Update_PortableSame", version),
                    },
                    isError: false);
                return;
            }

            ReleaseNotesUri = r.Status == UpdateCheckStatus.UpdateAvailable ? latest.ReleasePage : null;
            ShowWebsite = r.Status == UpdateCheckStatus.UpdateAvailable && latest.Installer is null;
            SetMessage(
                r.Status switch
                {
                    UpdateCheckStatus.UpdateAvailable when latest.Installer is null => () => L.Format("Update_AvailableNoInstaller", version),
                    UpdateCheckStatus.UpdateAvailable when latest.PublishedAt is { } at =>
                        () => L.Format("Update_Available", version, at.ToLocalTime().ToString("d", L.Culture)),
                    UpdateCheckStatus.UpdateAvailable => () => L.Format("Update_AvailableNoDate", version),
                    UpdateCheckStatus.NewerThanLatest => () => L.Format("Update_Newer", current, version),
                    _ => () => L.Format("Update_UpToDate", current),
                },
                isError: false);
            return;
        }

        var code = r.HttpStatus;
        SetMessage(
            r.Status switch
            {
                UpdateCheckStatus.NoRelease => () => L["Update_NoRelease"],
                UpdateCheckStatus.Offline => () => L["Update_Offline"],
                UpdateCheckStatus.Timeout => () => L["Update_Timeout"],
                UpdateCheckStatus.RateLimited => () => L["Update_RateLimited"],
                _ when code is { } c => () => L.Format("Update_BadResponseCode", c),
                _ => () => L["Update_BadResponse"],
            },
            isError: r.Status != UpdateCheckStatus.NoRelease);
    }

    private static string DownloadErrorText(UpdateDownloadError error, string detail) => error switch
    {
        UpdateDownloadError.Offline => L["Update_DlOffline"],
        UpdateDownloadError.Timeout => L["Update_DlTimeout"],
        UpdateDownloadError.HttpStatus => L.Format("Update_DlHttp", detail),
        UpdateDownloadError.DisallowedUrl => L["Update_DlDisallowed"],
        UpdateDownloadError.SizeMismatch => L["Update_DlSize"],
        UpdateDownloadError.ChecksumMissing => L["Update_DlNoChecksum"],
        UpdateDownloadError.ChecksumMismatch => L["Update_DlMismatch"],
        _ => L.Format("Update_DlWrite", detail),
    };

    private void SetMessage(Func<string>? message, bool isError)
    {
        _message = message;
        MessageIsError = isError;
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
    }
}
