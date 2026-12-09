using System.Text.Json;

namespace Rigvet.App.Settings;

/// <summary>
/// Loads and saves <c>settings.json</c>.
/// Installed copies (an <c>installed.txt</c> marker next to the exe) always use <c>%APPDATA%\rigvet</c>.
/// Portable mode: the file lives next to the exe when <c>portable.txt</c> or a <c>settings.json</c> is already there,
/// or when that folder is writable and no per-user file exists yet. Otherwise it lives in <c>%APPDATA%\rigvet</c>
/// (the platform's ApplicationData folder on other OSes).
/// </summary>
public sealed class SettingsStore
{
    public const string FileName = "settings.json";
    public const string PortableMarker = "portable.txt";

    /// <summary>Written by the Windows installer; forces settings into the per-user folder.</summary>
    public const string InstalledMarker = "installed.txt";

    public SettingsStore(string filePath) => FilePath = filePath;

    public string FilePath { get; private set; }

    /// <summary>Picks the settings location for this run.</summary>
    public static SettingsStore CreateDefault()
    {
        LegacyDataMigration.Run();
        var exeDir = AppContext.BaseDirectory;
        var userDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "rigvet");
        return new SettingsStore(ResolvePath(exeDir, userDir));
    }

    internal static string ResolvePath(string exeDir, string userDir)
    {
        var portableFile = Path.Combine(exeDir, FileName);
        var userFile = Path.Combine(userDir, FileName);

        // The installer drops installed.txt next to the exe: an installed copy always uses the per-user folder.
        if (File.Exists(Path.Combine(exeDir, InstalledMarker)))
        {
            return userFile;
        }

        if (File.Exists(Path.Combine(exeDir, PortableMarker)) || File.Exists(portableFile))
        {
            return portableFile;
        }

        if (File.Exists(userFile))
        {
            return userFile;
        }

        return IsWritable(exeDir) ? portableFile : userFile;
    }

    private static bool IsWritable(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".rigvet-write-test-{Environment.ProcessId}.tmp");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Reads the settings, or first-launch defaults if the file is missing or unreadable.</summary>
    public AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings);
                if (loaded is not null)
                {
                    return loaded.Normalize();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Fall through to defaults; a broken file is overwritten on the next save.
        }

        return AppSettings.CreateDefault();
    }

    /// <summary>Saves the settings. Falls back to the per-user folder if the portable location is not writable. Never throws.</summary>
    public void Save(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings);
        if (TryWrite(FilePath, json))
        {
            return;
        }

        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "rigvet", FileName);
        if (!string.Equals(fallback, FilePath, StringComparison.OrdinalIgnoreCase) && TryWrite(fallback, json))
        {
            FilePath = fallback;
        }
    }

    private static bool TryWrite(string path, string json)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
