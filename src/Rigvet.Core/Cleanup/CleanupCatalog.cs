namespace Rigvet.Core.Cleanup;

/// <summary>Every cleanup category. The ids travel to the elevated helper, so never renumber or rename them.</summary>
public enum CleanupCategory
{
    // Clean up computer
    UserTemp,
    WindowsTemp,
    BrowserCache,
    ThumbnailCache,
    ErrorReports,
    CrashDumps,
    WindowsUpdateCache,
    ShaderCache,
    RecycleBin,

    // Clean up drives (portable drives only)
    MacLeftovers,
    WindowsLeftovers,
    EmptyFolders,
}

public enum CleanupScope { Computer, Drive }

public enum CleanupItemKind
{
    File,

    /// <summary>A junction or symbolic link: only the link itself is deleted, never what it points to.</summary>
    Link,

    /// <summary>A folder, removed only if it is empty once its planned content is gone.</summary>
    Directory,
}

/// <summary>Why a category can't be scanned or cleaned.</summary>
public enum CleanupProblem
{
    /// <summary>This OS has no implementation.</summary>
    NotSupported,

    /// <summary>A root resolved to an unsafe place (a protected folder, one that contains it, a volume root, or a link).</summary>
    UnsafeLocation,

    /// <summary>The drive is the system drive or holds protected folders.</summary>
    SystemDrive,

    /// <summary>The drive is gone or isn't a local volume.</summary>
    DriveUnavailable,

    /// <summary>The Recycle Bin changed since the scan (or can't be read); scan again.</summary>
    RecycleBinChanged,

    /// <summary>Emptying or deleting failed as a whole.</summary>
    Failed,
}

/// <param name="RequiresAdmin">Cleaned by the elevated helper (<c>clean-paths</c>).</param>
/// <param name="MinAge">Only items last written at least this long before the scan are planned.</param>
public sealed record CleanupCategoryInfo(
    CleanupCategory Id,
    CleanupScope Scope,
    bool RequiresAdmin,
    bool SelectedByDefault,
    TimeSpan MinAge)
{
    public bool IsRecycleBin => Id == CleanupCategory.RecycleBin;
}

/// <summary>The resolved, checked roots of one category.</summary>
public sealed record CleanupRoots(IReadOnlyList<string> Roots, CleanupProblem? Problem)
{
    public static CleanupRoots None { get; } = new([], null);
}

/// <summary>
/// The allow-list: which categories exist, where each one may delete, and what it may delete there. Roots are always
/// resolved here from <see cref="ICleanupPlatform"/> known folders (never from a scan result or a helper payload).
/// </summary>
public static class CleanupCatalog
{
    private static readonly TimeSpan TempMinAge = TimeSpan.FromHours(24);

    public static IReadOnlyList<CleanupCategoryInfo> All { get; } =
    [
        new(CleanupCategory.UserTemp, CleanupScope.Computer, false, true, TempMinAge),
        new(CleanupCategory.WindowsTemp, CleanupScope.Computer, true, true, TempMinAge),
        new(CleanupCategory.BrowserCache, CleanupScope.Computer, false, true, TimeSpan.Zero),
        new(CleanupCategory.ThumbnailCache, CleanupScope.Computer, false, false, TimeSpan.Zero),
        new(CleanupCategory.ErrorReports, CleanupScope.Computer, true, true, TimeSpan.Zero),
        new(CleanupCategory.CrashDumps, CleanupScope.Computer, false, true, TimeSpan.Zero),
        new(CleanupCategory.WindowsUpdateCache, CleanupScope.Computer, true, false, TimeSpan.Zero),
        new(CleanupCategory.ShaderCache, CleanupScope.Computer, false, true, TimeSpan.Zero),
        new(CleanupCategory.RecycleBin, CleanupScope.Computer, false, false, TimeSpan.Zero),
        new(CleanupCategory.MacLeftovers, CleanupScope.Drive, false, true, TimeSpan.Zero),
        new(CleanupCategory.WindowsLeftovers, CleanupScope.Drive, false, true, TimeSpan.Zero),
        new(CleanupCategory.EmptyFolders, CleanupScope.Drive, false, false, TimeSpan.Zero),
    ];

