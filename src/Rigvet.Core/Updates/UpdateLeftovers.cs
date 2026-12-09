using System.Text.RegularExpressions;

namespace Rigvet.Core.Updates;

/// <summary>
/// Removes <c>rigvet-update-&lt;guid&gt;</c> folders left in %TEMP% by earlier in-app updates (the installer runs from that
/// folder, so it can't be deleted at the time). Called once at startup, in the background. Only folders that match the exact
/// name pattern (also aiodk-update-*, the name before 0.4.0) and are older than <see cref="MinAge"/> are touched; links are never followed; failures are ignored.
/// </summary>
public static partial class UpdateLeftovers
{
    /// <summary>Long enough that an installer started by the previous run has certainly finished.</summary>
    public static readonly TimeSpan MinAge = TimeSpan.FromHours(1);

    /// <returns>How many folders were removed.</returns>
    public static int Sweep(string tempRoot, DateTime nowUtc)
    {
        var removed = 0;
        IEnumerable<string> dirs;
        try
        {
            dirs = Directory.EnumerateDirectories(tempRoot, "*-update-*", SearchOption.TopDirectoryOnly).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        foreach (var dir in dirs)
        {
            try
            {
                var info = new DirectoryInfo(dir);
                if (!FolderName().IsMatch(info.Name)
                    || info.Attributes.HasFlag(FileAttributes.ReparsePoint)
                    || nowUtc - info.CreationTimeUtc < MinAge)
                {
                    continue;
                }

                // Only plain files directly inside (what the updater writes); anything else means it isn't ours.
                if (info.EnumerateFileSystemInfos().Any(e => e is DirectoryInfo || e.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                {
                    continue;
                }

                info.Delete(recursive: true);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use (installer still running) or not ours to delete: try again next start.
            }
        }

        return removed;
    }

    [GeneratedRegex("^(rigvet|aiodk)-update-[0-9a-f]{32}$")]
    private static partial Regex FolderName();
}
