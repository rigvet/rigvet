using System.Text.Json;
using Rigvet.Core.DiskIo;
using Rigvet.Core.Format;
using Rigvet.Core.Safety;
using Rigvet.Core.Tests.DiskIo;

namespace Rigvet.Core.Tests.Format;

public sealed class FullFormatTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Chunks_cover_the_whole_disk_in_whole_sectors()
    {
        const long disk = (20L * 1024 * 1024) + 1536 + 100; // a partial sector at the end is not addressable
        var chunks = FullFormat.Chunks(disk, 512, FullFormat.ChunkBytes).ToList();
        Assert.Equal([0L, 8L * 1024 * 1024, 16L * 1024 * 1024], chunks.Select(c => c.Offset));
        Assert.Equal((4L * 1024 * 1024) + 1536, chunks[^1].Length);
        Assert.Equal(FullFormat.FillBytes(disk, 512), chunks.Sum(c => (long)c.Length));
        Assert.All(chunks, c => Assert.Equal(0, c.Length % 512));
        Assert.Empty(FullFormat.Chunks(0, 512));
        Assert.Equal(2, FullFormat.Chunks(8192, 4096, 5000).Count()); // chunk rounded down to a sector multiple
    }

    [Fact]
    public void Estimate_assumes_30_MB_per_second()
    {
        Assert.Equal(TimeSpan.FromSeconds(1000), FullFormat.Estimate(30_000_000_000));
        Assert.Equal(TimeSpan.FromSeconds(10), FullFormat.Estimate(1_000_000_000, 100_000_000));
        Assert.Equal(TimeSpan.Zero, FullFormat.Estimate(0));
    }

    [Fact]
    public void Run_zeroes_everything_and_reports_progress()
    {
        var disk = new FaultyDisk(3 * 1024 * 1024);
        Array.Fill(disk.Data, (byte)0xAB);
        var progress = new List<FullFormatProgress>();

        var done = FullFormat.Run(disk, disk.Data.Length, 512, progress.Add, Ct, chunkBytes: 1024 * 1024);

        Assert.Equal(disk.Data.Length, done);
        Assert.All(disk.Data, b => Assert.Equal(0, b));
        Assert.Equal(3, progress.Count);
        Assert.Equal(1, progress[^1].Fraction);
        Assert.Equal(1.0 / 3, progress[0].Fraction, 6);
    }

    [Fact]
    public void Run_retries_flaky_chunks_and_fails_on_a_bad_one()
    {
        var disk = new FaultyDisk(2 * 1024 * 1024) { FailCode = 1, FailTimes = 2, FailAt = 1024 * 1024 };
        var log = new List<string>();
        var io = new RetryingDiskIo(disk, IoRetryPolicy.Default, log.Add, null, Ct, (_, _) => { });
        Assert.Equal(disk.Data.Length, FullFormat.Run(io, disk.Data.Length, 512, null, Ct, 1024 * 1024));
        Assert.Equal(2, log.Count);

        var bad = new FaultyDisk(2 * 1024 * 1024) { FailCode = 1117, FailTimes = int.MaxValue, FailAt = 1024 * 1024 };
        var ex = Assert.Throws<DiskIoException>(() => FullFormat.Run(new RetryingDiskIo(bad, IoRetryPolicy.Default, null, null, Ct, (_, _) => { }),
            bad.Data.Length, 512, null, Ct, 1024 * 1024));
        Assert.Equal(1024 * 1024, ex.Offset);
        Assert.Contains("at 1 MiB", ex.UserMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_stops_when_cancelled()
    {
        using var cts = new CancellationTokenSource();
        var disk = new FaultyDisk(4 * 1024 * 1024);
        Assert.Throws<OperationCanceledException>(() =>
            FullFormat.Run(disk, disk.Data.Length, 512, _ => cts.Cancel(), cts.Token, 1024 * 1024));
        Assert.Single(disk.Writes);
    }

    [Fact]
    public void Progress_round_trips_and_has_an_eta()
    {
        var p = new FullFormatProgress(30_000_000, 90_000_000, 30_000_000);
        Assert.Equal(p, FullFormatProgress.FromWire(p.ToWire()));
        Assert.Equal(2, p.EtaSeconds);
        Assert.Null(new FullFormatProgress(0, 10, 0).EtaSeconds);
        Assert.Null(FullFormatProgress.FromWire("Locked and dismounted"));
        Assert.Null(FullFormatProgress.FromWire("fill:1:2"));
        Assert.Null(FullFormatProgress.FromWire("fill:-1:2:3"));
        Assert.Null(FullFormatProgress.FromWire("flash:Write:1:2:3:0.5"));
    }

    [Fact]
    public void Full_flag_defaults_to_quick_and_round_trips()
    {
        var disk = new DiskIdentity(9, "SN", 64_000_000_000, "Stick");
        var full = new FormatRequest(disk, false, FormatFileSystem.ExFat, PartitionScheme.Mbr, "X", Full: true);
        var json = JsonSerializer.SerializeToElement(full, FormatJsonContext.Default.FormatRequest);
        Assert.True(json.GetProperty("full").GetBoolean());
        Assert.Equal(full, json.Deserialize(FormatJsonContext.Default.FormatRequest));
        Assert.Null(FormatRules.Validate(full));

        var old = JsonDocument.Parse(
            """{"target":{"number":9,"serialNumber":"SN","sizeBytes":64000000000,"model":"Stick"},"advanced":false,"fileSystem":"ExFat","scheme":"Mbr","label":""}""")
            .RootElement.Deserialize(FormatJsonContext.Default.FormatRequest);
        Assert.False(old!.Full);

        Assert.Throws<JsonException>(() => JsonDocument.Parse(
            """{"target":{"number":9,"serialNumber":"SN","sizeBytes":64000000000,"model":"Stick"},"advanced":false,"fileSystem":"ExFat","scheme":"Mbr","label":"","full":"yes"}""")
            .RootElement.Deserialize(FormatJsonContext.Default.FormatRequest));
    }
}
