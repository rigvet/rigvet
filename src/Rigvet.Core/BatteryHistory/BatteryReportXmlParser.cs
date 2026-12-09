using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Rigvet.Core.Models;

namespace Rigvet.Core.BatteryHistory;

/// <summary>
/// Parses the XML battery report written by <c>powercfg /batteryreport /xml</c> (namespace
/// <c>http://schemas.microsoft.com/battery/2012</c>). Elements are matched by local name so a namespace change doesn't break it.
/// </summary>
public static class BatteryReportXmlParser
{
    /// <summary>Most recent history periods kept for display.</summary>
    public const int MaxHistoryPoints = 24;

    /// <summary>Returns the report, or null when the XML lists no battery (desktop PC).</summary>
    /// <exception cref="XmlException">The text is not XML.</exception>
    public static BatteryHistoryReport? Parse(string xml)
    {
        var doc = XDocument.Parse(xml);
        var root = doc.Root ?? throw new XmlException("Empty battery report.");

        var batteries = Children(root, "Batteries").SelectMany(b => Children(b, "Battery")).ToList();
        if (batteries.Count == 0)
        {
            return null;
        }

        var design = SumOrNull(batteries.Select(b => ElementLong(b, "DesignCapacity")));
        var full = SumOrNull(batteries.Select(b => ElementLong(b, "FullChargeCapacity")));
        var cycles = batteries.Select(b => (int?)ElementLong(b, "CycleCount")).FirstOrDefault(c => c > 0);

        var history = Children(root, "History").SelectMany(h => Children(h, "HistoryEntry"))
            .Select(ParseHistoryEntry)
            .OfType<BatteryCapacityPoint>()
            .OrderBy(p => p.Start)
            .ToList();
        if (history.Count > MaxHistoryPoints)
        {
            history = history.GetRange(history.Count - MaxHistoryPoints, MaxHistoryPoints);
        }

        var drain = DrainFromEnergyDrains(root) ?? DrainFromUsage(root);
        return new BatteryHistoryReport(design, full, cycles, history, drain);
    }

    private static BatteryCapacityPoint? ParseHistoryEntry(XElement e)
    {
        var start = AttrDate(e, "StartDate");
        var end = AttrDate(e, "EndDate");
        var design = AttrLong(e, "DesignCapacity");
        var full = AttrLong(e, "FullChargeCapacity");
        if (start is null || end is null || design is null || full is not > 0)
        {
            return null;
        }

        var cycles = AttrLong(e, "CycleCount");
        return new BatteryCapacityPoint(start.Value, end.Value, design.Value, full.Value, cycles > 0 ? (int)cycles : null);
    }

    /// <summary>Average drain from <c>EnergyDrains/Drain</c> (Modern Standby machines record these).</summary>
    private static BatteryDrainSummary? DrainFromEnergyDrains(XElement root)
    {
        var periods = new List<(DateTimeOffset Start, double Hours, long Used, long? Full)>();
        foreach (var d in Children(root, "EnergyDrains").SelectMany(x => Children(x, "Drain")))
        {
            var start = AttrDate(d, "StartTimestamp");
            var end = AttrDate(d, "EndTimestamp");
            var from = AttrLong(d, "StartChargeCapacity");
            var to = AttrLong(d, "EndChargeCapacity");
            if (start is null || end is null || from is null || to is null)
            {
                continue;
            }

            periods.Add((start.Value, (end.Value - start.Value).TotalHours, from.Value - to.Value, AttrLong(d, "StartFullChargeCapacity")));
        }

        return Summarize(periods);
    }

    /// <summary>Fallback: consecutive <c>RecentUsage/UsageEntry</c> records while on battery (<c>Ac="0"</c>).</summary>
    private static BatteryDrainSummary? DrainFromUsage(XElement root)
    {
        var entries = Children(root, "RecentUsage").SelectMany(x => Children(x, "UsageEntry"))
            .Select(u => (Time: AttrDate(u, "Timestamp"), Ac: (string?)u.Attribute("Ac"), Charge: AttrLong(u, "ChargeCapacity"), Full: AttrLong(u, "FullChargeCapacity")))
            .Where(u => u.Time is not null && u.Charge is not null)
            .OrderBy(u => u.Time)
            .ToList();

        var periods = new List<(DateTimeOffset Start, double Hours, long Used, long? Full)>();
        for (var i = 0; i + 1 < entries.Count; i++)
        {
            var a = entries[i];
            var b = entries[i + 1];
            if (a.Ac != "0")
            {
                continue;
            }

            periods.Add((a.Time!.Value, (b.Time!.Value - a.Time.Value).TotalHours, a.Charge!.Value - b.Charge!.Value, a.Full));
        }

        return Summarize(periods);
    }

    /// <summary>Discharging periods only (energy went down over a positive time); charging periods are ignored.</summary>
    internal static BatteryDrainSummary? Summarize(IReadOnlyList<(DateTimeOffset Start, double Hours, long Used, long? Full)> periods)
    {
        var drains = periods.Where(p => p.Hours > 0 && p.Used > 0).ToList();
        if (drains.Count == 0)
        {
            return null;
        }

        var hours = drains.Sum(p => p.Hours);
        var used = drains.Sum(p => p.Used);
        if (hours < 1.0 / 60)
        {
            return null;
        }

        var withFull = drains.Where(p => p.Full > 0).ToList();
        double? percentPerHour = withFull.Count == drains.Count
            ? withFull.Sum(p => p.Used * 100.0 / p.Full!.Value) / hours
            : null;

        return new BatteryDrainSummary(hours, used, used / hours, percentPerHour, drains.Count, drains.Min(p => p.Start));
    }

    private static IEnumerable<XElement> Children(XElement parent, string localName) =>
        parent.Elements().Where(e => e.Name.LocalName == localName);

    private static long? ElementLong(XElement parent, string localName) =>
        Children(parent, localName).Select(e => ParseLong(e.Value)).FirstOrDefault();

    private static long? AttrLong(XElement e, string name) => ParseLong((string?)e.Attribute(name));

    private static long? ParseLong(string? s) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static DateTimeOffset? AttrDate(XElement e, string name) =>
        DateTimeOffset.TryParse((string?)e.Attribute(name), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var v) ? v : null;

    private static long? SumOrNull(IEnumerable<long?> values)
    {
        long sum = 0;
        var any = false;
        foreach (var v in values)
        {
            if (v > 0)
            {
                sum += v.Value;
                any = true;
            }
        }

        return any ? sum : null;
    }
}
