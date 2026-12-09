namespace Rigvet.Core.Cleanup;

/// <summary>One planned item: what the scan saw. The executor deletes it only if it still looks exactly like this.</summary>
/// <param name="LastWriteTicks">Last write time, UTC ticks (0 for folders, which are only removed when empty).</param>
public readonly record struct CleanupItem(string Path, long Size, long LastWriteTicks, CleanupItemKind Kind);

/// <summary>The scan result of one category, kept compact (folder table + name per item) to stay inside the memory budget.</summary>
public sealed class CategoryPlan
{
    private readonly List<string> _dirs = [];
    private readonly Dictionary<string, int> _dirIndex = new(StringComparer.Ordinal);
    private readonly List<Entry> _entries = [];
    private readonly int _maxItems;

    internal CategoryPlan(CleanupCategoryInfo info, IReadOnlyList<string> roots, CleanupProblem? problem, int maxItems = DefaultMaxItems)
    {
        Info = info;
        Roots = roots;
        Problem = problem;
        _maxItems = maxItems;
    }

    /// <summary>Items kept per category; a bigger folder is cleaned in several rounds (the plan says it was cut short).</summary>
    public const int DefaultMaxItems = 200_000;

    public CleanupCategoryInfo Info { get; }
    public CleanupCategory Id => Info.Id;

    /// <summary>The roots as resolved at scan time (for display; the executor resolves them again).</summary>
    public IReadOnlyList<string> Roots { get; }

    public CleanupProblem? Problem { get; internal set; }

    /// <summary>Bytes of the planned files.</summary>
    public long Bytes { get; private set; }

    /// <summary>Planned files and links.</summary>
    public long Files { get; private set; }

    /// <summary>Planned (to-be-empty) folders.</summary>
    public long Folders { get; private set; }

    public int Count => _entries.Count;

    /// <summary>Folders the scan couldn't read (usually: administrator only).</summary>
    public int InaccessibleFolders { get; internal set; }

    /// <summary>The scan stopped at the item limit; run it again after cleaning.</summary>
    public bool Truncated { get; private set; }

    /// <summary>Recycle Bin snapshot (Recycle Bin category only).</summary>
    public RecycleBinInfo? RecycleBin { get; internal set; }

    /// <summary>Nothing was hidden from the scan: every folder was readable and nothing was cut short.</summary>
    public bool IsComplete => Problem is null && InaccessibleFolders == 0 && !Truncated;

    public long TotalBytes => Info.IsRecycleBin ? RecycleBin?.Bytes ?? 0 : Bytes;
    public long TotalItems => Info.IsRecycleBin ? RecycleBin?.Items ?? 0 : Files;

    /// <summary>Nothing to do (and the scan saw everything there is).</summary>
    public bool IsEmpty => Info.IsRecycleBin ? RecycleBin is not { Items: > 0 } : Count == 0;

    public CleanupItem this[int index]
    {
        get
        {
            var e = _entries[index];
            return new CleanupItem(Path.Join(_dirs[e.Dir], e.Name), e.Size, e.LastWriteTicks, e.Kind);
        }
    }

    public IEnumerable<CleanupItem> Items
    {
        get
        {
            for (var i = 0; i < _entries.Count; i++)
            {
                yield return this[i];
            }
        }
    }

    /// <summary>The biggest planned files (for the expandable list in the UI).</summary>
    public IReadOnlyList<CleanupItem> Largest(int max)
    {
        var order = Enumerable.Range(0, _entries.Count).Where(i => _entries[i].Kind != CleanupItemKind.Directory)
            .OrderByDescending(i => _entries[i].Size).Take(max);
        return [.. order.Select(i => this[i])];
    }

    /// <returns>False once the item limit is reached.</returns>
    internal bool Add(string dir, string name, long size, long lastWriteTicks, CleanupItemKind kind)
    {
        if (_entries.Count >= _maxItems)
        {
            Truncated = true;
            return false;
        }

        if (!_dirIndex.TryGetValue(dir, out var index))
        {
            index = _dirs.Count;
            _dirs.Add(dir);
            _dirIndex.Add(dir, index);
        }

        _entries.Add(new Entry(index, name, size, lastWriteTicks, kind));
        switch (kind)
        {
            case CleanupItemKind.Directory:
                Folders++;
                break;
            default:
                Files++;
                Bytes += size;
                break;
        }

        return true;
    }

    private readonly record struct Entry(int Dir, string Name, long Size, long LastWriteTicks, CleanupItemKind Kind);
}

/// <summary>
/// A reviewed cleanup plan: one <see cref="CategoryPlan"/> per category of the scope. The user ticks categories; the
/// executor deletes only the items of ticked categories, and only those that haven't changed since <see cref="Cutoff"/>.
/// </summary>
public sealed class CleanupPlan(CleanupScope scope, string? driveRoot, DateTimeOffset cutoff, IReadOnlyList<CategoryPlan> categories)
{
    public CleanupScope Scope { get; } = scope;

    /// <summary>The portable drive for <see cref="CleanupScope.Drive"/>, as the user picked it (re-resolved before use).</summary>
    public string? DriveRoot { get; } = driveRoot;

    /// <summary>When the scan started. Nothing written at or after this moment is ever deleted.</summary>
    public DateTimeOffset Cutoff { get; } = cutoff;

    public IReadOnlyList<CategoryPlan> Categories { get; } = categories;

    public CategoryPlan? Get(CleanupCategory id) => Categories.FirstOrDefault(c => c.Id == id);
}

/// <summary>An item or payload that breaks the category rules: the whole request is refused.</summary>
public sealed class CleanupPlanException(string message) : Exception(message);
