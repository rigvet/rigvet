using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using global::Windows.Wdk;
using global::Windows.Wdk.System.SystemInformation;
using Rigvet.Core.Startup;

namespace Rigvet.Platform.Windows.Startup;

/// <summary>
/// Reads all processes with NtQuerySystemInformation(SystemProcessInformation), as Task Manager does: CPU times,
/// private working set and private bytes for every process, without opening any of them. 64-bit layout only.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class SystemProcessSampler
{
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    // SYSTEM_PROCESS_INFORMATION offsets on 64-bit Windows (stable since Vista).
    private const int OffWorkingSetPrivate = 8;
    private const int OffUserTime = 40;
    private const int OffKernelTime = 48;
    private const int OffImageNameLength = 56;
    private const int OffImageNameBuffer = 64;
    private const int OffProcessId = 80;
    private const int OffPrivatePageCount = 200;
    private const int MinEntrySize = 208;

    /// <summary>All processes, or null if the call isn't possible here (32-bit process, or it fails).</summary>
    public static List<ProcessSample>? TrySample()
    {
        if (IntPtr.Size != 8)
        {
            return null;
        }

        var size = 512u * 1024;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var buffer = NativeMemory.Alloc(size);
            try
            {
                uint needed = 0;
                var status = PInvoke.NtQuerySystemInformation(SYSTEM_INFORMATION_CLASS.SystemProcessInformation, buffer, size, ref needed);
                if (status.Value == StatusInfoLengthMismatch)
                {
                    size = Math.Max(size * 2, needed + (64 * 1024));
                    continue;
                }

                return status.Value < 0 ? null : Parse(new ReadOnlySpan<byte>(buffer, (int)size), (p, chars) => Marshal.PtrToStringUni(p, chars));
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }

        return null;
    }

    /// <summary>Walks the SYSTEM_PROCESS_INFORMATION chain. <paramref name="readName"/> reads a UTF-16 string (pointer, chars).</summary>
    internal static List<ProcessSample> Parse(ReadOnlySpan<byte> data, Func<nint, int, string?> readName)
    {
        var samples = new List<ProcessSample>(512);
        var offset = 0;
        while (offset >= 0 && offset + MinEntrySize <= data.Length)
        {
            var e = data[offset..];
            var next = BinaryPrimitives.ReadInt32LittleEndian(e);
            var pid = (int)BinaryPrimitives.ReadInt64LittleEndian(e[OffProcessId..]);
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(e[OffImageNameLength..]);
            var namePtr = (nint)BinaryPrimitives.ReadInt64LittleEndian(e[OffImageNameBuffer..]);
            var name = nameLength > 0 && namePtr != 0 ? readName(namePtr, nameLength / 2) : null;
            var cpu = BinaryPrimitives.ReadInt64LittleEndian(e[OffUserTime..]) + BinaryPrimitives.ReadInt64LittleEndian(e[OffKernelTime..]);
            samples.Add(new ProcessSample(
                pid,
                StripExe(name ?? (pid == 4 ? "System" : "Idle")),
                pid == 0 ? null : TimeSpan.FromTicks(cpu),
                BinaryPrimitives.ReadInt64LittleEndian(e[OffWorkingSetPrivate..]),
                BinaryPrimitives.ReadInt64LittleEndian(e[OffPrivatePageCount..])));
            if (next <= 0)
            {
                break;
            }

            offset += next;
        }

        return samples;
    }

    private static string StripExe(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
}