    public static CleanupCategoryInfo Get(CleanupCategory id) =>
        All.FirstOrDefault(c => c.Id == id) ?? throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown cleanup category.");

    public static IReadOnlyList<CleanupCategoryInfo> ForScope(CleanupScope scope) => [.. All.Where(c => c.Scope == scope)];

    /// <summary>Categories the elevated helper accepts: admin categories of the computer scope, nothing else.</summary>
    public static IReadOnlyList<CleanupCategoryInfo> AdminCategories { get; } = [.. All.Where(c => c.RequiresAdmin && c.Scope == CleanupScope.Computer)];

    /// <summary>Chromium-based browsers: (folder under %LOCALAPPDATA%, has a "User Data" folder with profiles).</summary>
    internal static readonly string[][] ChromiumUserData =
    [
        ["Google", "Chrome", "User Data"],
        ["Microsoft", "Edge", "User Data"],
        ["BraveSoftware", "Brave-Browser", "User Data"],
        ["Vivaldi", "User Data"],
    ];

    /// <summary>Cache folders inside a Chromium profile. Never cookies, history, passwords or sessions.</summary>
    internal static readonly string[][] ChromiumCacheFolders =
    [
        ["Cache", "Cache_Data"],
        ["Code Cache"],
        ["GPUCache"],
    ];

    internal static CleanupRule RuleFor(CleanupCategory id) => id switch
    {
        CleanupCategory.ThumbnailCache => new TopLevelFilesRule("thumbcache_", ".db"),
        CleanupCategory.MacLeftovers => DriveRules.Mac,
        CleanupCategory.WindowsLeftovers => DriveRules.Windows,
        CleanupCategory.EmptyFolders => DriveRules.EmptyFolders,
        CleanupCategory.RecycleBin => NothingRule.Instance,
        _ => WholeTreeRule.Instance,
    };

    /// <summary>
    /// Resolves and checks the roots of a category. Missing folders are simply left out (nothing to clean there); a root that
    /// is (or sits under) a link, is a protected folder or contains one makes the whole category unsafe.
    /// </summary>
    /// <param name="driveRoot">The portable drive for <see cref="CleanupScope.Drive"/> categories.</param>
    public static CleanupRoots ResolveRoots(CleanupCategory id, ICleanupPlatform platform, string? driveRoot = null)
    {
        ArgumentNullException.ThrowIfNull(platform);
        if (!platform.IsSupported)
        {
            return new([], CleanupProblem.NotSupported);
        }

        var info = Get(id);
        if (info.Scope == CleanupScope.Drive)
        {
            return ResolveDrive(platform, driveRoot);
        }

        if (id == CleanupCategory.RecycleBin)
        {
            return CleanupRoots.None;
        }

        var candidates = new List<(string Base, string Root)>();
        void Add(CleanupFolder folder, params string[] parts)
        {
            if (CleanupPaths.NormalizeRoot(platform.GetFolder(folder)) is { } b)
            {
                candidates.Add((b, Path.Combine([b, .. parts])));
            }
        }

        switch (id)
        {
            case CleanupCategory.UserTemp:
                if (CleanupPaths.NormalizeRoot(platform.GetFolder(CleanupFolder.Temp)) is { } temp)
                {
                    // The temp folder itself is the root; its own parent is trusted, the folder must not be a link.
                    candidates.Add((Path.GetDirectoryName(temp) ?? temp, temp));
                }

                break;
            case CleanupCategory.WindowsTemp:
                Add(CleanupFolder.Windows, "Temp");
                break;
            case CleanupCategory.BrowserCache:
                AddBrowserRoots(platform, candidates);
                break;
            case CleanupCategory.ThumbnailCache:
                Add(CleanupFolder.LocalAppData, "Microsoft", "Windows", "Explorer");
                break;
            case CleanupCategory.ErrorReports:
                Add(CleanupFolder.ProgramData, "Microsoft", "Windows", "WER", "ReportArchive");
                Add(CleanupFolder.ProgramData, "Microsoft", "Windows", "WER", "ReportQueue");
                break;
            case CleanupCategory.CrashDumps:
                Add(CleanupFolder.LocalAppData, "CrashDumps");
                break;
            case CleanupCategory.WindowsUpdateCache:
                Add(CleanupFolder.Windows, "SoftwareDistribution", "Download");
                break;
            case CleanupCategory.ShaderCache:
                Add(CleanupFolder.LocalAppData, "D3DSCache");
                break;
        }

        var roots = new List<string>();
        foreach (var (b, r) in candidates)
        {
            if (CleanupPaths.NormalizeRoot(r) is not { } root)
            {
                return new([], CleanupProblem.UnsafeLocation);
            }

            if (!Directory.Exists(root))
            {
                continue; // e.g. no Firefox installed
            }

            if (!CleanupPaths.IsRealFolderChain(b, root))
            {
                // A link is never followed. One relocated browser cache is just skipped; any other root is a red flag.
                if (id == CleanupCategory.BrowserCache)
                {
                    continue;
                }

                return new([], CleanupProblem.UnsafeLocation);
            }

            if (!CleanupPaths.IsSafeRoot(root, platform.ProtectedFolders, allowVolumeRoot: false))
            {
                return new([], CleanupProblem.UnsafeLocation);
            }

            if (!roots.Contains(root, StringComparer.OrdinalIgnoreCase))
            {
                roots.Add(root);
            }
        }

        return new(roots, null);
    }

