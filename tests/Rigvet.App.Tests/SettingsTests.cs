using System.Globalization;
using Rigvet.App.Settings;
using Xunit;

namespace Rigvet.App.Tests;

public sealed class SettingsTests
{
    [Theory]
    [InlineData("de-DE")]
    [InlineData("ru-RU")]
    [InlineData("en-GB")]
    public void First_launch_is_dark_and_english_whatever_the_os_language(string os)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(os);
            var s = AppSettings.CreateDefault();
            Assert.Equal(AppSettings.DarkTheme, s.Theme);
            Assert.Equal("en", s.Language);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public void Round_trips_and_prefers_portable_location()
    {
        var root = Path.Combine(Path.GetTempPath(), "rigvet-tests", Guid.NewGuid().ToString("N"));
        var exeDir = Path.Combine(root, "exe");
        var userDir = Path.Combine(root, "user");
        Directory.CreateDirectory(exeDir);
        try
        {
            // Writable exe folder, nothing saved yet: portable.
            Assert.Equal(Path.Combine(exeDir, SettingsStore.FileName), SettingsStore.ResolvePath(exeDir, userDir));

            // Existing per-user file wins over a merely writable exe folder.
            Directory.CreateDirectory(userDir);
            File.WriteAllText(Path.Combine(userDir, SettingsStore.FileName), "{}");
            Assert.Equal(Path.Combine(userDir, SettingsStore.FileName), SettingsStore.ResolvePath(exeDir, userDir));

            // portable.txt forces portable mode.
            File.WriteAllText(Path.Combine(exeDir, SettingsStore.PortableMarker), string.Empty);
            var path = SettingsStore.ResolvePath(exeDir, userDir);
            Assert.Equal(Path.Combine(exeDir, SettingsStore.FileName), path);

            var store = new SettingsStore(path);
            store.Save(new AppSettings { Theme = AppSettings.LightTheme, Language = "ru" });
            var loaded = store.Load();
            Assert.Equal(AppSettings.LightTheme, loaded.Theme);
            Assert.Equal("ru", loaded.Language);
            Assert.Contains("\"language\": \"ru\"", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Installed_copy_always_uses_per_user_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "rigvet-tests", Guid.NewGuid().ToString("N"));
        var exeDir = Path.Combine(root, "exe");
        var userDir = Path.Combine(root, "user");
        Directory.CreateDirectory(exeDir);
        try
        {
            // Writable install folder that even has a stray settings.json: installed.txt still wins.
            File.WriteAllText(Path.Combine(exeDir, SettingsStore.InstalledMarker), string.Empty);
            File.WriteAllText(Path.Combine(exeDir, SettingsStore.FileName), "{}");
            Assert.Equal(Path.Combine(userDir, SettingsStore.FileName), SettingsStore.ResolvePath(exeDir, userDir));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Broken_file_falls_back_to_defaults()
    {
        var path = Path.Combine(Path.GetTempPath(), "rigvet-tests", Guid.NewGuid().ToString("N") + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ not json");
        try
        {
            var s = new SettingsStore(path).Load();
            Assert.Equal(AppSettings.DarkTheme, s.Theme);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
