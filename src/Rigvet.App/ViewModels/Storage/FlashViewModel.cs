using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.App.Tasks;
using Rigvet.Core.Flash;
using Rigvet.Core.Helper;
using Rigvet.Core.Models;
using Rigvet.Core.Safety;

namespace Rigvet.App.ViewModels.Storage;

/// <summary>State of the optional "compare with the published SHA-256" check.</summary>
public enum HashCheckState { None, Running, Match, Mismatch, Invalid, Failed }

/// <summary>Live state of one flash task (changed on the UI thread only).</summary>
internal sealed class FlashRun(FlashImageInfo image)
{
    public FlashImageInfo Image { get; } = image;
    public FlashProgress? Live { get; set; }
}

/// <summary>
/// Flash image: writes a disk image byte for byte to a removable drive through the elevated helper, which then reads it
/// back and compares SHA-256. The image is inspected here first (size, hybrid ISO, partition table); the helper repeats
/// every check (target identity, size, image not on the target) itself.
/// </summary>
public sealed partial class FlashViewModel : PageViewModel
{
    private CancellationTokenSource? _prepareCts;
    private CancellationTokenSource? _hashCts;
    private string? _ownError;
    private ImageException? _imageException;
    private string? _imageReadError;
    private string? _actualHash;
    private bool _preparing;

    public FlashViewModel(AppServices services) : base(services, PageKind.Flash)
    {
        Picker = new DiskTargetPickerViewModel(services);
        Picker.SelectionChanged += OnPickerChanged;
        Confirm = new DestructiveConfirmViewModel();
        Confirm.PropertyChanged += OnConfirmChanged;
        if (Services.Tasks.Latest(Kind) is { Data: FlashRun run } task)
        {
            // Reopened during (or after) a run: show its image, progress and result again.
            Image = run.Image;
            AttachTask(task);
        }
    }

    private FlashProgress? LiveProgress => RunTask is { IsRunning: true, Data: FlashRun run } ? run.Live : null;

    private FlashResult? FinishedResult => RunTask is { State: TaskState.Succeeded } t ? t.Result as FlashResult : null;

    protected override string TitleKey => "Tools_FlashTitle";

    public override string? Subtitle => L["Flash_Subtitle"];

    public override bool CanRefresh => false;

    public DiskTargetPickerViewModel Picker { get; }

    public DestructiveConfirmViewModel Confirm { get; }

    /// <summary>Lines the helper logged during the current run.</summary>
    public ObservableCollection<string> Log => RunTask?.Log ?? NoLog;

    private static ObservableCollection<string> NoLog { get; } = [];

