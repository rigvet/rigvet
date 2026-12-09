using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.App.Tasks;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Cleanup;
using Rigvet.Core.Helper;
using Rigvet.Core.Models;
using Rigvet.Core.Safety;

namespace Rigvet.App.ViewModels.Storage;

internal enum CleanupPhase { Scan, Clean }

/// <summary>Live state of a cleanup task (changed on the UI thread only).</summary>
internal sealed class CleanupRun(CleanupPhase phase, string? driveRoot)
{
    public CleanupPhase Phase { get; } = phase;
    public string? DriveRoot { get; } = driveRoot;
    public string? AdminError { get; set; }
}

/// <summary>A volume of a removable disk the drive cleanup may scan.</summary>
public sealed record CleanupVolumeChoice(string Root, string Letter, string Display, DiskInfo Disk)
{
    public override string ToString() => Display;
}

/// <summary>One planned item in the expandable list of a category.</summary>
public sealed record CleanupPathRow(string Path, string Size);

/// <summary>One category of the reviewed plan: tick box, size, count, notes and its biggest items.</summary>
public sealed partial class CleanupCategoryRow : ObservableObject
{
    /// <summary>Paths shown per category; the rest are only counted.</summary>
    public const int MaxPaths = 200;

    private IReadOnlyList<CleanupPathRow>? _paths;

    public CleanupCategoryRow(CategoryPlan plan, bool helperAvailable)
    {
        Plan = plan;
        HelperAvailable = helperAvailable;
        IsSelected = CanSelect && plan.Info.SelectedByDefault;
    }

    private static Localizer L => Localizer.Instance;

    public CategoryPlan Plan { get; }
    public CleanupCategory Id => Plan.Id;
    public bool HelperAvailable { get; }
    public bool NeedsAdmin => Plan.Info.RequiresAdmin;

