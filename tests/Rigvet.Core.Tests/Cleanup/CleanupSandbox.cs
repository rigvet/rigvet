using System.Diagnostics;
using Rigvet.Core.Cleanup;

namespace Rigvet.Core.Tests.Cleanup;

/// <summary>
/// A temp directory laid out like a small computer (temp, local app data, Windows, ProgramData, a portable drive and an
/// "outside" folder that must never be touched), with an <see cref="ICleanupPlatform"/> pointing at it. Everything a test
/// deletes lives below <see cref="Root"/>, which is removed on dispose.
/// </summary>
internal sealed class CleanupSandbox : IDisposable
{
    public CleanupSandbox()
    {
        Root = Path.Combine(Path.GetTempPath(), "rigvet-cleanup-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Root = CleanupPaths.NormalizeRoot(new DirectoryInfo(Root).FullName)!;
        foreach (var d in new[] { Temp, Local, Windows, ProgramData, Drive, Outside, Profile })
        {
            Directory.CreateDirectory(d);
        }

        Platform = new SandboxPlatform(this);
    }

    public string Root { get; }
    public string Temp => Path.Combine(Root, "Temp");
    public string Local => Path.Combine(Root, "Profile", "AppData", "Local");
    public string Profile => Path.Combine(Root, "Profile");
    public string Windows => Path.Combine(Root, "Windows");
    public string ProgramData => Path.Combine(Root, "ProgramData");
    public string Drive => Path.Combine(Root, "Drive");
    public string Outside => Path.Combine(Root, "Outside");

    public SandboxPlatform Platform { get; }

    /// <summary>A cutoff safely after every file the test created.</summary>
    public static DateTimeOffset Cutoff => DateTimeOffset.UtcNow.AddMinutes(1);

    public static readonly DateTime Old = DateTime.UtcNow.AddDays(-3);

    public string File(string path, int bytes = 10, DateTime? written = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, new byte[bytes]);
        if (written is { } w)
        {
            System.IO.File.SetLastWriteTimeUtc(path, w);
        }

        return path;
    }

    public string Dir(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>A folder link (symbolic link, or a junction on Windows without the symlink privilege); null if neither works.</summary>
    public static string? TryLinkFolder(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return link;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe")
            {
                ArgumentList = { "/c", "mklink", "/J", link, target },
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            p.WaitForExit(10_000);
            return p.ExitCode == 0 && Directory.Exists(link) ? link : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        try
        {
            // Remove links first so the recursive delete never walks into a link target.
            foreach (var d in Directory.EnumerateDirectories(Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            {
                if ((System.IO.File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)
                {
                    Directory.Delete(d);
                }
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal sealed class SandboxPlatform(CleanupSandbox box) : ICleanupPlatform
    {
        public bool IsSupported => true;

        public RecycleBinInfo? RecycleBin { get; set; } = new(1000, 3);
        public int EmptyCalls { get; private set; }
        public List<string> Deletes { get; } = [];
        public Func<string, DeleteOutcome?>? Override { get; set; }

        public string? TempOverride { get; set; }

        public string? GetFolder(CleanupFolder folder) => folder switch
        {
            CleanupFolder.Temp => TempOverride ?? box.Temp,
            CleanupFolder.LocalAppData => box.Local,
            CleanupFolder.Windows => box.Windows,
            CleanupFolder.ProgramData => box.ProgramData,
            CleanupFolder.SystemDrive => box.Windows, // stands in for "C:\"
            _ => null,
        };

        public IReadOnlyList<string> ProtectedFolders => [box.Windows, box.Profile, box.Outside];

        public string? NormalizeDriveRoot(string drive) => drive;

        public RecycleBinInfo? QueryRecycleBin() => RecycleBin;

        public DeleteOutcome EmptyRecycleBin()
        {
            EmptyCalls++;
            RecycleBin = new RecycleBinInfo(0, 0);
            return DeleteOutcome.Deleted;
        }

        public DeleteOutcome DeleteFile(string path)
        {
            Deletes.Add(path);
            return Override?.Invoke(path) ?? CleanupFileOps.DeleteFile(path);
        }

        public DeleteOutcome DeleteDirectory(string path)
        {
            Deletes.Add(path);
            return Override?.Invoke(path) ?? CleanupFileOps.DeleteDirectory(path);
        }
    }
}
