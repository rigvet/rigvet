using Rigvet.App.Tasks;
using Rigvet.Core.Safety;
using Xunit;

namespace Rigvet.App.Tests;

public sealed class HistoryStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rigvet-history-" + Guid.NewGuid().ToString("N"));

    private HistoryStore NewStore() => new(Path.Combine(_dir, HistoryStore.FileName));

    private static HistoryEntry Entry(int minutesAgo, string tool = "Ping", string state = "Succeeded", string? id = null) =>
        new(id ?? Guid.NewGuid().ToString("N"), tool, "1.1.1.1", state, DateTimeOffset.Now.AddMinutes(-minutesAgo),
            DateTimeOffset.Now.AddMinutes(-minutesAgo).AddSeconds(5), "summary " + minutesAgo);

    [Fact]
    public void Entries_persist_newest_first_and_replace_by_id()
    {
        var store = NewStore();
        Assert.Empty(store.Load()); // no file yet
        store.Add(Entry(10, id: "a"));
        store.Add(Entry(1, id: "b"));
        store.Add(Entry(5, state: "Failed", id: "a"));

        var loaded = NewStore().Load();
        Assert.Equal(["b", "a"], loaded.Select(e => e.Id));
        Assert.Equal("Failed", loaded[1].State);
        var json = File.ReadAllText(store.FilePath);
        Assert.Contains("\"summary\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Store_keeps_the_latest_100_and_clear_deletes_the_file()
    {
        var store = NewStore();
        for (var i = 0; i < HistoryStore.MaxEntries + 20; i++)
        {
            store.Add(Entry(i, id: "e" + i));
        }

        var loaded = store.Load();
        Assert.Equal(HistoryStore.MaxEntries, loaded.Count);
        Assert.Equal("e0", loaded[0].Id);
        Assert.DoesNotContain(loaded, e => e.Id == "e" + (HistoryStore.MaxEntries + 5));

        Assert.True(store.Clear());
        Assert.False(File.Exists(store.FilePath));
        Assert.Empty(store.Load());
        Assert.True(store.Clear()); // nothing to delete is fine
    }

    [Fact]
    public void A_corrupt_file_reads_as_empty_and_is_replaced_on_the_next_write()
    {
        var store = NewStore();
        Directory.CreateDirectory(_dir);
        File.WriteAllText(store.FilePath, "{ not json [");
        Assert.Empty(store.Load());
        store.Add(Entry(1, id: "x"));
        Assert.Equal("x", Assert.Single(store.Load()).Id);
    }

    [Fact]
    public void Path_is_local_appdata_for_the_per_user_settings_folder_and_next_to_a_portable_settings_file()
    {
        var roaming = Path.Combine(_dir, "Roaming");
        var local = Path.Combine(_dir, "Local");
        Assert.Equal(Path.Combine(local, "rigvet", "history.json"),
            HistoryStore.ResolvePath(Path.Combine(roaming, "rigvet", "settings.json"), roaming, local));
        var portable = Path.Combine(_dir, "usb", "rigvet");
        Assert.Equal(Path.Combine(portable, "history.json"),
            HistoryStore.ResolvePath(Path.Combine(portable, "settings.json"), roaming, local));
    }

    [Fact]
    public void Audit_lines_become_one_entry_per_run_and_runs_known_as_tasks_are_not_listed_twice()
    {
        var t0 = DateTimeOffset.Now.AddHours(-2);
        var disk = new DiskIdentity(2, "SER", 32_000_000_000, "SanDisk Ultra");
        var audit = new[]
        {
            new AuditEntry(t0, "format", disk, "exFAT", "started", false),
            new AuditEntry(t0.AddSeconds(20), "format", disk, "exFAT", "ok", false, "letter F"),
            new AuditEntry(t0.AddMinutes(30), "clean", null, "CrashDumps", "ok", false),
            new AuditEntry(t0.AddMinutes(30).AddSeconds(1), "clean", null, "ShaderCache", "failed", false),
            new AuditEntry(t0.AddMinutes(60), "helper", null, "handshake", "refused", false),
            new AuditEntry(t0.AddMinutes(90), "flash", disk, "ubuntu.iso", "cancelled", true),
        };

        var all = HistoryStore.FromAudit(audit, []);
        Assert.Equal(["Flash", "Cleanup", "Format"], all.Select(e => e.Tool)); // newest first, helper lines left out
        Assert.All(all, e => Assert.True(e.FromAuditLog));
        var format = all.Single(e => e.Tool == "Format");
        Assert.Equal("Succeeded", format.State);
        Assert.Equal("SanDisk Ultra", format.Title);
        Assert.Equal(t0, format.StartedAt);
        Assert.Equal("letter F", format.Summary);
        Assert.Equal("Failed", all.Single(e => e.Tool == "Cleanup").State); // worst result wins
        var flash = all.Single(e => e.Tool == "Flash");
        Assert.Equal("Cancelled", flash.State);
        Assert.StartsWith("dry run", flash.Summary, StringComparison.Ordinal);

        // The format and the cleanup were app tasks (this or an earlier session): only the flash stays from the audit log.
        var known = new[]
        {
            new HistoryEntry("t1", "Format", "SanDisk Ultra (32 GB)", "Succeeded", t0.AddSeconds(-3), t0.AddSeconds(21), "done"),
            new HistoryEntry("t2", "CleanupComputer", "Clean up", "Failed", t0.AddMinutes(29), t0.AddMinutes(31), null),
        };
        Assert.Equal(["Flash"], HistoryStore.FromAudit(audit, known).Select(e => e.Tool));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }
}
