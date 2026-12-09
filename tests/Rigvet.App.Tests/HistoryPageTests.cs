using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rigvet.App.Services;
using Rigvet.App.Settings;
using Rigvet.App.Tasks;
using Rigvet.App.ViewModels;
using Rigvet.App.Views;
using Rigvet.Core.Safety;
using Xunit;

namespace Rigvet.App.Tests;

public sealed class HistoryPageTests
{
    private static void PumpUntil(Func<bool> condition)
    {
        var deadline = Environment.TickCount64 + 10_000;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < deadline, "Timed out waiting for the History page.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static List<string> AllText(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? string.Empty)];

    [Fact]
    public void History_lists_session_tasks_stored_summaries_and_audit_runs_and_clears_only_its_own_file()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("en");
            var dir = Path.Combine(Path.GetTempPath(), "rigvet-historypage-" + Guid.NewGuid().ToString("N"));
            var services = new AppServices(TestAppBuilder.Backend, new SettingsStore(Path.Combine(dir, "settings.json")), new AppSettings());
            var store = Assert.IsType<HistoryStore>(services.Tasks.History);
            Assert.Equal(Path.Combine(dir, "history.json"), store.FilePath); // portable: next to settings.json
            var audit = new AuditLog(Path.Combine(dir, "audit.log"));
            var t0 = DateTimeOffset.Now.AddDays(-1);
            audit.Append(new AuditEntry(t0, "flash", new DiskIdentity(2, "S", 16_000_000_000, "Kingston DT"), "debian.iso", "ok", false, "verified"));
            store.Add(new HistoryEntry("earlier", "SpeedTest", "speed.cloudflare.com", "Succeeded", t0.AddHours(1), t0.AddHours(1).AddSeconds(30),
                "Download 500 Mbit/s"));
            var auditBefore = File.ReadAllText(audit.Path);

            var task = services.Tasks.Start(PageKind.Ping, "1.1.1.1", (t, _) =>
            {
                t.SetSummary("4 sent, 4 received");
                return Task.CompletedTask;
            });
            PumpUntil(() => task.Completion.IsCompleted);

            var opened = new List<PageKind>();
            services.Navigate = opened.Add;
            using var page = new HistoryViewModel(services, audit);
            var window = new Window { Content = new HistoryView { DataContext = page }, Width = 1100, Height = 800 };
            window.Show();
            try
            {
                page.SetActive(true);
                PumpUntil(() => !page.IsBusy && page.Rows.Count == 3);
                Assert.Equal(["Ping", "Speed test", "Flash image"], page.Rows.Select(r => r.ToolText));
                Assert.Equal(["This session", "Earlier session (summary only)", "Audit log"], page.Rows.Select(r => r.SourceText));
                Assert.True(page.Rows[0].IsSuccess);
                var texts = AllText(window);
                Assert.Contains("4 sent, 4 received", texts);
                Assert.Contains("Kingston DT", texts);
                Assert.DoesNotContain(texts, t => t.StartsWith('[') && t.EndsWith(']'));

                // The session task is still the newest Ping: its row opens the Ping page.
                page.OpenCommand.Execute(page.Rows[0]);
                Assert.Equal([PageKind.Ping], opened);
                Assert.False(page.HasSelected);

                // Older entries show their stored summary in the details panel.
                page.OpenCommand.Execute(page.Rows[1]);
                PumpUntil(() => page.HasSelected);
                Assert.Contains("Download 500 Mbit/s", AllText(window));

                // A new task appears live while the page is open.
                var running = services.Tasks.Start(PageKind.Traceroute, "1.1.1.1", (_, ct) => Task.Delay(Timeout.Infinite, ct));
                PumpUntil(() => page.Rows.Count == 4);
                Assert.True(page.Rows[0].IsRunning);
                Assert.Equal("Running", page.Rows[0].StateText);
                running.Cancel();
                PumpUntil(() => page.Rows[0].IsWarning);

                // Clear: history.json and finished session tasks go; the audit log is never touched.
                page.AskClearCommand.Execute(null);
                page.ConfirmClearCommand.Execute(null);
                PumpUntil(() => page.Rows.Count == 1);
                Assert.Equal("Audit log", page.Rows[0].SourceText);
                Assert.False(File.Exists(store.FilePath));
                Assert.Empty(services.Tasks.Tasks);
                Assert.Equal(auditBefore, File.ReadAllText(audit.Path));
            }
            finally
            {
                window.Close();
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void Audit_log_page_links_to_History()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("en");
            var vm = new MainViewModel(TestAppBuilder.Services);
            try
            {
                vm.Navigate(PageKind.AuditLog);
                var audit = Assert.IsType<AuditLogViewModel>(vm.CurrentPage);
                audit.OpenHistoryCommand.Execute(null);
                Assert.IsType<HistoryViewModel>(vm.CurrentPage);
                Assert.Null(vm.SelectedTab); // History isn't a sidebar entry
                Assert.All(vm.NavGroups, g => Assert.Null(g.Selected));

                vm.Navigate(PageKind.Benchmark); // the sidebar works again afterwards
                Assert.Equal(PageKind.Benchmark, vm.SelectedTab?.Kind);
            }
            finally
            {
                vm.Dispose();
            }
        });
    }
}
