using Rigvet.Core.Benchmark;
using Rigvet.Core.Models;
using Rigvet.Core.Reports;
using Rigvet.Core.Tests.Fakes;

namespace Rigvet.Core.Tests.Benchmark;

public sealed class BenchmarkReportTests
{
    internal static BenchmarkReport Sample()
    {
        var volume = new VolumeInfo("E:", "USB <Stick>", "exFAT", 64_000_000_000, 10_000_000_000, "Healthy");
        var disk = new DiskInfo(2, "SanDisk Ultra ", "SER", null, 64_000_000_000, DiskBusType.Usb, DiskMediaType.Unknown, "MBR",
            false, false, true, false, false, "Healthy", [volume]);
        BenchmarkMeasurement M(BenchmarkTest t, BenchmarkDirection d, double mbps, double iops) => new(t, d, mbps, iops, []);
        var result = new BenchmarkResult(@"E:\", @"E:\rigvet-bench\rigvet-bench-test.tmp", 256 * BenchmarkOptions.MiB, 3, BenchmarkScore.Best,
        [
            M(BenchmarkTest.Seq1MQ8T1, BenchmarkDirection.Read, 412.5, 393.4),
            M(BenchmarkTest.Seq1MQ8T1, BenchmarkDirection.Write, 120.25, 114.7),
            M(BenchmarkTest.Rnd4KQ1T1, BenchmarkDirection.Read, 8.1, 1977.5),
        ]);
        return BenchmarkReport.Create(BenchmarkVolumeInfo.From(volume, disk, "E"), result, TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void Create_pairs_read_and_write_per_test()
    {
        var report = Sample();
        Assert.Equal("E", report.Volume.DriveLetter);
        Assert.Equal("SanDisk Ultra", report.Volume.DiskModel);
        Assert.Equal(DiskBusType.Usb, report.Volume.DiskBusType);
        Assert.Equal(new BenchmarkSettings(256 * BenchmarkOptions.MiB, 3, 3, BenchmarkScore.Best), report.Options);
        Assert.Equal(["SEQ1M Q8T1", "RND4K Q1T1"], report.Tests.Select(t => t.Name));
        Assert.Equal(412.5, report.Tests[0].ReadMBps);
        Assert.Equal(120.25, report.Tests[0].WriteMBps);
        Assert.Null(report.Tests[1].WriteMBps);
        Assert.Equal(1977.5, report.Tests[1].ReadIops);
        Assert.Equal(4096, report.Tests[1].BlockSizeBytes);
    }

    [Fact]
    public void Exports_json_and_html()
    {
        var envelope = ReportExporter.Wrap(ReportSchemas.Benchmark, Sample(), new FakeBackend());
        var json = ReportExporter.ToJson(envelope);
        Assert.Contains("\"schema\": \"benchmark\"", json, StringComparison.Ordinal);
        Assert.Contains("\"readMBps\": 412.5", json, StringComparison.Ordinal);
        Assert.Contains("\"score\": \"Best\"", json, StringComparison.Ordinal);

        var html = ReportExporter.ToHtml(envelope);
        Assert.Contains("Disk benchmark report", html, StringComparison.Ordinal);
        Assert.Contains("SEQ1M Q8T1", html, StringComparison.Ordinal);
        Assert.Contains("412.50", html, StringComparison.Ordinal);
        Assert.Contains("1,978", html, StringComparison.Ordinal);
        Assert.Contains("USB &lt;Stick&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
    }
}