    /// <summary>The scan couldn't see everything; the helper re-scans with the same rules (admin categories only).</summary>
    public bool NeedsRescanInHelper => NeedsAdmin && !Plan.IsComplete && Plan.Problem is null;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandText), nameof(Paths), nameof(MoreText), nameof(HasMore))]
    public partial bool IsExpanded { get; set; }

    public bool CanSelect
    {
        get
        {
            if (Plan.Problem is not null || (NeedsAdmin && !HelperAvailable))
            {
                return false;
            }

            if (Plan.Info.IsRecycleBin)
            {
                return Plan.RecycleBin is { Items: > 0 };
            }

            return Plan.Count > 0 || (NeedsAdmin && Plan.InaccessibleFolders > 0);
        }
    }

    public string Name => L["Clean_Cat" + Id];
    public string Description => L["Clean_CatDesc" + Id];

    public string SizeText => Plan.Problem is not null ? Fmt.Missing
        : NeedsRescanInHelper ? (Plan.TotalBytes > 0 ? "≥ " + Fmt.Bytes(Plan.TotalBytes) : L["Clean_SizeUnknown"])
        : Fmt.Bytes(Plan.TotalBytes);

    public string CountText => Plan.Problem is not null ? ""
        : Plan.Info.IsRecycleBin ? Count("Clean_RecycleItems", Plan.TotalItems)
        : Id == CleanupCategory.EmptyFolders ? Count("Clean_Folders", Plan.Folders)
        : Count("Clean_Files", Plan.Files);

    public string? Note
    {
        get
        {
            if (Plan.Problem is { } p)
            {
                return L["Clean_Problem" + p];
            }

            if (NeedsAdmin && !HelperAvailable)
            {
                return L["Clean_NoteNoHelper"];
            }

            var notes = new List<string>();
            if (Plan.InaccessibleFolders > 0)
            {
                notes.Add(NeedsAdmin ? L["Clean_NoteAdminUnreadable"] : L.Format("Clean_NoteInaccessible", Plan.InaccessibleFolders, Fmt.Number(Plan.InaccessibleFolders)));
            }

            if (Plan.Truncated)
            {
                notes.Add(L.Format("Clean_NoteTruncated", Fmt.Number(Plan.Count)));
            }

            if (notes.Count == 0 && Plan.IsEmpty)
            {
                notes.Add(L["Clean_NothingFound"]);
            }

            return notes.Count == 0 ? null : string.Join(" ", notes);
        }
    }

    public bool HasNote => Note is not null;

    public bool CanExpand => !Plan.Info.IsRecycleBin && Plan.Count > 0;

    public string ExpandText => IsExpanded ? L["Clean_HideItems"] : L["Clean_ShowItems"];

    /// <summary>The biggest planned files (at most <see cref="MaxPaths"/>), built only when expanded.</summary>
    public IReadOnlyList<CleanupPathRow> Paths
    {
        get
        {
            if (!IsExpanded)
            {
                return [];
            }

            if (_paths is null)
            {
                var rows = Plan.Largest(MaxPaths).Select(i => new CleanupPathRow(i.Path, Fmt.Bytes(i.Size))).ToList();
                if (rows.Count == 0)
                {
                    // Only folders (empty-folder category): list them.
                    rows = [.. Plan.Items.Take(MaxPaths).Select(i => new CleanupPathRow(i.Path, ""))];
                }

                _paths = rows;
            }

            return _paths;
        }
    }

    public bool HasMore => IsExpanded && Plan.Count > Paths.Count;

    public string MoreText => HasMore ? L.Format("Clean_MoreItems", Plan.Count - Paths.Count, Fmt.Number(Plan.Count - Paths.Count)) : "";

    private static string Count(string key, long n) => L.Format(key, n, Fmt.Number(n));

    [RelayCommand]
    private void ToggleExpand() => IsExpanded = !IsExpanded;

    public void Relocalize()
    {
        _paths = null;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>
/// "Clean up computer" and "Clean up drives": scan → reviewed plan (tick categories, expand to see items) → confirm →
/// execute only the plan → report. Ordinary categories run in-process; administrator categories go to the elevated helper
/// in one batch after one UAC prompt. All deletes go through <see cref="CleanupExecutor"/>, which re-checks every item.
/// </summary>
public sealed partial class CleanupViewModel : PageViewModel
{
    private CleanupPlan? _plan;
    private CleanupRunResult? _lastResult;
    private string? _lastAdminError;
    private AppTask? _applied;

    public CleanupViewModel(AppServices services, PageKind kind) : base(services, kind)
    {
        StatusText = L["Clean_Ready"];
        AttachTask(Services.Tasks.Latest(kind));
    }

    protected override string TitleKey => Kind == PageKind.CleanupComputer ? "Tools_CleanupComputerTitle" : "Tools_CleanupDrivesTitle";

    public override string? Subtitle => L[IsDrives ? "Clean_SubtitleDrives" : "Clean_SubtitleComputer"];

    public override bool CanRefresh => false;

    /// <summary>Audit log for the in-process part (the helper keeps its own). Tests point it at a temp file.</summary>
    internal AuditLog Audit { get; set; } = new(AuditLog.DefaultPath());

    private ICleanupPlatform Platform => Services.Backend.Cleanup;

    public bool IsDrives => Kind == PageKind.CleanupDrives;
    public bool IsComputer => !IsDrives;
    public bool IsSupported => Platform.IsSupported;
    public bool IsUnsupported => !IsSupported;

    public string PermanentNote => L[IsDrives ? "Clean_PermanentDrives" : "Clean_PermanentComputer"];

    public ObservableCollection<CleanupCategoryRow> Rows { get; } = [];
    public ObservableCollection<CleanupVolumeChoice> Volumes { get; } = [];
    /// <summary>Lines of the attached task (helper steps), newest last.</summary>
    public ObservableCollection<string> Log => RunTask?.Log ?? NoLog;

    private static ObservableCollection<string> NoLog { get; } = [];

    public ObservableCollection<string> ResultLines { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    public partial CleanupVolumeChoice? SelectedVolume { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoVolumes))]
    public partial bool VolumesLoaded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVolumeError))]
    public partial string? VolumeError { get; set; }

    public bool HasVolumeError => !string.IsNullOrEmpty(VolumeError);
    public bool HasNoVolumes => VolumesLoaded && Volumes.Count == 0 && !HasVolumeError;

    /// <summary>A scan or clean task of this page runs (also one started before the page was opened).</summary>
    public bool IsRunning => RunTask?.IsRunning == true;

    public bool IsIdle => !IsRunning;

    public double Progress => RunTask is { IsRunning: true } t ? 100 * (t.Progress ?? 0) : 0;

    [ObservableProperty]
    public partial string StatusText { get; set; }

    public string? Error => RunTask?.Error;

    public bool HasError => !string.IsNullOrEmpty(Error);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CleanCommand))]
    public partial bool HasPlan { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CleanCommand))]
    public partial bool IsConfirmOpen { get; set; }

    [ObservableProperty]
    public partial string ConfirmText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasResult { get; set; }

    [ObservableProperty]
    public partial string ResultSummary { get; set; } = "";

    public bool HasLog => Log.Count > 0;

    public IReadOnlyList<CleanupCategoryRow> SelectedRows => [.. Rows.Where(r => r.IsSelected && r.CanSelect)];

    public string SelectedText
    {
        get
        {
            var rows = SelectedRows;
            var bytes = rows.Sum(r => r.Plan.TotalBytes);
            return L.Format("Clean_Selected", Fmt.Bytes(bytes), rows.Count);
        }
    }

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (IsDrives && IsSupported)
        {
            await LoadVolumesAsync(cancellationToken);
        }
    }

    // ---- Drives ----

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task RefreshVolumesAsync() => LoadVolumesAsync(CancellationToken.None);

    private async Task LoadVolumesAsync(CancellationToken cancellationToken)
    {
        VolumeError = null;
        var keep = SelectedVolume?.Root ?? _plan?.DriveRoot ?? (RunTask?.Data as CleanupRun)?.DriveRoot;
        try
        {
            var result = await Services.Backend.Disks.GetAsync(cancellationToken);
            Volumes.Clear();
            if (result.Data is { } report)
            {
                foreach (var v in RemovableVolumes(report.Disks))
                {
                    Volumes.Add(v);
                }
            }
            else
            {
                VolumeError = L.Format("Clean_DrivesReadFailed", result.Message ?? "");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            VolumeError = L.Format("Clean_DrivesReadFailed", ex.Message);
        }

        SelectedVolume = Volumes.FirstOrDefault(v => v.Root == keep) ?? Volumes.FirstOrDefault();
        VolumesLoaded = true;
        OnPropertyChanged(nameof(HasNoVolumes));
    }

    /// <summary>
    /// Lettered volumes of removable disks (USB, SD, MMC) that are online and writable. The system disk never appears, and a
    /// volume carrying the system drive letter is left out as well.
    /// </summary>
    public static IReadOnlyList<CleanupVolumeChoice> RemovableVolumes(IEnumerable<DiskInfo> disks)
    {
        var systemDrive = DiskTargetPickerViewModel.SystemDrive;
        var systemLetter = systemDrive?.Trim().TrimEnd('\\', ':').ToUpperInvariant();
        var list = new List<CleanupVolumeChoice>();
        foreach (var verdict in TargetPolicy.EvaluateAll(disks, new TargetPolicyOptions(Advanced: true), systemDrive))
        {
            var d = verdict.Disk;
            if (!TargetPolicy.IsRemovableMedia(d) || d.IsOffline || d.IsReadOnly)
            {
                continue;
            }

            foreach (var v in d.Volumes)
            {
                var letter = v.DriveLetter?.Trim().TrimEnd('\\', ':').ToUpperInvariant();
                if (letter is not { Length: 1 } || !char.IsAsciiLetter(letter[0]) || letter == systemLetter)
                {
                    continue;
                }

                var label = string.IsNullOrWhiteSpace(v.Label) ? Localizer.Instance["Picker_NoLabel"] : v.Label.Trim();
                var details = string.Join(", ", new[] { v.FileSystem, v.SizeBytes is { } s ? Fmt.Bytes(s) : null }.Where(x => !string.IsNullOrEmpty(x)));
                var display = $"{letter}: {label} ({details}) · {d.Model.Trim()}";
                list.Add(new CleanupVolumeChoice(letter + @":\", letter, display, d));
            }
        }

        return list;
    }

    // ---- Scan ----

    public bool CanScan => IsIdle && IsSupported && (IsComputer || SelectedVolume is not null);

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        ClearPlan();
        HasResult = false;
        ResultLines.Clear();
        var drive = IsDrives ? SelectedVolume?.Root : null;
        var platform = Platform;
        var scope = IsDrives ? CleanupScope.Drive : CleanupScope.Computer;
        var title = L["Tasks_TitleScan"] + (drive is null ? "" : " " + drive);
        var task = StartTask(title, (t, ct) => ScanWorkAsync(t, platform, scope, drive, ct), new CleanupRun(CleanupPhase.Scan, drive));
        await task.Completion;
    }

    /// <summary>The scan, on the thread pool. The plan is the task's result; the page shows it for review.</summary>
    private static Task ScanWorkAsync(AppTask task, ICleanupPlatform platform, CleanupScope scope, string? drive, CancellationToken token)
    {
        task.SetProgress(null, L["Clean_Ready"]);
        var progress = task.CreateProgress<CleanupScanProgress>(p =>
        {
            if (!token.IsCancellationRequested)
            {
                task.SetStatus(L.Format("Clean_Scanning", L["Clean_Cat" + p.Category]));
            }
        });
        try
        {
            var plan = new CleanupScanner(platform).Scan(scope, drive, DateTimeOffset.UtcNow, progress, token);
            task.SetResult(plan, L.Format("Tasks_SummaryScan", Fmt.Bytes(plan.Categories.Where(c => c.Problem is null).Sum(c => c.TotalBytes))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            task.Fail(L.Format("Clean_ScanFailed", ex.Message));
        }

        return Task.CompletedTask;
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CleanupCategoryRow.IsSelected))
        {
            NotifySelection();
        }
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectedText));
        OnPropertyChanged(nameof(SelectedRows));
        CleanCommand.NotifyCanExecuteChanged();
    }

    // ---- Clean ----

    public bool CanClean => IsIdle && HasPlan && !IsConfirmOpen && SelectedRows.Count > 0;

    [RelayCommand(CanExecute = nameof(CanClean))]
    private void Clean()
    {
        var rows = SelectedRows;
        if (rows.Count == 0)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine(L["Clean_ConfirmIntro"]);
        sb.AppendLine(L[IsDrives ? "Clean_ConfirmPermanentDrive" : "Clean_ConfirmPermanent"]);
        sb.AppendLine();
        foreach (var r in rows)
        {
            sb.Append("• ");
            sb.AppendLine(r.Plan.Info.IsRecycleBin ? L.Format("Clean_ConfirmLineRecycle", r.Name, r.SizeText, r.CountText)
                : r.NeedsRescanInHelper ? L.Format("Clean_ConfirmLineRescan", r.Name)
                : L.Format("Clean_ConfirmLine", r.Name, r.SizeText, r.CountText));
        }

        var admin = rows.Where(r => r.NeedsAdmin).Select(r => r.Name).ToList();
        if (admin.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(L.Format("Clean_ConfirmAdmin", string.Join(", ", admin)));
        }

        if (IsDrives && SelectedVolume is { } v)
        {
            sb.AppendLine();
            sb.AppendLine(L.Format("Clean_ConfirmDrive", v.Display));
        }

        if (AppServices.DryRun)
        {
            sb.AppendLine();
            sb.AppendLine(L["Clean_ConfirmDryRun"]);
        }

        ConfirmText = sb.ToString().TrimEnd();
        IsConfirmOpen = true;
    }

    [RelayCommand]
    private void CancelConfirm() => IsConfirmOpen = false;

    [RelayCommand]
    private async Task ConfirmCleanAsync()
    {
        if (!IsConfirmOpen || _plan is not { } plan)
        {
            return;
        }

        IsConfirmOpen = false;
        var rows = SelectedRows;
        if (rows.Count == 0)
        {
            return;
        }

        ResultLines.Clear();
        HasResult = false;
        var job = new CleanJob(
            plan,
            [.. rows.Where(r => !r.NeedsAdmin).Select(r => r.Id)],
            [.. rows.Where(r => r.NeedsAdmin).Select(r => r.Id)],
            AppServices.DryRun,
            IsDrives,
            IsDrives ? SelectedVolume?.Root : null,
            Audit);
        var services = Services;
        var title = L["Tasks_TitleClean"] + (plan.DriveRoot is { } root ? " " + root : "");
        var task = StartTask(title, (t, ct) => CleanWorkAsync(services, t, job, ct), new CleanupRun(CleanupPhase.Clean, plan.DriveRoot),
            destructive: true);
        await task.Completion;
    }

    /// <summary>Everything the clean task needs, captured when the user confirmed.</summary>
    private sealed record CleanJob(CleanupPlan Plan, IReadOnlyList<CleanupCategory> Local, IReadOnlyList<CleanupCategory> Admin,
        bool DryRun, bool IsDrives, string? VolumeRoot, AuditLog Audit);

    /// <summary>Deletes the planned items, on the thread pool: in-process first, then the admin part in the helper.</summary>
    private static async Task CleanWorkAsync(AppServices services, AppTask task, CleanJob job, CancellationToken token)
    {
        var results = new List<CleanupCategoryResult>();
        var cancelled = false;
        string? adminError = null;
        var plan = job.Plan;
        try
        {
            if (job.IsDrives && !await DriveStillRemovableAsync(services, job.VolumeRoot, plan, token).ConfigureAwait(false))
            {
                task.Fail(L["Clean_DriveChanged"]);
                return;
            }

            var platform = services.Backend.Cleanup;
            if (job.Local.Count > 0)
            {
                var progress = task.CreateProgress<CleanupRunProgress>(p =>
                    task.SetProgress(p.Fraction * (job.Admin.Count > 0 ? 0.5 : 1), L.Format("Clean_Cleaning", L["Clean_Cat" + p.Category])));
                var run = new CleanupExecutor(platform).Execute(plan, job.Local, job.DryRun, progress, token);
                results.AddRange(run.Categories);
                cancelled |= run.Cancelled;
                foreach (var r in run.Categories)
                {
                    AuditCategory(job, r, run.DryRun, run.Cancelled);
                }
            }

            if (job.Admin.Count > 0 && !token.IsCancellationRequested)
            {
                task.SetStatus(L["Clean_WaitingForAdmin"]);
                task.AddLog(L["Clean_WaitingForAdmin"]);
                var payload = CleanPathsProtocol.Build(plan, job.Admin);
                var helperProgress = task.CreateProgress<HelperProgress>(p =>
                {
                    if (p.IsLog)
                    {
                        task.AddLog(p.Text);
                    }
                    else if (p.Fraction is { } f)
                    {
                        task.SetProgress(job.Local.Count > 0 ? 0.5 + f / 2 : f, L["Clean_CleaningAdmin"]);
                    }
                });
                try
                {
                    var element = JsonSerializer.SerializeToElement(payload, CleanupJsonContext.Default.CleanPathsPayload);
                    var reply = await HelperRunner.RunAsync(services, HelperCommands.CleanPaths, element, helperProgress, token).ConfigureAwait(false);
                    if (reply?.Deserialize(CleanupJsonContext.Default.CleanupRunResult) is { } adminRun)
                    {
                        results.AddRange(adminRun.Categories);
                        cancelled |= adminRun.Cancelled;
                    }
                }
                catch (Exception ex) when (ex is HelperLaunchException or HelperOperationException or HelperProtocolException
                    or OperationCanceledException or IOException or JsonException)
                {
                    adminError = HelperRunner.Describe(ex);
                    task.AddLog(adminError);
                    cancelled |= ex is OperationCanceledException;
                }
            }

            cancelled |= token.IsCancellationRequested;
            var result = new CleanupRunResult(results, job.DryRun, cancelled);
            task.Post(() =>
            {
                if (task.Data is CleanupRun data)
                {
                    data.AdminError = adminError;
                }
            });
            task.SetProgress(1, cancelled ? L["Clean_Cancelled"] : L["Clean_Done"]);
            task.SetResult(result, L.Format(result.DryRun ? "Clean_ResultSummaryDry" : "Clean_ResultSummary",
                Fmt.Bytes(result.FreedBytes), result.Deleted, Fmt.Number(result.Deleted)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            task.Fail(L.Format("Clean_CleanFailed", ex.Message));
        }
    }

    /// <summary>Cancels the scan or clean task (also one started before this page was opened).</summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel() => RunTask?.Cancel();

    private static async Task<bool> DriveStillRemovableAsync(AppServices services, string? volumeRoot, CleanupPlan plan, CancellationToken token)
    {
        if (volumeRoot is null || plan.DriveRoot is not { } root || !string.Equals(root, volumeRoot, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var result = await services.Backend.Disks.GetAsync(token).ConfigureAwait(false);
        return result.Data is { } report && RemovableVolumes(report.Disks).Any(x => x.Root == volumeRoot);
    }

    private static void AuditCategory(CleanJob job, CleanupCategoryResult r, bool dryRun, bool cancelled)
    {
        var target = job.IsDrives && job.Plan.DriveRoot is { } d ? $"{r.Id} on {d}" : r.Id.ToString();
        var detail = string.Create(CultureInfo.InvariantCulture,
            $"deleted {r.Deleted}, freed {r.FreedBytes} bytes, in use {r.InUse}, denied {r.Denied}, changed {r.Changed}, rejected {r.Rejected}, failed {r.Failed}{(r.Problem is { } p ? ", problem " + p : "")}");
        var outcome = r.Problem is not null || r.Rejected > 0 ? "failed" : cancelled ? "cancelled" : "ok";
        job.Audit.Append(new AuditEntry(DateTimeOffset.Now, "clean", null, target, outcome, dryRun, detail));
    }

    private void ShowResult()
    {
        ResultLines.Clear();
        if (_lastResult is not { } run)
        {
            HasResult = false;
            return;
        }

        ResultSummary = L.Format(run.DryRun ? "Clean_ResultSummaryDry" : "Clean_ResultSummary", Fmt.Bytes(run.FreedBytes), run.Deleted, Fmt.Number(run.Deleted));
        foreach (var r in run.Categories)
        {
            var name = L["Clean_Cat" + r.Id];
            if (r.Problem is { } p)
            {
                ResultLines.Add(L.Format("Clean_ResultProblem", name, L["Clean_Problem" + p]));
                continue;
            }

            var line = L.Format("Clean_ResultLine", name, Fmt.Number(r.Deleted), Fmt.Bytes(r.FreedBytes));
            if (r.InUse + r.Denied + r.Changed > 0)
            {
                line += " · " + L.Format("Clean_ResultSkipped", Fmt.Number(r.InUse), Fmt.Number(r.Denied), Fmt.Number(r.Changed));
            }

            if (r.Rejected + r.Failed > 0)
            {
                line += " · " + L.Format("Clean_ResultRejected", Fmt.Number(r.Rejected), Fmt.Number(r.Failed));
            }

            ResultLines.Add(line);
        }

        if (_lastAdminError is { } err)
        {
            ResultLines.Add(L.Format("Clean_AdminFailed", err));
        }

        if (run.Cancelled)
        {
            ResultLines.Add(L["Clean_Cancelled"]);
        }

        HasResult = true;
    }

    protected override void OnTaskChanged()
    {
        var task = RunTask;
        if (task is { IsRunning: true })
        {
            if (!string.IsNullOrEmpty(task.StatusText))
            {
                StatusText = task.StatusText;
            }
        }
        else if (task is { Data: CleanupRun run } && !ReferenceEquals(_applied, task))
        {
            // A task ended (or the page was opened after it ended): show its outcome once.
            _applied = task;
            if (run.Phase == CleanupPhase.Scan)
            {
                if (task is { State: TaskState.Succeeded, Result: CleanupPlan plan })
                {
                    ShowPlan(plan);
                    StatusText = L["Clean_ScanDone"];
                }
                else
                {
                    StatusText = task.State == TaskState.Cancelled ? L["Clean_ScanCancelled"] : L["Clean_Ready"];
                }
            }
            else if (task.Result is CleanupRunResult result)
            {
                _lastResult = result;
                _lastAdminError = run.AdminError;
                ShowResult();
                ClearPlan();
                StatusText = result.Cancelled ? L["Clean_Cancelled"] : L["Clean_Done"];
            }
        }

        foreach (var name in new[]
                 {
                     nameof(IsRunning), nameof(IsIdle), nameof(Progress), nameof(Error), nameof(HasError), nameof(Log), nameof(HasLog),
                     nameof(CanScan),
                 })
        {
            OnPropertyChanged(name);
        }

        ScanCommand.NotifyCanExecuteChanged();
        CleanCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        RefreshVolumesCommand.NotifyCanExecuteChanged();
    }

    private void ShowPlan(CleanupPlan plan)
    {
        ClearPlan();
        _plan = plan;
        var helper = Services.Backend.Helper.IsSupported;
        // The store edition has no helper: its administrator items are left out instead of shown as unavailable.
        var showAdmin = Services.Edition.ShowsAdminCleanup();
        foreach (var c in plan.Categories.Where(c => showAdmin || !c.Info.RequiresAdmin))
        {
            var row = new CleanupCategoryRow(c, helper);
            row.PropertyChanged += OnRowChanged;
            Rows.Add(row);
        }

        HasPlan = true;
        NotifySelection();
    }

    private void ClearPlan()
    {
        foreach (var r in Rows)
        {
            r.PropertyChanged -= OnRowChanged;
        }

        Rows.Clear();
        _plan = null;
        HasPlan = false;
        NotifySelection();
    }

    partial void OnSelectedVolumeChanged(CleanupVolumeChoice? value)
    {
        OnPropertyChanged(nameof(CanScan));
        if (_plan is not null && !IsRunning && !string.Equals(_plan.DriveRoot, value?.Root, StringComparison.OrdinalIgnoreCase))
        {
            ClearPlan(); // a plan belongs to the drive it was made for
            StatusText = L["Clean_Ready"];
        }
    }

    protected override void Relocalize()
    {
        foreach (var r in Rows)
        {
            r.Relocalize();
        }

        OnPropertyChanged(nameof(PermanentNote));
        OnPropertyChanged(nameof(SelectedText));
        StatusText = HasPlan ? L["Clean_ScanDone"] : L["Clean_Ready"];
        ShowResult();
    }

    protected override void DisposeCore() => ClearPlan(); // a running scan or clean keeps going as a task
}
