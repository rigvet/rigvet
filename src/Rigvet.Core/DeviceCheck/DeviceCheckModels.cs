using System.Text.Json.Serialization;

namespace Rigvet.Core.DeviceCheck;

/// <summary>How one check came out. Ordered from best to worst for sorting; Info and the two "no data" states sort last.</summary>
public enum CheckVerdict
{
    Good,
    Attention,
    Problem,
    /// <summary>A fact without a judgement (model name, specs).</summary>
    Info,
    /// <summary>This machine or Windows doesn't report it.</summary>
    NotAvailable,
    /// <summary>Windows only gives it to administrators; the check runs unelevated and moves on.</summary>
    NeedsElevation,
}

/// <summary>Result groups, in display order.</summary>
public enum CheckCategory
{
    Overview,
    Security,
    Battery,
    Storage,
    Processor,
    Memory,
    Graphics,
    Displays,
    Connectivity,
    Stability,
    Manual,
}

/// <summary>
/// One finished check. <see cref="Name"/>, <see cref="Value"/> and <see cref="Explanation"/> are English (the export); the UI
/// localizes the name from <see cref="Id"/> and the explanation from <see cref="ReasonKey"/> + <see cref="ReasonArgs"/>.
/// </summary>
/// <param name="Id">Stable check id, e.g. "BatteryWear".</param>
/// <param name="Subject">What the check is about when there can be several (a disk model, a display); null otherwise.</param>
/// <param name="Value">The measured or reported value, short and mostly technical ("87.5 %", "3,456 MB/s").</param>
/// <param name="Explanation">Plain-language reason for the verdict.</param>
/// <param name="Sensitive">The value identifies this device (serial number); hidden when exporting with "hide serial numbers".</param>
public sealed record DeviceCheckItem(
    string Id,
    CheckCategory Category,
    string? Subject,
    string Name,
    string Value,
    CheckVerdict Verdict,
    string Explanation,
    bool Sensitive = false)
{
    /// <summary>Key of the explanation template (see <see cref="DeviceCheckText.Reasons"/>).</summary>
    [JsonIgnore]
    public string ReasonKey { get; init; } = string.Empty;

    /// <summary>Arguments of the explanation template (numbers stay numbers so the UI formats them in its culture).</summary>
    [JsonIgnore]
    public IReadOnlyList<object> ReasonArgs { get; init; } = [];

    /// <summary>Problem and Attention items, worst first.</summary>
    [JsonIgnore]
    public bool IsIssue => Verdict is CheckVerdict.Problem or CheckVerdict.Attention;
}

/// <summary>Counts per verdict plus the most important issues in plain words (English).</summary>
public sealed record DeviceCheckSummary(
    int Good,
    int Attention,
    int Problem,
    int Info,
    int NotAvailable,
    int NeedsElevation,
    IReadOnlyList<string> TopIssues);

/// <summary>One sample of the CPU load test.</summary>
/// <param name="Seconds">Time since the load started (0 = the idle sample taken just before).</param>
/// <param name="LoadPercent">Total CPU load 0-100.</param>
/// <param name="PerformancePercent">Clock relative to the base clock in percent (100 = base, more = boost).</param>
/// <param name="TemperatureCelsius">Hottest thermal zone or CPU reading, if Windows exposes one.</param>
public sealed record CpuLoadSample(double Seconds, double? LoadPercent, double? PerformancePercent, double? TemperatureCelsius);

/// <summary>Outcome of the CPU load test. Averages cover the samples after the first few seconds of load.</summary>
/// <param name="Threads">Busy-loop threads started (one per logical processor).</param>
/// <param name="BaseClockMHz">Base clock as Windows reports it.</param>
/// <param name="AveragePerformancePercent">Average clock under load relative to base.</param>
/// <param name="MinimumPerformancePercent">Lowest sample under load.</param>
/// <param name="IdleTemperatureCelsius">Reading just before the load started.</param>
/// <param name="MaxTemperatureCelsius">Hottest reading during the load.</param>
public sealed record CpuLoadResult(
    double DurationSeconds,
    int Threads,
    int? BaseClockMHz,
    double? AverageLoadPercent,
    double? AveragePerformancePercent,
    double? MinimumPerformancePercent,
    double? IdleTemperatureCelsius,
    double? MaxTemperatureCelsius,
    IReadOnlyList<CpuLoadSample> Samples);

/// <summary>Disk speed measured on the system volume (decimal MB/s). Null where a direction failed.</summary>
public sealed record DiskSpeedResult(
    string Volume,
    string? DiskModel,
    string BusType,
    long TestSizeBytes,
    double? SequentialReadMBps,
    double? SequentialWriteMBps,
    double? RandomReadMBps,
    double? RandomWriteMBps);

