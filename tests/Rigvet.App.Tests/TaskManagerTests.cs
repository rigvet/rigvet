using System.Collections.Concurrent;
using Rigvet.App.Tasks;
using Rigvet.App.ViewModels;
using Xunit;

namespace Rigvet.App.Tests;

/// <summary>TaskManager / AppTask without a UI: a queue stands in for the UI thread, so marshalling is observable.</summary>
public sealed class TaskManagerTests
{
    /// <summary>A "UI thread" that runs posted work only when the test pumps it.</summary>
    private sealed class QueueContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

        public bool IsEmpty => _queue.IsEmpty;

        public void Pump()
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                while (_queue.TryDequeue(out var work))
                {
                    work.Callback(work.State);
                }
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public void PumpUntil(Func<bool> condition)
        {
            var deadline = Environment.TickCount64 + 10_000;
            while (!condition())
            {
                Assert.True(Environment.TickCount64 < deadline, "Timed out.");
                Pump();
                Thread.Sleep(2);
            }
        }
    }

    [Fact]
    public void Work_runs_off_the_ui_thread_and_updates_arrive_only_through_the_ui_queue()
    {
        var ui = new QueueContext();
        var manager = new TaskManager(ui: ui);
        var gate = new SemaphoreSlim(0);
        int? workThread = null;
        var task = manager.Start(PageKind.Benchmark, "E:", async (t, ct) =>
        {
            workThread = Environment.CurrentManagedThreadId;
            t.SetProgress(0.25, "quarter");
            t.AddLog("step one");
            t.Post(() => t.SetSummary("posted"));
            await gate.WaitAsync(ct);
            t.SetResult(42, "done");
        });

        Assert.True(task.IsRunning);
        Assert.Same(task, manager.Latest(PageKind.Benchmark));
        Assert.Equal(1, manager.RunningCount);
        SpinWait.SpinUntil(() => !ui.IsEmpty, 5000);
        Assert.Null(task.Progress); // not applied until the UI queue runs
        Assert.Empty(task.Log);

        var changes = new List<string?>();
        task.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        ui.PumpUntil(() => task.Log.Count == 1 && task.Summary == "posted");
        Assert.Equal(0.25, task.Progress);
        Assert.Equal("quarter", task.StatusText);
        Assert.Contains(nameof(AppTask.Data), changes);
        Assert.NotEqual(Environment.CurrentManagedThreadId, workThread);

        gate.Release();
        ui.PumpUntil(() => task.Completion.IsCompleted);
        Assert.Equal(TaskState.Succeeded, task.State);
        Assert.Equal(42, task.Result);
        Assert.Equal("done", task.Summary);
        Assert.NotNull(task.EndedAt);
        Assert.False(manager.HasRunning);
    }

    [Fact]
    public void Only_one_task_per_kind_runs_and_other_kinds_run_alongside()
    {
        var ui = new QueueContext();
        var manager = new TaskManager(ui: ui);
        var started = 0;
        Task Work(AppTask t, CancellationToken ct)
        {
            Interlocked.Increment(ref started);
            return Task.Delay(Timeout.Infinite, ct);
        }

        var first = manager.Start(PageKind.Ping, "1.1.1.1", Work);
        var again = manager.Start(PageKind.Ping, "8.8.8.8", Work);
        var other = manager.Start(PageKind.Traceroute, "1.1.1.1", Work);

        Assert.Same(first, again); // "starting again" just returns the running task
        Assert.Equal("1.1.1.1", again.Title);
        Assert.NotSame(first, other);
        Assert.Equal(2, manager.RunningCount);
        Assert.True(manager.IsRunning(PageKind.Ping));

        manager.CancelAll();
        ui.PumpUntil(() => first.Completion.IsCompleted && other.Completion.IsCompleted);
        Assert.Equal(TaskState.Cancelled, first.State);
        Assert.Equal(TaskState.Cancelled, other.State);
        Assert.Equal(2, started);
        Assert.False(manager.HasRunning);
    }

    [Fact]
    public void Cancel_ends_as_cancelled_and_failures_end_as_failed_with_a_message()
    {
        var ui = new QueueContext();
        var manager = new TaskManager(ui: ui);
        var ended = new List<AppTask>();
        manager.TaskEnded += (_, t) => ended.Add(t);

        var cancelled = manager.Start(PageKind.SpeedTest, "x", (t, ct) => Task.Delay(Timeout.Infinite, ct));
        cancelled.Cancel();
        ui.PumpUntil(() => cancelled.Completion.IsCompleted);
        Assert.Equal(TaskState.Cancelled, cancelled.State);

        var thrown = manager.Start(PageKind.Ping, "x", (_, _) => throw new InvalidOperationException("boom"));
        ui.PumpUntil(() => thrown.Completion.IsCompleted);
        Assert.Equal(TaskState.Failed, thrown.State);
        Assert.Equal("boom", thrown.Error);

        var reported = manager.Start(PageKind.Format, "disk", (t, _) =>
        {
            t.Fail("The drive changed.");
            return Task.CompletedTask;
        }, destructive: true);
        ui.PumpUntil(() => reported.Completion.IsCompleted);
        Assert.Equal(TaskState.Failed, reported.State);
        Assert.Equal("The drive changed.", reported.Error);
        Assert.True(reported.IsDestructive);

        Assert.Equal([cancelled, thrown, reported], ended);
        reported.Cancel(); // after the end: no effect, no exception
        Assert.Equal(TaskState.Failed, reported.State);
    }

    [Fact]
    public void Log_is_bounded_and_older_tasks_of_a_kind_drop_their_data()
    {
        var ui = new QueueContext();
        var manager = new TaskManager(ui: ui);
        var first = manager.Start(PageKind.Flash, "img", (t, _) =>
        {
            for (var i = 0; i < AppTask.DefaultMaxLogLines + 50; i++)
            {
                t.AddLog("line " + i);
            }

            t.AddLog("   "); // blank lines are ignored
            t.SetResult(new byte[1024], "ok");
            return Task.CompletedTask;
        }, data: new object());
        ui.PumpUntil(() => first.Completion.IsCompleted);
        Assert.Equal(AppTask.DefaultMaxLogLines, first.Log.Count);
        Assert.Equal("line 50", first.Log[0]);
        Assert.Equal("line " + (AppTask.DefaultMaxLogLines + 49), first.Log[^1]);
        Assert.NotNull(first.Result);

        // A newer run of the same tool: the old one keeps only its summary (History), not its buffers.
        var second = manager.Start(PageKind.Flash, "img2", (_, _) => Task.CompletedTask);
        Assert.Null(first.Result);
        Assert.Null(first.Data);
        Assert.Empty(first.Log);
        Assert.Equal("ok", first.Summary);
        Assert.Same(second, manager.Latest(PageKind.Flash));
        ui.PumpUntil(() => second.Completion.IsCompleted);

        manager.ClearFinished();
        Assert.Empty(manager.Tasks);
    }

    [Fact]
    public async Task Finished_tasks_are_written_to_history_and_WaitAll_reports_stragglers()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rigvet-tasks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ui = new QueueContext();
            var store = new HistoryStore(Path.Combine(dir, HistoryStore.FileName));
            var manager = new TaskManager(store, ui);
            var task = manager.Start(PageKind.Ping, "1.1.1.1", (t, _) =>
            {
                t.SetSummary("4 sent, 4 received");
                return Task.CompletedTask;
            });
            ui.PumpUntil(() => task.Completion.IsCompleted);
            var entry = Assert.Single(store.Load());
            Assert.Equal(task.HistoryId, entry.Id);
            Assert.Equal("Ping", entry.Tool);
            Assert.Equal("Succeeded", entry.State);
            Assert.Equal("4 sent, 4 received", entry.Summary);

            var stuck = manager.Start(PageKind.Traceroute, "x", (_, ct) => Task.Delay(Timeout.Infinite, ct));
            Assert.False(await manager.WaitAllAsync(TimeSpan.FromMilliseconds(50)));
            Assert.True(stuck.IsRunning);
            stuck.Cancel();
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
