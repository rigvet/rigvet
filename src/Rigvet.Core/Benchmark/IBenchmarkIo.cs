namespace Rigvet.Core.Benchmark;

/// <summary>
/// OS services for the disk benchmark: free space and sector size of a volume, and a test file opened with the OS cache
/// bypassed (Windows: FILE_FLAG_NO_BUFFERING + write-through). Runs unelevated; it only ever writes its own temporary file.
/// </summary>
public interface IBenchmarkIo
{
    bool IsSupported { get; }

    /// <summary>Free space available to this user and the logical sector size of the volume holding <paramref name="root"/>.</summary>
    /// <exception cref="BenchmarkException">The volume can't be read (not mounted, no access).</exception>
    BenchmarkVolumeSpace QueryVolume(string root);

    /// <summary>
    /// Creates a new, empty test file for this run (<c>rigvet-bench\rigvet-bench-&lt;guid&gt;.tmp</c> under <paramref name="root"/>).
    /// Disposing the file deletes it, and the folder too if it is then empty. The OS also deletes it if the process ends
    /// without disposing it.
    /// </summary>
    /// <exception cref="BenchmarkException">The file couldn't be created.</exception>
    IBenchmarkFile CreateTestFile(string root, long length);
}

/// <param name="FreeBytes">Bytes this user may still write on the volume.</param>
/// <param name="SectorSize">Logical sector size in bytes (512 or 4096 on almost every drive).</param>
public sealed record BenchmarkVolumeSpace(long FreeBytes, int SectorSize);

/// <summary>
/// The benchmark's own test file. Offsets, lengths and buffer addresses must be multiples of <see cref="Alignment"/>
/// (unbuffered I/O). Several reads or writes may be in flight at once; that is how queue depth is produced.
/// </summary>
public interface IBenchmarkFile : IDisposable
{
    /// <summary>Full path, shown in the UI.</summary>
    string Path { get; }

    /// <summary>Required alignment of offsets, lengths and buffers.</summary>
    int Alignment { get; }

    ValueTask<int> ReadAsync(Memory<byte> buffer, long offset, CancellationToken cancellationToken);

    ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, long offset, CancellationToken cancellationToken);
}

public sealed class UnsupportedBenchmarkIo : IBenchmarkIo
{
    private const string Message = "The disk benchmark isn't available on this system.";

    public static UnsupportedBenchmarkIo Instance { get; } = new();

    public bool IsSupported => false;

    public BenchmarkVolumeSpace QueryVolume(string root) => throw new BenchmarkException(BenchmarkError.NotSupported, Message);

    public IBenchmarkFile CreateTestFile(string root, long length) => throw new BenchmarkException(BenchmarkError.NotSupported, Message);
}
