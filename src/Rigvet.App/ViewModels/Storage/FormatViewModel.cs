using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.App.Tasks;
using Rigvet.Core.Format;
using Rigvet.Core.Helper;
using Rigvet.Core.Models;
using Rigvet.Core.Safety;

namespace Rigvet.App.ViewModels.Storage;

/// <summary>A file system in the Format options; the name is a technical term and is never translated.</summary>
public sealed record FileSystemChoice(FormatFileSystem Value)
{
    public string Name => FormatRules.Name(Value);

    public override string ToString() => Name;
}

public sealed record SchemeChoice(PartitionScheme Value)
{
    public string Name => FormatRules.Name(Value);

    public override string ToString() => Name;
}

/// <summary>
/// Format: erase a whole drive and create one partition (FAT32 / exFAT / NTFS, MBR or GPT), as a quick format or a full
/// format that first overwrites the whole drive with zeros.
/// The page picks the target, checks the options, asks for a typed confirmation plus countdown, re-checks the disk
/// identity, and hands the job to the elevated helper, which repeats every check itself.
/// </summary>
public sealed partial class FormatViewModel : PageViewModel
{
    private CancellationTokenSource? _prepareCts;
    private DiskIdentity? _optionsFor;
    private string? _ownError;

    public FormatViewModel(AppServices services) : this(services, new DestructiveConfirmViewModel())
    {
    }

    /// <param name="confirm">Injectable for tests (e.g. with an instant countdown).</param>
    internal FormatViewModel(AppServices services, DestructiveConfirmViewModel confirm) : base(services, PageKind.Format)
    {
        Picker = new DiskTargetPickerViewModel(services);
        Picker.SelectionChanged += OnSelectionChanged;
        Confirm = confirm;
        Confirm.PropertyChanged += OnConfirmChanged;
        SelectedFileSystem = FileSystems[0];
        SelectedScheme = Schemes[0];
        AttachTask(Services.Tasks.Latest(Kind));
    }

    protected override string TitleKey => "Tools_FormatTitle";

    public override string? Subtitle => L["Format_Subtitle"];

    public override bool CanRefresh => false;

    public DiskTargetPickerViewModel Picker { get; }

    public DestructiveConfirmViewModel Confirm { get; }

    public IReadOnlyList<FileSystemChoice> FileSystems { get; } =
        [new(FormatFileSystem.Fat32), new(FormatFileSystem.ExFat), new(FormatFileSystem.Ntfs)];

    public IReadOnlyList<SchemeChoice> Schemes { get; } = [new(PartitionScheme.Mbr), new(PartitionScheme.Gpt)];

    [ObservableProperty]
    public partial FileSystemChoice SelectedFileSystem { get; set; }

    [ObservableProperty]
    public partial SchemeChoice SelectedScheme { get; set; }

    [ObservableProperty]
    public partial string? Label { get; set; } = "";

    /// <summary>Full format (zero-fill the whole drive first). Quick is the default.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQuick))]
    public partial bool IsFull { get; set; }

    /// <summary>The other radio button of <see cref="IsFull"/>.</summary>
    public bool IsQuick
    {
        get => !IsFull;
        set => IsFull = !value;
    }

    /// <summary>"Estimate: about 35 min at 30 MB/s." for the selected drive.</summary>
    public string? FullEstimate => Disk is { } d ? L.Format("Format_FullEstimate", Fmt.Duration(FullFormat.Estimate(d.SizeBytes))) : null;

    public bool ShowFullEstimate => IsFull && FullEstimate is not null;

    /// <summary>A format task runs (also one started before this page was opened).</summary>
    public bool IsRunning => RunTask?.IsRunning == true;

    public bool IsIdle => !IsRunning;

    /// <summary>0–100.</summary>
    public double Progress => RunTask switch
    {
        { State: TaskState.Running } t => 100 * (t.Progress ?? 0),
        { State: TaskState.Succeeded } => 100,
        { } t => 100 * (t.Progress ?? 0),
        null => 0,
    };

