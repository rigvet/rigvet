namespace Rigvet.Core.DiskIo;

/// <summary>
/// Positional reads and writes on a whole disk. Offsets and lengths are multiples of the sector size. No position state,
/// so a failed chunk can simply be written again at the same offset (see <see cref="RetryingDiskIo"/>).
/// </summary>
public interface IRawDiskIo
{
    /// <summary>Writes all of <paramref name="data"/> at <paramref name="offset"/>.</summary>
    /// <exception cref="IOException">The device reported an error.</exception>
    void WriteAt(long offset, ReadOnlySpan<byte> data);

    /// <summary>Reads up to <c>buffer.Length</c> bytes at <paramref name="offset"/>; fewer only at the end of the disk.</summary>
    int ReadAt(long offset, Span<byte> buffer);
}

/// <summary>An <see cref="IRawDiskIo"/> over a seekable stream (tests, images in memory).</summary>
public sealed class StreamDiskIo(Stream stream) : IRawDiskIo
{
    public void WriteAt(long offset, ReadOnlySpan<byte> data)
    {
        stream.Position = offset;
        stream.Write(data);
    }

    public int ReadAt(long offset, Span<byte> buffer)
    {
        stream.Position = offset;
        return stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
    }
}
