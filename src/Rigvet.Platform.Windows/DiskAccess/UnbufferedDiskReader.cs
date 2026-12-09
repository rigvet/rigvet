using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Rigvet.Core.DiskIo;
using Rigvet.Core.Helper;
using Rigvet.Platform.Windows.Native;

namespace Rigvet.Platform.Windows.DiskAccess;

/// <summary>
/// Read-only access to <c>\\.\PhysicalDriveN</c> opened with FILE_FLAG_NO_BUFFERING, so a verify pass reads what is on
/// the drive rather than anything Windows still holds in memory. Reads go through an internal page-aligned buffer (the flag
/// requires aligned memory), so callers can pass ordinary arrays; offsets and lengths must be multiples of the sector size.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed unsafe class UnbufferedDiskReader : IRawDiskIo, IDisposable
{
    private const uint FileFlagNoBuffering = 0x20000000;
    private const int Alignment = 4096;
    private const int ChunkBytes = 4 * 1024 * 1024;

    private readonly SafeFileHandle _handle;
    private readonly int _sectorSize;
    private byte* _aligned;

    private UnbufferedDiskReader(SafeFileHandle handle, long length, int sectorSize)
    {
        _handle = handle;
        Length = length;
        _sectorSize = sectorSize;
        _aligned = (byte*)NativeMemory.AlignedAlloc(ChunkBytes, Alignment);
    }

    /// <exception cref="HelperCommandException">The disk couldn't be opened for unbuffered reading.</exception>
    public static UnbufferedDiskReader Open(int number, long length, int sectorSize)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $@"\\.\PhysicalDrive{number}");
        var handle = NativeIo.OpenDevice(path, NativeIo.GenericRead, FileFlagNoBuffering)
            ?? throw new HelperCommandException($"Could not open disk {number} to verify it (error {Marshal.GetLastPInvokeError()}).");
        return new UnbufferedDiskReader(handle, length, sectorSize);
    }

    public long Length { get; }

    public int ReadAt(long offset, Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_aligned is null, this);
        if (offset % _sectorSize != 0)
        {
            throw new ArgumentException("The offset must be sector-aligned.", nameof(offset));
        }

        var total = 0;
        var position = offset;
        while (total < buffer.Length && position < Length)
        {
            var want = (int)Math.Min(Math.Min(buffer.Length - total, ChunkBytes), Length - position);
            var aligned = (want + _sectorSize - 1) / _sectorSize * _sectorSize;
            var got = RandomAccess.Read(_handle, new Span<byte>(_aligned, aligned), position);
            if (got <= 0)
            {
                break;
            }

            var copy = Math.Min(got, want);
            new ReadOnlySpan<byte>(_aligned, copy).CopyTo(buffer[total..]);
            total += copy;
            position += copy;
            if (got < aligned)
            {
                break;
            }
        }

        return total;
    }

    public void WriteAt(long offset, ReadOnlySpan<byte> data) => throw new NotSupportedException("The verify handle is read-only.");

    public void Dispose()
    {
        if (_aligned is not null)
        {
            NativeMemory.AlignedFree(_aligned);
            _aligned = null;
        }

        _handle.Dispose();
    }
}
