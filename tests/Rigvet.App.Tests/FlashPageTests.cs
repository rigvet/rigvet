using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rigvet.App.ViewModels;
using Rigvet.App.ViewModels.Storage;
using Rigvet.App.Views;
using Rigvet.Core.Models;
using Rigvet.Core.Safety;
using Xunit;

namespace Rigvet.App.Tests;

public sealed class FlashPageTests
{
    private static void Pump()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    /// <summary>Runs the UI loop until <paramref name="done"/> holds (async work hops through the thread pool).</summary>
    private static void PumpUntil(Func<bool> done, int timeoutMs = 15_000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (!done())
        {
            Assert.True(Environment.TickCount64 < until, "Timed out waiting for the page.");
            Pump();
            Thread.Sleep(10);
        }

        Pump();
    }

    private static void Snap(Window window, string name)
    {
        var dir = Environment.GetEnvironmentVariable("RIGVET_SCREENSHOTS") ?? Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(dir);
        Pump();
        window.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static IEnumerable<string> AllText(Visual root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? string.Empty);

    /// <summary>A small raw image with an MBR partition entry (and optionally an ISO 9660 descriptor).</summary>
    private static string WriteImage(string name, bool iso = false)
    {
        var data = new byte[40_000];
        data[446] = 0x80;
        data[450] = iso ? (byte)0x00 : (byte)0x0C;
        data[458] = 0x10;
        data[510] = 0x55;
        data[511] = 0xAA;
        if (iso)
        {
            data[0x8000] = 1;
            "CD001"u8.CopyTo(data.AsSpan(0x8001));
        }

        var path = Path.Combine(Path.GetTempPath(), $"rigvet-flashpage-{Guid.NewGuid():N}-{name}");
        File.WriteAllBytes(path, data);
        return path;
    }

    private static (MainWindow Window, MainViewModel Vm, FlashViewModel Page) OpenFlash()
    {
        TestAppBuilder.Services.SetLanguage("en");
        var vm = new MainViewModel(TestAppBuilder.Services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        Pump();
        vm.Navigate(PageKind.Flash);
        var page = Assert.IsType<FlashViewModel>(vm.CurrentPage);
        PumpUntil(() => !page.Picker.IsLoading && page.Picker.Choices.Count > 0);
        return (window, vm, page);
    }

    [Fact]
    public void Page_renders_with_target_list_and_disabled_flash_button()
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.Tasks.ClearFinished(); // no task left over from another test
            var (window, vm, page) = OpenFlash();
            try
            {
                var texts = AllText(window).ToList();
                Assert.Contains("Flash image to USB", texts);
                Assert.Contains("Choose image…", texts);
                Assert.Contains("No image chosen.", texts);

                // The system disk (0) is never offered; the USB drive is.
                Assert.DoesNotContain(page.Picker.Choices, c => c.Disk.Number == 0);
                Assert.Contains(page.Picker.Choices, c => c.Disk.Number == 1);
                Assert.False(page.FlashCommand.CanExecute(null));
                Assert.NotNull(window.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.Name == "FlashButton"));
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Image_and_target_enable_flash_and_too_small_drives_block_it()
    {
        var path = WriteImage("disk.img");
        Ui.Run(() =>
        {
            TestAppBuilder.Services.Tasks.ClearFinished(); // no task left over from another test
            var (window, vm, page) = OpenFlash();
            try
            {
                var task = page.SetImageAsync(path);
                PumpUntil(() => task.IsCompleted);
                Assert.True(page.HasImage);
                Assert.Equal(Path.GetFileName(path), page.ImageName);
                Assert.Contains("MBR", page.ImageType, StringComparison.Ordinal);
                Assert.False(page.HasImageWarnings);

                page.Picker.Selected = page.Picker.Choices.Single(c => c.Disk.Number == 1);
                Pump();
                Assert.Null(page.Blocker);
                Assert.Contains("SanDisk", page.Summary, StringComparison.Ordinal);
                Assert.True(page.FlashCommand.CanExecute(null));
                Assert.Contains(AllText(window), t => t.Contains("Everything on that drive is erased", StringComparison.Ordinal));
                Snap(window, "flash");

                // A drive smaller than the image can't be chosen as a target for it.
                var tiny = new DiskInfo(5, "Tiny Card", "T1", null, 20_000, DiskBusType.Sd, DiskMediaType.Unknown, "MBR",
                    false, false, true, false, false, "Healthy", []);
                page.Picker.SetDisksForTest([tiny]);
                page.Picker.Selected = page.Picker.Choices.Single();
                Pump();
                Assert.NotNull(page.Blocker);
                Assert.Contains("larger than the drive", page.Blocker, StringComparison.Ordinal);
                Assert.False(page.FlashCommand.CanExecute(null));
            }
            finally
            {
                window.Close();
                vm.Dispose();
                File.Delete(path);
            }
        });
    }

    [Fact]
    public void Plain_iso_warns_and_unsupported_files_are_explained()
    {
        var iso = WriteImage("installer.iso", iso: true);
        var xz = WriteImage("image.img.xz");
        Ui.Run(() =>
        {
            TestAppBuilder.Services.Tasks.ClearFinished(); // no task left over from another test
            var (window, vm, page) = OpenFlash();
            try
            {
                var task = page.SetImageAsync(iso);
                PumpUntil(() => task.IsCompleted);
                Assert.Contains("ISO 9660", page.ImageType, StringComparison.Ordinal);
                Assert.Contains(page.ImageWarnings, w => w.Contains("isn't a hybrid image", StringComparison.Ordinal));

                task = page.SetImageAsync(xz);
                PumpUntil(() => task.IsCompleted);
                Assert.False(page.HasImage);
                Assert.True(page.HasImageError);
                Assert.Contains(".xz", page.ImageError, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
                vm.Dispose();
                File.Delete(iso);
                File.Delete(xz);
            }
        });
    }

    [Fact]
    public void Expected_checksum_is_compared_with_the_file()
    {
        var path = WriteImage("sum.img");
        var sha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        Ui.Run(() =>
        {
            TestAppBuilder.Services.Tasks.ClearFinished(); // no task left over from another test
            var (window, vm, page) = OpenFlash();
            try
            {
                var task = page.SetImageAsync(path);
                PumpUntil(() => task.IsCompleted);

                page.ExpectedHash = sha.ToUpperInvariant() + "  sum.img";
                page.CheckHashCommand.Execute(null);
                PumpUntil(() => page.HashState is not (HashCheckState.Running or HashCheckState.None));
                Assert.Equal(HashCheckState.Match, page.HashState);

                page.ExpectedHash = new string('0', 64);
                page.CheckHashCommand.Execute(null);
                PumpUntil(() => page.HashState is not (HashCheckState.Running or HashCheckState.None));
                Assert.Equal(HashCheckState.Mismatch, page.HashState);
                Assert.Contains(sha, page.HashStatus, StringComparison.Ordinal);

                page.ExpectedHash = "not a hash";
                page.CheckHashCommand.Execute(null);
                Pump();
                Assert.Equal(HashCheckState.Invalid, page.HashState);
            }
            finally
            {
                window.Close();
                vm.Dispose();
                File.Delete(path);
            }
        });
    }

    [Fact]
    public void Flash_asks_for_typed_confirmation_then_reports_the_helper_error()
    {
        var path = WriteImage("go.img");
        Ui.Run(() =>
        {
            TestAppBuilder.Services.Tasks.ClearFinished(); // no task left over from another test
            var (window, vm, page) = OpenFlash();
            try
            {
                var task = page.SetImageAsync(path);
                PumpUntil(() => task.IsCompleted);
                var choice = page.Picker.Choices.Single(c => c.Disk.Number == 1);
                page.Picker.Selected = choice;
                Pump();

                page.FlashCommand.Execute(null);
                PumpUntil(() => page.Confirm.IsOpen);
                Assert.False(page.FlashCommand.CanExecute(null));
                Assert.Contains("SanDisk", page.Confirm.Summary, StringComparison.Ordinal);

                page.Confirm.Typed = "wrong";
                Assert.False(page.Confirm.ConfirmCommand.CanExecute(null));
                page.Confirm.Typed = Confirmation.SizeText(choice.Disk.SizeBytes);
                Assert.True(page.Confirm.ConfirmCommand.CanExecute(null));
                page.Confirm.ConfirmCommand.Execute(null);

                // After the countdown the page hands over to the helper; the fake backend has none, so it explains that.
                PumpUntil(() => page.HasError && !page.IsRunning);
                Assert.Equal("This operation isn't available on this system.", page.Error);
                Assert.False(page.HasResult);
                PumpUntil(() => page.FlashCommand.CanExecute(null));
            }
            finally
            {
                window.Close();
                vm.Dispose();
                File.Delete(path);
            }
        });
    }
}
