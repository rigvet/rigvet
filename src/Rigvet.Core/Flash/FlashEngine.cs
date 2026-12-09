using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Rigvet.Core.DiskIo;

namespace Rigvet.Core.Flash;

public enum FlashPhase
{
    /// <summary>Zeroing the last MiB of the drive (stale GPT backup header).</summary>
    Wipe,

    /// <summary>Writing the image.</summary>
    Write,

    /// <summary>Reading it back from the drive.</summary>
    Verify,

    /// <summary>Dry run: reading and hashing the image only.</summary>
    Hash,
}

/// <param name="Total">Bytes the phase will cover; null when unknown (gzip write).</param>
/// <param name="Fraction">0..1 through the phase.</param>
public sealed record FlashProgress(FlashPhase Phase, long Bytes, long? Total, double BytesPerSecond, double Fraction)
{
    /// <summary>0..1 across the whole operation: write is the first half, verify the second; a dry run is one hash pass.</summary>
    public double Overall => Phase switch
    {
        FlashPhase.Wipe => 0,
        FlashPhase.Write => 0.5 * Fraction,
        FlashPhase.Verify => 0.5 + (0.5 * Fraction),
        _ => Fraction,
    };

    private const string Prefix = "flash:";

    /// <summary>
    /// Progress travels from the helper as text; this machine-readable form lets the app show it in the user's language.
    /// </summary>
    public string ToWire() => string.Create(CultureInfo.InvariantCulture,
        $"{Prefix}{Phase}:{Bytes}:{Total ?? -1}:{BytesPerSecond:0}:{Fraction:0.####}");

    public static FlashProgress? FromWire(string? text)
    {
        if (text is null || !text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var p = text[Prefix.Length..].Split(':');
        var inv = CultureInfo.InvariantCulture;
        return p.Length == 5
            && Enum.TryParse<FlashPhase>(p[0], ignoreCase: false, out var phase) && Enum.IsDefined(phase)
            && long.TryParse(p[1], NumberStyles.Integer, inv, out var bytes)
            && long.TryParse(p[2], NumberStyles.Integer, inv, out var total)
            && double.TryParse(p[3], NumberStyles.Float, inv, out var bps)
            && double.TryParse(p[4], NumberStyles.Float, inv, out var fraction)
            ? new FlashProgress(phase, bytes, total < 0 ? null : total, bps, fraction)
            : null;
    }
}

/// <param name="Bytes">Image bytes written (without the zero padding of the last sector).</param>
/// <param name="Sha256">Lowercase hex SHA-256 of those bytes.</param>
public sealed record FlashCopyResult(long Bytes, string Sha256);

/// <summary>
/// The stream-copy core of Flash, on plain streams so it is testable without a disk. The disk stream must accept
/// reads and writes in whole sectors only, so every operation uses one sector-aligned buffer and pads the final partial sector.
/// </summary>
public static class FlashEngine
{
    /// <summary>4 MiB: a multiple of every sector size, big enough for full USB speed.</summary>
    public const int BufferSize = 4 * 1024 * 1024;

    /// <summary>The last MiB of the drive is zeroed so a stale GPT backup header can't confuse Windows or firmware.</summary>
    public const int TailWipeBytes = 1024 * 1024;

    /// <summary>Where the tail wipe starts, or null when the image covers that region anyway.</summary>
    public static long? TailWipeStart(long diskLength, int sectorSize, long? imageLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sectorSize);
        var start = Math.Max(0, diskLength - TailWipeBytes) / sectorSize * sectorSize;
        return imageLength is { } len && len >= diskLength ? null : start < diskLength ? start : null;
    }

    /// <summary>Rounds up to whole sectors.</summary>
    public static long AlignUp(long bytes, int sectorSize) => (bytes + sectorSize - 1) / sectorSize * sectorSize;

    /// <summary>
    /// The first MiB (partition table, boot code) is written last: until then Windows sees the old, locked layout and has no
    /// new partition table to mount in the middle of the write.
    /// </summary>
    public const int HeadBytes = 1024 * 1024;

    /// <summary>Zeroes the last MiB of the disk unless a known image covers it. Returns the bytes zeroed.</summary>
    public static long WipeTail(Stream disk, long diskLength, int sectorSize, long? imageLength, byte[] buffer, CancellationToken cancellationToken) =>
        WipeTail(new StreamDiskIo(disk), diskLength, sectorSize, imageLength, buffer, cancellationToken);

    /// <inheritdoc cref="WipeTail(Stream, long, int, long?, byte[], CancellationToken)"/>
    public static long WipeTail(IRawDiskIo disk, long diskLength, int sectorSize, long? imageLength, byte[] buffer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(disk);
        CheckBuffer(buffer, sectorSize);
        if (TailWipeStart(diskLength, sectorSize, imageLength) is not { } start)
        {
            return 0;
        }

        var length = (int)(diskLength - start);
        var zeros = buffer.AsSpan(0, Math.Min(length, buffer.Length) / sectorSize * sectorSize);
        zeros.Clear();
        for (var done = 0; done < length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var n = Math.Min(zeros.Length, length - done);
            disk.WriteAt(start + done, zeros[..n]);
            done += n;
        }

        return length;
    }

