namespace Rigvet.Core.Benchmark;

/// <summary>
/// CrystalDiskMark-style benchmark on a temporary test file: fill it with random (incompressible) data, run every test's
/// read passes on it, then every test's write passes over it. Queue depth comes from that many reads or writes in flight
/// on one handle. The test file is deleted when the run ends, fails or is cancelled.
/// </summary>
public sealed class BenchmarkRunner
{
    private const int FillChunk = 1024 * 1024;

    private static readonly BenchmarkDirection[] Directions = [BenchmarkDirection.Read, BenchmarkDirection.Write];

    private readonly IBenchmarkIo _io;
    private readonly TimeProvider _time;

    public BenchmarkRunner(IBenchmarkIo io, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(io);
        _io = io;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Checks the option ranges; returns null when they are valid.</summary>
    public static string? Validate(BenchmarkOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.TestSizeBytes <= 0 || options.TestSizeBytes % BenchmarkOptions.MiB != 0)
        {
            return "The test size must be a positive multiple of 1 MiB.";
        }

        if (options.Passes is < BenchmarkOptions.MinPasses or > BenchmarkOptions.MaxPasses)
        {
            return $"Passes must be {BenchmarkOptions.MinPasses}-{BenchmarkOptions.MaxPasses}.";
        }

        if (options.PassDuration <= TimeSpan.Zero || options.PassDuration > TimeSpan.FromMinutes(1))
        {
            return "The pass duration must be between 0 and 60 seconds.";
        }

        var tests = options.EffectiveTests;
        if (tests.Count == 0 || tests.Any(t => t.BlockSize <= 0 || t.QueueDepth is < 1 or > 64 || options.TestSizeBytes % t.BlockSize != 0))
        {
            return "Every test needs a block size that divides the test size and a queue depth of 1-64.";
        }

        return null;
    }

