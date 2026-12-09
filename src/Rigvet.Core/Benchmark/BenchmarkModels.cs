namespace Rigvet.Core.Benchmark;

public enum BenchmarkPattern { Sequential, Random }

public enum BenchmarkDirection { Read, Write }

/// <summary>How the passes of one test become the reported number.</summary>
public enum BenchmarkScore
{
    /// <summary>The fastest pass, as CrystalDiskMark reports it.</summary>
    Best,

    /// <summary>The middle pass (mean of the two middle ones for an even count).</summary>
    Median,
}

/// <summary>One CrystalDiskMark-style test, e.g. SEQ1M Q8T1: pattern, block size and queue depth on one thread.</summary>
public sealed record BenchmarkTest(BenchmarkPattern Pattern, int BlockSize, int QueueDepth)
{
    public static BenchmarkTest Seq1MQ8T1 { get; } = new(BenchmarkPattern.Sequential, 1024 * 1024, 8);
    public static BenchmarkTest Seq1MQ1T1 { get; } = new(BenchmarkPattern.Sequential, 1024 * 1024, 1);
    public static BenchmarkTest Rnd4KQ32T1 { get; } = new(BenchmarkPattern.Random, 4096, 32);
    public static BenchmarkTest Rnd4KQ1T1 { get; } = new(BenchmarkPattern.Random, 4096, 1);

    /// <summary>The four standard tests, in display order.</summary>
    public static IReadOnlyList<BenchmarkTest> Standard { get; } = [Seq1MQ8T1, Seq1MQ1T1, Rnd4KQ32T1, Rnd4KQ1T1];

    /// <summary>"SEQ1M Q8T1", "RND4K Q32T1" (technical label, not translated).</summary>
    public string Name
    {
        get
        {
            var size = BlockSize % (1024 * 1024) == 0 ? $"{BlockSize / (1024 * 1024)}M" : $"{BlockSize / 1024}K";
            return $"{(Pattern == BenchmarkPattern.Sequential ? "SEQ" : "RND")}{size} Q{QueueDepth}T1";
        }
    }
}

/// <param name="TestSizeBytes">Size of the test file; a multiple of 1 MiB.</param>
/// <param name="Passes">Passes per test, 1–5.</param>
/// <param name="PassDuration">How long each pass runs.</param>
public sealed record BenchmarkOptions(long TestSizeBytes, int Passes, TimeSpan PassDuration, BenchmarkScore Score = BenchmarkScore.Best)
{
    public const long MiB = 1024 * 1024;

    /// <summary>Test sizes offered in the UI: 64 MiB, 256 MiB (default), 1 GiB, 4 GiB.</summary>
    public static IReadOnlyList<long> SizeChoices { get; } = [64 * MiB, 256 * MiB, 1024 * MiB, 4096 * MiB];

    public const long DefaultSize = 256 * MiB;
    public const int MinPasses = 1;
    public const int MaxPasses = 5;
    public const int DefaultPasses = 3;

    public static TimeSpan DefaultPassDuration { get; } = TimeSpan.FromSeconds(3);

    /// <summary>Tests to run; null means <see cref="BenchmarkTest.Standard"/>.</summary>
    public IReadOnlyList<BenchmarkTest>? Tests { get; init; }

    public IReadOnlyList<BenchmarkTest> EffectiveTests => Tests ?? BenchmarkTest.Standard;
}

/// <summary>Bytes and operations counted during one timed pass.</summary>
public readonly record struct BenchmarkPass(long Bytes, long Operations, TimeSpan Elapsed)
{
    /// <summary>Decimal megabytes per second (1 MB = 1,000,000 bytes), like CrystalDiskMark.</summary>
    public double MegabytesPerSecond => Elapsed > TimeSpan.Zero ? Bytes / Elapsed.TotalSeconds / 1_000_000d : 0;

    public double Iops => Elapsed > TimeSpan.Zero ? Operations / Elapsed.TotalSeconds : 0;
}

/// <summary>The reported result of one test in one direction, plus every pass for reference.</summary>
public sealed record BenchmarkMeasurement(
    BenchmarkTest Test,
    BenchmarkDirection Direction,
    double MegabytesPerSecond,
    double Iops,
    IReadOnlyList<BenchmarkPass> Passes);

public enum BenchmarkStage { Preparing, Filling, Measuring }

/// <param name="Fraction">0–1 across the whole run.</param>
/// <param name="Completed">Set once, when a test direction has finished all its passes.</param>
public sealed record BenchmarkProgress(
    double Fraction,
    BenchmarkStage Stage,
    BenchmarkTest? Test = null,
    BenchmarkDirection? Direction = null,
    int Pass = 0,
    int Passes = 0,
    BenchmarkMeasurement? Completed = null);

public sealed record BenchmarkResult(
    string Root,
    string TestFilePath,
    long TestSizeBytes,
    int Passes,
    BenchmarkScore Score,
    IReadOnlyList<BenchmarkMeasurement> Measurements);

public enum BenchmarkError
{
    NotSupported,
    InvalidOptions,
    VolumeUnavailable,
    InsufficientSpace,
    CannotCreateFile,
    UnsupportedSectorSize,
    IoFailed,
}

/// <summary>An expected failure (no space, no access, I/O error). The test file is already deleted when this is thrown.</summary>
public sealed class BenchmarkException : Exception
{
    public BenchmarkException(BenchmarkError error, string message, Exception? inner = null) : base(message, inner) => Error = error;

    public BenchmarkError Error { get; }

    /// <summary>For <see cref="BenchmarkError.InsufficientSpace"/>: bytes needed (test size + 10 %).</summary>
    public long RequiredBytes { get; init; }

    /// <summary>For <see cref="BenchmarkError.InsufficientSpace"/>: bytes free.</summary>
    public long FreeBytes { get; init; }
}
