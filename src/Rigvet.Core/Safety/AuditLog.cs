using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rigvet.Core.Safety;

/// <summary>One line of the local audit log: what destructive step ran, on what, with what result.</summary>
/// <param name="Action">e.g. "format", "flash", "clean".</param>
/// <param name="Disk">The disk written to, if any.</param>
/// <param name="Target">Human-readable target (volume, path count, image name).</param>
/// <param name="Result">"started", "ok", "failed", "cancelled", "refused".</param>
public sealed record AuditEntry(
    DateTimeOffset Time,
    string Action,
    DiskIdentity? Disk,
    string Target,
    string Result,
    bool DryRun,
    string? Detail = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AuditEntry))]
internal sealed partial class AuditJsonContext : JsonSerializerContext;

/// <summary>
/// Appends JSON lines to a local file (Windows: <c>%LOCALAPPDATA%\rigvet\audit.log</c>). Never sent anywhere.
/// Writing the log must never break the operation it records, so failures are swallowed and reported as false.
/// </summary>
public sealed class AuditLog(string path)
{
    private static readonly Lock Gate = new();

    public string Path { get; } = path;

    public static string DefaultPath() =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rigvet", "audit.log");

    public bool Append(AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        try
        {
            var line = JsonSerializer.Serialize(entry, AuditJsonContext.Default.AuditEntry) + "\n";
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                File.AppendAllText(Path, line, new UTF8Encoding(false));
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Reads the newest entries (see <see cref="AuditLogReader"/>).</summary>
    public AuditLogSnapshot Read(int maxEntries = AuditLogReader.DefaultMaxEntries, long maxBytes = AuditLogReader.DefaultMaxBytes) =>
        AuditLogReader.Read(Path, maxEntries, maxBytes);

    /// <summary>Deletes the log file (the user's own local file). True when it is gone afterwards.</summary>
    public bool Clear()
    {
        try
        {
            lock (Gate)
            {
                File.Delete(Path);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>The entries read from the audit log, newest first.</summary>
/// <param name="Exists">False when the file does not exist (nothing was ever logged, or it was cleared).</param>
/// <param name="SkippedLines">Lines that were not a valid entry (malformed JSON, missing fields).</param>
/// <param name="Truncated">True when older entries were left out (file larger than the read window, or more entries than the cap).</param>
/// <param name="Error">Set when the file exists but could not be read.</param>
public sealed record AuditLogSnapshot(
    IReadOnlyList<AuditEntry> Entries,
    bool Exists,
    int SkippedLines,
    bool Truncated,
    string? Error = null)
{
    public static AuditLogSnapshot Missing { get; } = new([], false, 0, false);
}

/// <summary>
/// Tolerant reader for the JSON-lines audit log: reads at most the last <c>maxBytes</c> of the file, keeps the last
/// <c>maxEntries</c> valid entries, skips (and counts) malformed lines, and never throws for I/O problems.
/// </summary>
public static class AuditLogReader
{
    public const int DefaultMaxEntries = 2000;
    public const long DefaultMaxBytes = 4L * 1024 * 1024;

    public static AuditLogSnapshot Read(string path, int maxEntries = DefaultMaxEntries, long maxBytes = DefaultMaxBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1);
        try
        {
            if (!File.Exists(path))
            {
                return AuditLogSnapshot.Missing;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var truncated = false;
            if (stream.Length > maxBytes)
            {
                stream.Seek(stream.Length - maxBytes, SeekOrigin.Begin);
                truncated = true;
            }

            using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: !truncated);
            if (truncated)
            {
                reader.ReadLine(); // the first line is probably cut in the middle
            }

            return Parse(ReadLines(reader), maxEntries, truncated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new AuditLogSnapshot([], true, 0, false, ex.Message);
        }
    }

    /// <summary>Parses lines in file order (oldest first) and returns the last <paramref name="maxEntries"/> valid ones, newest first.</summary>
    internal static AuditLogSnapshot Parse(IEnumerable<string> lines, int maxEntries, bool truncated = false)
    {
        var kept = new Queue<AuditEntry>();
        var skipped = 0;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (TryParse(line) is not { } entry)
            {
                skipped++;
                continue;
            }

            kept.Enqueue(entry);
            if (kept.Count > maxEntries)
            {
                kept.Dequeue();
                truncated = true;
            }
        }

        var list = kept.ToList();
        list.Reverse();
        return new AuditLogSnapshot(list, true, skipped, truncated);
    }

    internal static AuditEntry? TryParse(string line)
    {
        try
        {
            var entry = JsonSerializer.Deserialize(line, AuditJsonContext.Default.AuditEntry);
            return entry is null || entry.Time == default || string.IsNullOrWhiteSpace(entry.Action) || string.IsNullOrWhiteSpace(entry.Result)
                ? null
                : entry with { Target = entry.Target ?? string.Empty };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<string> ReadLines(StreamReader reader)
    {
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    /// <summary>Entries matching the action and result (null or empty = any; case-insensitive), order kept.</summary>
    public static IReadOnlyList<AuditEntry> Filter(IEnumerable<AuditEntry> entries, string? action, string? result)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return
        [
            .. entries.Where(e =>
                (string.IsNullOrEmpty(action) || string.Equals(e.Action, action, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrEmpty(result) || string.Equals(e.Result, result, StringComparison.OrdinalIgnoreCase))),
        ];
    }

    /// <summary>Distinct values (case-insensitive, sorted) for a filter combo box.</summary>
    public static IReadOnlyList<string> DistinctValues(IEnumerable<AuditEntry> entries, Func<AuditEntry, string> selector)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(selector);
        return [.. entries.Select(selector).Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
    }
}
