using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using global::Windows.Win32;
using Microsoft.Win32.SafeHandles;
using Rigvet.Core.DiskIo;
using Rigvet.Core.Helper;
using Rigvet.Platform.Windows.Cim;
using Rigvet.Platform.Windows.Native;

namespace Rigvet.Platform.Windows.DiskAccess;

/// <summary>
/// Exclusive raw access to one physical disk, for Format and Flash (inside the elevated helper only).
/// <see cref="Open"/> locks and dismounts every volume on the disk first and aborts if any lock fails; the locks are held
/// until <see cref="Dispose"/>, which also asks Windows to re-read the partition table.
/// Reads and writes are positional (<see cref="RandomAccess"/> on the device handle, no FileStream: no SetFilePointer,
/// GetFileSize or SetLength calls a device may reject) and must start and end on <see cref="SectorSize"/> boundaries.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed class RawDisk : IRawDiskIo, IDisposable
{
    private const uint FsctlLockVolume = 0x00090018;
    private const uint FsctlUnlockVolume = 0x0009001C;
    private const uint FsctlDismountVolume = 0x00090020;
    private const uint IoctlDiskGetDriveGeometryEx = 0x000700A0;
    private const uint IoctlDiskGetLengthInfo = 0x0007405C;
    private const uint IoctlDiskUpdateProperties = 0x00070140;

    private readonly List<SafeFileHandle> _volumeLocks;
    private readonly HashSet<string> _lockedPaths;
    private readonly SafeFileHandle _disk;
    private readonly bool _dryRun;

    private RawDisk(int number, SafeFileHandle disk, List<SafeFileHandle> volumeLocks, HashSet<string> lockedPaths, long length, int sectorSize,
        bool dryRun)
    {
        Number = number;
        _disk = disk;
        _volumeLocks = volumeLocks;
        _lockedPaths = lockedPaths;
        Length = length;
        SectorSize = sectorSize;
        _dryRun = dryRun;
    }

    public int Number { get; }

    /// <summary>Addressable size in bytes (IOCTL_DISK_GET_LENGTH_INFO, else the geometry), whole sectors only.</summary>
    public long Length { get; }

    /// <summary>Logical sector size (512 or 4096).</summary>
    public int SectorSize { get; }

    /// <param name="number">Disk number, already checked with <see cref="TargetGuard.Verify(Core.Safety.DiskIdentity, bool, CancellationToken)"/>.</param>
    /// <param name="dryRun">Locks nothing and opens the disk read-only; <see cref="WriteAt"/> refuses, so nothing can be written.</param>
    /// <exception cref="HelperCommandException">A volume couldn't be locked (in use) or the disk couldn't be opened.</exception>
    public static RawDisk Open(int number, bool dryRun, IHelperReporter? reporter, CancellationToken cancellationToken)
    {
        var locks = new List<SafeFileHandle>();
        var lockedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!dryRun)
            {
                foreach (var volume in VolumePaths(number, cancellationToken))
                {
                    locks.Add(LockAndDismount(volume, cancellationToken));
                    lockedPaths.Add(volume);
                    reporter?.Log($"Locked and dismounted {volume}.");
                }
            }

            var access = dryRun ? NativeIo.GenericRead : NativeIo.GenericRead | NativeIo.GenericWrite;
            var path = string.Create(CultureInfo.InvariantCulture, $@"\\.\PhysicalDrive{number}");
            var disk = NativeIo.OpenDevice(path, access)
                ?? throw new HelperCommandException($"Could not open disk {number} for {(dryRun ? "reading" : "writing")} (error {Marshal.GetLastPInvokeError()}).");

            Span<byte> geometry = stackalloc byte[256];
            var n = NativeIo.Ioctl(disk, IoctlDiskGetDriveGeometryEx, default, geometry);
            if (n < 32)
            {
                disk.Dispose();
                throw new HelperCommandException($"Could not read the geometry of disk {number}.");
            }

            // DISK_GEOMETRY_EX: DISK_GEOMETRY { Cylinders i64, MediaType i32, TracksPerCylinder u32, SectorsPerTrack u32, BytesPerSector u32 } then DiskSize i64.
            var sector = (int)BinaryPrimitives.ReadUInt32LittleEndian(geometry[20..]);
            sector = sector is 512 or 4096 ? sector : 512;
            var geometrySize = BinaryPrimitives.ReadInt64LittleEndian(geometry[24..]);

            // GET_LENGTH_INFORMATION { Length i64 }: what the driver really addresses. Some USB bridges report a geometry
            // size past the last sector they accept, and a write there fails.
            Span<byte> lengthInfo = stackalloc byte[8];
            var size = NativeIo.Ioctl(disk, IoctlDiskGetLengthInfo, default, lengthInfo) >= 8
                && BinaryPrimitives.ReadInt64LittleEndian(lengthInfo) is > 0 and var real
                ? real
                : geometrySize;
            if (size != geometrySize)
            {
                reporter?.Log(string.Create(CultureInfo.InvariantCulture,
                    $"Disk {number}: length {size} bytes (geometry says {geometrySize}); using the length."));
            }

            return new RawDisk(number, disk, locks, lockedPaths, size / sector * sector, sector, dryRun);
        }
        catch
        {
            foreach (var h in locks)
            {
                h.Dispose();
            }

            throw;
        }
    }

    /// <inheritdoc/>
    public void WriteAt(long offset, ReadOnlySpan<byte> data)
    {
        if (_dryRun)
        {
            throw new InvalidOperationException("Dry run: the disk is open read-only and nothing may be written.");
        }

        CheckRange(offset, data.Length);
        RandomAccess.Write(_disk, data, offset);
    }

    /// <inheritdoc/>
    public int ReadAt(long offset, Span<byte> buffer)
    {
        var count = (int)Math.Clamp(Length - offset, 0, buffer.Length);
        CheckRange(offset, count);
        return count == 0 ? 0 : RandomAccess.Read(_disk, buffer[..count], offset);
    }

    /// <summary>
    /// Flushes the drive's write cache (FlushFileBuffers). Many USB sticks and card readers don't implement the flush command
    /// and answer "Incorrect function"; that is logged and ignored (the writes themselves already succeeded).
    /// </summary>
    /// <exception cref="DiskIoException">Any other flush failure.</exception>
    public void Flush(IHelperReporter? reporter)
    {
        if (_dryRun || PInvoke.FlushFileBuffers(_disk))
        {
            return;
        }

        var error = Marshal.GetLastPInvokeError();
        if (error is DiskIoErrors.InvalidFunction or DiskIoErrors.NotSupported)
        {
            reporter?.Log($"The drive does not support flushing its write cache ({DiskIoErrors.Name(error)}); continuing.");
            return;
        }

        throw new DiskIoException(writing: true, 0, 1,
            new IOException($"FlushFileBuffers failed ({DiskIoErrors.Name(error)}).", unchecked((int)0x80070000) | error));
    }

    /// <summary>
    /// Before a retry: Windows may have mounted a volume again (e.g. after a USB reset). Lock and dismount any volume that
    /// isn't locked yet; abort if one can't be locked, as before the first write.
    /// </summary>
    /// <exception cref="HelperCommandException">A volume re-appeared and couldn't be locked.</exception>
    public void RelockVolumes(IHelperReporter? reporter, CancellationToken cancellationToken)
    {
        if (_dryRun)
        {
            return;
        }

        IReadOnlyList<string> volumes;
        try
        {
            volumes = VolumePaths(Number, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            reporter?.Log("Could not list the disk's volumes before retrying: " + ex.Message);
            return;
        }

        foreach (var volume in volumes.Where(v => !_lockedPaths.Contains(v)))
        {
            _volumeLocks.Add(LockAndDismount(volume, cancellationToken));
            _lockedPaths.Add(volume);
            reporter?.Log($"Volume {volume} appeared again; locked and dismounted it.");
        }
    }

    /// <summary>
    /// This disk behind <see cref="IoRetryPolicy.Default"/>: transient errors are logged and retried, with
    /// <see cref="RelockVolumes"/> before each retry.
    /// </summary>
    public RetryingDiskIo WithRetry(IHelperReporter reporter, CancellationToken cancellationToken) =>
        new(this, IoRetryPolicy.Default, reporter.Log, () => RelockVolumes(reporter, cancellationToken), cancellationToken);

    /// <summary>Asks Windows to re-read the partition table after it was rewritten.</summary>
    public void UpdateProperties() => NativeIo.Ioctl(_disk, IoctlDiskUpdateProperties, default, default);

    public void Dispose()
    {
        UpdateProperties();
        _disk.Dispose();
        foreach (var h in _volumeLocks)
        {
            NativeIo.Ioctl(h, FsctlUnlockVolume, default, default);
            h.Dispose();
        }
    }

    private void CheckRange(long offset, int count)
    {
        if (offset < 0 || offset % SectorSize != 0 || count % SectorSize != 0 || offset + count > Length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), string.Create(CultureInfo.InvariantCulture,
                $"Disk I/O of {count} bytes at {offset} is not sector-aligned or runs past the end ({Length} bytes)."));
        }
    }

    /// <summary><c>\\.\Volume{guid}</c> for every partition of the disk that has a volume.</summary>
    internal static IReadOnlyList<string> VolumePaths(int number, CancellationToken cancellationToken)
    {
        using var cim = new CimQuery(cancellationToken);
        return
        [
            .. cim.Query(CimQuery.Storage, string.Create(CultureInfo.InvariantCulture, $"SELECT AccessPaths FROM MSFT_Partition WHERE DiskNumber = {number}"))
                .SelectMany(r => r.Strings("AccessPaths"))
                .Where(p => p.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase))
                .Select(p => @"\\.\" + p[4..].TrimEnd('\\'))
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static SafeFileHandle LockAndDismount(string volume, CancellationToken cancellationToken)
    {
        var h = NativeIo.OpenDevice(volume, NativeIo.GenericRead | NativeIo.GenericWrite)
            ?? throw new HelperCommandException($"Could not open {volume} to lock it. Nothing was written.");
        for (var attempt = 0; ; attempt++)
        {
            if (NativeIo.Ioctl(h, FsctlLockVolume, default, default) >= 0)
            {
                break;
            }

            if (attempt >= 9)
            {
                h.Dispose();
                throw new HelperCommandException("A volume on this disk is in use (an open file or Explorer window?). Close it and try again. Nothing was written.");
            }

            cancellationToken.WaitHandle.WaitOne(300);
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (NativeIo.Ioctl(h, FsctlDismountVolume, default, default) < 0)
        {
            NativeIo.Ioctl(h, FsctlUnlockVolume, default, default);
            h.Dispose();
            throw new HelperCommandException($"Could not dismount {volume}. Nothing was written.");
        }

        return h;
    }
}
