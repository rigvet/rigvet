using Rigvet.Core.Benchmark;

namespace Rigvet.Core.Tests.Benchmark;

public sealed class BenchmarkRunnerTests
{
    private const long Size = 8 * BenchmarkOptions.MiB;

    private static (BenchmarkRunner Runner, FakeBenchmarkIo Io) Create()
    {
        var time = new ManualTimeProvider();
        var io = new FakeBenchmarkIo(time);
        return (new BenchmarkRunner(io, time), io);
    }

    private static BenchmarkOptions Options(int passes = 2, BenchmarkScore score = BenchmarkScore.Best) =>
        new(Size, passes, TimeSpan.FromMilliseconds(20), score);

    /// <summary>Collects progress synchronously (Progress&lt;T&gt; would post to the thread pool).</summary>
    private sealed class Collect : IProgress<BenchmarkProgress>
    {
        public List<BenchmarkProgress> Items { get; } = [];

        public void Report(BenchmarkProgress value)
        {
            lock (Items)
            {
                Items.Add(value);
            }
        }
    }

    [Fact]
    public async Task Runs_every_test_read_then_write_and_deletes_the_file()
    {
        var (runner, io) = Create();
        var progress = new Collect();

        var result = await runner.RunAsync(@"X:\", Options(), progress, TestContext.Current.CancellationToken);

        Assert.Equal(@"X:\", io.LastRoot);
        var file = Assert.Single(io.Files);
        Assert.True(file.Disposed);
        Assert.False(file.UsedAfterDispose);
        Assert.True(file.Reads > 0);
        Assert.True(file.Writes > Size / BenchmarkOptions.MiB, "write passes run after the fill");

        Assert.Equal(8, result.Measurements.Count);
        Assert.Equal(
            BenchmarkTest.Standard.Select(t => (t, BenchmarkDirection.Read)).Concat(BenchmarkTest.Standard.Select(t => (t, BenchmarkDirection.Write))),
            result.Measurements.Select(m => (m.Test, m.Direction)));
        Assert.All(result.Measurements, m =>
        {
            Assert.Equal(2, m.Passes.Count);
            Assert.True(m.MegabytesPerSecond > 0);
            Assert.True(m.Iops > 0);
        });

        // The fake clock moves 1 ms per read: about 1000 IOPS whatever the queue depth.
        var rnd = result.Measurements.Single(m => m.Test == BenchmarkTest.Rnd4KQ1T1 && m.Direction == BenchmarkDirection.Read);
        Assert.InRange(rnd.Iops, 900, 1100);
        var seqWrite = result.Measurements.Single(m => m.Test == BenchmarkTest.Seq1MQ1T1 && m.Direction == BenchmarkDirection.Write);
        Assert.InRange(seqWrite.MegabytesPerSecond, 1048576 / 2000.0 * 0.9, 1048576 / 2000.0 * 1.1); // 1 MiB per 2 ms

        Assert.Equal(BenchmarkStage.Preparing, progress.Items[0].Stage);
        Assert.Equal(8, progress.Items.Count(p => p.Completed is not null));
        Assert.Equal(1.0, progress.Items.Last().Fraction, 6);
        Assert.True(progress.Items.Select(p => p.Fraction).Zip(progress.Items.Skip(1).Select(p => p.Fraction)).All(x => x.First <= x.Second + 1e-9));
    }

    [Fact]
    public async Task Refuses_when_free_space_is_below_test_size_plus_ten_percent()
    {
        var (runner, io) = Create();
        io.FreeBytes = Size + Size / 10 - 1;

        var ex = await Assert.ThrowsAsync<BenchmarkException>(() => runner.RunAsync(@"X:\", Options(), null, TestContext.Current.CancellationToken));

        Assert.Equal(BenchmarkError.InsufficientSpace, ex.Error);
        Assert.Equal(BenchmarkStatistics.RequiredFreeBytes(Size), ex.RequiredBytes);
        Assert.Equal(io.FreeBytes, ex.FreeBytes);
        Assert.Empty(io.Files);
    }

    [Fact]
    public async Task Cancellation_during_a_pass_deletes_the_test_file()
    {
        var (runner, io) = Create();
        using var cts = new CancellationTokenSource();
        io.AfterOperation = n =>
        {
            if (n == 40)
            {
                cts.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(@"X:\", Options(), null, cts.Token));

        var file = Assert.Single(io.Files);
        Assert.True(file.Disposed);
        Assert.False(file.UsedAfterDispose);
    }

    [Fact]
    public async Task Cancellation_during_the_fill_deletes_the_test_file()
    {
        var (runner, io) = Create();
        using var cts = new CancellationTokenSource();
        io.AfterOperation = n =>
        {
            if (n == 3)
            {
                cts.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(@"X:\", Options(), null, cts.Token));

        Assert.True(Assert.Single(io.Files).Disposed);
    }

    [Fact]
    public async Task An_io_error_becomes_a_benchmark_exception_and_deletes_the_file()
    {
        var (runner, io) = Create();
        io.FailOnWrite = 20; // during the write passes (the fill is 8 writes)

        var ex = await Assert.ThrowsAsync<BenchmarkException>(() => runner.RunAsync(@"X:\", Options(), null, TestContext.Current.CancellationToken));

        Assert.Equal(BenchmarkError.IoFailed, ex.Error);
        Assert.Contains("Simulated", ex.Message, StringComparison.Ordinal);
        var file = Assert.Single(io.Files);
        Assert.True(file.Disposed);
        Assert.False(file.UsedAfterDispose);
    }

    [Fact]
    public async Task Sector_size_above_4k_is_refused_and_the_file_deleted()
    {
        var (runner, io) = Create();
        io.Alignment = 8192;

        var ex = await Assert.ThrowsAsync<BenchmarkException>(() => runner.RunAsync(@"X:\", Options(), null, TestContext.Current.CancellationToken));

        Assert.Equal(BenchmarkError.UnsupportedSectorSize, ex.Error);
        Assert.True(Assert.Single(io.Files).Disposed);
    }

    [Fact]
    public async Task Unsupported_io_and_invalid_options_are_refused_before_any_file_exists()
    {
        var (runner, io) = Create();
        io.IsSupported = false;
        var ex = await Assert.ThrowsAsync<BenchmarkException>(() => runner.RunAsync(@"X:\", Options(), null, TestContext.Current.CancellationToken));
        Assert.Equal(BenchmarkError.NotSupported, ex.Error);

        io.IsSupported = true;
        ex = await Assert.ThrowsAsync<BenchmarkException>(() => runner.RunAsync(@"X:\", Options(passes: 9), null, TestContext.Current.CancellationToken));
        Assert.Equal(BenchmarkError.InvalidOptions, ex.Error);
        Assert.Empty(io.Files);

        var unsupported = new BenchmarkRunner(UnsupportedBenchmarkIo.Instance);
        ex = await Assert.ThrowsAsync<BenchmarkException>(() => unsupported.RunAsync(@"X:\", Options(), null, TestContext.Current.CancellationToken));
        Assert.Equal(BenchmarkError.NotSupported, ex.Error);
    }

    [Fact]
    public async Task Median_score_is_passed_through()
    {
        var (runner, _) = Create();
        var result = await runner.RunAsync(@"X:\", Options(passes: 3, score: BenchmarkScore.Median) with
        {
            Tests = [BenchmarkTest.Rnd4KQ1T1],
        }, null, TestContext.Current.CancellationToken);

        Assert.Equal(BenchmarkScore.Median, result.Score);
        Assert.Equal(2, result.Measurements.Count);
        Assert.All(result.Measurements, m => Assert.Equal(3, m.Passes.Count));
    }
}
