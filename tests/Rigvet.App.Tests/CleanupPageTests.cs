using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rigvet.App.Services;
using Rigvet.App.Settings;
using Rigvet.App.ViewModels;
using Rigvet.App.ViewModels.Storage;
using Rigvet.App.Views;
using Rigvet.App.Views.Storage;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Cleanup;
using Rigvet.Core.Safety;
using Xunit;

namespace Rigvet.App.Tests;

public sealed class CleanupPageTests
{
    private static void Pump()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void Wait(Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!task.IsCompleted && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Assert.True(task.IsCompleted, "Timed out.");
        task.GetAwaiter().GetResult();
        Pump();
    }

    private static List<string> AllText(Control root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")];

    [Theory]
    [InlineData(PageKind.CleanupComputer)]
    [InlineData(PageKind.CleanupDrives)]
    public void Both_pages_render_from_navigation(PageKind kind)
    {
        Ui.Run(() =>
        {
            TestAppBuilder.Services.SetLanguage("en");
            var vm = new MainViewModel(TestAppBuilder.Services);
            var window = new MainWindow { DataContext = vm, Width = 1200, Height = 780 };
            window.Show();
            try
            {
                vm.Navigate(kind);
                Pump();
                var page = Assert.IsType<CleanupViewModel>(vm.CurrentPage);
                Assert.Equal(kind == PageKind.CleanupDrives, page.IsDrives);
                var texts = AllText(window);
                Assert.Contains("Scan", texts);
                // The shared test backend has no cleanup platform: the page says so and can't scan.
                Assert.False(page.CanScan);
                Assert.Contains(texts, t => t.Contains("isn't available", StringComparison.Ordinal));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Removable_volume_list_never_contains_system_or_internal_disks()
    {
        Ui.Run(() =>
        {
            var disks = new Core.Models.DiskInfo[]
            {
                new(0, "SSD", "S0", null, 1_000_000_000_000, Core.Models.DiskBusType.Nvme, Core.Models.DiskMediaType.Ssd, "GPT", true, true, false, false, false, "Healthy",
                    [new("C", "Windows", "NTFS", 1, 1, "Healthy")]),
                new(1, "HDD", "S1", null, 1_000_000_000_000, Core.Models.DiskBusType.Sata, Core.Models.DiskMediaType.Hdd, "GPT", false, false, false, false, false, "Healthy",
                    [new("D", "Data", "NTFS", 1, 1, "Healthy")]),
                new(2, "Stick", "S2", null, 64_000_000_000, Core.Models.DiskBusType.Usb, Core.Models.DiskMediaType.Unknown, "MBR", false, false, true, false, false, "Healthy",
                    [new("F", "STICK", "exFAT", 1, 1, "Healthy"), new(null, "Hidden", "FAT32", 1, 1, "Healthy")]),
                new(3, "Locked card", "S3", null, 32_000_000_000, Core.Models.DiskBusType.Sd, Core.Models.DiskMediaType.Unknown, "MBR", false, false, true, false, true, "Healthy",
                    [new("G", "CARD", "FAT32", 1, 1, "Healthy")]),
            };
            var v = Assert.Single(CleanupViewModel.RemovableVolumes(disks));
            Assert.Equal(@"F:\", v.Root);
        });
    }

    [Fact]
    public void Store_edition_leaves_out_the_administrator_items()
    {
        Ui.Run(() =>
        {
            using var box = new TempPlatform();
            box.File(Path.Combine(box.Local, "CrashDumps", "app.dmp"), 300);
            box.File(Path.Combine(box.Windows, "Temp", "old.tmp"), 50, DateTime.UtcNow.AddDays(-3));
            var (vm, window) = Open(box, PageKind.CleanupComputer, AppEdition.Limited);
            try
            {
                Wait(vm.ScanCommand.ExecuteAsync(null));
                Assert.True(vm.HasPlan);
                Assert.Contains(vm.Rows, r => r.Id == CleanupCategory.CrashDumps);
                Assert.DoesNotContain(vm.Rows, r => r.NeedsAdmin);
                Assert.DoesNotContain(vm.Rows, r => r.Id == CleanupCategory.WindowsTemp);
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Computer_page_scans_confirms_and_deletes_only_the_plan()
    {
        Ui.Run(() =>
        {
            using var box = new TempPlatform();
            var dump = box.File(Path.Combine(box.Local, "CrashDumps", "app.dmp"), 300);
            var shader = box.File(Path.Combine(box.Local, "D3DSCache", "s.bin"), 200);
            var thumb = box.File(Path.Combine(box.Local, "Microsoft", "Windows", "Explorer", "thumbcache_256.db"), 100);
            var adminFile = box.File(Path.Combine(box.Windows, "Temp", "old.tmp"), 50, DateTime.UtcNow.AddDays(-3));
            var (vm, window) = Open(box, PageKind.CleanupComputer);
            try
            {
                Wait(vm.ScanCommand.ExecuteAsync(null));
                Assert.True(vm.HasPlan);
                var rows = vm.Rows.ToDictionary(r => r.Id);
                Assert.True(rows[CleanupCategory.CrashDumps].IsSelected);
                Assert.False(rows[CleanupCategory.ThumbnailCache].IsSelected); // unticked by default
                Assert.False(rows[CleanupCategory.RecycleBin].IsSelected);
                Assert.False(rows[CleanupCategory.WindowsTemp].CanSelect); // no helper in the test backend
                Assert.True(rows[CleanupCategory.WindowsTemp].NeedsAdmin);

                rows[CleanupCategory.CrashDumps].ToggleExpandCommand.Execute(null);
                Pump();
                Assert.Equal(dump, Assert.Single(rows[CleanupCategory.CrashDumps].Paths).Path);
                Assert.Contains(AllText(window), t => t.Contains("administrator", StringComparison.Ordinal));

                vm.CleanCommand.Execute(null);
                Assert.True(vm.IsConfirmOpen);
                Assert.Contains(rows[CleanupCategory.CrashDumps].Name, vm.ConfirmText, StringComparison.Ordinal);
                Assert.DoesNotContain(rows[CleanupCategory.ThumbnailCache].Name, vm.ConfirmText, StringComparison.Ordinal);

                Wait(vm.ConfirmCleanCommand.ExecuteAsync(null));

                Assert.True(vm.HasResult);
                Assert.False(vm.HasPlan);
                Assert.False(File.Exists(dump));
                Assert.False(File.Exists(shader));
                Assert.True(File.Exists(thumb));
                Assert.True(File.Exists(adminFile));
                Assert.Contains("500", vm.ResultSummary, StringComparison.Ordinal);
                Assert.Contains("\"clean\"", File.ReadAllText(vm.Audit.Path), StringComparison.Ordinal);
                Assert.Equal(0, box.EmptyCalls);
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public void Drives_page_cleans_leftovers_on_the_picked_removable_drive()
    {
        Ui.Run(() =>
        {
            using var box = new TempPlatform();
            var apple = box.File(Path.Combine(box.Drive, "._photo.jpg"), 4);
            var thumbs = box.File(Path.Combine(box.Drive, "DCIM", "Thumbs.db"), 4);
            var photo = box.File(Path.Combine(box.Drive, "photo.jpg"), 4);
            var (vm, window) = Open(box, PageKind.CleanupDrives);
            try
            {
                Wait(vm.RefreshAsync());
                Assert.Equal(@"E:\", vm.SelectedVolume?.Root);
                Assert.Contains(AllText(window), t => t.Contains("E: Backup", StringComparison.Ordinal));

                Wait(vm.ScanCommand.ExecuteAsync(null));
                Assert.Equal(3, vm.Rows.Count);
                vm.CleanCommand.Execute(null);
                Assert.Contains("no Recycle Bin", vm.ConfirmText, StringComparison.Ordinal);
                Wait(vm.ConfirmCleanCommand.ExecuteAsync(null));

                Assert.False(File.Exists(apple));
                Assert.False(File.Exists(thumbs));
                Assert.True(File.Exists(photo));
                Assert.True(vm.HasResult);
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    private static (CleanupViewModel Vm, Window Window) Open(TempPlatform box, PageKind kind, AppEdition edition = AppEdition.Full)
    {
        TestAppBuilder.Services.SetLanguage("en");
        var backend = new FakeBackend { Cleanup = box };
        var services = new AppServices(backend, new SettingsStore(Path.Combine(box.Root, "settings.json")), new AppSettings(), edition);
        var vm = new CleanupViewModel(services, kind) { Audit = new AuditLog(Path.Combine(box.Root, "audit.log")) };
        var window = new Window { Width = 1100, Height = 900, Content = new CleanupView { DataContext = vm } };
        window.Show();
        Pump();
        return (vm, window);
    }

    /// <summary>Cleanup platform over a temp folder; drive letter E: maps to a temp "drive". Never touches real data.</summary>
    private sealed class TempPlatform : ICleanupPlatform, IDisposable
    {
        public TempPlatform()
        {
            Root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rigvet-cleanup-app-tests", Guid.NewGuid().ToString("N"))).FullName;
            foreach (var d in new[] { Temp, Local, Windows, ProgramData, Drive })
            {
                Directory.CreateDirectory(d);
            }
        }

        public string Root { get; }
        public string Temp => Path.Combine(Root, "Temp");
        public string Local => Path.Combine(Root, "Local");
        public string Windows => Path.Combine(Root, "Windows");
        public string ProgramData => Path.Combine(Root, "ProgramData");
        public string Drive => Path.Combine(Root, "Drive");
        public int EmptyCalls { get; private set; }

        public bool IsSupported => true;

        public IReadOnlyList<string> ProtectedFolders => [Windows];

        public string? GetFolder(CleanupFolder folder) => folder switch
        {
            CleanupFolder.Temp => Temp,
            CleanupFolder.LocalAppData => Local,
            CleanupFolder.Windows => Windows,
            CleanupFolder.ProgramData => ProgramData,
            CleanupFolder.SystemDrive => Windows,
            _ => null,
        };

        public string? NormalizeDriveRoot(string drive) => drive is @"E:\" ? Drive : null;

        public RecycleBinInfo? QueryRecycleBin() => new(1234, 2);

        public DeleteOutcome EmptyRecycleBin()
        {
            EmptyCalls++;
            return DeleteOutcome.Deleted;
        }

        public DeleteOutcome DeleteFile(string path) => CleanupFileOps.DeleteFile(path);

        public DeleteOutcome DeleteDirectory(string path) => CleanupFileOps.DeleteDirectory(path);

        public string File(string path, int bytes, DateTime? written = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllBytes(path, new byte[bytes]);
            if (written is { } w)
            {
                System.IO.File.SetLastWriteTimeUtc(path, w);
            }

            return path;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
