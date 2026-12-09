using System.Diagnostics;
using System.Globalization;
using Rigvet.Core.DiskIo;

namespace Rigvet.Core.Format;

/// <summary>Progress of the zero-fill of a full format, sent from the helper as machine-readable text.</summary>
/// <param name="Bytes">Bytes zeroed so far.</param>
/// <param name="Total">Bytes to zero.</param>
public sealed record FullFormatProgress(long Bytes, long Total, double BytesPerSecond)
{
    private const string Prefix = "fill:";

    public double Fraction => Total <= 0 ? 1 : Math.Clamp((double)Bytes / Total, 0, 1);

    /// <summary>Seconds left at the current rate, or null while the rate is unknown.</summary>
    public double? EtaSeconds => BytesPerSecond > 0 ? Math.Max(0, Total - Bytes) / BytesPerSecond : null;

    public string ToWire() => string.Create(CultureInfo.InvariantCulture, $"{Prefix}{Bytes}:{Total}:{BytesPerSecond:0}");

    public static FullFormatProgress? FromWire(string? text)
    {
        if (text is null || !text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var p = text[Prefix.Length..].Split(':');
        var inv = CultureInfo.InvariantCulture;
        return p.Length == 3
            && long.TryParse(p[0], NumberStyles.Integer, inv, out var bytes) && bytes >= 0
            && long.TryParse(p[1], NumberStyles.Integer, inv, out var total) && total >= 0
            && double.TryParse(p[2], NumberStyles.Float, inv, out var bps) && bps >= 0
            ? new FullFormatProgress(bytes, total, bps)
            : null;
    }
}

/// <summary>
/// Full format: overwrite the whole disk with zeros before the new layout is written. Slow, but it removes every old byte
/// and makes the drive accept a write on every sector (a sector it refuses fails the format, with the offset logged).
/// </summary>
public static class FullFormat
{
    /// <summary>8 MiB chunks: a multiple of every sector size, large enough for full USB speed.</summary>
    public const int ChunkBytes = 8 * 1024 * 1024;

    /// <summary>The speed the estimate in the UI assumes (a typical USB 3 flash drive writing sequentially).</summary>
    public const double EstimateBytesPerSecond = 30_000_000;

    /// <summary>Rough duration of the zero-fill. Only an estimate: real drives run from 5 to 500 MB/s.</summary>
    public static TimeSpan Estimate(long diskBytes, double bytesPerSecond = EstimateBytesPerSecond) =>
        bytesPerSecond <= 0 || diskBytes <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(diskBytes / bytesPerSecond);

    /// <summary>Bytes a full format zeroes: the whole disk, rounded down to whole sectors.</summary>
    public static long FillBytes(long diskLength, int sectorSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sectorSize);
        return Math.Max(0, diskLength) / sectorSize * sectorSize;
    }

    /// <summary>The (offset, length) chunks that cover <see cref="FillBytes"/>, each a whole number of sectors.</summary>
    public static IEnumerable<(long Offset, int Length)> Chunks(long diskLength, int sectorSize, int chunkBytes = ChunkBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chunkBytes);
        var total = FillBytes(diskLength, sectorSize);
        var chunk = Math.Max(sectorSize, chunkBytes / sectorSize * sectorSize);
        for (long offset = 0; offset < total; offset += chunk)
        {
            yield return (offset, (int)Math.Min(chunk, total - offset));
        }
    }

    /// <summary>Zeroes the whole disk chunk by chunk. Returns the bytes written.</summary>
    /// <param name="disk">Normally a <see cref="RetryingDiskIo"/>, so a flaky chunk is retried.</param>
    public static long Run(IRawDiskIo disk, long diskLength, int sectorSize, Action<FullFormatProgress>? progress,
        CancellationToken cancellationToken, int chunkBytes = ChunkBytes)
    {
        ArgumentNullException.ThrowIfNull(disk);
        var total = FillBytes(diskLength, sectorSize);
        var zeros = new byte[(int)Math.Min(Math.Max(sectorSize, chunkBytes / sectorSize * sectorSize), Math.Max(sectorSize, total))];
        var sw = Stopwatch.StartNew();
        long done = 0;
        foreach (var (offset, length) in Chunks(diskLength, sectorSize, zeros.Length))
        {
            cancellationToken.ThrowIfCancellationRequested();
            disk.WriteAt(offset, zeros.AsSpan(0, length));
            done += length;
            var seconds = sw.Elapsed.TotalSeconds;
            progress?.Invoke(new FullFormatProgress(done, total, seconds > 0.05 ? done / seconds : 0));
        }

        return done;
    }
}
