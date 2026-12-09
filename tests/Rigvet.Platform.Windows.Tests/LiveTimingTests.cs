using System.Globalization;

namespace Rigvet.Platform.Windows.Tests;

/// <summary>Timing tests run after the parallel tests, alone: on a small CI runner the other smoke tests
/// (process sampling, event logs, CIM) otherwise make every sample look slow.</summary>
[CollectionDefinition(nameof(TimingCollection), DisableParallelization = true)]
public sealed class TimingCollection;

[Collection(nameof(TimingCollection))]
public class LiveTimingTests(ITestOutputHelper output)
{
    private static readonly WindowsPlatformBackend Backend = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Live_IsCheap()
    {
        var first = await Backend.Live.SampleAsync(Ct);
        await Task.Delay(250, Ct);
        // Fastest of a few samples; the collection runs alone, so other tests don't skew the timing.
        var fastest = TimeSpan.MaxValue;
        var second = first;
        for (var i = 0; i < 5; i++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            second = await Backend.Live.SampleAsync(Ct);
            sw.Stop();
            fastest = sw.Elapsed < fastest ? sw.Elapsed : fastest;
            await Task.Delay(50, Ct);
        }

        Assert.NotNull(second.CpuLoadPercent);
        Assert.InRange(second.CpuLoadPercent!.Value, 0, 100);
        Assert.True(second.MemoryTotalBytes > 0 && second.MemoryUsedBytes > 0);
        Assert.True(second.Uptime > TimeSpan.Zero);
        Assert.True(fastest.TotalMilliseconds < 50, $"SampleAsync took at least {fastest.TotalMilliseconds:F0} ms");
        output.WriteLine($"{first}\n{second}\nfastest sample {fastest.TotalMilliseconds.ToString("F2", CultureInfo.InvariantCulture)} ms");
    }
}