    public async Task<BenchmarkResult> RunAsync(string root, BenchmarkOptions options, IProgress<BenchmarkProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (Validate(options) is { } invalid)
        {
            throw new BenchmarkException(BenchmarkError.InvalidOptions, invalid);
        }

        if (!_io.IsSupported)
        {
            throw new BenchmarkException(BenchmarkError.NotSupported, "The disk benchmark isn't available on this system.");
        }

        var tests = options.EffectiveTests;
        var totalSteps = BenchmarkStatistics.TotalSteps(tests.Count, options.Passes);
        progress?.Report(new BenchmarkProgress(0, BenchmarkStage.Preparing));

        var space = _io.QueryVolume(root);
        if (!BenchmarkStatistics.HasRoom(space.FreeBytes, options.TestSizeBytes))
        {
            throw new BenchmarkException(BenchmarkError.InsufficientSpace,
                $"Not enough free space: the test needs {BenchmarkStatistics.RequiredFreeBytes(options.TestSizeBytes)} bytes, {space.FreeBytes} are free.")
            {
                RequiredBytes = BenchmarkStatistics.RequiredFreeBytes(options.TestSizeBytes),
                FreeBytes = space.FreeBytes,
            };
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var file = _io.CreateTestFile(root, options.TestSizeBytes);
        var alignment = file.Alignment;
        if (alignment <= 0 || (alignment & (alignment - 1)) != 0 || FillChunk % alignment != 0
            || tests.Any(t => t.BlockSize % alignment != 0))
        {
            throw new BenchmarkException(BenchmarkError.UnsupportedSectorSize,
                $"The volume's sector size ({alignment} bytes) doesn't fit the 4 KiB tests.");
        }

        try
        {
            var bufferSize = Math.Max(FillChunk, tests.Max(t => t.BlockSize * t.QueueDepth));
            var buffer = new AlignedBuffer(bufferSize, alignment);
            Random.Shared.NextBytes(buffer.Memory.Span);

            await FillAsync(file, buffer, options.TestSizeBytes, totalSteps, progress, cancellationToken).ConfigureAwait(false);

            var measurements = new List<BenchmarkMeasurement>(tests.Count * 2);
            double done = BenchmarkStatistics.FillSteps;
            foreach (var direction in Directions)
            {
                foreach (var test in tests)
                {
                    var passes = new List<BenchmarkPass>(options.Passes);
                    for (var pass = 1; pass <= options.Passes; pass++)
                    {
                        progress?.Report(new BenchmarkProgress(BenchmarkStatistics.Fraction(done, totalSteps), BenchmarkStage.Measuring,
                            test, direction, pass, options.Passes));
                        passes.Add(await RunPassAsync(file, test, direction, buffer, options.TestSizeBytes, options.PassDuration,
                            cancellationToken).ConfigureAwait(false));
                        done++;
                    }

                    var measurement = BenchmarkStatistics.Summarize(test, direction, passes, options.Score);
                    measurements.Add(measurement);
                    progress?.Report(new BenchmarkProgress(BenchmarkStatistics.Fraction(done, totalSteps), BenchmarkStage.Measuring,
                        test, direction, options.Passes, options.Passes, measurement));
                }
            }

            return new BenchmarkResult(root, file.Path, options.TestSizeBytes, options.Passes, options.Score, measurements);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BenchmarkException(BenchmarkError.IoFailed, ex.Message, ex);
        }
    }

    private static async Task FillAsync(IBenchmarkFile file, AlignedBuffer buffer, long length, int totalSteps,
        IProgress<BenchmarkProgress>? progress, CancellationToken cancellationToken)
    {
        var chunk = buffer.Slice(0, FillChunk);
        var chunks = length / FillChunk;
        for (long i = 0; i < chunks; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await file.WriteAsync(chunk, i * FillChunk, cancellationToken).ConfigureAwait(false);
            if (i % 16 == 15)
            {
                var stepFraction = BenchmarkStatistics.FillSteps * (double)(i + 1) / chunks;
                progress?.Report(new BenchmarkProgress(BenchmarkStatistics.Fraction(stepFraction, totalSteps), BenchmarkStage.Filling));
            }
        }
    }

    /// <summary>One timed pass: <see cref="BenchmarkTest.QueueDepth"/> workers keep one I/O each in flight until the time is up.</summary>
    internal async Task<BenchmarkPass> RunPassAsync(IBenchmarkFile file, BenchmarkTest test, BenchmarkDirection direction,
        AlignedBuffer buffer, long length, TimeSpan duration, CancellationToken cancellationToken)
    {
        var block = test.BlockSize;
        var blocks = length / block;
        long bytes = 0;
        long operations = 0;
        long nextSequential = -1;

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = stop.Token;
        var start = _time.GetTimestamp();
        var workers = new Task[test.QueueDepth];
        for (var i = 0; i < workers.Length; i++)
        {
            var slice = buffer.Slice(i * block, block);
            var seed = HashCode.Combine(i, start);
            workers[i] = Task.Run(() => Worker(slice, seed), CancellationToken.None);
        }

        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        catch
        {
            // Report the real failure, not a sibling's OperationCanceledException caused by it.
            cancellationToken.ThrowIfCancellationRequested();
            var failure = workers.Where(w => w.IsFaulted).SelectMany(w => w.Exception!.InnerExceptions)
                .FirstOrDefault(e => e is not OperationCanceledException);
            if (failure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }

            throw;
        }

        var elapsed = _time.GetElapsedTime(start);
        cancellationToken.ThrowIfCancellationRequested();
        return new BenchmarkPass(bytes, operations, elapsed);

        async Task Worker(Memory<byte> slice, int seed)
        {
            var random = new Random(seed);
            try
            {
                while (!token.IsCancellationRequested && _time.GetElapsedTime(start) < duration)
                {
                    var offset = test.Pattern == BenchmarkPattern.Sequential
                        ? Interlocked.Increment(ref nextSequential) % blocks * block
                        : random.NextInt64(blocks) * block;
                    if (direction == BenchmarkDirection.Read)
                    {
                        var read = await file.ReadAsync(slice, offset, token).ConfigureAwait(false);
                        if (read <= 0)
                        {
                            throw new IOException($"Read returned no data at offset {offset}.");
                        }
                    }
                    else
                    {
                        await file.WriteAsync(slice, offset, token).ConfigureAwait(false);
                    }

                    Interlocked.Add(ref bytes, block);
                    Interlocked.Increment(ref operations);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await stop.CancelAsync().ConfigureAwait(false);
                throw;
            }
        }
    }
}
