using System.ComponentModel;
using Rigvet.Core.DiskIo;
using Rigvet.Core.Flash;
using Rigvet.Core.Tests.Flash;

namespace Rigvet.Core.Tests.DiskIo;

/// <summary>An in-memory disk that fails chosen writes/reads with a Win32 error, like a flaky USB bridge.</summary>
internal sealed class FaultyDisk(int size) : IRawDiskIo
{
    public byte[] Data { get; } = new byte[size];

    /// <summary>Offsets written, in order.</summary>
    public List<long> Writes { get; } = [];

    public int Calls { get; private set; }

    /// <summary>Win32 error for the next N calls (then success); null code means no failures.</summary>
    public int FailCode { get; set; }

    public int FailTimes { get; set; }

    /// <summary>Only calls at this offset fail (null: any).</summary>
    public long? FailAt { get; set; }

    public static IOException Win32(int code) => new($"Win32 error {code}", unchecked((int)0x80070000) | code);

    private void MaybeFail(long offset)
    {
        Calls++;
        if (FailTimes > 0 && (FailAt is null || FailAt == offset))
        {
            FailTimes--;
            throw FailCode == DiskIoErrors.AccessDenied ? new UnauthorizedAccessException("denied") : Win32(FailCode);
        }
    }

    public void WriteAt(long offset, ReadOnlySpan<byte> data)
    {
        MaybeFail(offset);
        data.CopyTo(Data.AsSpan((int)offset));
        Writes.Add(offset);
    }

    public int ReadAt(long offset, Span<byte> buffer)
    {
        MaybeFail(offset);
        var n = Math.Min(buffer.Length, Data.Length - (int)offset);
        Data.AsSpan((int)offset, n).CopyTo(buffer);
        return n;
    }
}

