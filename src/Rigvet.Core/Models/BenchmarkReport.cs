using Rigvet.Core.Benchmark;

namespace Rigvet.Core.Models;

/// <summary>Exported result of one finished disk benchmark run (<c>schemas/benchmark.schema.json</c>).</summary>
public sealed record BenchmarkReport(
    BenchmarkVolumeInfo Volume,
    BenchmarkSettings Options,
    IReadOnlyList<BenchmarkTestResult> Tests)
{
    /// <summary>Builds the report from a finished run. A test direction without a measurement is written as null.</summary>
    public static BenchmarkReport Create(BenchmarkVolumeInfo volume, BenchmarkResult result, TimeSpan passDuration)
    {
        ArgumentNullException.ThrowIfNull(volume);
        ArgumentNullException.ThrowIfNull(result);
        var tests = result.Measurements
            .Select(m => m.Test)
            .Distinct()
            .Select(test =>
            {
                var read = result.Measurements.FirstOrDefault(m => m.Test == test && m.Direction == BenchmarkDirection.Read);
                var write = result.Measurements.FirstOrDefault(m => m.Test == test && m.Direction == BenchmarkDirection.Write);
                return new BenchmarkTestResult(
                    test.Name,
                    test.Pattern,
                    test.BlockSize,
                    test.QueueDepth,
                    1,
                    read?.MegabytesPerSecond,
                    write?.MegabytesPerSecond,
                    read?.Iops,
                    write?.Iops);
            })
            .ToList();
        return new BenchmarkReport(
            volume,
            new BenchmarkSettings(result.TestSizeBytes, result.Passes, passDuration.TotalSeconds, result.Score),
            tests);
    }
}

/// <summary>The volume the temporary test file was written to, and its disk when known.</summary>
/// <param name="DriveLetter">"C" (no colon).</param>
public sealed record BenchmarkVolumeInfo(
    string DriveLetter,
    string? Label,
    string? FileSystem,
    long? SizeBytes,
    int? DiskNumber,
    string? DiskModel,
    DiskBusType? DiskBusType)
{
    public static BenchmarkVolumeInfo From(VolumeInfo volume, DiskInfo? disk, string driveLetter)
    {
        ArgumentNullException.ThrowIfNull(volume);
        ArgumentException.ThrowIfNullOrWhiteSpace(driveLetter);
        return new BenchmarkVolumeInfo(
            driveLetter,
            string.IsNullOrWhiteSpace(volume.Label) ? null : volume.Label.Trim(),
            string.IsNullOrWhiteSpace(volume.FileSystem) ? null : volume.FileSystem.Trim(),
            volume.SizeBytes,
            disk?.Number,
            string.IsNullOrWhiteSpace(disk?.Model) ? null : disk.Model.Trim(),
            disk?.BusType);
    }
}

/// <param name="TestSizeBytes">Size of the temporary test file.</param>
/// <param name="Passes">Passes per test and direction.</param>
/// <param name="PassDurationSeconds">How long each pass ran.</param>
/// <param name="Score">How the passes became the reported number.</param>
public sealed record BenchmarkSettings(long TestSizeBytes, int Passes, double PassDurationSeconds, BenchmarkScore Score);

/// <summary>One test (e.g. "SEQ1M Q8T1"); speeds in decimal MB/s (1 MB = 1,000,000 bytes).</summary>
public sealed record BenchmarkTestResult(
    string Name,
    BenchmarkPattern Pattern,
    int BlockSizeBytes,
    int QueueDepth,
    int Threads,
    double? ReadMBps,
    double? WriteMBps,
    double? ReadIops,
    double? WriteIops);
