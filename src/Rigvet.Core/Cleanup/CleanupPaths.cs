namespace Rigvet.Core.Cleanup;

/// <summary>
/// Path checks shared by the scanner, the executor and the elevated helper. A path is only ever acted on when it is
/// canonical, local, and strictly inside one of its category's freshly resolved roots.
/// </summary>
public static class CleanupPaths
{
    /// <summary>Longest path accepted anywhere (Windows long-path limit).</summary>
    public const int MaxPathLength = 32_767;

    internal static StringComparison Comparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly char[] WindowsInvalid = ['*', '?', '"', '<', '>', '|', '/'];

    /// <summary>
    /// A fully qualified, canonical local path: no <c>..</c> or <c>.</c> segments, no device (<c>\\?\</c>, <c>\\.\</c>) or UNC
    /// prefix, no alternate data stream, no wildcard, and unchanged by <see cref="Path.GetFullPath(string)"/>.
    /// </summary>
    public static bool IsAcceptable(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > MaxPathLength || path.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
            || path.StartsWith(@"\??\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            // "C:\x" only: a second colon would name an alternate data stream, '/' isn't canonical here.
            if (path.IndexOfAny(WindowsInvalid) >= 0 || path.IndexOf(':', 2) >= 0 || path.Length < 3 || path[1] != ':')
            {
                return false;
            }
        }

        // A trailing separator is only canonical on a volume root ("E:\", "/").
        if (Path.EndsInDirectorySeparator(path) && !string.Equals(Path.GetPathRoot(path), path, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var segment in path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (segment is "." or "..")
            {
                return false;
            }

            // Windows silently drops trailing dots and spaces, so "Temp." would name "Temp".
            if (OperatingSystem.IsWindows() && segment.Length > 0 && (segment[^1] == '.' || segment[^1] == ' '))
            {
                return false;
            }
        }

        try
        {
            return string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>The canonical form of a root folder (full path, no trailing separator except for a volume root).</summary>
    public static string? NormalizeRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var full = Path.GetFullPath(path.Trim());
            var trimmed = Path.TrimEndingDirectorySeparator(full);
            if (Path.GetPathRoot(full) is { } root && string.Equals(root, full, StringComparison.Ordinal))
            {
                trimmed = full;
            }

            return IsAcceptable(trimmed) ? trimmed : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>True when <paramref name="path"/> is strictly inside <paramref name="root"/> (never the root itself).</summary>
    public static bool IsStrictlyInside(string root, string path)
    {
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return path.Length > prefix.Length && path.StartsWith(prefix, Comparison);
    }

    /// <summary>Equal, or <paramref name="path"/> inside <paramref name="root"/>.</summary>
    public static bool IsSameOrInside(string root, string path) =>
        string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(path), Comparison) || IsStrictlyInside(root, path);

    /// <summary>
    /// Finds the root that <paramref name="path"/> is strictly inside and returns the relative segments (last one is the
    /// item's own name). False for anything not acceptable or outside every root.
    /// </summary>
    public static bool TryRelative(IReadOnlyList<string> roots, string path, out string root, out string[] segments)
    {
        root = "";
        segments = [];
        if (!IsAcceptable(path))
        {
            return false;
        }

        foreach (var r in roots)
        {
            if (IsStrictlyInside(r, path))
            {
                var rest = path[(r.EndsWith(Path.DirectorySeparatorChar) ? r.Length : r.Length + 1)..];
                var parts = rest.Split(Path.DirectorySeparatorChar);
                if (parts.Any(p => p.Length == 0))
                {
                    return false;
                }

                root = r;
                segments = parts;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A root may hold cleanable items only if it is not a protected folder, does not contain one, and (for whole-folder
    /// categories) is not a volume root.
    /// </summary>
    public static bool IsSafeRoot(string root, IReadOnlyList<string> protectedFolders, bool allowVolumeRoot)
    {
        if (!IsAcceptable(root))
        {
            return false;
        }

        if (!allowVolumeRoot && string.Equals(Path.GetPathRoot(root), root, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var p in protectedFolders)
        {
            if (NormalizeRoot(p) is { } prot && IsSameOrInside(root, prot))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// True when <paramref name="dir"/> and every folder between <paramref name="trustedBase"/> (exclusive) and it are real
    /// folders, not junctions or symbolic links.
    /// </summary>
    public static bool IsRealFolderChain(string trustedBase, string dir)
    {
        if (!IsSameOrInside(trustedBase, dir))
        {
            return false;
        }

        var current = dir;
        while (true)
        {
            if (string.Equals(Path.TrimEndingDirectorySeparator(current), Path.TrimEndingDirectorySeparator(trustedBase), Comparison))
            {
                return true;
            }

            if (!IsRealFolder(current))
            {
                return false;
            }

            var parent = Path.GetDirectoryName(current);
            if (parent is null)
            {
                return false;
            }

            current = parent;
        }
    }

    /// <summary>An existing folder that is not a reparse point. Read-only query; never follows the link.</summary>
    public static bool IsRealFolder(string dir)
    {
        try
        {
            var a = File.GetAttributes(dir);
            return (a & FileAttributes.Directory) != 0 && (a & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