public sealed class RetryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RetryingDiskIo Retrying(IRawDiskIo disk, List<string> log, List<TimeSpan> waits, Action? recover = null) =>
        new(disk, IoRetryPolicy.Default, log.Add, recover, Ct, (d, _) => waits.Add(d));

    [Theory]
    [InlineData(1, true)]   // Incorrect function (USB bridge rejected the command)
    [InlineData(21, true)]  // not ready
    [InlineData(31, true)]  // device not functioning
    [InlineData(121, true)] // semaphore timeout
    [InlineData(170, true)]
    [InlineData(1117, true)]
    [InlineData(1460, true)]
    [InlineData(5, false)]  // access denied: never transient
    [InlineData(19, false)] // write-protected
    [InlineData(27, false)] // sector not found
    [InlineData(87, false)]
    [InlineData(55, false)] // device gone
    [InlineData(1167, false)]
    [InlineData(23, false)]
    public void Only_transient_errors_are_retried(int code, bool transient)
    {
        Assert.Equal(transient, DiskIoErrors.IsTransient(code));
        Assert.Equal(transient, IoRetryPolicy.Default.ShouldRetry(FaultyDisk.Win32(code), 1));
    }

    [Fact]
    public void Codes_come_from_HResult_inner_exceptions_and_Win32Exception()
    {
        Assert.Equal(1, DiskIoErrors.Win32Code(FaultyDisk.Win32(1)));
        Assert.Equal(5, DiskIoErrors.Win32Code(new UnauthorizedAccessException()));
        Assert.Equal(121, DiskIoErrors.Win32Code(new InvalidOperationException("x", new Win32Exception(121))));
        Assert.Null(DiskIoErrors.Win32Code(new IOException("no code")));
        Assert.False(IoRetryPolicy.Default.ShouldRetry(new IOException("no code"), 1));
    }

    [Fact]
    public void Policy_has_four_retries_with_growing_backoff()
    {
        var p = IoRetryPolicy.Default;
        Assert.Equal(5, p.MaxAttempts);
        Assert.Equal([250, 500, 1000, 2000], Enumerable.Range(1, 4).Select(i => p.Delay(i).TotalMilliseconds));
        Assert.True(p.ShouldRetry(FaultyDisk.Win32(1), 4));
        Assert.False(p.ShouldRetry(FaultyDisk.Win32(1), 5));
        Assert.False(p.ShouldRetry(FaultyDisk.Win32(1), 0));
    }

    [Fact]
    public void Incorrect_function_twice_then_success_is_retried_and_logged()
    {
        var disk = new FaultyDisk(4096) { FailCode = 1, FailTimes = 2 };
        var log = new List<string>();
        var waits = new List<TimeSpan>();
        var recovered = 0;
        var io = Retrying(disk, log, waits, recover: () => recovered++);

        io.WriteAt(512, new byte[512]);

        Assert.Equal(3, disk.Calls);
        Assert.Equal([512L], disk.Writes);
        Assert.Equal(2, io.Retries);
        Assert.Equal(2, recovered);
        Assert.Equal([TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500)], waits);
        Assert.Equal("Write at offset 512 failed (Incorrect function), retry 1/4 in 250 ms.", log[0]);
        Assert.Contains("retry 2/4", log[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Permanent_failure_gives_up_after_the_last_retry_with_a_friendly_message()
    {
        var disk = new FaultyDisk(4096) { FailCode = 1, FailTimes = int.MaxValue };
        var log = new List<string>();
        var io = Retrying(disk, log, []);

        var ex = Assert.Throws<DiskIoException>(() => io.WriteAt(1024 * 1024 * 0, new byte[512]));

        Assert.Equal(5, disk.Calls);
        Assert.Equal(4, log.Count);
        Assert.Equal(5, ex.Attempts);
        Assert.Equal(1, ex.Win32Code);
        Assert.True(ex.Writing);
        Assert.Contains("Incorrect function", ex.Message, StringComparison.Ordinal); // technical, for the log
        Assert.DoesNotContain("IOException", ex.UserMessage, StringComparison.Ordinal);
        Assert.Contains("even after 5 attempts", ex.UserMessage, StringComparison.Ordinal);
        Assert.Contains("USB port, hub or cable", ex.UserMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5, "denied access")]
    [InlineData(19, "write-protected")]
    [InlineData(1167, "disconnected")]
    [InlineData(27, "larger size")]
    public void Permanent_errors_are_not_retried(int code, string message)
    {
        var disk = new FaultyDisk(4096) { FailCode = code, FailTimes = 1 };
        var log = new List<string>();
        var ex = Assert.Throws<DiskIoException>(() => Retrying(disk, log, []).WriteAt(0, new byte[512]));
        Assert.Equal(1, disk.Calls);
        Assert.Empty(log);
        Assert.Contains(message, ex.UserMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("—", ex.UserMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Cancellation_during_backoff_stops_retrying()
    {
        using var cts = new CancellationTokenSource();
        var disk = new FaultyDisk(4096) { FailCode = 31, FailTimes = int.MaxValue };
        var io = new RetryingDiskIo(disk, IoRetryPolicy.Default, null, null, cts.Token, (_, _) => cts.Cancel());
        Assert.Throws<OperationCanceledException>(() => io.WriteAt(0, new byte[512]));
        Assert.Equal(1, disk.Calls);
    }

    [Fact]
    public void Reads_are_retried_too()
    {
        var disk = new FaultyDisk(4096) { FailCode = 1117, FailTimes = 1 };
        disk.Data[100] = 7;
        var buffer = new byte[512];
        Assert.Equal(512, Retrying(disk, [], []).ReadAt(0, buffer));
        Assert.Equal(7, buffer[100]);
    }

    [Fact]
    public void Flash_writes_the_first_mebibyte_last_and_survives_flaky_chunks()
    {
        var image = TestImages.Make(3 * 1024 * 1024 + 700, mbr: true);
        var disk = new FaultyDisk(4 * 1024 * 1024) { FailCode = 1, FailTimes = 2, FailAt = 2 * 1024 * 1024 };
        var log = new List<string>();
        var io = Retrying(disk, log, []);
        using var reader = ImageReader.Open(new MemoryStream(image), ImageFormat.Raw, null);

        var written = FlashEngine.Write(reader, io, disk.Data.Length, 512, new byte[1024 * 1024], null, Ct);

        Assert.Equal(image.Length, written.Bytes);
        Assert.Equal(image, disk.Data[..image.Length]);
        Assert.Equal(0, disk.Writes[^1]); // partition table last
        Assert.DoesNotContain(0L, disk.Writes[..^1]);
        Assert.Equal(2, log.Count);
        Assert.Equal(written.Sha256, FlashEngine.ReadBack(io, written.Bytes, 512, new byte[64 * 1024], null, Ct));
    }

    [Fact]
    public void Flash_with_a_small_buffer_still_holds_the_whole_head_back()
    {
        var image = TestImages.Make(1024 * 1024 + 4096, seed: 4);
        var disk = new FaultyDisk(2 * 1024 * 1024);
        using var reader = ImageReader.Open(new MemoryStream(image), ImageFormat.Raw, null);
        FlashEngine.Write(reader, disk, disk.Data.Length, 512, new byte[64 * 1024], null, Ct);
        Assert.Equal([1024L * 1024, 0L], disk.Writes);
        Assert.Equal(image, disk.Data[..image.Length]);
    }
}
