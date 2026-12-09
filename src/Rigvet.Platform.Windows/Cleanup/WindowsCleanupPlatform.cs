using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Rigvet.Core.Cleanup;

namespace Rigvet.Platform.Windows.Cleanup;

/// <summary>
/// Known folders, Recycle Bin and in-use aware deletes for cache cleanup. Folders come from the shell's known folders
/// (<see cref="Environment.GetFolderPath(Environment.SpecialFolder)"/>) and <see cref="Path.GetTempPath"/>; no registry access.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed partial class WindowsCleanupPlatform : ICleanupPlatform
{
    private const uint SherbNoConfirmation = 0x1;
    private const uint SherbNoProgressUi = 0x2;
    private const uint SherbNoSound = 0x4;

    private readonly IReadOnlyDictionary<CleanupFolder, string>? _overrides;

    public WindowsCleanupPlatform()
    {
    }

    /// <summary>Test only: resolves the given folders to (temp) directories instead of the real ones.</summary>
    internal WindowsCleanupPlatform(IReadOnlyDictionary<CleanupFolder, string> overrides) => _overrides = overrides;

    public bool IsSupported => true;

    public string? GetFolder(CleanupFolder folder)
    {
        if (_overrides is not null)
        {
            return _overrides.TryGetValue(folder, out var o) ? o : null;
        }

        var path = folder switch
        {
            CleanupFolder.Temp => Path.GetTempPath(),
            CleanupFolder.LocalAppData => Known(Environment.SpecialFolder.LocalApplicationData),
            CleanupFolder.Windows => Known(Environment.SpecialFolder.Windows),
            CleanupFolder.ProgramData => Known(Environment.SpecialFolder.CommonApplicationData),
            CleanupFolder.SystemDrive => Path.GetPathRoot(Known(Environment.SpecialFolder.Windows) ?? ""),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    public IReadOnlyList<string> ProtectedFolders { get; } =
    [
        .. new[]
        {
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonProgramFiles,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.Favorites,
            Environment.SpecialFolder.CommonDocuments,
        }.Select(Known).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>"E", "E:" or "E:\" of a ready, local (removable or fixed) volume, as "E:\".</summary>
    public string? NormalizeDriveRoot(string drive)
    {
        var t = drive?.Trim() ?? "";
        if (t.Length is < 1 or > 3 || !char.IsAsciiLetter(t[0]) || (t.Length >= 2 && t[1] != ':') || (t.Length == 3 && t[2] != '\\'))
        {
            return null;
        }

        var root = char.ToUpperInvariant(t[0]) + @":\";
        if (_overrides is not null)
        {
            return root;
        }

        try
        {
            var info = new DriveInfo(root);
            return info.IsReady && info.DriveType is DriveType.Removable or DriveType.Fixed ? root : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public RecycleBinInfo? QueryRecycleBin()
    {
        // SHQUERYRBINFO is packed to 1 byte on 32-bit Windows and naturally aligned on 64-bit (shellapi.h).
        if (Environment.Is64BitProcess)
        {
            var info = new QueryInfo64 { CbSize = (uint)Marshal.SizeOf<QueryInfo64>() };
            return SHQueryRecycleBinW(null, ref info) >= 0 ? new RecycleBinInfo(info.Size, info.NumItems) : null;
        }

        var info32 = new QueryInfo32 { CbSize = (uint)Marshal.SizeOf<QueryInfo32>() };
        return SHQueryRecycleBinW32(null, ref info32) >= 0 ? new RecycleBinInfo(info32.Size, info32.NumItems) : null;
    }

    public DeleteOutcome EmptyRecycleBin() =>
        SHEmptyRecycleBinW(IntPtr.Zero, null, SherbNoConfirmation | SherbNoProgressUi | SherbNoSound) >= 0 ? DeleteOutcome.Deleted : DeleteOutcome.Failed;

    public DeleteOutcome DeleteFile(string path) => CleanupFileOps.DeleteFile(path);

    public DeleteOutcome DeleteDirectory(string path) => CleanupFileOps.DeleteDirectory(path);

    private static string? Known(Environment.SpecialFolder folder)
    {
        var p = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        return string.IsNullOrWhiteSpace(p) ? null : p;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHQueryRecycleBinW(string? rootPath, ref QueryInfo64 info);

    [LibraryImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHQueryRecycleBinW32(string? rootPath, ref QueryInfo32 info);

    [LibraryImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHEmptyRecycleBinW(IntPtr hwnd, string? rootPath, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryInfo64
    {
        public uint CbSize;
        public long Size;
        public long NumItems;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct QueryInfo32
    {
        public uint CbSize;
        public long Size;
        public long NumItems;
    }
}
