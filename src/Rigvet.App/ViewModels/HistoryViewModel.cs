using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.App.Tasks;
using Rigvet.Core.Safety;

namespace Rigvet.App.ViewModels;

/// <summary>
/// One History line: a task of this session (live, follows the task) or a stored summary (earlier session, or a format /
/// flash / cleanup run read from the audit log).
/// </summary>
public sealed partial class HistoryRow : ObservableObject, IDisposable
{
    private static Localizer L => Localizer.Instance;

    public HistoryRow(AppTask task)
    {
        Task = task;
        Entry = TaskManager.ToEntry(task);
        task.PropertyChanged += OnTaskChanged;
    }

    public HistoryRow(HistoryEntry entry) => Entry = entry;

    /// <summary>The live task (this session), or null for a stored entry.</summary>
    public AppTask? Task { get; }

    /// <summary>The summary (refreshed from <see cref="Task"/> while it is live).</summary>
    public HistoryEntry Entry { get; private set; }

    public PageKind? Kind => Task?.Kind ?? (Enum.TryParse<PageKind>(Entry.Tool, out var k) ? k : null);

    public string ToolText => Kind is { } kind ? MainViewModel.ToolName(kind) : L["History_ToolCleanup"];

    public string TitleText => string.IsNullOrWhiteSpace(Entry.Title) ? Fmt.Missing : Entry.Title;

    public bool IsRunning => Task?.IsRunning == true;

    public string StateText => IsRunning && Task?.Progress is { } p
        ? L.Format("History_StateRunningPercent", Fmt.Percent(100 * p))
        : L["History_State" + (Enum.TryParse<TaskState>(Entry.State, out var s) ? s.ToString() : "Unknown")];

    public bool IsSuccess => Entry.State == nameof(TaskState.Succeeded);
    public bool IsDanger => Entry.State == nameof(TaskState.Failed);
    public bool IsWarning => Entry.State == nameof(TaskState.Cancelled);

    public string StartedText => Entry.StartedAt.ToLocalTime().ToString("g", L.Culture);

    public string DurationText => Entry.EndedAt is { } end ? Fmt.Duration(end - Entry.StartedAt) : Fmt.Missing;

    /// <summary>One line: the result, or why it failed.</summary>
    public string ResultLine => Entry.Error ?? Entry.Summary ?? (IsRunning ? Task?.StatusText ?? "" : "");

    public bool HasResultLine => !string.IsNullOrWhiteSpace(ResultLine);

    public string SourceText => Task is not null ? L["History_SourceSession"]
        : Entry.FromAuditLog ? L["History_SourceAudit"]
        : L["History_SourceEarlier"];

    public string EndedText => Entry.EndedAt is { } end ? end.ToLocalTime().ToString("G", L.Culture) : Fmt.Missing;

    public void Relocalize() => Raise();

    private void OnTaskChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppTask.Data) or nameof(AppTask.Log))
        {
            return; // live rows, log lines: nothing History shows
        }

        Entry = TaskManager.ToEntry(Task!);
        Raise();
    }

    private void Raise() => OnPropertyChanged(string.Empty);

    public void Dispose()
    {
        if (Task is not null)
        {
            Task.PropertyChanged -= OnTaskChanged;
        }
    }
}

/// <summary>
/// History: the latest tasks, running and finished, newest first. This session's tasks are live and open their tool page;
/// earlier ones come from <c>history.json</c> (summaries only), and format, flash and cleanup runs also from the audit log,
/// which History only reads.
/// </summary>
public sealed partial class HistoryViewModel : PageViewModel
{
    private readonly AuditLog _audit;
    private IReadOnlyList<HistoryEntry> _stored = [];
    private IReadOnlyList<AuditEntry> _auditEntries = [];
    private bool _loaded;

    public HistoryViewModel(AppServices services) : this(services, new AuditLog(AuditLog.DefaultPath()))
    {
    }

    /// <summary>Tests pass a temporary audit log.</summary>
    internal HistoryViewModel(AppServices services, AuditLog audit) : base(services, PageKind.History)
    {
        _audit = audit;
        Services.Tasks.Tasks.CollectionChanged += OnTasksChanged;
    }