    /// <inheritdoc cref="Write(ImageReader, IRawDiskIo, long, int, byte[], Action{FlashProgress}?, CancellationToken)"/>
    public static FlashCopyResult Write(ImageReader image, Stream disk, long diskLength, int sectorSize, byte[] buffer,
        Action<FlashProgress>? progress, CancellationToken cancellationToken) =>
        Write(image, new StreamDiskIo(disk), diskLength, sectorSize, buffer, progress, cancellationToken);

    /// <summary>
    /// Copies the image to the start of the disk, hashing the source bytes as they go. The first <see cref="HeadBytes"/>
    /// are held back and written last.
    /// </summary>
    /// <param name="buffer">Reused for every chunk; length a multiple of <paramref name="sectorSize"/>.</param>
    /// <exception cref="FlashException">The image doesn't fit, or isn't as long as its header said.</exception>
    public static FlashCopyResult Write(ImageReader image, IRawDiskIo disk, long diskLength, int sectorSize, byte[] buffer,
        Action<FlashProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(disk);
        CheckBuffer(buffer, sectorSize);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var sw = Stopwatch.StartNew();
        var head = new byte[AlignUp(HeadBytes, sectorSize)];
        var headUsed = 0;
        long written = 0;
        long offset = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var n = image.Read(buffer);
            if (n == 0)
            {
                break;
            }

            if (image.Length is { } declared && written + n > declared)
            {
                throw new FlashException($"The image is longer than its archive said ({declared} bytes). The archive may be damaged.");
            }

            var padded = (int)AlignUp(n, sectorSize);
            if (offset + padded > diskLength)
            {
                throw new FlashException($"The image is larger than the drive ({diskLength} bytes). The drive now holds a partial image.");
            }

            hash.AppendData(buffer, 0, n);
            if (padded > n)
            {
                buffer.AsSpan(n, padded - n).Clear();
            }

            // The part of this chunk inside the head is kept for later; the rest goes to the disk now.
            var inHead = (int)Math.Clamp(head.Length - offset, 0, padded);
            if (inHead > 0)
            {
                buffer.AsSpan(0, inHead).CopyTo(head.AsSpan((int)offset));
                headUsed = (int)offset + inHead;
            }

            if (padded > inHead)
            {
                disk.WriteAt(offset + inHead, buffer.AsSpan(inHead, padded - inHead));
            }

            written += n;
            offset += padded;
            progress?.Invoke(new FlashProgress(FlashPhase.Write, written, image.Length, Rate(written, sw), image.Fraction));
            if (n < buffer.Length)
            {
                break; // ImageReader only returns a short read at the end
            }
        }

        if (image.Length is { } expected && written != expected)
        {
            throw new FlashException($"The image ended after {written} bytes, but its archive said {expected}. The archive may be damaged.");
        }

        if (written == 0)
        {
            throw new FlashException("The image is empty.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        disk.WriteAt(0, head.AsSpan(0, headUsed));
        return new FlashCopyResult(written, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    /// <inheritdoc cref="ReadBack(IRawDiskIo, long, int, byte[], Action{FlashProgress}?, CancellationToken)"/>
    public static string ReadBack(Stream disk, long length, int sectorSize, byte[] buffer, Action<FlashProgress>? progress,
        CancellationToken cancellationToken) =>
        ReadBack(new StreamDiskIo(disk), length, sectorSize, buffer, progress, cancellationToken);

    /// <summary>Reads exactly <paramref name="length"/> bytes back from the start of the disk and hashes them.</summary>
    public static string ReadBack(IRawDiskIo disk, long length, int sectorSize, byte[] buffer, Action<FlashProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(disk);
        CheckBuffer(buffer, sectorSize);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var sw = Stopwatch.StartNew();
        long done = 0;
        while (done < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var want = (int)Math.Min(buffer.Length, length - done);
            var chunk = (int)AlignUp(want, sectorSize);
            var got = disk.ReadAt(done, buffer.AsSpan(0, chunk));
            if (got < want)
            {
                throw new FlashException($"The drive returned only {done + got} of {length} bytes when reading back.");
            }

            hash.AppendData(buffer, 0, want);
            done += want;
            progress?.Invoke(new FlashProgress(FlashPhase.Verify, done, length, Rate(done, sw), (double)done / length));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>Dry run: reads (decompresses) the whole image and hashes it, writing nothing.</summary>
    public static FlashCopyResult Hash(ImageReader image, byte[] buffer, Action<FlashProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(buffer);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var sw = Stopwatch.StartNew();
        long total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var n = image.Read(buffer);
            if (n == 0)
            {
                break;
            }

            hash.AppendData(buffer, 0, n);
            total += n;
            progress?.Invoke(new FlashProgress(FlashPhase.Hash, total, image.Length, Rate(total, sw), image.Fraction));
            if (n < buffer.Length)
            {
                break;
            }
        }

        if (image.Length is { } expected && total != expected)
        {
            throw new FlashException($"The image ended after {total} bytes, but its archive said {expected}. The archive may be damaged.");
        }

        return new FlashCopyResult(total, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static void CheckBuffer(byte[] buffer, int sectorSize)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sectorSize);
        if (buffer.Length == 0 || buffer.Length % sectorSize != 0)
        {
            throw new ArgumentException("The buffer must be a whole number of sectors.", nameof(buffer));
        }
    }

    private static double Rate(long bytes, Stopwatch sw) => sw.Elapsed.TotalSeconds > 0.05 ? bytes / sw.Elapsed.TotalSeconds : 0;
}
