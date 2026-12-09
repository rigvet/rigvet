using Rigvet.Core.Benchmark;

namespace Rigvet.Core.Tests.Benchmark;

/// <summary>A clock that only moves when the fake I/O says so, in microseconds.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private long _micros;

    public override long TimestampFrequency => 1_000_000;

    public override long GetTimestamp() => Interlocked.Read(ref _micros);

    public void Advance(long micros) => Interlocked.Add(ref _micros, micros);
}

/// <summary>In-memory benchmark I/O: checks alignment and bounds, advances the clock per operation, can fail or cancel.</summary>
internal sealed class FakeBenchmarkIo : IBenchmarkIo
{
    public FakeBenchmarkIo(ManualTimeProvider time) => Time = time;

    public ManualTimeProvider Time { get; }
    public bool IsSupported { get; set; } = true;
    public long FreeBytes { get; set; } = 100L * 1024 * 1024 * 1024;
    public int Alignment { get; set; } = 4096;

    /// <summary>Clock advance per read / write, in microseconds.</summary>
    public long ReadMicros { get; set; } = 1000;
    public long WriteMicros { get; set; } = 2000;

    /// <summary>Throw an IOException on this write (1-based, counting the fill), or never.</summary>
    public long FailOnWrite { get; set; } = -1;

    /// <summary>Called after every operation with the total count so far (e.g. to cancel mid-run).</summary>
    public Action<long>? AfterOperation { get; set; }

    public List<FakeFile> Files { get; } = [];
    public string? LastRoot { get; private set; }

    public BenchmarkVolumeSpace QueryVolume(string root) => new(FreeBytes, 512);

    public IBenchmarkFile CreateTestFile(string root, long length)
    {
        LastRoot = root;
        var file = new FakeFile(this, length);
        Files.Add(file);
        return file;
    }

    internal sealed class FakeFile(FakeBenchmarkIo owner, long length) : IBenchmarkFile
    {
        private long _operations;
        private long _writes;
        private long _reads;

        public string Path => @"X:\rigvet-bench\rigvet-bench-test.tmp";
        public int Alignment => owner.Alignment;
        public bool Disposed { get; private set; }
        public long Reads => Interlocked.Read(ref _reads);
        public long Writes => Interlocked.Read(ref _writes);

        /// <summary>True if any I/O happened after Dispose.</summary>
        public bool UsedAfterDispose { get; private set; }

        public ValueTask<int> ReadAsync(Memory<byte> buffer, long offset, CancellationToken cancellationToken)
        {
            Check(buffer.Length, offset, cancellationToken);
            Interlocked.Increment(ref _reads);
            owner.Time.Advance(owner.ReadMicros);
            After();
            return ValueTask.FromResult(buffer.Length);
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, long offset, CancellationToken cancellationToken)
        {
            Check(buffer.Length, offset, cancellationToken);
            var n = Interlocked.Increment(ref _writes);
            if (n == owner.FailOnWrite)
            {
                throw new IOException("Simulated device error.");
            }

            owner.Time.Advance(owner.WriteMicros);
            After();
            return ValueTask.CompletedTask;
        }

        public void Dispose() => Disposed = true;

        private void Check(int count, long offset, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            UsedAfterDispose |= Disposed;
            if (offset % Alignment != 0 || count % Alignment != 0 || offset < 0 || offset + count > length)
            {
                throw new InvalidOperationException($"Misaligned or out-of-range I/O: offset {offset}, count {count}.");
            }
        }

        private void After() => owner.AfterOperation?.Invoke(Interlocked.Increment(ref _operations));
    }
}
