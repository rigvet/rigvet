using Rigvet.Core.Benchmark;

namespace Rigvet.Core.Tests.Benchmark;

public sealed class BenchmarkStatisticsTests
{
    private static BenchmarkPass Pass(double mbps) => new((long)(mbps * 1_000_000), (long)(mbps * 10), TimeSpan.FromSeconds(1));

    [Fact]
    public void Pass_converts_bytes_and_time_to_decimal_megabytes_and_iops()
    {
        var p = new BenchmarkPass(3_000_000, 500, TimeSpan.FromSeconds(2));
        Assert.Equal(1.5, p.MegabytesPerSecond, 9);
        Assert.Equal(250, p.Iops, 9);
        Assert.Equal(0, new BenchmarkPass(1, 1, TimeSpan.Zero).MegabytesPerSecond);
    }

    [Fact]
    public void Best_score_reports_the_fastest_pass()
    {
        var m = BenchmarkStatistics.Summarize(BenchmarkTest.Seq1MQ8T1, BenchmarkDirection.Read, [Pass(100), Pass(300), Pass(200)], BenchmarkScore.Best);
        Assert.Equal(300, m.MegabytesPerSecond, 6);
        Assert.Equal(3000, m.Iops, 6);
        Assert.Equal(3, m.Passes.Count);
    }

    [Fact]
    public void Median_score_reports_the_middle_pass()
    {
        var odd = BenchmarkStatistics.Summarize(BenchmarkTest.Rnd4KQ1T1, BenchmarkDirection.Write, [Pass(100), Pass(300), Pass(200)], BenchmarkScore.Median);
        Assert.Equal(200, odd.MegabytesPerSecond, 6);
        var even = BenchmarkStatistics.Summarize(BenchmarkTest.Rnd4KQ1T1, BenchmarkDirection.Write, [Pass(100), Pass(400), Pass(200), Pass(300)], BenchmarkScore.Median);
        Assert.Equal(250, even.MegabytesPerSecond, 6);
        Assert.Equal(0, BenchmarkStatistics.Median([]));
        Assert.Equal(0, BenchmarkStatistics.Summarize(BenchmarkTest.Rnd4KQ1T1, BenchmarkDirection.Read, [], BenchmarkScore.Best).MegabytesPerSecond);
    }

    [Fact]
    public void Free_space_rule_is_test_size_plus_ten_percent()
    {
        const long size = 256L * 1024 * 1024;
        Assert.Equal(size + size / 10 + 1, BenchmarkStatistics.RequiredFreeBytes(size)); // rounded up
        Assert.Equal(110, BenchmarkStatistics.RequiredFreeBytes(100));
        Assert.True(BenchmarkStatistics.HasRoom(110, 100));
        Assert.False(BenchmarkStatistics.HasRoom(109, 100));
    }

    [Fact]
    public void Standard_tests_have_crystaldiskmark_names()
    {
        Assert.Equal(["SEQ1M Q8T1", "SEQ1M Q1T1", "RND4K Q32T1", "RND4K Q1T1"], BenchmarkTest.Standard.Select(t => t.Name));
    }

    [Fact]
    public void Options_are_validated()
    {
        Assert.Null(BenchmarkRunner.Validate(new BenchmarkOptions(BenchmarkOptions.DefaultSize, 3, TimeSpan.FromSeconds(1))));
        Assert.NotNull(BenchmarkRunner.Validate(new BenchmarkOptions(0, 3, TimeSpan.FromSeconds(1))));
        Assert.NotNull(BenchmarkRunner.Validate(new BenchmarkOptions(BenchmarkOptions.MiB + 1, 3, TimeSpan.FromSeconds(1))));
        Assert.NotNull(BenchmarkRunner.Validate(new BenchmarkOptions(BenchmarkOptions.MiB, 0, TimeSpan.FromSeconds(1))));
        Assert.NotNull(BenchmarkRunner.Validate(new BenchmarkOptions(BenchmarkOptions.MiB, 6, TimeSpan.FromSeconds(1))));
        Assert.NotNull(BenchmarkRunner.Validate(new BenchmarkOptions(BenchmarkOptions.MiB, 1, TimeSpan.Zero)));
        Assert.NotNull(BenchmarkRunner.Validate(new BenchmarkOptions(BenchmarkOptions.MiB, 1, TimeSpan.FromSeconds(1)) { Tests = [] }));
        Assert.Equal(4, BenchmarkOptions.SizeChoices.Count);
        Assert.Contains(BenchmarkOptions.DefaultSize, BenchmarkOptions.SizeChoices);
    }

    [Fact]
    public void Aligned_buffer_starts_on_the_requested_boundary()
    {
        foreach (var alignment in new[] { 512, 4096, 65536 })
        {
            var buffer = new AlignedBuffer(8192, alignment);
            Assert.Equal(0, buffer.Address % alignment);
            Assert.Equal(8192, buffer.Memory.Length);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => new AlignedBuffer(4096, 3000));
    }
}
