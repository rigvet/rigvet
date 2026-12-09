using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rigvet.App.ViewModels;
using Rigvet.App.ViewModels.Storage;
using Rigvet.App.Views;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Format;
using Rigvet.Core.Helper;
using Xunit;

namespace Rigvet.App.Tests;

public sealed class FormatPageTests
{
    private static void Pump()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void PumpUntil(Func<bool> done, int timeoutMs = 15_000)
    {
        var sw = Stopwatch.StartNew();
        while (!done() && sw.ElapsedMilliseconds < timeoutMs)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        Assert.True(done(), "Timed out waiting for the page.");
    }

    [Fact]
    public void Format_page_renders_and_lists_only_non_system_disks()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.Tasks.ClearFinished(); // no task left over from another test
            TestAppBuilder.Services.SetLanguage("en");
            var vm = new MainViewModel(TestAppBuilder.Services);
            var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
            window.Show();
            try
            {
                vm.Navigate(PageKind.Format);
                Pump();
                var page = Assert.IsType<FormatViewModel>(vm.CurrentPage);
                Pump();

                // The system disk (0) is hidden; the USB drive is offered.
                var choice = Assert.Single(page.Picker.Choices);
                Assert.Equal(1, choice.Disk.Number);
                Assert.False(page.CanFormat);

                page.Picker.Selected = choice;
                Pump();
                Assert.Equal(FormatFileSystem.ExFat, page.SelectedFileSystem.Value); // 2 TB: exFAT by default
                Assert.Equal(PartitionScheme.Mbr, page.SelectedScheme.Value);
                Assert.Contains("SanDisk Extreme 55AE", page.Summary, StringComparison.Ordinal);
                Assert.Contains("E: Backup", page.Summary, StringComparison.Ordinal);
                Assert.True(page.CanFormat);

                var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
                Assert.Contains("Format", texts);
                Assert.Contains("File system", texts);
                var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "FormatButton");
                Assert.True(button.IsEffectivelyEnabled);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Options_are_validated_per_file_system()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.Tasks.ClearFinished(); // no task left over from another test
            TestAppBuilder.Services.SetLanguage("en");
            using var page = new FormatViewModel(TestAppBuilder.Services);
            page.SetActive(true);
            Pump();
            page.Picker.Selected = page.Picker.Choices[0];

            page.SelectedFileSystem = page.FileSystems.Single(f => f.Value == FormatFileSystem.Fat32);
            Assert.True(page.ShowCustomFat32Note); // 2 TB FAT32 is written by Rigvet
            Assert.False(page.HasPlanError);

            page.Label = "photos";
            Assert.Equal("PHOTOS", page.NormalizedLabel);
            Assert.False(page.HasLabelError);

            page.Label = "MUCH TOO LONG";
            Assert.True(page.HasLabelError);
            Assert.False(page.CanFormat);

            page.Label = "A.B";
            Assert.True(page.HasLabelError);

