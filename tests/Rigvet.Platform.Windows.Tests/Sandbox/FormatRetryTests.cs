using Rigvet.Core.DiskIo;
using Rigvet.Core.Format;
using Rigvet.Platform.Windows.Format;

namespace Rigvet.Platform.Windows.Tests.Sandbox;

/// <summary>
/// The format handler's write path on a fault-injecting in-memory disk: no real disk, no VHDX. Simulates the
/// "Incorrect function" a USB bridge returns now and then.
/// </summary>
public sealed class FormatRetryTests
{
    private const int Mib = 1024 * 1024;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FlakyDisk(int size) : IRawDiskIo
    {
        public byte[] Data { get; } = new byte[size];
        public int FailCode { get; init; } = DiskIoErrors.InvalidFunction;
        public int FailTimes { get; set; }
        public long? FailAt { get; init; }
        public int Calls { get; private set; }

        public void WriteAt(long offset, ReadOnlySpan<byte> data)
        {
            Calls++;
            if (FailTimes > 0 && (FailAt is null || FailAt == offset))
            {
                FailTimes--;
                throw new IOException("Incorrect function.", unchecked((int)0x80070000) | FailCode);
            }

            data.CopyTo(Data.AsSpan((int)offset));
        }

        public int ReadAt(long offset, Span<byte> buffer) => throw new NotSupportedException();
    }

    private static RetryingDiskIo Retrying(IRawDiskIo disk, FakeReporter reporter) =>
        new(disk, IoRetryPolicy.Default, reporter.Log, null, Ct, (_, _) => { });

    private static FormatPlan Plan(long size) => FormatPlanner.Create(FormatFileSystem.ExFat, PartitionScheme.Mbr, "X", size, 512,
        new FormatIds(0x12345678, Guid.Empty, Guid.Empty, 1, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local)));

    [Fact]
    public void Incorrect_function_twice_then_success_writes_the_layout()
    {
        const int size = 64 * Mib;
        var disk = new FlakyDisk(size) { FailTimes = 2, FailAt = 0 };
        var reporter = new FakeReporter();
        var plan = Plan(size);

        FormatDiskHandler.Execute(Retrying(disk, reporter), plan, reporter, 0, 1, skipZeroRuns: false, Ct);

        Assert.Equal(2, reporter.Logs.Count(l => l.Contains("failed (Incorrect function), retry", StringComparison.Ordinal)));
        Assert.Equal(0x55, disk.Data[510]); // MBR signature made it
        Assert.Equal(0xAA, disk.Data[511]);
        Assert.Equal(1, reporter.Fractions[^1], 6);
    }

    [Fact]
    public void A_permanent_failure_ends_with_a_friendly_message()
    {
        const int size = 64 * Mib;
        var disk = new FlakyDisk(size) { FailTimes = int.MaxValue };
        var reporter = new FakeReporter();

        var ex = Assert.Throws<DiskIoException>(() =>
            FormatDiskHandler.Execute(Retrying(disk, reporter), Plan(size), reporter, 0, 1, skipZeroRuns: false, Ct));
        Assert.Equal(IoRetryPolicy.Default.MaxAttempts, disk.Calls);

        var friendly = FormatDiskHandler.Friendly(ex, wrote: true);
        Assert.DoesNotContain("IOException", friendly.Message, StringComparison.Ordinal);
        Assert.Contains("stopped responding", friendly.Message, StringComparison.Ordinal);
        Assert.Contains("no usable partition", friendly.Message, StringComparison.Ordinal);
        Assert.Contains("Incorrect function", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Full_format_zero_fills_every_byte_with_retries_and_progress()
    {
        const int size = 24 * Mib;
        var disk = new FlakyDisk(size) { FailTimes = 1, FailAt = 8 * Mib };
        Array.Fill(disk.Data, (byte)0xEE);
        var reporter = new FakeReporter();

        var done = FormatDiskHandler.ZeroFill(Retrying(disk, reporter), size, 512, reporter, 0.1, 0.9, Ct);

        Assert.Equal(size, done);
        Assert.All(disk.Data, b => Assert.Equal(0, b));
        Assert.Contains(reporter.Logs, l => l.Contains("retry 1/4", StringComparison.Ordinal));
        Assert.Equal(0.9, reporter.Fractions[^1], 6);
        Assert.All(reporter.Fractions, f => Assert.InRange(f, 0.1, 0.9));

        // After the fill, the plan's zero runs are skipped: only the structures are written.
        var plan = Plan(size);
        var before = disk.Calls;
        FormatDiskHandler.Execute(disk, plan, reporter, 0.9, 1, skipZeroRuns: true, Ct);
        Assert.Equal(plan.Operations.Count(o => o.Kind == DiskOpKind.Write), disk.Calls - before);
    }
}
