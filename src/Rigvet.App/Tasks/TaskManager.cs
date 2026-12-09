using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Rigvet.App.ViewModels;

namespace Rigvet.App.Tasks;

/// <summary>
/// Owns the long runs of the tool pages (<see cref="AppTask"/>), so they survive page changes. One running task per
/// <see cref="PageKind"/>; the newest task of a kind keeps its data for the page to show, older ones keep only their
/// summary. No timers: the manager only reacts to its tasks. All members are used on the UI thread.
/// </summary>
public sealed class TaskManager : ObservableObject
{
    /// <summary>Tasks kept in <see cref="Tasks"/> for this session (the newest; History reads older ones from disk).</summary>
    public const int MaxSessionTasks = 100;

    private readonly SynchronizationContext? _ui;
    private int _nextId;

    /// <param name="history">Where finished tasks are summarized; null keeps no history (tests).</param>
    /// <param name="ui">The UI thread's context; null captures the caller's context on each <see cref="Start"/>.</param>
    public TaskManager(HistoryStore? history = null, SynchronizationContext? ui = null)
    {
        History = history;
        _ui = ui;
    }

    public HistoryStore? History { get; }

    /// <summary>This session's tasks, newest first.</summary>
    public ObservableCollection<AppTask> Tasks { get; } = [];

    public IReadOnlyList<AppTask> Running => [.. Tasks.Where(t => t.IsRunning)];

    public int RunningCount => Tasks.Count(t => t.IsRunning);

    public bool HasRunning => RunningCount > 0;

    /// <summary>Raised on the UI thread after a task reached its final state (and was written to History).</summary>
    public event EventHandler<AppTask>? TaskEnded;

    /// <summary>Raised when a task starts or ends (sidebar markers, the History badge).</summary>
    public event EventHandler? RunningChanged;

    public AppTask? RunningTask(PageKind kind) => Tasks.FirstOrDefault(t => t.Kind == kind && t.IsRunning);

    public bool IsRunning(PageKind kind) => RunningTask(kind) is not null;

    /// <summary>The newest task of this kind, running or finished this session; a page attaches to it when opened.</summary>
    public AppTask? Latest(PageKind kind) => Tasks.FirstOrDefault(t => t.Kind == kind);

    /// <summary>
    /// Starts <paramref name="work"/> on the thread pool. If a task of this kind is already running, nothing new starts
    /// and that task is returned. The work reports through the task's thread-safe methods; throwing
    /// <see cref="OperationCanceledException"/> after <see cref="AppTask.Cancel"/> ends it as Cancelled, any other
    /// exception as Failed.
    /// </summary>
    public AppTask Start(PageKind kind, string title, Func<AppTask, CancellationToken, Task> work, object? data = null,
        bool destructive = false)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (RunningTask(kind) is { } running)
        {
            return running;
        }

        // Only the newest task of a kind keeps its data; drop the big parts of the one it replaces.
        Latest(kind)?.ReleaseData();

        var task = new AppTask(++_nextId, kind, title, destructive, data, _ui ?? SynchronizationContext.Current, AppTask.DefaultMaxLogLines);
        Tasks.Insert(0, task);
        while (Tasks.Count > MaxSessionTasks)
        {
            Tasks.RemoveAt(Tasks.Count - 1);
        }

        NotifyRunning();
        var token = task.Token;
        _ = Task.Run(async () =>
        {
            Exception? failure = null;
            try
            {
                await work(task, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            task.Finish(failure, OnEnded);
        }, CancellationToken.None);
        return task;
    }

    /// <summary>Cancels every running task (app exit).</summary>
    public void CancelAll()
    {
        foreach (var t in Running)
        {
            t.Cancel();
        }
    }

    /// <summary>Waits until every running task has ended, or the timeout passed. True if all ended.</summary>
    public async Task<bool> WaitAllAsync(TimeSpan timeout)
    {
        var pending = Running.Select(t => t.Completion).ToList();
        if (pending.Count == 0)
        {
            return true;
        }

        var all = Task.WhenAll(pending);
        return await Task.WhenAny(all, Task.Delay(timeout)) == all;
    }

    /// <summary>Forgets finished tasks of this session (History "Clear", tests). Running tasks stay.</summary>
    public void ClearFinished()
    {
        foreach (var t in Tasks.Where(t => !t.IsRunning).ToList())
        {
            t.ReleaseData();
            Tasks.Remove(t);
        }
    }

    /// <summary>The persisted form of a finished task.</summary>
    public static HistoryEntry ToEntry(AppTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return new HistoryEntry(task.HistoryId, task.Kind.ToString(), task.Title, task.State.ToString(), task.StartedAt, task.EndedAt,
            task.Summary, task.Error);
    }

    private void OnEnded(AppTask task)
    {
        History?.Add(ToEntry(task));
        NotifyRunning();
        TaskEnded?.Invoke(this, task);
    }

    private void NotifyRunning()
    {
        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(HasRunning));
        RunningChanged?.Invoke(this, EventArgs.Empty);
    }
}
