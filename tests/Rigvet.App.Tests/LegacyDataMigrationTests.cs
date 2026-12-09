using Rigvet.App.Settings;
using Xunit;

namespace Rigvet.App.Tests;

public sealed class LegacyDataMigrationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rigvet-migrate-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Legacy => Path.Combine(_root, "aiodk");
    private string Current => Path.Combine(_root, "rigvet");

    [Fact]
    public void Copies_the_aiodk_folder_once_and_keeps_the_original()
    {
        Directory.CreateDirectory(Path.Combine(Legacy, "sub"));
        File.WriteAllText(Path.Combine(Legacy, "settings.json"), "{\"theme\":\"light\"}");
        File.WriteAllText(Path.Combine(Legacy, "sub", "audit.log"), "line");

        LegacyDataMigration.Run(_root);

        Assert.Equal("{\"theme\":\"light\"}", File.ReadAllText(Path.Combine(Current, "settings.json")));
        Assert.Equal("line", File.ReadAllText(Path.Combine(Current, "sub", "audit.log")));
        Assert.True(File.Exists(Path.Combine(Legacy, "settings.json")));
        Assert.False(Directory.Exists(Current + ".migrating"));

        // Later changes to the old folder are not copied again.
        File.WriteAllText(Path.Combine(Legacy, "settings.json"), "{}");
        LegacyDataMigration.Run(_root);
        Assert.Equal("{\"theme\":\"light\"}", File.ReadAllText(Path.Combine(Current, "settings.json")));
    }

    [Fact]
    public void Never_overwrites_an_existing_rigvet_folder()
    {
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Path.Combine(Legacy, "settings.json"), "old");
        Directory.CreateDirectory(Current);
        File.WriteAllText(Path.Combine(Current, "settings.json"), "new");

        LegacyDataMigration.Run(_root);

        Assert.Equal("new", File.ReadAllText(Path.Combine(Current, "settings.json")));
    }

    [Fact]
    public void Nothing_to_migrate_creates_nothing()
    {
        LegacyDataMigration.Run(_root, "");
        Assert.False(Directory.Exists(Current));
    }
}
