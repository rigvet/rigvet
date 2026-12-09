using System.Runtime.Versioning;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;

namespace Rigvet.Platform.Windows.Flash;

/// <summary>Which volume a file lives on, by volume GUID (also correct for folder mount points, where letters don't help).</summary>
[SupportedOSPlatform("windows6.0.6000")]
internal static unsafe class ImageLocation
{
    /// <summary>"Volume{guid}" (lowercase) of the volume holding <paramref name="path"/>, or null (network share, error).</summary>
    public static string? VolumeOf(string path)
    {
        const int Size = 1024;
        var mount = stackalloc char[Size];
        var name = stackalloc char[Size];
        fixed (char* p = path)
        {
            if (!PInvoke.GetVolumePathName(new PCWSTR(p), new PWSTR(mount), Size))
            {
                return null;
            }
        }

        if (!PInvoke.GetVolumeNameForVolumeMountPoint(new PCWSTR(mount), new PWSTR(name), Size))
        {
            return null;
        }

        return VolumeId(new string(name));
    }

    /// <summary>"Volume{guid}" from <c>\\?\Volume{guid}\</c> or <c>\\.\Volume{guid}</c>; null if there is none.</summary>
    internal static string? VolumeId(string? path)
    {
        if (path is null)
        {
            return null;
        }

        var start = path.IndexOf("Volume{", StringComparison.OrdinalIgnoreCase);
        var end = start < 0 ? -1 : path.IndexOf('}', start);
        return end < 0 ? null : path[start..(end + 1)].ToLowerInvariant();
    }
}
