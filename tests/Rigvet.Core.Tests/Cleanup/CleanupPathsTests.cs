using Rigvet.Core.Cleanup;

namespace Rigvet.Core.Tests.Cleanup;

public sealed class CleanupPathsTests
{
    private static readonly string Sep = Path.DirectorySeparatorChar.ToString();

    private static string Abs(params string[] parts) =>
        OperatingSystem.IsWindows() ? @"C:\" + string.Join(@"\", parts) : "/" + string.Join("/", parts);

    [Fact]
    public void Accepts_canonical_local_paths()
    {
        Assert.True(CleanupPaths.IsAcceptable(Abs("Users", "me", "AppData", "Local", "Temp", "a.tmp")));
        Assert.True(CleanupPaths.IsAcceptable(Abs("x")));
    }

    [Fact]
    public void Rejects_relative_dot_segments_and_empty()
    {
        Assert.False(CleanupPaths.IsAcceptable(null));
        Assert.False(CleanupPaths.IsAcceptable(""));
        Assert.False(CleanupPaths.IsAcceptable("relative" + Sep + "file.txt"));
        Assert.False(CleanupPaths.IsAcceptable(Abs("Temp", "..", "Windows", "system.ini")));
        Assert.False(CleanupPaths.IsAcceptable(Abs("Temp", ".", "a.tmp")));
        Assert.False(CleanupPaths.IsAcceptable(Abs("Temp", "a\0b")));
        Assert.False(CleanupPaths.IsAcceptable(Abs("Temp", "a") + Sep)); // not canonical for an item
    }

    [Fact]
    public void Rejects_device_unc_streams_and_wildcards_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path syntax.");
        Assert.False(CleanupPaths.IsAcceptable(@"\\?\C:\Temp\a.tmp"));
        Assert.False(CleanupPaths.IsAcceptable(@"\\.\PhysicalDrive0"));
        Assert.False(CleanupPaths.IsAcceptable(@"\\server\share\a.tmp"));
        Assert.False(CleanupPaths.IsAcceptable(@"\??\C:\Temp\a.tmp"));
        Assert.False(CleanupPaths.IsAcceptable(@"C:\Temp\a.tmp:hidden"));
        Assert.False(CleanupPaths.IsAcceptable(@"C:\Temp\a.tmp::$DATA"));
        Assert.False(CleanupPaths.IsAcceptable(@"C:\Temp\*.tmp"));
        Assert.False(CleanupPaths.IsAcceptable(@"C:/Temp/a.tmp"));
        Assert.False(CleanupPaths.IsAcceptable(@"C:Temp\a.tmp"));
        Assert.False(CleanupPaths.IsAcceptable(@"C:\Temp.\a.tmp"));
        Assert.False(CleanupPaths.IsAcceptable(@"C:\Temp \a.tmp"));
    }

    [Fact]
    public void Relative_segments_only_for_paths_strictly_inside_a_root()
    {
        var root = Abs("Temp");
        Assert.True(CleanupPaths.TryRelative([root], Abs("Temp", "sub", "a.tmp"), out var r, out var segments));
        Assert.Equal(root, r);
        Assert.Equal(["sub", "a.tmp"], segments);

        Assert.False(CleanupPaths.TryRelative([root], root, out _, out _));
        Assert.False(CleanupPaths.TryRelative([root], Abs("Temp2", "a.tmp"), out _, out _));
        Assert.False(CleanupPaths.TryRelative([root], Abs("Temp", "..", "Temp2", "a.tmp"), out _, out _));
        Assert.False(CleanupPaths.TryRelative([root], Abs("Other", "a.tmp"), out _, out _));
    }

    [Fact]
    public void Safe_roots_never_are_or_contain_protected_folders()
    {
        IReadOnlyList<string> prot = [Abs("Windows"), Abs("Users", "me")];
        Assert.True(CleanupPaths.IsSafeRoot(Abs("Windows", "Temp"), prot, allowVolumeRoot: false));
        Assert.True(CleanupPaths.IsSafeRoot(Abs("Users", "me", "AppData", "Local", "Temp"), prot, allowVolumeRoot: false));
        Assert.False(CleanupPaths.IsSafeRoot(Abs("Windows"), prot, allowVolumeRoot: false));
        Assert.False(CleanupPaths.IsSafeRoot(Abs("Users"), prot, allowVolumeRoot: false));
        Assert.False(CleanupPaths.IsSafeRoot(Path.GetPathRoot(Abs("x"))!, [], allowVolumeRoot: false));
        Assert.True(CleanupPaths.IsSafeRoot(Path.GetPathRoot(Abs("x"))!, [], allowVolumeRoot: true));
        Assert.False(CleanupPaths.IsSafeRoot(Path.GetPathRoot(Abs("x"))!, prot, allowVolumeRoot: true));
    }

    [Fact]
    public void Normalize_root_trims_separators_and_refuses_junk()
    {
        Assert.Equal(Abs("Temp"), CleanupPaths.NormalizeRoot(Abs("Temp") + Sep));
        Assert.Null(CleanupPaths.NormalizeRoot(null));
        Assert.Null(CleanupPaths.NormalizeRoot("  "));
        var volume = Path.GetPathRoot(Abs("x"))!;
        Assert.Equal(volume, CleanupPaths.NormalizeRoot(volume));
    }
}