    protected override string TitleKey => "Nav_History";

    public override string? Subtitle => L["History_Subtitle"];

    public ObservableCollection<HistoryRow> Rows { get; } = [];

    public string? StorePath => Services.Tasks.History?.FilePath;

    public string StorePathText => StorePath is { } p ? L.Format("History_StoredIn", p) : string.Empty;

    public bool IsEmpty => _loaded && Rows.Count == 0;

    public bool HasRows => Rows.Count > 0;

    public string CountText => L.Format("History_Count", Rows.Count);

    /// <summary>The entry whose details are shown (one that has no live page to open).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelected))]
    public partial HistoryRow? Selected { get; set; }

    public bool HasSelected => Selected is not null;

    [ObservableProperty]
    public partial bool IsConfirmOpen { get; set; }

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        var store = Services.Tasks.History;
        var (stored, audit) = await Task.Run(() => (store?.Load() ?? [], _audit.Read().Entries), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _stored = stored;
        _auditEntries = audit;
        _loaded = true;
        Rebuild();
    }

    private void OnTasksChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    /// <summary>Session tasks first-class, then stored summaries not in this session, then audit runs not covered by either.</summary>
    private void Rebuild()
    {
        var selectedId = Selected?.Entry.Id;
        foreach (var row in Rows)
        {
            row.Dispose();
        }

        Rows.Clear();
        var session = Services.Tasks.Tasks.ToList();
        var sessionIds = session.Select(t => t.HistoryId).ToHashSet(StringComparer.Ordinal);
        var earlier = _stored.Where(e => !sessionIds.Contains(e.Id)).ToList();
        var known = session.Select(TaskManager.ToEntry).Concat(earlier).ToList();
        var rows = session.Select(t => new HistoryRow(t))
            .Concat(earlier.Select(e => new HistoryRow(e)))
            .Concat(HistoryStore.FromAudit(_auditEntries, known).Select(e => new HistoryRow(e)))
            .OrderByDescending(r => r.Entry.StartedAt)
            .Take(HistoryStore.MaxEntries);
        foreach (var row in rows)
        {
            Rows.Add(row);
        }

        Selected = selectedId is null ? null : Rows.FirstOrDefault(r => r.Entry.Id == selectedId);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>
    /// A task of this session that its page still shows (the newest of its kind) opens that page; anything else shows its
    /// stored summary in the details panel.
    /// </summary>
    [RelayCommand]
    private void Open(HistoryRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (row.Task is { } task && ReferenceEquals(Services.Tasks.Latest(task.Kind), task) && Services.Navigate is { } navigate)
        {
            Selected = null;
            navigate(task.Kind);
            return;
        }

        Selected = row;
    }

    [RelayCommand]
    private void CloseDetails() => Selected = null;

    [RelayCommand]
    private void OpenAuditLog() => Services.Navigate?.Invoke(PageKind.AuditLog);

    /// <summary>The audit log page only exists where the elevated helper does (not in the store edition).</summary>
    public bool ShowAuditLogLink => Services.Edition.IsPageAvailable(PageKind.AuditLog);

    [RelayCommand]
    private void AskClear() => IsConfirmOpen = true;

    [RelayCommand]
    private void CancelClear() => IsConfirmOpen = false;

    /// <summary>Deletes <c>history.json</c> and forgets this session's finished tasks. Running tasks and the audit log stay.</summary>
    [RelayCommand]
    private void ConfirmClear()
    {
        IsConfirmOpen = false;
        var ok = Services.Tasks.History?.Clear() ?? true;
        Services.Tasks.ClearFinished();
        _stored = [];
        Selected = null;
        Rebuild();
        ShowNotice(L[ok ? "History_Cleared" : "History_ClearFailed"], isError: !ok);
    }

    protected override void Relocalize()
    {
        foreach (var row in Rows)
        {
            row.Relocalize();
        }

        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(StorePathText));
    }

    protected override void DisposeCore()
    {
        Services.Tasks.Tasks.CollectionChanged -= OnTasksChanged;
        foreach (var row in Rows)
        {
            row.Dispose();
        }
    }
}
