namespace Rigvet.Core.Cleanup;

/// <summary>Base folders the cleanup categories are resolved from. Never taken from the app or a payload.</summary>
public enum CleanupFolder
{
    /// <summary>The user's temp folder (<c>%TEMP%</c>).</summary>
    Temp,

    /// <summary><c>%LOCALAPPDATA%</c>.</summary>
    LocalAppData,

    /// <summary><c>%WINDIR%</c>.</summary>
    Windows,

    /// <summary><c>%PROGRAMDATA%</c>.</summary>
    ProgramData,

    /// <summary>Root of the system volume, e.g. <c>C:\</c>.</summary>
    SystemDrive,
}

/// <summary>What happened to one delete call.</summary>
public enum DeleteOutcome
{
    Deleted,

    /// <summary>Already gone (someone else removed it); nothing to do.</summary>
    Gone,

    /// <summary>Open in another program (sharing violation); skipped.</summary>
    InUse,

    /// <summary>Access denied; skipped.</summary>
    Denied,

    /// <summary>A folder that still has content; kept.</summary>
    NotEmpty,

    Failed,
}

/// <summary>Size and item count of the Recycle Bin (all drives, current user).</summary>
public sealed record RecycleBinInfo(long Bytes, long Items);

/// <summary>
/// OS services for cache cleanup (computer and portable drives): where the allow-listed folders are, the Recycle Bin, and
/// deletes that report in-use and access-denied files instead of throwing. The scanner and executor in this namespace work
/// only through this interface (plus read-only file-system queries), so they can be tested on temp folders.
/// </summary>
public interface ICleanupPlatform
{
    bool IsSupported { get; }

    /// <summary>Full path of a base folder, or null if it isn't known on this system.</summary>
    string? GetFolder(CleanupFolder folder);

    /// <summary>
    /// Folders a category root may never be equal to or contain (Windows, Program Files, the user profile, Documents, ...).
    /// Protects against a temp variable pointing somewhere it shouldn't.
    /// </summary>
    IReadOnlyList<string> ProtectedFolders { get; }

    /// <summary>The canonical root of a portable drive (Windows: <c>E:\</c>), or null if it isn't a usable local volume.</summary>
    string? NormalizeDriveRoot(string drive);

    /// <summary>Null if the Recycle Bin can't be queried.</summary>
    RecycleBinInfo? QueryRecycleBin();

    /// <summary>Empties the Recycle Bin of every drive, without UI.</summary>
    DeleteOutcome EmptyRecycleBin();

    /// <summary>Deletes one file or file link (the link itself, never its target).</summary>
    DeleteOutcome DeleteFile(string path);

    /// <summary>Deletes one empty folder or folder link (the link itself). Never recursive.</summary>
    DeleteOutcome DeleteDirectory(string path);
}

public sealed class UnsupportedCleanupPlatform : ICleanupPlatform
{
    public static UnsupportedCleanupPlatform Instance { get; } = new();

    public bool IsSupported => false;

    public IReadOnlyList<string> ProtectedFolders => [];

    public string? GetFolder(CleanupFolder folder) => null;

    public string? NormalizeDriveRoot(string drive) => null;

    public RecycleBinInfo? QueryRecycleBin() => null;

    public DeleteOutcome EmptyRecycleBin() => DeleteOutcome.Failed;

    public DeleteOutcome DeleteFile(string path) => DeleteOutcome.Failed;

    public DeleteOutcome DeleteDirectory(string path) => DeleteOutcome.Failed;
}

/// <summary>
/// The plain BCL deletes behind <see cref="ICleanupPlatform.DeleteFile"/> and <see cref="ICleanupPlatform.DeleteDirectory"/>:
/// never recursive, never follow links, and map in-use / access-denied / already-gone to an outcome instead of throwing.
/// </summary>
public static class CleanupFileOps
{
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;
    private const int ErrorDirNotEmpty = 145;

    public static DeleteOutcome DeleteFile(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) != 0 && (attributes & FileAttributes.ReparsePoint) == 0)
            {
                return DeleteOutcome.Failed; // a real folder is never deleted as a file
            }

            if (OperatingSystem.IsWindows() && (attributes & FileAttributes.ReadOnly) != 0 && (attributes & FileAttributes.ReparsePoint) == 0)
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }

            File.Delete(path);
            return DeleteOutcome.Deleted;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Map(ex);
        }
    }

    public static DeleteOutcome DeleteDirectory(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            var isLink = (attributes & FileAttributes.ReparsePoint) != 0;
            if (isLink && !OperatingSystem.IsWindows())
            {
                File.Delete(path); // unlink removes a folder symlink itself on Unix
                return DeleteOutcome.Deleted;
            }

            if (!isLink && Directory.EnumerateFileSystemEntries(path).Any())
            {
                return DeleteOutcome.NotEmpty;
            }

            // RemoveDirectory: removes a junction/symlink itself, and only an empty real folder.
            Directory.Delete(path, recursive: false);
            return DeleteOutcome.Deleted;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Map(ex);
        }
    }

    internal static DeleteOutcome Map(Exception ex) => ex switch
    {
        FileNotFoundException or DirectoryNotFoundException => DeleteOutcome.Gone,
        UnauthorizedAccessException => DeleteOutcome.Denied,
        IOException io when (io.HResult & 0xFFFF) is ErrorSharingViolation or ErrorLockViolation && OperatingSystem.IsWindows() => DeleteOutcome.InUse,
        IOException io when (io.HResult & 0xFFFF) == ErrorDirNotEmpty && OperatingSystem.IsWindows() => DeleteOutcome.NotEmpty,
        _ => DeleteOutcome.Failed,
    };
}