    private static void AddBrowserRoots(ICleanupPlatform platform, List<(string Base, string Root)> candidates)
    {
        if (CleanupPaths.NormalizeRoot(platform.GetFolder(CleanupFolder.LocalAppData)) is not { } local)
        {
            return;
        }

        foreach (var userData in ChromiumUserData)
        {
            var dir = Path.Combine([local, .. userData]);
            foreach (var profile in RealSubfolders(dir).Where(IsChromiumProfile))
            {
                foreach (var cache in ChromiumCacheFolders)
                {
                    candidates.Add((local, Path.Combine([profile, .. cache])));
                }
            }
        }

        foreach (var profile in RealSubfolders(Path.Combine(local, "Mozilla", "Firefox", "Profiles")))
        {
            candidates.Add((local, Path.Combine(profile, "cache2")));
        }
    }

    internal static bool IsChromiumProfile(string profileDir)
    {
        var name = Path.GetFileName(profileDir);
        return name.Equals("Default", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Guest Profile", StringComparison.OrdinalIgnoreCase)
            || name.Equals("System Profile", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Direct subfolders that are real folders (links are skipped, never followed).</summary>
    private static IEnumerable<string> RealSubfolders(string dir)
    {
        if (!CleanupPaths.IsRealFolder(dir))
        {
            return [];
        }

        try
        {
            var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true, RecurseSubdirectories = false };
            return [.. Directory.EnumerateDirectories(dir, "*", options).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static CleanupRoots ResolveDrive(ICleanupPlatform platform, string? driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot) || CleanupPaths.NormalizeRoot(platform.NormalizeDriveRoot(driveRoot)) is not { } root
            || !Directory.Exists(root))
        {
            return new([], CleanupProblem.DriveUnavailable);
        }

        // Never the system drive, and never a volume (or folder) that holds Windows, Program Files or a user profile.
        if (CleanupPaths.NormalizeRoot(platform.GetFolder(CleanupFolder.SystemDrive)) is { } system && CleanupPaths.IsSameOrInside(root, system))
        {
            return new([], CleanupProblem.SystemDrive);
        }

        if (!CleanupPaths.IsSafeRoot(root, platform.ProtectedFolders, allowVolumeRoot: true))
        {
            return new([], CleanupProblem.SystemDrive);
        }

        if (!CleanupPaths.IsRealFolder(root) && !string.Equals(Path.GetPathRoot(root), root, StringComparison.Ordinal))
        {
            return new([], CleanupProblem.UnsafeLocation);
        }

        return new([root], null);
    }
}
