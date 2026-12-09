using Rigvet.Core.Benchmark;
using Rigvet.Platform.Windows.Benchmark;

namespace Rigvet.Platform.Windows.Tests.Benchmark;

/// <summary>
/// Runs the real unbuffered I/O against a temporary folder on the system drive. Non-destructive: the benchmark only writes
/// its own small test file and deletes it.
/// </summary>
public sealed class WindowsBenchmarkIoTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rigvet-bench-tests-" + Guid.NewGuid().ToString("N"));

    public WindowsBenchmarkIoTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string BenchFolder => Path.Combine(_root, WindowsBenchmarkIo.FolderName);

    [Fact]
    public void Query_volume_reports_free_space_and_a_sector_size()
    {
        var space = new WindowsBenchmarkIo().QueryVolume(_root);
        Assert.True(space.FreeBytes > 0);
        Assert.Contains(space.SectorSize, new[] { 512, 4096 });
        Assert.Throws<BenchmarkException>(() => new WindowsBenchmarkIo().QueryVolume("relative\\path"));
    }

    [Fact]
    public async Task Test_file_lives_in_a_hidden_folder_and_disappears_on_dispose()
    {
        var io = new WindowsBenchmarkIo();
        string path;
        using (var file = io.CreateTestFile(_root, 4 * 1024 * 1024))
        {
            path = file.Path;
            Assert.StartsWith(BenchFolder, path, StringComparison.OrdinalIgnoreCase);
            Assert.Matches(@"rigvet-bench-[0-9a-f]{32}\.tmp$", path);
            Assert.True(File.Exists(path));
            Assert.True(new DirectoryInfo(BenchFolder).Attributes.HasFlag(FileAttributes.Hidden));
            Assert.Equal(0, file.Alignment % 4096);

            var buffer = new AlignedBuffer(file.Alignment * 2, file.Alignment);
            Random.Shared.NextBytes(buffer.Memory.Span);
            var expected = buffer.Memory.ToArray();
            await file.WriteAsync(buffer.Memory, 0, TestContext.Current.CancellationToken);
            buffer.Memory.Span.Clear();
            Assert.Equal(buffer.Length, await file.ReadAsync(buffer.Memory, 0, TestContext.Current.CancellationToken));
            Assert.Equal(expected, buffer.Memory.ToArray());
        }

        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(BenchFolder));
    }

    [Fact]
    public async Task A_tiny_real_benchmark_runs_and_cleans_up()
    {
        var runner = new BenchmarkRunner(new WindowsBenchmarkIo());
        var options = new BenchmarkOptions(8 * BenchmarkOptions.MiB, 1, TimeSpan.FromMilliseconds(150));

        var result = await runner.RunAsync(_root, options, null, TestContext.Current.CancellationToken);

        Assert.Equal(8, result.Measurements.Count);
        Assert.All(result.Measurements, m => Assert.True(m.MegabytesPerSecond > 0, $"{m.Test.Name} {m.Direction}"));
        Assert.False(File.Exists(result.TestFilePath));
        Assert.False(Directory.Exists(BenchFolder));
    }

    [Fact]
    public async Task Cancelling_a_real_benchmark_deletes_the_test_file()
    {
        var runner = new BenchmarkRunner(new WindowsBenchmarkIo());
        var options = new BenchmarkOptions(8 * BenchmarkOptions.MiB, 5, TimeSpan.FromSeconds(5));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(_root, options, null, cts.Token));

        Assert.False(Directory.Exists(BenchFolder));
    }
}
