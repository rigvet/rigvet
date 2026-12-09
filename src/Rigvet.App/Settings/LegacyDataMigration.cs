namespace Rigvet.App.Settings;

/// <summary>
/// Rigvet was called aiodk up to 0.3.x. On the first run after the rename, the per-user folders
/// (<c>%APPDATA%\aiodk</c>: settings; <c>%LOCALAPPDATA%\aiodk</c>: audit log, history) are copied to the new
/// <c>rigvet</c> folders. The old folders are left in place. Runs only while the new folder doesn't exist yet,
/// never follows links, and never throws.
/// </summary>
public static class LegacyDataMigration
{
    public const string LegacyFolderName = "aiodk";
    public const string FolderName = "rigvet";

    public static void Run() => Run(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static void Run(params string[] roots)
    {
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root))
            {
                continue;
            }

            TryCopy(Path.Combine(root, LegacyFolderName), Path.Combine(root, FolderName));
        }
    }

    /// <summary>Copies <paramref name="from"/> into a new <paramref name="to"/>; false if nothing was copied.</summary>
    internal static bool TryCopy(string from, string to)
    {
        try
        {
            var source = new DirectoryInfo(from);
            if (!source.Exists || IsLink(source) || Directory.Exists(to))
            {
                return false;
            }

            // Copy into a temporary sibling, then rename, so a half-finished copy never looks like a migrated folder.
            var staging = to + ".migrating";
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }

            CopyTree(source, Directory.CreateDirectory(staging));
            Directory.Move(staging, to);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static void CopyTree(DirectoryInfo source, DirectoryInfo target)
    {
        foreach (var file in source.EnumerateFiles())
        {
            if (!IsLink(file))
            {
                file.CopyTo(Path.Combine(target.FullName, file.Name), overwrite: false);
            }
        }

        foreach (var dir in source.EnumerateDirectories())
        {
            if (!IsLink(dir))
            {
                CopyTree(dir, target.CreateSubdirectory(dir.Name));
            }
        }
    }

    private static bool IsLink(FileSystemInfo info) =>
        info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint);
}