    // ---- Image -------------------------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FlashCommand), nameof(CheckHashCommand))]
    public partial FlashImageInfo? Image { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FlashCommand))]
    public partial bool IsInspecting { get; private set; }

    public bool HasImage => Image is not null;

    public string? ImageError => _imageException is { } ex
        ? ex.Code == Rigvet.Core.Flash.ImageError.ZipSeveralImages ? L.Format("Flash_ErrZipSeveralImages", ex.Count) : L["Flash_Err" + ex.Code]
        : _imageReadError;

    public bool HasImageError => !string.IsNullOrEmpty(ImageError);

    public bool ShowNoImage => !HasImage && !HasImageError && !IsInspecting;

    public string ImageName => Image is { } i ? i.ZipEntry is { } e ? $"{i.FileName} / {e}" : i.FileName : Fmt.Missing;

    public string ImageSize => Image switch
    {
        null => Fmt.Missing,
        { ImageSize: null } i => L.Format("Flash_SizeUnknown", Fmt.Bytes(i.FileSize)),
        { Format: ImageFormat.Raw } i => Fmt.Bytes(i.ImageSize),
        var i => L.Format("Flash_SizeCompressed", Fmt.Bytes(i.ImageSize), Fmt.Bytes(i.FileSize)),
    };

    public string ImageType
    {
        get
        {
            if (Image is not { } i)
            {
                return Fmt.Missing;
            }

            var c = i.Content;
            var kind = L[c.IsHybridIso ? "Flash_TypeHybridIso"
                : c.IsPlainIso ? "Flash_TypeIso"
                : c.HasGpt ? "Flash_TypeGpt"
                : c.HasMbr ? "Flash_TypeMbr"
                : "Flash_TypeUnknown"];
            return i.Format switch
            {
                ImageFormat.Gzip => L.Format("Flash_InGzip", kind),
                ImageFormat.Zip => L.Format("Flash_InZip", kind),
                _ => kind,
            };
        }
    }

    /// <summary>Warnings about the image (plain ISO, no partition table, unknown size). They don't block writing.</summary>
    public IReadOnlyList<string> ImageWarnings => Image?.Warnings.Select(w => L["Flash_Warn" + w]).ToList() ?? [];

    public bool HasImageWarnings => ImageWarnings.Count > 0;

    /// <summary>Called by the view with the file the user picked.</summary>
    public async Task SetImageAsync(string path)
    {
        if (IsRunning || _preparing)
        {
            return;
        }

        _hashCts?.Cancel();
        Image = null;
        _imageException = null;
        _imageReadError = null;
        AttachTask(null);
        SetOwnError(null);
        HashState = HashCheckState.None;
        IsInspecting = true;
        RaiseImage();
        RaiseRun();
        try
        {
            Image = await Task.Run(() => ImageInspector.Inspect(path));
        }
        catch (ImageException ex)
        {
            _imageException = ex;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _imageReadError = L.Format("Flash_ErrRead", ex.Message);
        }
        finally
        {
            IsInspecting = false;
            RaiseImage();
            RaiseState();
        }
    }

    /// <summary>The picker returned something that isn't a local file.</summary>
    public void SetImageNotLocal()
    {
        Image = null;
        _imageException = null;
        _imageReadError = L["Flash_ErrNotLocal"];
        RaiseImage();
        RaiseState();
    }

    // ---- Optional checksum -------------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckHashCommand))]
    public partial string? ExpectedHash { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HashStatus), nameof(HasHashStatus), nameof(IsHashing), nameof(HashMatched), nameof(HashFailed))]
    [NotifyCanExecuteChangedFor(nameof(CheckHashCommand), nameof(CancelHashCommand), nameof(FlashCommand))]
    public partial HashCheckState HashState { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HashStatus))]
    public partial double HashProgress { get; private set; }

    public bool IsHashing => HashState == HashCheckState.Running;
    public bool HashMatched => HashState == HashCheckState.Match;
    public bool HashFailed => HashState is HashCheckState.Mismatch or HashCheckState.Invalid or HashCheckState.Failed;

    public string? HashStatus => HashState switch
    {
        HashCheckState.Running => L.Format("Flash_HashRunning", Fmt.Percent(HashProgress * 100)),
        HashCheckState.Match => L["Flash_HashMatch"],
        HashCheckState.Mismatch => L.Format("Flash_HashMismatch", _actualHash),
        HashCheckState.Invalid => L["Flash_HashInvalid"],
        HashCheckState.Failed => L.Format("Flash_ErrRead", _actualHash),
        _ => null,
    };

    public bool HasHashStatus => HashStatus is not null;

    private bool CanCheckHash => Image is not null && !IsHashing && !IsRunning && !string.IsNullOrWhiteSpace(ExpectedHash);

    [RelayCommand(CanExecute = nameof(CanCheckHash))]
    private async Task CheckHashAsync()
    {
        if (Image is not { } image)
        {
            return;
        }

        if (FileHash.NormalizeSha256(ExpectedHash) is not { } expected)
        {
            HashState = HashCheckState.Invalid;
            return;
        }

        _hashCts?.Dispose();
        _hashCts = new CancellationTokenSource();
        var token = _hashCts.Token;
        HashProgress = 0;
        HashState = HashCheckState.Running;
        try
        {
            var progress = new Progress<double>(f => HashProgress = f);
            _actualHash = await FileHash.Sha256Async(image.Path, progress, token);
            HashState = string.Equals(_actualHash, expected, StringComparison.Ordinal) ? HashCheckState.Match : HashCheckState.Mismatch;
        }
        catch (OperationCanceledException)
        {
            HashState = HashCheckState.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _actualHash = ex.Message;
            HashState = HashCheckState.Failed;
        }
    }

    [RelayCommand(CanExecute = nameof(IsHashing))]
    private void CancelHash() => _hashCts?.Cancel();

    partial void OnExpectedHashChanged(string? value)
    {
        if (!IsHashing)
        {
            HashState = HashCheckState.None;
        }
    }

    // ---- Target and summary ------------------------------------------------------------------------------------------

    /// <summary>Why the selected image can't go to the selected drive (too large, lives on it); null if it can.</summary>
    public string? Blocker => Image is { } image && Picker.SelectedAllowed is { } choice ? BlockerFor(image, choice.Disk) : null;

    public bool HasBlocker => Blocker is not null;

    public string Summary => Image is { } image && Picker.SelectedAllowed is { } choice
        ? L.Format("Flash_Summary", ImageName, image.ImageSize is { } s ? Fmt.Bytes(s) : L["Flash_SizeUnknownShort"], choice.Title, choice.Size)
        : L["Flash_ChooseBoth"];

    private static string? BlockerFor(FlashImageInfo image, DiskInfo disk)
    {
        if (FlashChecks.IsOnDisk(image.Path, disk))
        {
            return L["Flash_BlockOnTarget"];
        }

        return FlashChecks.Fits(image.ImageSize, disk.SizeBytes)
            ? null
            : L.Format("Flash_BlockTooLarge", Fmt.Bytes(image.ImageSize), Fmt.Bytes(disk.SizeBytes));
    }

    // ---- Run ---------------------------------------------------------------------------------------------------------

    /// <summary>A flash task runs (also one started before this page was opened).</summary>
    public bool IsRunning => RunTask?.IsRunning == true;

    public bool IsIdle => !IsRunning;

    /// <summary>0–100: writing is the first half, verifying the second.</summary>
    public double Progress => RunTask switch
    {
        { State: TaskState.Succeeded } => 100,
        { } t => 100 * (t.Progress ?? 0),
        null => 0,
    };

    public string? Error => _ownError ?? RunTask?.Error;

    public bool HasError => !string.IsNullOrEmpty(Error);

    public bool ShowProgress => IsRunning || Log.Count > 0;

    public string Status => LiveProgress is { } p ? Describe(p) : IsRunning ? L["Flash_Starting"] : FinishedResult is not null ? ResultTitle : "";

    public bool HasResult => FinishedResult is not null;
    public bool ResultVerified => FinishedResult is { Match: true, DryRun: false };
    public bool ResultIsDryRun => FinishedResult is { DryRun: true };
    public string ResultTitle => FinishedResult is { DryRun: true } ? L["Flash_DryRunDone"] : L["Flash_Verified"];
    public string ResultBytes => FinishedResult is { } r ? $"{Fmt.Bytes(r.DryRun ? r.ImageBytes : r.BytesWritten)} ({Fmt.Number(r.DryRun ? r.ImageBytes : r.BytesWritten)} B)" : Fmt.Missing;
    public string ResultDuration => FinishedResult is { } r ? TimeSpan.FromSeconds(Math.Round(r.DurationSeconds)).ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : Fmt.Missing;
    public string ResultSource => Fmt.Text(FinishedResult?.SourceSha256);
    public string ResultReadBack => Fmt.Text(FinishedResult?.ReadBackSha256);

    private bool CanFlash => Image is not null && !IsInspecting && !IsRunning && !_preparing && !IsHashing && !Confirm.IsOpen
        && Picker.SelectedAllowed is not null && !HasBlocker;

    [RelayCommand(CanExecute = nameof(CanFlash))]
    private async Task FlashAsync()
    {
        if (Image is not { } image || Picker.SelectedAllowed is not { } choice)
        {
            return;
        }

        _preparing = true;
        FlashCommand.NotifyCanExecuteChanged();
        SetOwnError(null);
        AttachTask(null);
        _prepareCts?.Dispose();
        _prepareCts = new CancellationTokenSource();
        var token = _prepareCts.Token;
        AppTask? task = null;
        try
        {
            // Re-read the disk before asking, so the confirmation describes the drive as it is now.
            if (await RecheckAsync(choice, image, token) is not { } disk)
            {
                return;
            }

            var ok = await Confirm.AskAsync(
                L.Format("Flash_ConfirmSummary", choice.Title, choice.Size, ImageName),
                Confirmation.SizeText(disk.SizeBytes),
                L["Flash_ConfirmAction"],
                t => Confirmation.Matches(t, disk));
            if (!ok || token.IsCancellationRequested)
            {
                return;
            }

            // And once more right before handing over to the helper (which checks again itself).
            if (await RecheckAsync(choice, image, token) is null)
            {
                return;
            }

            var payload = new FlashPayload(choice.Identity, Picker.Advanced, image.Path, image.Format, image.ZipEntry, image.ImageSize);
            if (FlashChecks.Validate(payload) is { } invalid)
            {
                SetOwnError(invalid);
                return;
            }

            // Confirmed and re-checked: the write runs as an app task and keeps going if the user opens another page.
            task = StartTask($"{ImageName} -> {choice.Title} ({choice.Size})", (t, ct) => RunAsync(Services, t, payload, ct),
                new FlashRun(image), destructive: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SetOwnError(HelperRunner.Describe(ex));
        }
        finally
        {
            _preparing = false;
            _prepareCts?.Dispose();
            _prepareCts = null;
            RaiseRun();
            FlashCommand.NotifyCanExecuteChanged();
        }

        if (task is null)
        {
            return;
        }

        await task.Completion;

        // Volumes changed (or vanished); show the drive as it is now.
        try
        {
            await Picker.RefreshAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The list shows its own error; the flash result stays.
        }
    }

    /// <summary>The helper run, on the thread pool; reports only through the task.</summary>
    private static async Task RunAsync(AppServices services, AppTask task, FlashPayload payload, CancellationToken token)
    {
        task.SetProgress(0, L["Flash_Starting"]);
        var progress = task.CreateProgress<HelperProgress>(p =>
        {
            // Log lines may arrive just after the result; keep them. Progress only matters while running.
            if (p.IsLog)
            {
                task.AddLog(p.Text);
                return;
            }

            if (task.Data is not FlashRun run || !task.IsRunning)
            {
                return;
            }

            run.Live = FlashProgress.FromWire(p.Text) ?? run.Live;
            task.SetProgress(p.Fraction ?? task.Progress, run.Live is { } live ? Describe(live) : null);
        });

        try
        {
            var json = await HelperRunner.RunAsync(services, HelperCommands.FlashImage,
                JsonSerializer.SerializeToElement(payload, FlashJsonContext.Default.FlashPayload), progress, token).ConfigureAwait(false);
            var result = json?.Deserialize(FlashJsonContext.Default.FlashResult);
            if (result is null)
            {
                task.Fail(L.Format("Helper_Failed", "no result"));
                return;
            }

            task.SetProgress(1);
            task.SetResult(result, result.DryRun
                ? L["Flash_DryRunDone"]
                : L.Format("Tasks_SummaryFlash", L["Flash_Verified"], Fmt.Bytes(result.BytesWritten)));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            task.Fail(L["Flash_CancelledNote"]);
            throw;
        }
        catch (Exception ex)
        {
            task.Fail(HelperRunner.Describe(ex));
        }
        finally
        {
            task.Post(() =>
            {
                if (task.Data is FlashRun run)
                {
                    run.Live = null;
                }
            });
        }
    }

    /// <summary>Cancels the flash task (also one started before this page was opened).</summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel() => RunTask?.Cancel();

    /// <summary>Reads the disk list again; null (with <see cref="Error"/> set) if the drive changed or no longer fits.</summary>
    private async Task<DiskInfo?> RecheckAsync(DiskChoice choice, FlashImageInfo image, CancellationToken token)
    {
        var current = await Picker.RereadSelectedAsync(token);
        if (IdentityCheck.Compare(choice.Identity, current).Count > 0 || current is null)
        {
            SetOwnError(L["Flash_DiskChanged"]);
            await Picker.RefreshAsync(token);
            return null;
        }

        if (BlockerFor(image, current) is { } blocked)
        {
            SetOwnError(blocked);
            return null;
        }

        return current;
    }

    private static string Describe(FlashProgress p)
    {
        var speed = L.Format("Flash_Speed", (p.BytesPerSecond / 1e6).ToString("0.0", L.Culture));
        return p.Phase switch
        {
            FlashPhase.Wipe => L["Flash_PhaseWipe"],
            FlashPhase.Write when p.Total is { } t => L.Format("Flash_PhaseWrite", Fmt.Bytes(p.Bytes), Fmt.Bytes(t), speed),
            FlashPhase.Write => L.Format("Flash_PhaseWriteNoTotal", Fmt.Bytes(p.Bytes), speed),
            FlashPhase.Verify => L.Format("Flash_PhaseVerify", Fmt.Bytes(p.Bytes), Fmt.Bytes(p.Total), speed),
            _ => L.Format("Flash_PhaseHash", Fmt.Bytes(p.Bytes), speed),
        };
    }

    // ---- Page lifecycle ------------------------------------------------------------------------------------------------

    protected override Task LoadAsync(CancellationToken cancellationToken) => Picker.RefreshAsync(cancellationToken);

    protected override void Relocalize()
    {
        RaiseImage();
        RaiseState();
        RaiseRun();
        OnPropertyChanged(nameof(HashStatus));
    }

    protected override void DisposeCore()
    {
        Picker.SelectionChanged -= OnPickerChanged;
        Confirm.PropertyChanged -= OnConfirmChanged;
        Confirm.Cancel();
        _prepareCts?.Cancel(); // only the confirmation step; a started flash keeps running as a task
        _hashCts?.Cancel();
    }

    private void OnPickerChanged(object? sender, EventArgs e) => RaiseState();

    private void OnConfirmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DestructiveConfirmViewModel.IsOpen))
        {
            FlashCommand.NotifyCanExecuteChanged();
        }
    }

    private void RaiseImage()
    {
        OnPropertyChanged(nameof(HasImage));
        OnPropertyChanged(nameof(ImageError));
        OnPropertyChanged(nameof(HasImageError));
        OnPropertyChanged(nameof(ShowNoImage));
        OnPropertyChanged(nameof(ImageName));
        OnPropertyChanged(nameof(ImageSize));
        OnPropertyChanged(nameof(ImageType));
        OnPropertyChanged(nameof(ImageWarnings));
        OnPropertyChanged(nameof(HasImageWarnings));
    }

    private void RaiseState()
    {
        OnPropertyChanged(nameof(Blocker));
        OnPropertyChanged(nameof(HasBlocker));
        OnPropertyChanged(nameof(Summary));
        FlashCommand.NotifyCanExecuteChanged();
    }

    protected override void OnTaskChanged()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(Log));
        FlashCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        CheckHashCommand.NotifyCanExecuteChanged();
        RaiseRun();
    }

    private void SetOwnError(string? error)
    {
        _ownError = error;
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
    }

    private void RaiseRun()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(ShowProgress));
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(ResultVerified));
        OnPropertyChanged(nameof(ResultIsDryRun));
        OnPropertyChanged(nameof(ResultTitle));
        OnPropertyChanged(nameof(ResultBytes));
        OnPropertyChanged(nameof(ResultDuration));
        OnPropertyChanged(nameof(ResultSource));
        OnPropertyChanged(nameof(ResultReadBack));
    }
}
