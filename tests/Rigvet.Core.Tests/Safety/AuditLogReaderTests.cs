using System.Text;
using Rigvet.Core.Safety;

namespace Rigvet.Core.Tests.Safety;

public sealed class AuditLogReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rigvet-auditread-" + Guid.NewGuid().ToString("N"));

    private string LogPath => Path.Combine(_dir, "audit.log");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static AuditEntry Entry(int minute, string action = "format", string result = "ok", bool dryRun = false) =>
        new(new DateTimeOffset(2026, 12, 1, 10, minute, 0, TimeSpan.Zero), action, null, "E:", result, dryRun);

    [Fact]
    public void Missing_file_is_an_empty_snapshot()
    {
        var snapshot = AuditLogReader.Read(LogPath);
        Assert.False(snapshot.Exists);
        Assert.Empty(snapshot.Entries);
        Assert.Null(snapshot.Error);
    }

    [Fact]
    public void Reads_newest_first_and_skips_malformed_lines()
    {
        var log = new AuditLog(LogPath);
        var disk = new DiskIdentity(2, "SER1", 32_000_000_000, "SanDisk Ultra");
        Assert.True(log.Append(Entry(1) with { Disk = disk, DryRun = true }));
        File.AppendAllText(LogPath, "not json\n{\"action\":\"format\"}\n\n{broken\n", new UTF8Encoding(false));
        Assert.True(log.Append(Entry(2, "flash", "failed") with { Detail = "boom" }));

        var snapshot = log.Read();
        Assert.True(snapshot.Exists);
        Assert.Equal(3, snapshot.SkippedLines); // "not json", the entry without time/result, "{broken"
        Assert.False(snapshot.Truncated);
        Assert.Equal(["flash", "format"], snapshot.Entries.Select(e => e.Action));
        Assert.Equal("boom", snapshot.Entries[0].Detail);
        Assert.Equal(disk, snapshot.Entries[1].Disk);
        Assert.True(snapshot.Entries[1].DryRun);
    }

    [Fact]
    public void Keeps_only_the_last_entries()
    {
        var lines = Enumerable.Range(0, 10).Select(i => System.Text.Json.JsonSerializer.Serialize(Entry(i), AuditJsonContext.Default.AuditEntry));
        var snapshot = AuditLogReader.Parse(lines, maxEntries: 3);
        Assert.True(snapshot.Truncated);
        Assert.Equal([9, 8, 7], snapshot.Entries.Select(e => e.Time.Minute));
    }

    [Fact]
    public void Reads_only_the_tail_of_a_large_file()
    {
        var log = new AuditLog(LogPath);
        for (var i = 0; i < 50; i++)
        {
            Assert.True(log.Append(Entry(i)));
        }

        var lineLength = new FileInfo(LogPath).Length / 50;
        var snapshot = AuditLogReader.Read(LogPath, maxEntries: 1000, maxBytes: lineLength * 5 + lineLength / 2);
        Assert.True(snapshot.Truncated);
        Assert.Equal(0, snapshot.SkippedLines); // the cut first line is dropped, not counted
        Assert.Equal([49, 48, 47, 46, 45], snapshot.Entries.Select(e => e.Time.Minute));
    }

    [Fact]
    public void Filter_and_distinct_values()
    {
        AuditEntry[] entries = [Entry(3, "clean", "ok"), Entry(2, "format", "refused"), Entry(1, "Format", "ok")];
        Assert.Equal(3, AuditLogReader.Filter(entries, null, "").Count);
        Assert.Equal([2, 1], AuditLogReader.Filter(entries, "format", null).Select(e => e.Time.Minute));
        Assert.Equal([1], AuditLogReader.Filter(entries, "format", "OK").Select(e => e.Time.Minute));
        Assert.Equal(["clean", "format"], AuditLogReader.DistinctValues(entries, e => e.Action));
        Assert.Equal(["ok", "refused"], AuditLogReader.DistinctValues(entries, e => e.Result));
    }

    [Fact]
    public void Clear_deletes_the_file()
    {
        var log = new AuditLog(LogPath);
        Assert.True(log.Append(Entry(1)));
        Assert.True(log.Clear());
        Assert.False(File.Exists(LogPath));
        Assert.True(log.Clear()); // already gone is fine
        Assert.False(log.Read().Exists);
    }
}
