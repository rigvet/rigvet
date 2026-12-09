using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Rigvet.App.ViewModels;

namespace Rigvet.App.Tasks;

public enum TaskState
{
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>
/// One long run (benchmark, format, flash, cleanup, network test) owned by <see cref="TaskManager"/>, not by a page, so
/// it keeps running when the user opens another page. Observable; every property changes on the UI thread only.
/// The work runs on the thread pool and reports through the thread-safe methods (<see cref="SetProgress"/>,
/// <see cref="AddLog"/>, <see cref="Post"/>, ...), which marshal to the UI thread.
/// </summary>
public sealed class AppTask : ObservableObject
{
    public const int DefaultMaxLogLines = 500;

    private readonly SynchronizationContext? _ui;
    private readonly Lock _inlineGate = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskState _state = TaskState.Running;
    private double? _progress;
    private string _statusText = string.Empty;
    private string? _summary;
    private string? _error;
    private DateTimeOffset? _endedAt;
    private object? _result;
    private object? _data;
    private volatile bool _failRequested;

    internal AppTask(int id, PageKind kind, string title, bool isDestructive, object? data, SynchronizationContext? ui, int maxLogLines)
    {
        Id = id;
        Kind = kind;
        Title = title;
        IsDestructive = isDestructive;
        _data = data;
        _ui = ui;
        MaxLogLines = maxLogLines;
        StartedAt = DateTimeOffset.Now;
        HistoryId = Guid.NewGuid().ToString("N");
    }

    /// <summary>Session-unique number.</summary>
    public int Id { get; }

    /// <summary>Stable id of this run in <c>history.json</c>.</summary>
    public string HistoryId { get; }

    /// <summary>The tool page that shows this task.</summary>
    public PageKind Kind { get; }

    /// <summary>What runs, e.g. "E: (SanDisk Ultra)" or "1.1.1.1"; shown in History and the close prompt.</summary>
    public string Title { get; }

    /// <summary>Writes to a disk or deletes files: stopping it midway can leave the target unusable.</summary>
    public bool IsDestructive { get; }

    public int MaxLogLines { get; }

    public DateTimeOffset StartedAt { get; }

    public DateTimeOffset? EndedAt
    {
        get => _endedAt;
        private set => SetProperty(ref _endedAt, value);
    }

    public TimeSpan Duration => (EndedAt ?? DateTimeOffset.Now) - StartedAt;

    public TaskState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(IsRunning));
            }
        }
    }

    public bool IsRunning => State == TaskState.Running;

    /// <summary>0..1, or null when the run has no measurable progress.</summary>
    public double? Progress
    {
        get => _progress;
        private set => SetProperty(ref _progress, value);
    }

    /// <summary>What the task is doing now (localized when it was reported).</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>One-line result for History ("Verified, 4.2 GB written"), set by the work.</summary>
    public string? Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    /// <summary>Why the task failed (user-facing), or null.</summary>
    public string? Error
    {
        get => _error;
        private set => SetProperty(ref _error, value);
    }

    /// <summary>Lines the work logged, newest last, at most <see cref="MaxLogLines"/>.</summary>
    public ObservableCollection<string> Log { get; } = [];

    /// <summary>The run's final data (e.g. a benchmark report). Released when a newer task of the same kind starts.</summary>
    public object? Result
    {
        get => _result;
        private set => SetProperty(ref _result, value);
    }

    /// <summary>
    /// Tool-specific live state (rows, measurements) owned by the task and changed only through <see cref="Post"/>; every
    /// <see cref="Post"/> raises a change notification for this property so an attached page can refresh.
    /// </summary>
    public object? Data
    {
        get => _data;
        private set => SetProperty(ref _data, value);
    }

    public CancellationToken Token => _cts.Token;

    public bool IsCancellationRequested => _cts.IsCancellationRequested;

    /// <summary>Completes (on the UI thread) once the final state is set.</summary>
    public Task Completion => _done.Task;

    /// <summary>Asks the work to stop. Safe to call from any thread and more than once.</summary>
    public void Cancel()
    {
        if (!IsRunning)
        {
            return;
        }

        _cts.Cancel();
    }

    // ---- Thread-safe reporting from the work -------------------------------------------------------------------------

    public void SetProgress(double? fraction, string? status = null) => Post(() =>
    {
        Progress = fraction is { } f ? Math.Clamp(f, 0, 1) : null;
        if (status is not null)
        {
            StatusText = status;
        }
    }, data: false);

    public void SetStatus(string text) => Post(() => StatusText = text, data: false);

    public void AddLog(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        Post(() =>
        {
            if (Log.Count >= MaxLogLines)
            {
                Log.RemoveAt(0);
            }

            Log.Add(line);
            OnPropertyChanged(nameof(Log));
        }, data: false);
    }

    /// <summary>Stores the final data and the one-line result.</summary>
    public void SetResult(object? result, string? summary) => Post(() =>
    {
        Result = result;
        if (summary is not null)
        {
            Summary = summary;
        }
    }, data: false);

    public void SetSummary(string summary) => Post(() => Summary = summary, data: false);

    /// <summary>Marks the run as failed with a user-facing reason; the work may return normally afterwards.</summary>
    public void Fail(string message)
    {
        _failRequested = true;
        Post(() => Error = message, data: false);
    }

    /// <summary>Runs <paramref name="apply"/> on the UI thread, then notifies <see cref="Data"/> watchers.</summary>
    public void Post(Action apply) => Post(apply, data: true);

    /// <summary>An <see cref="IProgress{T}"/> whose handler runs on the UI thread (and then notifies <see cref="Data"/> watchers).</summary>
    public IProgress<T> CreateProgress<T>(Action<T> handler) => new Reporter<T>(this, handler);

    private void Post(Action apply, bool data)
    {
        void Run()
        {
            apply();
            if (data)
            {
                OnPropertyChanged(nameof(Data));
            }
        }

        if (_ui is null)
        {
            lock (_inlineGate)
            {
                Run();
            }
        }
        else if (SynchronizationContext.Current == _ui)
        {
            Run();
        }
        else
        {
            _ui.Post(static s => ((Action)s!)(), (Action)Run);
        }
    }

    // ---- Lifecycle (TaskManager) ---------------------------------------------------------------------------------------

    /// <summary>Queues the final state behind every update the work posted, then completes <see cref="Completion"/>.</summary>
    internal void Finish(Exception? exception, Action<AppTask> ended) => Post(() =>
    {
        if (exception is OperationCanceledException && _cts.IsCancellationRequested)
        {
            State = TaskState.Cancelled;
        }
        else if (exception is not null)
        {
            Error ??= exception.Message;
            State = TaskState.Failed;
        }
        else if (_failRequested)
        {
            State = TaskState.Failed;
        }
        else
        {
            State = _cts.IsCancellationRequested ? TaskState.Cancelled : TaskState.Succeeded;
        }

        EndedAt = DateTimeOffset.Now;
        OnPropertyChanged(nameof(Duration));
        try
        {
            ended(this);
        }
        finally
        {
            _done.TrySetResult();
        }
    }, data: false);

    /// <summary>Drops the large parts (result, live data, log) of a finished task; History keeps only the summary.</summary>
    internal void ReleaseData()
    {
        if (IsRunning)
        {
            return;
        }

        Result = null;
        Data = null;
        Log.Clear();
    }

    private sealed class Reporter<T>(AppTask task, Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => task.Post(() => handler(value));
    }
}
