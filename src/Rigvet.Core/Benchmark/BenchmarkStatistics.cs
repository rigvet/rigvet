namespace Rigvet.Core.Benchmark;

/// <summary>Pure arithmetic for the benchmark: scoring passes, the free-space rule and progress weights.</summary>
public static class BenchmarkStatistics
{
    /// <summary>Picks the reported pass: the fastest (<see cref="BenchmarkScore.Best"/>) or the median by MB/s.</summary>
    public static BenchmarkMeasurement Summarize(BenchmarkTest test, BenchmarkDirection direction, IReadOnlyList<BenchmarkPass> passes, BenchmarkScore score)
    {
        ArgumentNullException.ThrowIfNull(passes);
        if (passes.Count == 0)
        {
            return new BenchmarkMeasurement(test, direction, 0, 0, passes);
        }

        if (score == BenchmarkScore.Best)
        {
            var best = passes.MaxBy(p => p.MegabytesPerSecond);
            return new BenchmarkMeasurement(test, direction, best.MegabytesPerSecond, best.Iops, passes);
        }

        return new BenchmarkMeasurement(test, direction,
            Median(passes.Select(p => p.MegabytesPerSecond)), Median(passes.Select(p => p.Iops)), passes);
    }

    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0)
        {
            return 0;
        }

        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    /// <summary>Free space needed for a test file: its size plus 10 %, so the benchmark never fills a volume.</summary>
    public static long RequiredFreeBytes(long testSizeBytes) => testSizeBytes + (testSizeBytes + 9) / 10;

    public static bool HasRoom(long freeBytes, long testSizeBytes) => freeBytes >= RequiredFreeBytes(testSizeBytes);

    /// <summary>
    /// Progress weights: filling the file counts as two passes, then every pass of every test direction counts one.
    /// Returns the total number of steps.
    /// </summary>
    public static int TotalSteps(int tests, int passes) => FillSteps + tests * 2 * passes;

    public const int FillSteps = 2;

    /// <summary>0–1 from completed steps plus the fraction of the current one.</summary>
    public static double Fraction(double completedSteps, int totalSteps) =>
        totalSteps <= 0 ? 0 : Math.Clamp(completedSteps / totalSteps, 0, 1);
}
