using System.Text.Json.Serialization;

namespace Rigvet.Core.Cleanup;

/// <summary>What cleaning one category did. In a dry run, <see cref="Deleted"/> and <see cref="FreedBytes"/> are what would go.</summary>
/// <param name="Deleted">Files, links and empty folders deleted.</param>
/// <param name="InUse">Skipped: open in another program.</param>
/// <param name="Denied">Skipped: access denied.</param>
/// <param name="Changed">Skipped: changed, replaced or gone since the scan.</param>
/// <param name="Rejected">Refused: outside the category's allow-list (should never happen; logged).</param>
/// <param name="Failed">Delete failed for another reason.</param>
/// <param name="Problem">The category as a whole couldn't be cleaned.</param>
/// <param name="Errors">A few example paths/messages for the log (at most <see cref="CleanupExecutor.MaxErrors"/>).</param>
public sealed record CleanupCategoryResult(
    CleanupCategory Id,
    long Deleted,
    long FreedBytes,
    long InUse,
    long Denied,
    long Changed,
    long Rejected,
    long Failed,
    CleanupProblem? Problem,
    IReadOnlyList<string> Errors)
{
    [JsonIgnore]
    public long Skipped => InUse + Denied + Changed + Rejected + Failed;
}

public sealed record CleanupRunResult(IReadOnlyList<CleanupCategoryResult> Categories, bool DryRun, bool Cancelled)
{
    [JsonIgnore]
    public long Deleted => Categories.Sum(c => c.Deleted);
    [JsonIgnore]
    public long FreedBytes => Categories.Sum(c => c.FreedBytes);
    [JsonIgnore]
    public long Skipped => Categories.Sum(c => c.Skipped);
}

public sealed record CleanupRunProgress(double Fraction, CleanupCategory Category, long Deleted, long FreedBytes);

/// <summary>
/// Deletes the items of a reviewed plan, and nothing else. For every item it re-resolves the category's roots (never trusting
/// the plan's), checks the path is canonical and strictly inside one of them, that the category rule allows it, that no
/// folder on the way has become a link, and that the item still has the size and time the scan saw. Files are deleted
/// permanently through <see cref="ICleanupPlatform"/> (in-use and access-denied files are skipped), then emptied folders
/// are removed deepest first. The Recycle Bin is only emptied if it still matches its snapshot.
/// </summary>
public sealed class CleanupExecutor(ICleanupPlatform platform)
{
    public const int MaxErrors = 10;

    private readonly ICleanupPlatform _platform = platform ?? throw new ArgumentNullException(nameof(platform));

    /// <param name="selected">The categories the user ticked; others are left alone.</param>
    /// <param name="dryRun">Do every check, delete nothing.</param>
    /// <returns>Per category counts. On cancellation it stops between items and returns what was done so far.</returns>
    public CleanupRunResult Execute(CleanupPlan plan, IEnumerable<CleanupCategory> selected, bool dryRun,
        IProgress<CleanupRunProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(selected);
        var ids = selected.ToHashSet();
        var categories = plan.Categories.Where(c => ids.Contains(c.Id)).ToList();
        var total = (double)Math.Max(1, categories.Sum(c => (long)Math.Max(1, c.Count)));
        long before = 0;
        var results = new List<CleanupCategoryResult>();
        var cancelled = false;
        foreach (var category in categories)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            var tally = new Tally(category.Id);
            var start = before;
            cancelled = !Clean(plan, category, tally, dryRun, cancellationToken, n =>
            {
                if (n % 64 == 0)
                {
                    progress?.Report(new CleanupRunProgress(Math.Min(1, (start + n) / total), category.Id, tally.Deleted, tally.Freed));
                }
            });
            before += Math.Max(1, category.Count);
            progress?.Report(new CleanupRunProgress(Math.Min(1, before / total), category.Id, tally.Deleted, tally.Freed));
            results.Add(tally.ToResult());
            if (cancelled)
            {
                break;
            }
        }