    public string? Status => RunTask is { IsRunning: true } t ? t.StatusText : null;

    public string? Error => _ownError ?? RunTask?.Error;

    public bool HasError => !string.IsNullOrEmpty(Error);

    public string? ResultText => RunTask is { State: TaskState.Succeeded } t ? t.Summary : null;

    public bool HasResult => !string.IsNullOrEmpty(ResultText);

    /// <summary>Steps reported by the helper (English, technical), newest last.</summary>
    public ObservableCollection<string> Log => RunTask?.Log ?? NoLog;

    private static ObservableCollection<string> NoLog { get; } = [];

    public bool HasLog => Log.Count > 0;

    public bool ShowProgress => IsRunning || HasLog;

    private DiskInfo? Disk => Picker.SelectedAllowed?.Disk;

    /// <summary>The label as it will be written (trimmed; upper case for FAT32).</summary>
    public string NormalizedLabel => FormatRules.NormalizeLabel(SelectedFileSystem.Value, Label);

    public string LabelHint => L.Format("Format_LabelHint", FormatRules.MaxLabelLength(SelectedFileSystem.Value));

    public string? LabelError => FormatRules.CheckLabel(SelectedFileSystem.Value, NormalizedLabel) switch
    {
        null => null,
        LabelProblem.TooLong => L.Format("Format_LabelTooLong", SelectedFileSystem.Name, FormatRules.MaxLabelLength(SelectedFileSystem.Value)),
        _ => L.Format("Format_LabelInvalid", SelectedFileSystem.Name),
    };

    public bool HasLabelError => LabelError is not null;

    /// <summary>Why the options don't fit the selected disk (checked with 512-byte sectors; the helper checks the real ones).</summary>
    public string? PlanError => Disk is { } d && FormatPlanner.Check(SelectedFileSystem.Value, SelectedScheme.Value, d.SizeBytes) is { } p
        ? L["Format_Problem" + p]
        : null;

    public bool HasPlanError => PlanError is not null;

    /// <summary>Shown when Rigvet writes FAT32 itself (above 32 GiB).</summary>
    public bool ShowCustomFat32Note => Disk is { } d && SelectedFileSystem.Value == FormatFileSystem.Fat32
        && FormatRules.UsesCustomFat32(FormatFileSystem.Fat32, d.SizeBytes - (1024 * 1024)) && !HasPlanError;

    /// <summary>"This erases everything on SanDisk Ultra (57.3 GB): E: STICK."</summary>
    public string? Summary => Disk is { } d ? BuildSummary(d) : null;

    public bool HasSummary => Summary is not null;

    public bool CanFormat => Disk is not null && !HasLabelError && !HasPlanError && !IsRunning && !Confirm.IsOpen;

    protected override Task LoadAsync(CancellationToken cancellationToken) => Picker.RefreshAsync(cancellationToken);

