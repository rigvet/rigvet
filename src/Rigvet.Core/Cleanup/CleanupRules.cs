namespace Rigvet.Core.Cleanup;

/// <summary>
/// What a category may delete inside one of its roots. The same predicates decide what the scanner plans and what the
/// executor (in the app and again in the helper) accepts, so a plan can never hold more than the rule allows.
/// Segments are relative to the root; the last one is the item's own name.
/// </summary>
internal abstract class CleanupRule
{
    /// <summary>Whether the scanner looks inside this (real, non-link) folder.</summary>
    public abstract bool MayDescend(IReadOnlyList<string> segments);

    /// <summary>Whether a file, or a link (deleted as itself), may be deleted.</summary>
    public abstract bool AllowsFile(IReadOnlyList<string> segments);

    /// <summary>Whether a folder may be removed once it is empty.</summary>
    public abstract bool AllowsDirectory(IReadOnlyList<string> segments);

    public bool Allows(IReadOnlyList<string> segments, CleanupItemKind kind) =>
        segments.Count > 0 && (kind == CleanupItemKind.Directory ? AllowsDirectory(segments) : AllowsFile(segments));
}

/// <summary>Everything inside the root (temp and cache folders), never the root itself.</summary>
internal sealed class WholeTreeRule : CleanupRule
{
    public static WholeTreeRule Instance { get; } = new();

    public override bool MayDescend(IReadOnlyList<string> segments) => true;

    public override bool AllowsFile(IReadOnlyList<string> segments) => true;

    public override bool AllowsDirectory(IReadOnlyList<string> segments) => true;
}

/// <summary>Files directly in the root whose name has a fixed prefix and suffix (thumbcache_*.db).</summary>
internal sealed class TopLevelFilesRule(string prefix, string suffix) : CleanupRule
{
    public override bool MayDescend(IReadOnlyList<string> segments) => false;

    public override bool AllowsFile(IReadOnlyList<string> segments) =>
        segments.Count == 1 && segments[0].Length > prefix.Length + suffix.Length
        && segments[0].StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && segments[0].EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

    public override bool AllowsDirectory(IReadOnlyList<string> segments) => false;
}

/// <summary>Allows nothing (the Recycle Bin is emptied through the OS, not file by file).</summary>
internal sealed class NothingRule : CleanupRule
{
    public static NothingRule Instance { get; } = new();

    public override bool MayDescend(IReadOnlyList<string> segments) => false;

    public override bool AllowsFile(IReadOnlyList<string> segments) => false;

    public override bool AllowsDirectory(IReadOnlyList<string> segments) => false;
}

/// <summary>
/// The portable-drive rules. They are disjoint by construction (each item belongs to one category at most), and none of
/// them ever enters <c>System Volume Information</c>.
/// </summary>
internal static class DriveRules
{
    public const string SystemVolumeInformation = "System Volume Information";
    public const string RecycleBinFolder = "$RECYCLE.BIN";

    /// <summary>Folders macOS creates at the top of a volume.</summary>
    public static readonly string[] MacFolders = [".Trashes", ".Spotlight-V100", ".fseventsd", ".TemporaryItems"];

    public static readonly string[] WindowsFiles = ["Thumbs.db", "ehthumbs.db"];

    public static CleanupRule Mac { get; } = new MacLeftoversRule();
    public static CleanupRule Windows { get; } = new WindowsLeftoversRule();
    public static CleanupRule EmptyFolders { get; } = new EmptyFoldersRule();

    internal static bool Is(string name, string expected) => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);

    public static bool HasSystemVolumeInformation(IReadOnlyList<string> s) => s.Any(x => Is(x, SystemVolumeInformation));

    public static bool InMacFolder(IReadOnlyList<string> s) => s.Count > 0 && MacFolders.Any(m => Is(s[0], m));

    public static bool InRecycleBin(IReadOnlyList<string> s) => s.Count > 0 && Is(s[0], RecycleBinFolder);

    /// <summary>AppleDouble resource-fork files ("._name") and Finder's .DS_Store.</summary>
    public static bool IsMacFile(string name) => (name.StartsWith("._", StringComparison.Ordinal) && name.Length > 2) || Is(name, ".DS_Store");

    public static bool IsWindowsFile(string name) => WindowsFiles.Any(w => Is(name, w));

    /// <summary>macOS leftovers: the macOS folders at the top (with everything inside), ._* and .DS_Store anywhere else.</summary>
    private sealed class MacLeftoversRule : CleanupRule
    {
        public override bool MayDescend(IReadOnlyList<string> s) => !HasSystemVolumeInformation(s) && !InRecycleBin(s);

        public override bool AllowsFile(IReadOnlyList<string> s) =>
            !HasSystemVolumeInformation(s) && !InRecycleBin(s) && (InMacFolder(s) || IsMacFile(s[^1]));

        public override bool AllowsDirectory(IReadOnlyList<string> s) => !HasSystemVolumeInformation(s) && InMacFolder(s);
    }

    /// <summary>Windows leftovers: Thumbs.db / ehthumbs.db anywhere, and the content of the drive's own $RECYCLE.BIN.</summary>
    private sealed class WindowsLeftoversRule : CleanupRule
    {
        public override bool MayDescend(IReadOnlyList<string> s) => !HasSystemVolumeInformation(s) && !InMacFolder(s);

        public override bool AllowsFile(IReadOnlyList<string> s) =>
            !HasSystemVolumeInformation(s) && !InMacFolder(s) && ((InRecycleBin(s) && s.Count >= 2) || IsWindowsFile(s[^1]));

        // $RECYCLE.BIN itself stays; Windows expects it.
        public override bool AllowsDirectory(IReadOnlyList<string> s) =>
            !HasSystemVolumeInformation(s) && InRecycleBin(s) && s.Count >= 2;
    }

    /// <summary>Folders with nothing in them at all (recursively), outside the system and leftover folders.</summary>
    private sealed class EmptyFoldersRule : CleanupRule
    {
        public override bool MayDescend(IReadOnlyList<string> s) => !HasSystemVolumeInformation(s) && !InRecycleBin(s) && !InMacFolder(s);

        public override bool AllowsFile(IReadOnlyList<string> s) => false;

        public override bool AllowsDirectory(IReadOnlyList<string> s) => MayDescend(s);
    }
}