            page.SelectedFileSystem = page.FileSystems.Single(f => f.Value == FormatFileSystem.Ntfs);
            Assert.False(page.HasLabelError);
            Assert.False(page.ShowCustomFat32Note);
            Assert.True(page.CanFormat);
        });
    }

    [Fact]
    public void Format_confirms_then_runs_the_helper_and_shows_the_drive_letter()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.Tasks.ClearFinished(); // no task left over from another test
            TestAppBuilder.Services.SetLanguage("en");
            var backend = TestAppBuilder.Backend;
            var previous = backend.Helper;
            var handler = new FakeFormatHandler();
            backend.Helper = new PipeHelperLauncher(handler);
            try
            {
                using var page = new FormatViewModel(TestAppBuilder.Services, new DestructiveConfirmViewModel((_, _) => Task.CompletedTask));
                page.SetActive(true);
                Pump();
                page.Picker.Selected = page.Picker.Choices[0];
                page.Label = "  New Disk ";

                var run = page.FormatCommand.ExecuteAsync(null);
                PumpUntil(() => page.Confirm.IsOpen);
                Assert.Equal("2 TB", page.Confirm.ExpectedText);
                Assert.Contains("SanDisk Extreme 55AE", page.Confirm.Summary, StringComparison.Ordinal);
                Assert.False(page.Confirm.CanConfirm);
                Assert.Null(handler.Request); // nothing happens before the typed confirmation

                page.Confirm.Typed = "2tb";
                Assert.True(page.Confirm.CanConfirm);
                page.Confirm.ConfirmCommand.Execute(null);
                PumpUntil(() => run.IsCompleted);

                Assert.Null(page.Error);
                var request = Assert.IsType<FormatRequest>(handler.Request);
                Assert.Equal(1, request.Target.Number);
                Assert.Equal("323130", request.Target.SerialNumber);
                Assert.Equal(2_000_365_289_472, request.Target.SizeBytes);
                Assert.Equal(FormatFileSystem.ExFat, request.FileSystem);
                Assert.Equal("New Disk", request.Label);
                Assert.False(request.Full); // quick by default
                Assert.Contains("F:", page.ResultText, StringComparison.Ordinal);
                Assert.Contains("fake step", page.Log);
                Assert.Equal(100, page.Progress);
            }
            finally
            {
                backend.Helper = previous;
            }
        });
    }

    [Fact]
    public void Quick_is_the_default_and_full_format_sends_the_flag_with_a_stronger_confirmation()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.Tasks.ClearFinished(); // no task left over from another test
            TestAppBuilder.Services.SetLanguage("en");
            var backend = TestAppBuilder.Backend;
            var previous = backend.Helper;
            var handler = new FakeFormatHandler();
            backend.Helper = new PipeHelperLauncher(handler);
            var vm = new MainViewModel(TestAppBuilder.Services);
            var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
            window.Show();
            try
            {
                vm.Navigate(PageKind.Format);
                Pump();
                var page = Assert.IsType<FormatViewModel>(vm.CurrentPage);
                Pump();
                page.Picker.Selected = page.Picker.Choices[0];
                Pump();

                var radios = window.GetVisualDescendants().OfType<RadioButton>().ToList();
                var quick = radios.Single(r => r.Name == "QuickRadio");
                var full = radios.Single(r => r.Name == "FullRadio");
                Assert.True(quick.IsChecked);
                Assert.False(full.IsChecked);
                Assert.True(page.IsQuick);
                Assert.False(page.ShowFullEstimate);

                full.IsChecked = true;
                Pump();
                Assert.True(page.IsFull);
                Assert.False(page.IsQuick);
                Assert.True(page.ShowFullEstimate);
                Assert.Contains("30 MB/s", page.FullEstimate, StringComparison.Ordinal);
                var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
                Assert.Contains(texts, t => t.StartsWith("Full format (overwrite the whole drive with zeros", StringComparison.Ordinal));
                Assert.Contains(page.FullEstimate, texts);

                // Run it on a page with an instant countdown: the helper gets Full = true after the stronger confirmation.
                using var instant = new FormatViewModel(TestAppBuilder.Services, new DestructiveConfirmViewModel((_, _) => Task.CompletedTask));
                instant.SetActive(true);
                Pump();
                instant.Picker.Selected = instant.Picker.Choices[0];
                instant.IsFull = true;
                var run = instant.FormatCommand.ExecuteAsync(null);
                PumpUntil(() => instant.Confirm.IsOpen);
                Assert.Contains("every sector", instant.Confirm.Summary, StringComparison.Ordinal);
                instant.Confirm.Typed = "2 TB";
                instant.Confirm.ConfirmCommand.Execute(null);
                PumpUntil(() => run.IsCompleted);

                Assert.Null(instant.Error);
                Assert.True(Assert.IsType<FormatRequest>(handler.Request).Full);
            }
            finally
            {
                window.Close();
                backend.Helper = previous;
            }
        });
    }

    [Fact]
    public void Cancelling_the_confirmation_runs_nothing()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.Tasks.ClearFinished(); // no task left over from another test
            TestAppBuilder.Services.SetLanguage("en");
            var backend = TestAppBuilder.Backend;
            var previous = backend.Helper;
            var handler = new FakeFormatHandler();
            backend.Helper = new PipeHelperLauncher(handler);
            try
            {
                using var page = new FormatViewModel(TestAppBuilder.Services);
                page.SetActive(true);
                Pump();
                page.Picker.Selected = page.Picker.Choices[0];
                var run = page.FormatCommand.ExecuteAsync(null);
                PumpUntil(() => page.Confirm.IsOpen);
                Assert.False(page.CanFormat);
                page.Confirm.CancelCommand.Execute(null);
                PumpUntil(() => run.IsCompleted);
                Assert.Null(handler.Request);
                Assert.Null(page.ResultText);
                Assert.True(page.CanFormat);
            }
            finally
            {
                backend.Helper = previous;
            }
        });
    }

    private sealed class FakeFormatHandler : IHelperCommandHandler
    {
        public string Command => HelperCommands.FormatDisk;

        public FormatRequest? Request { get; private set; }

        public Task<JsonElement?> HandleAsync(HelperRequest request, IHelperReporter reporter, CancellationToken cancellationToken)
        {
            Request = request.Payload!.Value.Deserialize(FormatJsonContext.Default.FormatRequest);
            reporter.Log("fake step");
            reporter.Progress(0.5, "half");
            var result = new FormatResult(Request!.FileSystem, Request.Scheme, Request.Label, 1 << 20, Request.Target.SizeBytes - (1 << 20), false, "F", false);
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(result, FormatJsonContext.Default.FormatResult));
        }
    }

    /// <summary>A helper "launched" in-process: a HelperHost on one end of a local pipe, no UAC.</summary>
    private sealed class PipeHelperLauncher(IHelperCommandHandler handler) : IHelperLauncher
    {
        private const string Nonce = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

        public bool IsSupported => true;

        public async Task<HelperClient> StartAsync(CancellationToken cancellationToken = default)
        {
            var name = "rigvet-format-test-" + Guid.NewGuid().ToString("N");
            var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            var accept = server.WaitForConnectionAsync(cancellationToken);
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
            await accept.ConfigureAwait(false);
            _ = Task.Run(() => new HelperHost([handler], Nonce, new PingResult(true, 1, "test")).RunAsync(server, CancellationToken.None), CancellationToken.None);
            var helper = new HelperClient(client);
            await helper.HandshakeAsync(Nonce, cancellationToken).ConfigureAwait(false);
            return helper;
        }
    }
}
