using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rigvet.App.ViewModels;
using Rigvet.App.Views;
using Rigvet.Core.Safety;
using Xunit;

namespace Rigvet.App.Tests;

public sealed class AuditLogPageTests
{
    private static void Pump()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void PumpUntil(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < deadline, "Timed out waiting for the audit log page.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Pump();
    }

    private static List<string> AllText(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? string.Empty)];

    private static (Window Window, AuditLogViewModel Page) Show(AuditLog log, Func<string, bool>? openFolder = null)
    {
        var page = new AuditLogViewModel(TestAppBuilder.Services, log, openFolder ?? (_ => true));
        var window = new Window { Content = new AuditLogView { DataContext = page }, Width = 1100, Height = 760 };
        window.Show();
        page.SetActive(true);
        PumpUntil(() => !page.IsBusy);
        return (window, page);
    }

    [Fact]
    public void Page_shows_entries_filters_and_clears_the_log()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("en");
            var dir = Path.Combine(Path.GetTempPath(), "rigvet-auditpage-" + Guid.NewGuid().ToString("N"));
            var log = new AuditLog(Path.Combine(dir, "audit.log"));
            var disk = new DiskIdentity(3, "SER-42", 32_000_000_000, "SanDisk Ultra");
            log.Append(new AuditEntry(DateTimeOffset.Now.AddMinutes(-2), "format", disk, "exFAT on MBR, label \"STICK\"", "ok", false));
            File.AppendAllText(log.Path, "garbage\n", new UTF8Encoding(false));
            log.Append(new AuditEntry(DateTimeOffset.Now.AddMinutes(-1), "flash", disk, "ubuntu.iso", "refused", true, "size changed"));
            log.Append(new AuditEntry(DateTimeOffset.Now, "clean", null, "TempFiles", "ok", false, "deleted 3"));
            string? opened = null;
            var (window, page) = Show(log, f => { opened = f; return true; });
            try
            {
                Assert.Equal(3, page.TotalCount);
                Assert.Equal(["clean", "flash", "format"], page.Rows.Select(r => r.Entry.Action)); // newest first
                var texts = AllText(window);
                Assert.Contains("Audit log", texts);
                Assert.Contains("3 entries", texts);
                Assert.Contains(texts, t => t.Contains("1 line couldn't be read", StringComparison.Ordinal));
                Assert.Contains("Refused", texts);
                Assert.Contains("Dry run", texts);
                Assert.Contains("Flash image", texts);
                Assert.Contains(texts, t => t.Contains("SanDisk Ultra", StringComparison.Ordinal) && t.Contains("SER-42", StringComparison.Ordinal));
                Assert.DoesNotContain(texts, t => t.StartsWith('[') && t.EndsWith(']'));
                Assert.True(page.Rows.Single(r => r.Entry.Action == "flash").IsDanger);
                Assert.True(page.Rows.Single(r => r.Entry.Action == "clean").IsSuccess);

                page.SelectedResult = page.ResultChoices.Single(c => c.Value == "ok");
                Pump();
                Assert.Equal(["clean", "format"], page.Rows.Select(r => r.Entry.Action));
                Assert.Equal("2 of 3 entries", page.CountText);
                page.SelectedAction = page.ActionChoices.Single(c => c.Value == "flash");
                Pump();
                Assert.True(page.HasNoMatches);
                page.SelectedAction = page.ActionChoices[0];
                page.SelectedResult = page.ResultChoices[0];

                page.OpenFolderCommand.Execute(null);
                Assert.Equal(dir, opened);

                Assert.True(page.AskClearCommand.CanExecute(null));
                page.AskClearCommand.Execute(null);
                Pump();
                Assert.True(page.IsConfirmOpen);
                Assert.Contains(AllText(window), t => t.Contains("Delete the audit log file?", StringComparison.Ordinal));
                var clear = page.ConfirmClearCommand.ExecuteAsync(null);
                PumpUntil(() => clear.IsCompleted && !page.IsBusy);
                Assert.False(File.Exists(log.Path));
                Assert.True(page.IsEmpty);
                Assert.Empty(page.Rows);
                Assert.Equal("The audit log was deleted.", page.Notice);
                Assert.False(page.AskClearCommand.CanExecute(null));
            }
            finally
            {
                window.Close();
                page.Dispose();
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
        });
    }

    [Fact]
    public void Missing_log_shows_the_empty_state()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("en");
            var dir = Path.Combine(Path.GetTempPath(), "rigvet-auditpage-" + Guid.NewGuid().ToString("N"));
            var (window, page) = Show(new AuditLog(Path.Combine(dir, "audit.log")));
            try
            {
                Assert.True(page.IsEmpty);
                Assert.False(page.HasEntries);
                Assert.Contains(AllText(window), t => t.StartsWith("No entries yet.", StringComparison.Ordinal));
                page.OpenFolderCommand.Execute(null);
                Assert.True(page.NoticeIsError); // the folder doesn't exist yet
                Assert.False(Directory.Exists(dir)); // nothing was created

                TestAppBuilder.Services.SetLanguage("ru");
                Pump();
                Assert.DoesNotContain(AllText(window), t => t.StartsWith('[') && t.EndsWith(']'));
            }
            finally
            {
                TestAppBuilder.Services.SetLanguage("en");
                window.Close();
                page.Dispose();
            }
        });
    }
}
