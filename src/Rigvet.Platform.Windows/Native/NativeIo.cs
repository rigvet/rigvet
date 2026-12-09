using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using global::Windows.Win32;
using global::Windows.Win32.Devices.DeviceAndDriverInstallation;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.Storage.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace Rigvet.Platform.Windows.Native;

/// <summary>Small helpers over the CsWin32-generated P/Invokes: open device handles, DeviceIoControl, PnP config manager.</summary>
[SupportedOSPlatform("windows6.0.6000")]
internal static unsafe class NativeIo
{
    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;

    /// <summary>Opens a device path. Returns null on failure (never throws).</summary>
    public static SafeFileHandle? OpenDevice(string path, uint access) => OpenDevice(path, access, 0);

    /// <summary>Opens a device path with extra CreateFile flags (e.g. FILE_FLAG_NO_BUFFERING). Returns null on failure.</summary>
    public static SafeFileHandle? OpenDevice(string path, uint access, uint flags)
    {
        fixed (char* p = path)
        {
            var h = PInvoke.CreateFile(
                new PCWSTR(p),
                access,
                FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
                null,
                FILE_CREATION_DISPOSITION.OPEN_EXISTING,
                (FILE_FLAGS_AND_ATTRIBUTES)flags,
                default);
            if ((nint)h.Value == -1 || h.IsNull)
            {
                return null;
            }

            return new SafeFileHandle((nint)h.Value, ownsHandle: true);
        }
    }

    /// <summary>DeviceIoControl; returns bytes returned, or -1 on failure.</summary>
    public static int Ioctl(SafeFileHandle handle, uint code, ReadOnlySpan<byte> input, Span<byte> output)
    {
        var ok = PInvoke.DeviceIoControl(handle, code, input, output, out var returned, null);
        return ok ? (int)returned : -1;
    }

    /// <summary>Present device interface paths for an interface class GUID.</summary>
    public static IReadOnlyList<string> GetInterfacePaths(Guid interfaceClass)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (PInvoke.CM_Get_Device_Interface_List_Size(out var len, interfaceClass, default, CM_GET_DEVICE_INTERFACE_LIST_FLAGS.CM_GET_DEVICE_INTERFACE_LIST_PRESENT) != CONFIGRET.CR_SUCCESS || len <= 1)
            {
                return [];
            }

            var buffer = new char[len];
            fixed (char* b = buffer)
            {
                var cr = PInvoke.CM_Get_Device_Interface_List(interfaceClass, default, new PZZWSTR(b), len, CM_GET_DEVICE_INTERFACE_LIST_FLAGS.CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
                if (cr == CONFIGRET.CR_BUFFER_SMALL)
                {
                    continue; // devices arrived between calls
                }

                if (cr != CONFIGRET.CR_SUCCESS)
                {
                    return [];
                }
            }

            return SplitMultiSz(buffer);
        }

        return [];
    }

    /// <summary>Parent device instance id of a device instance id, or null.</summary>
    public static string? GetParentInstanceId(string instanceId)
    {
        uint devInst;
        fixed (char* p = instanceId)
        {
            if (PInvoke.CM_Locate_DevNode(out devInst, new PWSTR(p), CM_LOCATE_DEVNODE_FLAGS.CM_LOCATE_DEVNODE_NORMAL) != CONFIGRET.CR_SUCCESS)
            {
                return null;
            }
        }

        if (PInvoke.CM_Get_Parent(out var parent, devInst, 0) != CONFIGRET.CR_SUCCESS)
        {
            return null;
        }

        Span<char> buf = stackalloc char[512];
        buf.Clear();
        if (PInvoke.CM_Get_Device_IDW(parent, buf, 0) != CONFIGRET.CR_SUCCESS)
        {
            return null;
        }

        var end = buf.IndexOf('\0');
        return new string(end < 0 ? buf : buf[..end]);
    }

    internal static IReadOnlyList<string> SplitMultiSz(ReadOnlySpan<char> buffer)
    {
        var list = new List<string>();
        var start = 0;
        for (var i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] != '\0')
            {
                continue;
            }

            if (i == start)
            {
                break; // double NUL terminator
            }

            list.Add(new string(buffer[start..i]));
            start = i + 1;
        }

        return list;
    }

    /// <summary>
    /// Converts a device interface path (<c>\\?\usb#vid_1234&amp;pid_5678#serial#{guid}</c>) to its device instance id
    /// (<c>USB\VID_1234&amp;PID_5678\SERIAL</c>). Instance ids never contain '#', so this is exact.
    /// </summary>
    internal static string? InterfacePathToInstanceId(string path)
    {
        var s = path;
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal) || s.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            s = s[4..];
        }

        var guidStart = s.LastIndexOf("#{", StringComparison.Ordinal);
        if (guidStart > 0)
        {
            s = s[..guidStart];
        }

        return s.Length == 0 ? null : s.Replace('#', '\\').ToUpperInvariant();
    }

    public static string? Utf16(ReadOnlySpan<byte> bytes)
    {
        var chars = MemoryMarshal.Cast<byte, char>(bytes[..(bytes.Length & ~1)]);
        var end = chars.IndexOf('\0');
        var s = new string(end < 0 ? chars : chars[..end]).Trim();
        return s.Length == 0 ? null : s;
    }
}