    [RelayCommand(CanExecute = nameof(CanFormat))]
    private async Task FormatAsync()
    {
        if (Picker.SelectedAllowed is not { } choice)
        {
            return;
        }

        SetOwnError(null);
        AttachTask(null); // a new attempt: stop showing the previous run's result
        var fs = SelectedFileSystem.Value;
        var scheme = SelectedScheme.Value;
        var label = NormalizedLabel;
        var expected = choice.Identity;
        var advanced = Picker.Advanced;
        var full = IsFull;

        _prepareCts?.Dispose();
        _prepareCts = new CancellationTokenSource();
        var token = _prepareCts.Token;
        AppTask task;
        try
        {
            // The disk list may be minutes old: re-read it before asking, and again right before starting.
            var disk = await RecheckAsync(expected, token);
            if (disk is null)
            {
                return;
            }

            var confirmed = await Confirm.AskAsync(full ? BuildFullSummary(disk) : BuildSummary(disk), Confirmation.SizeText(disk.SizeBytes),
                full ? L["Format_ConfirmActionFull"] : L["Format_ConfirmAction"],
                t => Confirmation.Matches(t, disk));
            if (!confirmed || token.IsCancellationRequested || await RecheckAsync(expected, token) is null)
            {
                return;
            }

            // Confirmed and re-checked: the run itself is an app task, so it keeps going if the user opens another page.
            var request = new FormatRequest(expected, advanced, fs, scheme, label, full);
            var title = $"{(string.IsNullOrWhiteSpace(disk.Model) ? L.Format("Picker_DiskNumber", disk.Number) : disk.Model.Trim())} ({Fmt.Bytes(disk.SizeBytes)})";
            task = StartTask(title, (t, ct) => RunAsync(Services, t, request, ct), destructive: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetOwnError(HelperRunner.Describe(ex));
            return;
        }
        finally
        {
            _prepareCts?.Dispose();
            _prepareCts = null;
        }

        await task.Completion;

        // Show the drive as it is now (new volume, or whatever is left after a failure).
        try
        {
            await Picker.RefreshAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Picker.Error = ex.Message;
        }
    }

    /// <summary>The helper run, on the thread pool; reports only through the task. The helper repeats every check.</summary>
    private static async Task RunAsync(AppServices services, AppTask task, FormatRequest request, CancellationToken token)
    {
        task.SetProgress(0, L["Format_Starting"]);
        var progress = task.CreateProgress<HelperProgress>(p =>
        {
            if (p.IsLog)
            {
                task.AddLog(p.Text);
            }
            else if (p.Fraction is { } f)
            {
                task.SetProgress(f, FullFormatProgress.FromWire(p.Text) is { } fill
                    ? DescribeFill(fill, 100 * f)
                    : L.Format("Format_Running", Fmt.Percent(100 * f)));
            }
        });

        try
        {
            var payload = JsonSerializer.SerializeToElement(request, FormatJsonContext.Default.FormatRequest);
            var json = await HelperRunner.RunAsync(services, HelperCommands.FormatDisk, payload, progress, token).ConfigureAwait(false);
            var result = json?.Deserialize(FormatJsonContext.Default.FormatResult);
            task.SetProgress(1, string.Empty);
            task.SetResult(null, result switch
            {
                null => L["Format_Done"],
                { DryRun: true } => L["Format_DoneDryRun"],
                { DriveLetter: { Length: > 0 } letter } => L.Format("Format_DoneLetter", FormatRules.Name(result.FileSystem), letter),
                _ => L.Format("Format_DoneNoLetter", FormatRules.Name(result.FileSystem)),
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Cancelling ends as Cancelled, but the page still says what happened (the helper's message).
            task.Fail(HelperRunner.Describe(ex));
            if (ex is OperationCanceledException && token.IsCancellationRequested)
            {
                throw;
            }
        }
    }

    /// <summary>Re-reads the disk list and compares number + serial + size + model with what the user picked.</summary>
    private async Task<DiskInfo?> RecheckAsync(DiskIdentity expected, CancellationToken token)
    {
        var current = await Picker.RereadSelectedAsync(token);
        token.ThrowIfCancellationRequested();
        if (IdentityCheck.Compare(expected, current).Count == 0)
        {
            return current;
        }

        SetOwnError(L["Format_DiskChanged"]);
        await Picker.RefreshAsync(token);
        return null;
    }

    /// <summary>Cancels the format task (also one started before this page was opened).</summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel() => RunTask?.Cancel();

    private string BuildSummary(DiskInfo d)
    {
        var name = string.IsNullOrWhiteSpace(d.Model) ? L.Format("Picker_DiskNumber", d.Number) : d.Model.Trim();
        var volumes = d.Volumes.Count == 0
            ? L["Format_NoVolumes"]
            : string.Join(", ", d.Volumes.Select(v =>
                $"{(string.IsNullOrEmpty(v.DriveLetter) ? "" : v.DriveLetter.TrimEnd(':') + ": ")}{(string.IsNullOrWhiteSpace(v.Label) ? L["Picker_NoLabel"] : v.Label.Trim())}"));
        return L.Format("Format_Summary", name, Fmt.Bytes(d.SizeBytes), volumes);
    }

    /// <summary>The confirmation text for a full format: stronger, with the estimated time.</summary>
    private string BuildFullSummary(DiskInfo d)
    {
        var name = string.IsNullOrWhiteSpace(d.Model) ? L.Format("Picker_DiskNumber", d.Number) : d.Model.Trim();
        var volumes = d.Volumes.Count == 0
            ? L["Format_NoVolumes"]
            : string.Join(", ", d.Volumes.Select(v =>
                $"{(string.IsNullOrEmpty(v.DriveLetter) ? "" : v.DriveLetter.TrimEnd(':') + ": ")}{(string.IsNullOrWhiteSpace(v.Label) ? L["Picker_NoLabel"] : v.Label.Trim())}"));
        return L.Format("Format_SummaryFull", name, Fmt.Bytes(d.SizeBytes), volumes, Fmt.Duration(FullFormat.Estimate(d.SizeBytes)));
    }

    private static string DescribeFill(FullFormatProgress p, double percent)
    {
        var speed = L.Format("Flash_Speed", (p.BytesPerSecond / 1e6).ToString("0.0", L.Culture));
        var eta = p.EtaSeconds is { } s ? Fmt.Duration(TimeSpan.FromSeconds(s)) : Fmt.Missing;
        return L.Format("Format_Filling", Fmt.Percent(percent), Fmt.Bytes(p.Bytes), Fmt.Bytes(p.Total), speed, eta);
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        // New disk: suggest the defaults for its size (FAT32 up to 32 GiB, exFAT above; MBR unless too big).
        if (Picker.SelectedAllowed is { } c && c.Identity != _optionsFor)
        {
            _optionsFor = c.Identity;
            SelectedFileSystem = FileSystems.First(f => f.Value == FormatRules.DefaultFileSystem(c.Disk.SizeBytes));
            SelectedScheme = Schemes.First(s => s.Value == FormatRules.DefaultScheme(c.Disk.SizeBytes));
        }

        RefreshOptions();
    }

    private void OnConfirmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DestructiveConfirmViewModel.IsOpen))
        {
            RefreshOptions();
        }
    }

    partial void OnSelectedFileSystemChanged(FileSystemChoice value) => RefreshOptions();

    partial void OnSelectedSchemeChanged(SchemeChoice value) => RefreshOptions();

    partial void OnLabelChanged(string? value) => RefreshOptions();

    partial void OnIsFullChanged(bool value) => RefreshOptions();

    protected override void OnTaskChanged()
    {
        foreach (var name in new[]
                 {
                     nameof(IsRunning), nameof(IsIdle), nameof(Progress), nameof(Status), nameof(Error), nameof(HasError),
                     nameof(ResultText), nameof(HasResult), nameof(Log), nameof(HasLog), nameof(ShowProgress),
                 })
        {
            OnPropertyChanged(name);
        }

        CancelCommand.NotifyCanExecuteChanged();
        RefreshOptions();
    }

    private void SetOwnError(string? error)
    {
        _ownError = error;
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
    }

    private void RefreshOptions()
    {
        OnPropertyChanged(nameof(NormalizedLabel));
        OnPropertyChanged(nameof(LabelHint));
        OnPropertyChanged(nameof(LabelError));
        OnPropertyChanged(nameof(HasLabelError));
        OnPropertyChanged(nameof(PlanError));
        OnPropertyChanged(nameof(HasPlanError));
        OnPropertyChanged(nameof(ShowCustomFat32Note));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasSummary));
        OnPropertyChanged(nameof(FullEstimate));
        OnPropertyChanged(nameof(ShowFullEstimate));
        OnPropertyChanged(nameof(CanFormat));
        FormatCommand.NotifyCanExecuteChanged();
    }

    protected override void Relocalize() => RefreshOptions();

    protected override void DisposeCore()
    {
        _prepareCts?.Cancel(); // only the confirmation step; a started format keeps running as a task
        Confirm.Cancel();
        Picker.SelectionChanged -= OnSelectionChanged;
        Confirm.PropertyChanged -= OnConfirmChanged;
    }
}