        return new CleanupRunResult(results, dryRun, cancelled);
    }

    /// <returns>False if cancelled part-way.</returns>
    private bool Clean(CleanupPlan plan, CategoryPlan category, Tally tally, bool dryRun, CancellationToken ct, Action<long> step)
    {
        var roots = CleanupCatalog.ResolveRoots(category.Id, _platform, plan.DriveRoot);
        if (category.Problem is { } scanProblem)
        {
            tally.Problem = scanProblem;
            return true;
        }

        if (roots.Problem is { } p)
        {
            tally.Problem = p;
            tally.Rejected = category.Count;
            return true;
        }

        if (category.Info.IsRecycleBin)
        {
            EmptyRecycleBin(category, tally, dryRun);
            return true;
        }

        var rule = CleanupCatalog.RuleFor(category.Id);
        var limit = CleanupScanner.LimitUtc(category.Info, plan.Cutoff);
        var realFolders = new HashSet<string>(StringComparer.Ordinal);
        long n = 0;

        // Files and links first, then folders deepest first (each only if it is empty by then).
        var order = Enumerable.Range(0, category.Count)
            .Select(i => (Index: i, Item: category[i]))
            .OrderBy(x => x.Item.Kind == CleanupItemKind.Directory ? 1 : 0)
            .ThenByDescending(x => x.Item.Kind == CleanupItemKind.Directory ? Depth(x.Item.Path) : 0)
            .ThenBy(x => x.Index)
            .Select(x => x.Item);
        foreach (var item in order)
        {
            if (ct.IsCancellationRequested)
            {
                return false;
            }

            One(item, roots.Roots, rule, limit, realFolders, tally, dryRun);
            step(++n);
        }

        return true;
    }

    private void EmptyRecycleBin(CategoryPlan category, Tally tally, bool dryRun)
    {
        var now = _platform.QueryRecycleBin();
        if (category.RecycleBin is not { Items: > 0 } planned || now != planned)
        {
            // Emptying would delete things the user hasn't seen.
            tally.Problem = CleanupProblem.RecycleBinChanged;
            return;
        }

        if (dryRun)
        {
            tally.Deleted = planned.Items;
            tally.Freed = planned.Bytes;
            return;
        }

        switch (_platform.EmptyRecycleBin())
        {
            case DeleteOutcome.Deleted:
                tally.Deleted = planned.Items;
                tally.Freed = planned.Bytes;
                break;
            default:
                tally.Problem = CleanupProblem.Failed;
                break;
        }
    }

    private void One(CleanupItem item, IReadOnlyList<string> roots, CleanupRule rule, DateTime limit, HashSet<string> realFolders, Tally tally, bool dryRun)
    {
        if (Validate(item, roots, rule, limit) is { } why)
        {
            tally.Rejected++;
            tally.Error($"{item.Path}: {why}");
            return;
        }

        if (!StillAsPlanned(item, roots, realFolders))
        {
            tally.Changed++;
            return;
        }

        if (dryRun)
        {
            tally.Deleted++;
            tally.Freed += item.Size;
            return;
        }

        var outcome = item.Kind switch
        {
            CleanupItemKind.File => _platform.DeleteFile(item.Path),
            CleanupItemKind.Link => IsFolderLink(item.Path) ? _platform.DeleteDirectory(item.Path) : _platform.DeleteFile(item.Path),
            _ => _platform.DeleteDirectory(item.Path),
        };
        switch (outcome)
        {
            case DeleteOutcome.Deleted:
                tally.Deleted++;
                tally.Freed += item.Size;
                break;
            case DeleteOutcome.Gone:
                tally.Changed++;
                break;
            case DeleteOutcome.InUse:
                tally.InUse++;
                break;
            case DeleteOutcome.Denied:
                tally.Denied++;
                break;
            case DeleteOutcome.NotEmpty:
                break; // a folder that kept an in-use or new file; not an error
            default:
                tally.Failed++;
                tally.Error($"{item.Path}: delete failed");
                break;
        }
    }

    /// <summary>
    /// The static part of the checks (no file system access): a canonical path strictly inside one of the roots, allowed by
    /// the category rule, and (for files) written before the limit.
    /// </summary>
    /// <returns>Null if acceptable, otherwise why not.</returns>
    internal static string? Validate(CleanupItem item, IReadOnlyList<string> roots, CleanupRule rule, DateTime limitUtc)
    {
        if (!Enum.IsDefined(item.Kind) || item.Size < 0 || item.LastWriteTicks < 0 || item.LastWriteTicks > DateTime.MaxValue.Ticks)
        {
            return "malformed item";
        }

        if (!CleanupPaths.IsAcceptable(item.Path))
        {
            return "not a canonical local path";
        }

        if (!CleanupPaths.TryRelative(roots, item.Path, out _, out var segments))
        {
            return "outside the allowed folders";
        }

        if (!rule.Allows(segments, item.Kind))
        {
            return "not allowed by the category rules";
        }

        if (item.Kind != CleanupItemKind.Directory && item.LastWriteTicks >= limitUtc.Ticks)
        {
            return "newer than the scan";
        }

        if (item.Kind != CleanupItemKind.File && item.Size != 0)
        {
            return "malformed item";
        }

        return null;
    }

    /// <summary>The live part: no folder on the way is a link, and the item is still the same kind, size and time.</summary>
    private static bool StillAsPlanned(CleanupItem item, IReadOnlyList<string> roots, HashSet<string> realFolders)
    {
        CleanupPaths.TryRelative(roots, item.Path, out var root, out _);
        var parent = Path.GetDirectoryName(item.Path);
        if (parent is null || (!CleanupPaths.IsRealFolder(root) && !CleanupScanner.IsVolumeRoot(root)))
        {
            return false;
        }

        if (!realFolders.Contains(parent))
        {
            if (!CleanupPaths.IsRealFolderChain(root, parent))
            {
                return false;
            }

            realFolders.Add(parent);
        }

        try
        {
            var attributes = File.GetAttributes(item.Path);
            var isLink = (attributes & FileAttributes.ReparsePoint) != 0;
            var isDir = (attributes & FileAttributes.Directory) != 0;
            switch (item.Kind)
            {
                case CleanupItemKind.Link:
                    return isLink;
                case CleanupItemKind.Directory:
                    return isDir && !isLink;
                default:
                    if (isLink || isDir)
                    {
                        return false;
                    }

                    var info = new FileInfo(item.Path);
                    return info.Length == item.Size && info.LastWriteTimeUtc.Ticks == item.LastWriteTicks;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsFolderLink(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.Directory) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int Depth(string path) => path.Count(c => c == Path.DirectorySeparatorChar);

    private sealed class Tally(CleanupCategory id)
    {
        private readonly List<string> _errors = [];

        public long Deleted { get; set; }
        public long Freed { get; set; }
        public long InUse { get; set; }
        public long Denied { get; set; }
        public long Changed { get; set; }
        public long Rejected { get; set; }
        public long Failed { get; set; }
        public CleanupProblem? Problem { get; set; }

        public void Error(string text)
        {
            if (_errors.Count < MaxErrors)
            {
                _errors.Add(text);
            }
        }

        public CleanupCategoryResult ToResult() => new(id, Deleted, Freed, InUse, Denied, Changed, Rejected, Failed, Problem, [.. _errors]);
    }
}
