using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rigvet.Core.Cleanup;

/// <summary>
/// Payload of the helper's <c>clean-paths</c> command: the administrator categories the user ticked, and the moment their
/// scan started.
/// <para>
/// A category normally carries its reviewed item list (path, size, time, kind). The helper resolves the roots itself, checks
/// every item against them and the category rules (refusing the whole request if one fails), and deletes only items that
/// still match. When the app could not see the whole folder (Windows\Temp, for one, can't be listed without administrator
/// rights) or the list would not fit the pipe's 1 MiB message limit, <see cref="CleanPathsCategory.Items"/> is null: the
/// reviewed plan is then the category itself, "every item its rules allow that was last written before
/// <see cref="Cutoff"/>", and the helper re-scans with the same rules and cutoff. Either way nothing newer than the scan,
/// and nothing outside the allow-list, is ever deleted.
/// </para>
/// </summary>
public sealed record CleanPathsPayload(DateTimeOffset Cutoff, IReadOnlyList<CleanPathsCategory> Categories);

/// <param name="Items">The reviewed items, or null for "re-scan with the same rules and cutoff".</param>
public sealed record CleanPathsCategory(CleanupCategory Id, IReadOnlyList<CleanupItem>? Items);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CleanPathsPayload))]
[JsonSerializable(typeof(CleanupRunResult))]
public sealed partial class CleanupJsonContext : JsonSerializerContext;

/// <summary>Builds and checks <see cref="CleanPathsPayload"/>s. The helper runs <see cref="Validate"/> before anything else.</summary>
public static class CleanPathsProtocol
{
    /// <summary>Payload budget; the helper pipe takes at most 1 MiB per message, including the request envelope.</summary>
    public const int MaxPayloadBytes = 768 * 1024;

    /// <summary>Most items the helper accepts in one request.</summary>
    public const int MaxItems = 20_000;

    /// <summary>A scan older than this must be repeated.</summary>
    public static readonly TimeSpan MaxScanAge = TimeSpan.FromHours(24);

    /// <summary>
    /// The payload for the ticked administrator categories of <paramref name="plan"/>: item lists where the scan saw
    /// everything, dropped (largest first) to the re-scan form when they don't fit <paramref name="maxBytes"/>.
    /// </summary>
    public static CleanPathsPayload Build(CleanupPlan plan, IEnumerable<CleanupCategory> categories, int maxBytes = MaxPayloadBytes)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(categories);
        var chosen = categories.Distinct()
            .Select(id => plan.Get(id) ?? throw new ArgumentException($"{id} is not in the plan.", nameof(categories)))
            .Where(c => CleanupCatalog.AdminCategories.Any(a => a.Id == c.Id))
            .ToList();
        var lists = chosen.ToDictionary(c => c.Id, c => c.IsComplete && c.Count <= MaxItems ? (IReadOnlyList<CleanupItem>?)[.. c.Items] : null);
        while (true)
        {
            var payload = new CleanPathsPayload(plan.Cutoff, [.. chosen.Select(c => new CleanPathsCategory(c.Id, lists[c.Id]))]);
            var total = lists.Values.Sum(l => l?.Count ?? 0);
            if (total <= MaxItems && JsonSerializer.SerializeToUtf8Bytes(payload, CleanupJsonContext.Default.CleanPathsPayload).Length <= maxBytes)
            {
                return payload;
            }

            var largest = lists.Where(kv => kv.Value is not null).MaxBy(kv => kv.Value!.Count).Key;
            lists[largest] = null;
        }
    }

    /// <returns>Null if the payload is acceptable, otherwise a sentence for the user (and the audit log).</returns>
    public static string? Validate(CleanPathsPayload? payload, DateTimeOffset now)
    {
        if (payload?.Categories is not { Count: > 0 } categories)
        {
            return "The cleanup request is empty.";
        }

        if (payload.Cutoff > now + TimeSpan.FromMinutes(5) || payload.Cutoff < now - MaxScanAge)
        {
            return "The scan is too old. Scan again.";
        }

        if (categories.Count > CleanupCatalog.AdminCategories.Count || categories.Select(c => c?.Id).Distinct().Count() != categories.Count)
        {
            return "The cleanup request lists a category more than once.";
        }

        long items = 0;
        foreach (var c in categories)
        {
            if (c is null || !Enum.IsDefined(c.Id) || !CleanupCatalog.AdminCategories.Any(a => a.Id == c.Id))
            {
                return "The cleanup request names a category the administrator helper doesn't clean.";
            }

            if (c.Items is null)
            {
                continue;
            }

            items += c.Items.Count;
            if (items > MaxItems)
            {
                return "The cleanup request lists too many items.";
            }

            foreach (var i in c.Items)
            {
                if (string.IsNullOrEmpty(i.Path) || i.Path.Length > CleanupPaths.MaxPathLength || i.Size < 0 || !Enum.IsDefined(i.Kind)
                    || i.LastWriteTicks < 0 || i.LastWriteTicks > DateTime.MaxValue.Ticks)
                {
                    return "The cleanup request has a malformed item.";
                }
            }
        }

        return null;
    }
}
