using System.Runtime.Versioning;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;
using Microsoft.Win32.SafeHandles;
using Rigvet.Core.Benchmark;

namespace Rigvet.Platform.Windows.Benchmark;

/// <summary>
/// Cache-bypassing file I/O for the benchmark: the test file is opened with FILE_FLAG_NO_BUFFERING | FILE_FLAG_WRITE_THROUGH
/// and overlapped I/O, so several requests can be in flight on one handle (queue depth). Runs unelevated.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed class WindowsBenchmarkIo : IBenchmarkIo
{
    /// <summary>FILE_FLAG_NO_BUFFERING: .NET accepts it in <see cref="FileOptions"/> although it has no named member.</summary>
    internal const FileOptions NoBuffering = (FileOptions)0x20000000;

    internal const string FolderName = "rigvet-bench";

    public bool IsSupported => true;

    public BenchmarkVolumeSpace QueryVolume(string root)
    {
        var volume = VolumeRoot(root);
        try
        {
            var free = new DriveInfo(volume).AvailableFreeSpace;
            return new BenchmarkVolumeSpace(free, SectorSize(volume));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new BenchmarkException(BenchmarkError.VolumeUnavailable, $"Could not read volume {volume}: {ex.Message}", ex);
        }
    }

    public IBenchmarkFile CreateTestFile(string root, long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        var volume = VolumeRoot(root);
        var sector = SectorSize(volume);
        var folder = CreateFolder(root) ?? CreateTempFolderOnSameVolume(volume)
            ?? throw new BenchmarkException(BenchmarkError.CannotCreateFile,
                $"Could not create a test folder on {volume} (no write access to its root).");

        var path = Path.Combine(folder, $"rigvet-bench-{Guid.NewGuid():N}.tmp");
        try
        {
            var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                FileOptions.Asynchronous | FileOptions.WriteThrough | FileOptions.DeleteOnClose | NoBuffering, preallocationSize: length);
            return new TestFile(handle, path, folder, Math.Max(sector, 4096));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TestFile.RemoveFolderIfEmpty(folder);
            throw new BenchmarkException(BenchmarkError.CannotCreateFile, $"Could not create the test file: {ex.Message}", ex);
        }
    }

    private static string VolumeRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || Path.GetPathRoot(root) is not { Length: > 0 } volume)
        {
            throw new BenchmarkException(BenchmarkError.VolumeUnavailable, $"Not a volume path: {root}");
        }

        return volume;
    }

    /// <summary>Logical bytes per sector from GetDiskFreeSpace; 512 if Windows doesn't say.</summary>
    private static unsafe int SectorSize(string volume)
    {
        uint sectorsPerCluster, bytesPerSector, freeClusters, totalClusters;
        fixed (char* p = volume)
        {
            if (!PInvoke.GetDiskFreeSpace(new PCWSTR(p), &sectorsPerCluster, &bytesPerSector, &freeClusters, &totalClusters))
            {
                return 512;
            }
        }

        return bytesPerSector is >= 512 and <= 65536 ? (int)bytesPerSector : 512;
    }

    /// <summary>Hidden <c>rigvet-bench</c> folder under <paramref name="root"/>; null if it can't be created there.</summary>
    private static string? CreateFolder(string root)
    {
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, FolderName));
            dir.Attributes |= FileAttributes.Hidden;
            return dir.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Falls back to %TEMP% only when it is on the volume being tested; a folder on another drive would measure the wrong drive.
    /// </summary>
    private static string? CreateTempFolderOnSameVolume(string volume)
    {
        var temp = Path.GetTempPath();
        return string.Equals(Path.GetPathRoot(temp), volume, StringComparison.OrdinalIgnoreCase) ? CreateFolder(temp) : null;
    }

    private sealed class TestFile : IBenchmarkFile
    {
        private readonly SafeFileHandle _handle;
        private readonly string _folder;

        public TestFile(SafeFileHandle handle, string path, string folder, int alignment)
        {
            _handle = handle;
            Path = path;
            _folder = folder;
            Alignment = alignment;
        }

        public string Path { get; }
        public int Alignment { get; }

        public ValueTask<int> ReadAsync(Memory<byte> buffer, long offset, CancellationToken cancellationToken) =>
            RandomAccess.ReadAsync(_handle, buffer, offset, cancellationToken);

        public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, long offset, CancellationToken cancellationToken) =>
            RandomAccess.WriteAsync(_handle, buffer, offset, cancellationToken);

        public void Dispose()
        {
            // DeleteOnClose removes the file when the handle closes; delete explicitly too in case that didn't happen.
            _handle.Dispose();
            try
            {
                File.Delete(Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            RemoveFolderIfEmpty(_folder);
        }

        internal static void RemoveFolderIfEmpty(string folder)
        {
            try
            {
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
