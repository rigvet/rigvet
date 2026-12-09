using System.Text.Json;
using System.Text.Json.Serialization;
using Rigvet.Core.Safety;

namespace Rigvet.App.Tasks;

/// <summary>
/// One finished task as kept in <c>history.json</c>: a summary only (no logs, no raw data). <see cref="Tool"/> is the
/// <c>PageKind</c> name; <see cref="State"/> the <see cref="TaskState"/> name.
/// </summary>
public sealed record HistoryEntry(
    string Id,
    string Tool,
    string Title,
    string State,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    string? Summary,
    string? Error = null,
    bool FromAuditLog = false);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(List<HistoryEntry>))]
internal sealed partial class HistoryJsonContext : JsonSerializerContext;

/// <summary>
/// Local list of the latest finished tasks (<see cref="MaxEntries"/>), newest first, written when a task ends. Stays on
/// this computer; never sent anywhere. A missing or broken file reads as empty and is replaced on the next write.
/// </summary>
public sealed class HistoryStore
{
    public const string FileName = "history.json";
    public const int MaxEntries = 100;

    private readonly Lock _gate = new();

    public HistoryStore(string path) => FilePath = path;

    public string FilePath { get; }

    /// <summary>
    /// Next to a portable <c>settings.json</c>; for the per-user (installed) settings folder, <c>%LOCALAPPDATA%\rigvet</c>
    /// like the audit log.
    /// </summary>
    public static string ResolvePath(string settingsFilePath, string roamingAppData, string localAppData)
    {
        var settingsDir = Path.GetDirectoryName(Path.GetFullPath(settingsFilePath)) ?? localAppData;
        var userDir = Path.GetFullPath(Path.Combine(roamingAppData, "rigvet"));
        var dir = string.Equals(settingsDir.TrimEnd('\\', '/'), userDir.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(localAppData, "rigvet")
            : settingsDir;
        return Path.Combine(dir, FileName);
    }

    public IReadOnlyList<HistoryEntry> Load()
    {
        lock (_gate)
        {
            return LoadCore();
        }
    }

    /// <summary>Adds (or replaces, by id) an entry and keeps the newest <see cref="MaxEntries"/>. Never throws.</summary>
    public void Add(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            var list = LoadCore().Where(e => e.Id != entry.Id).Append(entry)
                .OrderByDescending(e => e.StartedAt)
                .Take(MaxEntries)
                .ToList();
            Write(list);
        }
    }

    /// <summary>Deletes the file. The audit log is not touched.</summary>
    public bool Clear()
    {
        lock (_gate)
        {
            try
            {
                File.Delete(FilePath);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private List<HistoryEntry> LoadCore()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var list = JsonSerializer.Deserialize(File.ReadAllText(FilePath), HistoryJsonContext.Default.ListHistoryEntry);
                if (list is not null)
                {
                    return [.. list.Where(e => e is { Id: not null, Tool: not null }).OrderByDescending(e => e.StartedAt).Take(MaxEntries)];
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // Unreadable: start over; the next write replaces it.
        }

        return [];
    }

    private void Write(List<HistoryEntry> list)
    {
        try
        {
            if (Path.GetDirectoryName(FilePath) is { Length: > 0 } dir)
            {
                Directory.CreateDirectory(dir);
            }

            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(list, HistoryJsonContext.Default.ListHistoryEntry));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // History is a convenience; a read-only folder must not break a run.
        }
    }

    // ---- Audit log ---------------------------------------------------------------------------------------------------

    /// <summary>The tool page an audit action belongs to (format, flash, clean); null for other lines (helper handshakes).</summary>
    public static string? ToolForAudit(string action) => action.ToLowerInvariant() switch
    {
        "format" => "Format",
        "flash" => "Flash",
        "clean" => "Cleanup",
        _ => null,
    };

    /// <summary>
    /// Turns audit lines into history entries: one entry per run (lines of the same action within two minutes of each
    /// other form one run; "started" lines only mark the start), worst result wins. Entries already covered by a task in
    /// <paramref name="known"/> (same tool family, overlapping time) are dropped. The audit log itself is never changed.
    /// </summary>
    public static IReadOnlyList<HistoryEntry> FromAudit(IEnumerable<AuditEntry> audit, IReadOnlyList<HistoryEntry> known)
    {
        var runs = new List<HistoryEntry>();
        var gap = TimeSpan.FromMinutes(2);
        foreach (var group in audit.Where(a => ToolForAudit(a.Action) is not null)
                     .OrderBy(a => a.Time)
                     .GroupBy(a => ToolForAudit(a.Action)!))
        {
            var current = new List<AuditEntry>();
            foreach (var e in group)
            {
                if (current.Count > 0 && e.Time - current[^1].Time > gap)
                {
                    Flush(group.Key, current, runs);
                    current = [];
                }

                current.Add(e);
            }

            Flush(group.Key, current, runs);
        }

        return [.. runs.Where(r => !known.Any(k => Covers(k, r))).OrderByDescending(r => r.StartedAt)];
    }

    private static void Flush(string tool, List<AuditEntry> lines, List<HistoryEntry> into)
    {
        var final = lines.Where(l => !string.Equals(l.Result, "started", StringComparison.OrdinalIgnoreCase)).ToList();
        if (lines.Count == 0)
        {
            return;
        }

        var results = final.Select(l => l.Result.ToLowerInvariant()).ToList();
        var state = results.Count == 0 ? "Unknown"
            : results.Any(r => r is "failed" or "refused") ? nameof(TaskState.Failed)
            : results.Contains("cancelled") ? nameof(TaskState.Cancelled)
            : nameof(TaskState.Succeeded);
        var targets = lines.Select(l => l.Target).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).Take(4).ToList();
        var title = lines.Select(l => l.Disk).FirstOrDefault(d => d is not null) is { } disk && !string.IsNullOrWhiteSpace(disk.Model)
            ? disk.Model.Trim()
            : string.Join(", ", targets);
        var detail = final.LastOrDefault()?.Detail;
        var dry = lines.Any(l => l.DryRun);
        into.Add(new HistoryEntry(
            "audit-" + tool + "-" + lines[0].Time.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
            tool,
            title,
            state,
            lines[0].Time,
            lines[^1].Time,
            (dry ? "dry run" + (detail is null ? "" : ": ") : "") + detail,
            FromAuditLog: true));
    }

    private static bool Covers(HistoryEntry task, HistoryEntry audit)
    {
        if (task.FromAuditLog || !Family(task.Tool).Equals(audit.Tool, StringComparison.Ordinal))
        {
            return false;
        }

        var slack = TimeSpan.FromSeconds(5);
        var end = (task.EndedAt ?? DateTimeOffset.MaxValue - slack) + slack;
        return audit.StartedAt >= task.StartedAt - slack && audit.StartedAt <= end;
    }

    /// <summary>CleanupComputer / CleanupDrives log as "clean".</summary>
    public static string Family(string tool) => tool.StartsWith("Cleanup", StringComparison.Ordinal) ? "Cleanup" : tool;
}
