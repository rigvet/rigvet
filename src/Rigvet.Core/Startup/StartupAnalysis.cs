using Rigvet.Core.Models;

namespace Rigvet.Core.Startup;

/// <summary>One reading of a process: CPU time is null when the process couldn't be opened.</summary>
public sealed record ProcessSample(int Pid, string Name, TimeSpan? CpuTime, long MemoryBytes, long PrivateBytes);

/// <summary>Pure helpers for the Startup &amp; load page: parsing startup records and ranking processes. No OS calls.</summary>
public static class StartupAnalysis
{
    /// <summary>
    /// Enabled state from a StartupApproved value (what Task Manager writes when an entry is toggled):
    /// an even first byte (02, 06) means enabled, an odd one (01, 03, 07) disabled. No data: null.
    /// </summary>
    public static bool? ParseApproved(ReadOnlySpan<byte> value) => value.IsEmpty ? null : (value[0] & 1) == 0;

    /// <summary>The executable path of a command line: the quoted part, else everything up to ".exe", else the first word.</summary>
    public static string? ExecutablePath(string? command)
    {
        var s = command?.Trim();
        if (string.IsNullOrEmpty(s))
        {
            return null;
        }

        if (s[0] == '"')
        {
            var end = s.IndexOf('"', 1);
            var quoted = end < 0 ? s[1..] : s[1..end];
            return quoted.Length == 0 ? null : quoted;
        }

        var exe = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0 && (exe + 4 == s.Length || char.IsWhiteSpace(s[exe + 4])))
        {
            return s[..(exe + 4)];
        }

        var space = s.IndexOf(' ');
        return space < 0 ? s : s[..space];
    }

    /// <summary>
    /// Ranks processes by CPU (from two samples <paramref name="elapsed"/> apart, as a share of all logical processors)
    /// and by memory (from the second sample). The idle process (PID 0) is left out.
    /// </summary>
    public static ProcessSnapshot Rank(
        IReadOnlyList<ProcessSample> first,
        IReadOnlyList<ProcessSample> second,
        TimeSpan elapsed,
        int processorCount,
        int top = 15)
    {
        var before = new Dictionary<int, ProcessSample>();
        foreach (var p in first)
        {
            before.TryAdd(p.Pid, p);
        }

        var capacity = elapsed.TotalMilliseconds * Math.Max(1, processorCount);
        var unreadable = 0;
        var usage = new List<ProcessUsage>(second.Count);
        foreach (var p in second)
        {
            if (p.Pid == 0)
            {
                continue;
            }

            double? cpu = null;
            if (p.CpuTime is { } now
                && before.TryGetValue(p.Pid, out var b)
                && string.Equals(b.Name, p.Name, StringComparison.OrdinalIgnoreCase)
                && b.CpuTime is { } then
                && capacity > 0)
            {
                cpu = Math.Clamp((now - then).TotalMilliseconds / capacity * 100.0, 0, 100);
            }
            else if (p.CpuTime is null)
            {
                unreadable++;
            }

            usage.Add(new ProcessUsage(p.Pid, p.Name, cpu, p.MemoryBytes, p.PrivateBytes));
        }

        var byCpu = usage
            .Where(u => u.CpuPercent is not null)
            .OrderByDescending(u => u.CpuPercent)
            .ThenByDescending(u => u.MemoryBytes)
            .ThenBy(u => u.Pid)
            .Take(top)
            .ToList();
        var byMemory = usage
            .OrderByDescending(u => u.MemoryBytes)
            .ThenBy(u => u.Pid)
            .Take(top)
            .ToList();
        return new ProcessSnapshot(byCpu, byMemory, usage.Count, unreadable, (int)Math.Round(elapsed.TotalMilliseconds));
    }
}
