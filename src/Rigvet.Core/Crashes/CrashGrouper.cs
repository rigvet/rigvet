using Rigvet.Core.Models;

namespace Rigvet.Core.Crashes;

/// <summary>De-duplicates system crash events and groups everything by kind and app / bug check code.</summary>
public static class CrashGrouper
{
    /// <summary>Default look-back window.</summary>
    public const int DefaultDays = 30;

    /// <summary>Maximum events read per log.</summary>
    public const int MaxEventsPerLog = 200;

    /// <summary>One incident (restart) can log a bug check, Kernel-Power 41 and EventLog 6008 within a few minutes.</summary>
    internal static readonly TimeSpan IncidentWindow = TimeSpan.FromMinutes(15);

    public static CrashReport Build(IEnumerable<CrashEvent> events, int days, bool truncated)
    {
        var all = events.ToList();
        var system = Deduplicate(all.Where(IsSystem));
        var merged = system.Concat(all.Where(e => !IsSystem(e))).ToList();

        var groups = merged
            .GroupBy(e => (e.Kind, Key: e.Kind == CrashKind.BlueScreen ? e.BugCheckCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) : e.Name?.ToUpperInvariant()))
            .Select(g =>
            {
                var latest = g.MaxBy(e => e.Time)!;
                var info = latest.BugCheckCode is { } code ? BugCheckCodes.Lookup(code) : null;
                var modules = g.Select(e => e.Module).OfType<string>()
                    .GroupBy(m => m, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(m => m.Count())
                    .Select(m => m.Key)
                    .Take(3)
                    .ToList();
                return new CrashGroup(g.Key.Kind, latest.Name, latest.BugCheckCode, info?.Name, info?.Explanation, g.Count(), latest.Time, modules);
            })
            .OrderBy(g => g.Kind is CrashKind.BlueScreen or CrashKind.UnexpectedShutdown ? 0 : 1)
            .ThenByDescending(g => g.LastSeen)
            .ToList();

        return new CrashReport(days, merged.Count, truncated, groups);
    }

    private static bool IsSystem(CrashEvent e) => e.Kind is CrashKind.BlueScreen or CrashKind.UnexpectedShutdown;

    /// <summary>
    /// Clusters system events less than <see cref="IncidentWindow"/> apart and keeps one per cluster: the blue screen with a
    /// code if there is one, otherwise the first unexpected shutdown.
    /// </summary>
    internal static List<CrashEvent> Deduplicate(IEnumerable<CrashEvent> systemEvents)
    {
        var result = new List<CrashEvent>();
        var cluster = new List<CrashEvent>();
        foreach (var e in systemEvents.OrderBy(e => e.Time))
        {
            if (cluster.Count > 0 && e.Time - cluster[^1].Time > IncidentWindow)
            {
                result.Add(Pick(cluster));
                cluster.Clear();
            }

            cluster.Add(e);
        }

        if (cluster.Count > 0)
        {
            result.Add(Pick(cluster));
        }

        return result;
    }

    private static CrashEvent Pick(List<CrashEvent> cluster) =>
        cluster.FirstOrDefault(e => e.Kind == CrashKind.BlueScreen) ?? cluster[0];
}
