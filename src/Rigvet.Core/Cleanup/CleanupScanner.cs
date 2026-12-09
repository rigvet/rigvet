namespace Rigvet.Core.Cleanup;

/// <summary>Progress of a scan: the category being scanned and what it has found so far.</summary>
public sealed record CleanupScanProgress(CleanupCategory Category, long Items, long Bytes);

/// <summary>
/// Builds a <see cref="CleanupPlan"/>. Walks each root by hand so every entry's attributes are checked: links are never
/// followed (a link the rule allows is planned as the link itself), unreadable folders are counted, and only items last
/// written before the cutoff (minus the category's minimum age) are planned. Read-only: never deletes anything.
/// </summary>
public sealed class CleanupScanner(ICleanupPlatform platform)
{
    /// <summary>Deeper than any real cache; protects against pathological trees.</summary>
    internal const int MaxDepth = 64;

    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = 0, // see hidden/system files too (Thumbs.db); links are checked by hand below
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple,
    };

    private readonly ICleanupPlatform _platform = platform ?? throw new ArgumentNullException(nameof(platform));

    /// <summary>Item limit per category (lower in tests).</summary>
    internal int MaxItems { get; init; } = CategoryPlan.DefaultMaxItems;

    /// <summary>Scans every category of <paramref name="scope"/>.</summary>
    public CleanupPlan Scan(CleanupScope scope, string? driveRoot, DateTimeOffset cutoff, IProgress<CleanupScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var categories = new List<CategoryPlan>();
        foreach (var info in CleanupCatalog.ForScope(scope))
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new CleanupScanProgress(info.Id, 0, 0));
            var roots = CleanupCatalog.ResolveRoots(info.Id, _platform, driveRoot);
            categories.Add(ScanCategory(info, roots, cutoff, progress, cancellationToken));
        }

        return new CleanupPlan(scope, driveRoot, cutoff, categories);
    }

    /// <summary>Scans one category over already resolved roots.</summary>
    public CategoryPlan ScanCategory(CleanupCategoryInfo info, CleanupRoots roots, DateTimeOffset cutoff,
        IProgress<CleanupScanProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(roots);
        var plan = new CategoryPlan(info, roots.Roots, roots.Problem, MaxItems);
        if (roots.Problem is not null)
        {
            return plan;
        }

        if (info.IsRecycleBin)
        {
            plan.RecycleBin = _platform.QueryRecycleBin();
            if (plan.RecycleBin is null)
            {
                plan.Problem = CleanupProblem.Failed;
            }

            return plan;
        }

        var walk = new Walk(CleanupCatalog.RuleFor(info.Id), LimitUtc(info, cutoff), plan, progress, cancellationToken);
        foreach (var root in roots.Roots)
        {
            if (!CleanupPaths.IsRealFolder(root) && !IsVolumeRoot(root))
            {
                continue;
            }

            walk.Folder(root, [], 0);
            if (plan.Truncated)
            {
                break;
            }
        }

        progress?.Report(new CleanupScanProgress(info.Id, plan.Files, plan.Bytes));
        return plan;
    }

    /// <summary>Only items written strictly before this moment are planned.</summary>
    public static DateTime LimitUtc(CleanupCategoryInfo info, DateTimeOffset cutoff)
    {
        ArgumentNullException.ThrowIfNull(info);
        var limit = cutoff.UtcDateTime - info.MinAge;
        return limit < DateTime.MinValue.AddDays(1) ? DateTime.MinValue : limit;
    }

    internal static bool IsVolumeRoot(string root) => string.Equals(Path.GetPathRoot(root), root, StringComparison.Ordinal);

    /// <summary>
    /// Rebuilds the plan in the elevated helper from its payload: each category's roots are resolved again by the helper itself;
    /// a category that came with its item list gets exactly those items (each checked against the rules, or the whole request
    /// is refused); one that came without gets a fresh scan with the same rules and the same cutoff.
    /// </summary>
    /// <exception cref="CleanupPlanException">An item breaks its category's rules.</exception>
    public CleanupPlan PlanForHelper(CleanPathsPayload payload, IProgress<CleanupScanProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var categories = new List<CategoryPlan>();
        foreach (var c in payload.Categories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = CleanupCatalog.Get(c.Id);
            var roots = CleanupCatalog.ResolveRoots(c.Id, _platform);
            if (c.Items is null || roots.Problem is not null)
            {
                categories.Add(ScanCategory(info, roots, payload.Cutoff, progress, cancellationToken));
                continue;
            }

            var plan = new CategoryPlan(info, roots.Roots, null, Math.Max(MaxItems, c.Items.Count));
            var rule = CleanupCatalog.RuleFor(c.Id);
            var limit = LimitUtc(info, payload.Cutoff);
            foreach (var item in c.Items)
            {
                if (CleanupExecutor.Validate(item, roots.Roots, rule, limit) is { } why)
                {
                    throw new CleanupPlanException($"{c.Id}: {why}");
                }

                plan.Add(Path.GetDirectoryName(item.Path)!, Path.GetFileName(item.Path), item.Size, item.LastWriteTicks, item.Kind);
            }

            categories.Add(plan);
        }

        return new CleanupPlan(CleanupScope.Computer, null, payload.Cutoff, categories);
    }

    private sealed class Walk(CleanupRule rule, DateTime limitUtc, CategoryPlan plan, IProgress<CleanupScanProgress>? progress, CancellationToken ct)
    {
        private long _seen;

        /// <summary>Plans what the rule allows below <paramref name="dir"/>.</summary>
        /// <returns>True when everything inside was planned, so the folder will be empty after cleaning.</returns>
        public bool Folder(string dir, List<string> segments, int depth)
        {
            IEnumerator<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Options).GetEnumerator();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                plan.InaccessibleFolders++;
                return false;
            }

            var all = true;
            using (entries)
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    FileSystemInfo entry;
                    try
                    {
                        if (!entries.MoveNext())
                        {
                            break;
                        }

                        entry = entries.Current;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        plan.InaccessibleFolders++;
                        return false;
                    }

                    segments.Add(entry.Name);
                    try
                    {
                        all &= Visit(dir, entry, segments, depth);
                    }
                    finally
                    {
                        segments.RemoveAt(segments.Count - 1);
                    }

                    if (plan.Truncated)
                    {
                        return false;
                    }

                    if (++_seen % 2048 == 0)
                    {
                        progress?.Report(new CleanupScanProgress(plan.Id, plan.Files, plan.Bytes));
                    }
                }
            }

            return all;
        }

        private bool Visit(string dir, FileSystemInfo entry, List<string> segments, int depth)
        {
            var path = entry.FullName;
            if (!CleanupPaths.IsAcceptable(path))
            {
                return false; // e.g. a name Windows can't address canonically ("name.")
            }

            FileAttributes attributes;
            DateTime written;
            try
            {
                attributes = entry.Attributes;
                written = entry.LastWriteTimeUtc;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                // Never followed. Only the link itself may go.
                return rule.AllowsFile(segments) && written < limitUtc
                    && plan.Add(dir, entry.Name, 0, written.Ticks, CleanupItemKind.Link);
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                var emptied = rule.MayDescend(segments) && depth < MaxDepth && Folder(path, segments, depth + 1);
                return emptied && rule.AllowsDirectory(segments) && plan.Add(dir, entry.Name, 0, 0, CleanupItemKind.Directory);
            }

            if (!rule.AllowsFile(segments) || written >= limitUtc)
            {
                return false;
            }

            long length;
            try
            {
                length = ((FileInfo)entry).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }

            return plan.Add(dir, entry.Name, length, written.Ticks, CleanupItemKind.File);
        }
    }
}