/// <summary>
/// The exported device check (<c>schemas/device-check.schema.json</c>): every item with its verdict, plus the raw CPU load
/// samples and disk speeds. Build it with <see cref="Create"/> so the summary always matches the items.
/// </summary>
public sealed record DeviceCheckReport(
    DateTimeOffset StartedAt,
    double DurationSeconds,
    bool SerialNumbersHidden,
    DeviceCheckSummary Summary,
    IReadOnlyList<DeviceCheckItem> Items,
    DiskSpeedResult? DiskSpeed,
    CpuLoadResult? CpuLoad)
{
    public const string HiddenValue = "(hidden)";

    public static DeviceCheckReport Create(DateTimeOffset startedAt, TimeSpan duration, IReadOnlyList<DeviceCheckItem> items,
        DiskSpeedResult? diskSpeed = null, CpuLoadResult? cpuLoad = null, bool serialNumbersHidden = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new DeviceCheckReport(startedAt, Math.Round(duration.TotalSeconds, 1), serialNumbersHidden, Summarize(items), items, diskSpeed, cpuLoad);
    }

    /// <summary>The same report with items replaced or added (by id and subject), e.g. the interactive checks; the summary is rebuilt.</summary>
    public DeviceCheckReport WithItems(IEnumerable<DeviceCheckItem> replacements)
    {
        ArgumentNullException.ThrowIfNull(replacements);
        var list = Items.ToList();
        foreach (var item in replacements)
        {
            var index = list.FindIndex(i => i.Id == item.Id && i.Subject == item.Subject);
            if (index >= 0)
            {
                list[index] = item;
            }
            else
            {
                list.Add(item);
            }
        }

        return this with { Items = list, Summary = Summarize(list) };
    }

    /// <summary>A copy for sharing: serial numbers replaced by "(hidden)".</summary>
    public DeviceCheckReport WithoutSerialNumbers()
    {
        var items = Items.Select(i => i.Sensitive ? i with { Value = HiddenValue } : i).ToList();
        return this with { Items = items, SerialNumbersHidden = true, Summary = Summarize(items) };
    }

    /// <summary>The most important issues: Problems before Attention items, in check order.</summary>
    public static IReadOnlyList<DeviceCheckItem> TopIssues(IEnumerable<DeviceCheckItem> items, int count = 3) =>
        [.. items.Where(i => i.IsIssue).OrderBy(i => i.Verdict == CheckVerdict.Problem ? 0 : 1).Take(count)];

    public static DeviceCheckSummary Summarize(IReadOnlyList<DeviceCheckItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        int Count(CheckVerdict v) => items.Count(i => i.Verdict == v);
        return new DeviceCheckSummary(
            Count(CheckVerdict.Good),
            Count(CheckVerdict.Attention),
            Count(CheckVerdict.Problem),
            Count(CheckVerdict.Info),
            Count(CheckVerdict.NotAvailable),
            Count(CheckVerdict.NeedsElevation),
            [.. TopIssues(items).Select(i => (i.Subject is null ? i.Name : i.Name + " (" + i.Subject + ")") + ": " + i.Explanation)]);
    }
}

/// <summary>What to run. Quick = read-only checks plus the short disk speed test; Thorough adds the CPU load test.</summary>
public sealed record DeviceCheckOptions
{
    public static DeviceCheckOptions Quick { get; } = new();

    public static DeviceCheckOptions Thorough { get; } = new() { CpuLoadTest = true };

    /// <summary>All read-only checks (identity, battery, storage health, ...).</summary>
    public bool ReadOnlyChecks { get; init; } = true;

    /// <summary>Short benchmark of the system volume through a temporary file.</summary>
    public bool DiskSpeedTest { get; init; } = true;

    /// <summary>All cores busy for <see cref="CpuLoadDuration"/>, recording clock and temperatures.</summary>
    public bool CpuLoadTest { get; init; }

    /// <summary>Volume root for the disk speed test ("C:\"); null = the Windows volume.</summary>
    public string? DiskRoot { get; init; }

    public long DiskTestSizeBytes { get; init; } = 256 * 1024 * 1024;
    public TimeSpan DiskPassDuration { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan CpuLoadDuration { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan CpuSampleInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Look-back window for crashes; the crash probe itself decides (30 days on Windows).</summary>
    public int CrashDays { get; init; } = 30;

    /// <summary>Rough duration in seconds for the start screen (measured on a mid-range laptop).</summary>
    public int EstimatedSeconds =>
        (ReadOnlyChecks ? 6 : 0)
        + (DiskSpeedTest ? (int)Math.Ceiling(4 * DiskPassDuration.TotalSeconds) + 2 : 0)
        + (CpuLoadTest ? (int)Math.Ceiling(CpuLoadDuration.TotalSeconds) + 3 : 0);
}

/// <summary>Steps of a run, in order. The UI shows "Check_Step_&lt;Step&gt;".</summary>
public enum DeviceCheckStep
{
    Identity,
    Security,
    Processor,
    Memory,
    Graphics,
    Displays,
    Battery,
    Storage,
    DiskSpeed,
    Connectivity,
    Stability,
    CpuLoad,
    Done,
}

/// <param name="Fraction">0-1 across the whole run.</param>
/// <param name="NewItems">Items finished since the last report (empty while a step is still running).</param>
/// <param name="CpuSample">Set during the CPU load test, once per sample.</param>
public sealed record DeviceCheckProgress(double Fraction, DeviceCheckStep Step, IReadOnlyList<DeviceCheckItem> NewItems, CpuLoadSample? CpuSample = null);

/// <summary>The result of an interactive check the user does by hand.</summary>
public enum ManualResult { NotDone, Pass, Fail, Skip }
