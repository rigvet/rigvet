using System.IO.Compression;

namespace Rigvet.Core.Flash;

/// <summary>
/// The image's bytes as they will be written: the file itself, or its gzip / zip content decompressed on the fly.
/// Owns the file stream (and archive) and disposes them.
/// </summary>
public sealed class ImageReader : IDisposable
{
    /// <summary>Raw image file extensions, written as-is (also the image entries looked for inside a .zip).</summary>
    public static IReadOnlyList<string> RawExtensions { get; } = [".img", ".iso", ".raw", ".bin", ".dd"];

    /// <summary>Compressed formats without a decoder in .NET: refused with a clear message.</summary>
    public static IReadOnlyList<string> UnsupportedCompressedExtensions { get; } = [".xz", ".bz2", ".7z", ".zst", ".lz4", ".lzma", ".rar"];

    private readonly Stream _file;
    private readonly ZipArchive? _zip;
    private readonly Stream _content;
    private long _read;

    private ImageReader(Stream file, ZipArchive? zip, Stream content, long? length, string? zipEntry)
    {
        _file = file;
        _zip = zip;
        _content = content;
        Length = length;
        ZipEntry = zipEntry;
    }

    /// <summary>Bytes that will be written; null when unknown (gzip).</summary>
    public long? Length { get; }

    /// <summary>The image entry inside a .zip.</summary>
    public string? ZipEntry { get; }

    /// <summary>Bytes read from <see cref="Read"/> so far.</summary>
    public long Position => _read;

    /// <summary>0..1 through the image: by content when its length is known, otherwise by position in the compressed file.</summary>
    public double Fraction => Length is > 0 and var len
        ? Math.Min(1, (double)_read / len)
        : _file.CanSeek && _file.Length > 0 ? Math.Min(1, (double)_file.Position / _file.Length) : 0;

    /// <summary>Which format a file name implies.</summary>
    /// <exception cref="ImageException">An unsupported extension.</exception>
    public static ImageFormat FormatFromName(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (RawExtensions.Contains(ext))
        {
            return ImageFormat.Raw;
        }

        if (ext == ".gz")
        {
            return ImageFormat.Gzip;
        }

        if (ext == ".zip")
        {
            return ImageFormat.Zip;
        }

        throw UnsupportedCompressedExtensions.Contains(ext)
            ? new ImageException(ImageError.UnsupportedCompression, $"{ext} images can't be decompressed here; decompress the file first.")
            : new ImageException(ImageError.UnsupportedType, "Unsupported file type; use .img, .iso, .raw, .bin, .dd, .gz or .zip.");
    }

    /// <summary>Opens an image file for reading (shared read access only, so nobody can change it while it is written).</summary>
    /// <param name="zipEntry">For <see cref="ImageFormat.Zip"/>: the entry to read; null picks the single image entry.</param>
    public static ImageReader Open(string path, ImageFormat format, string? zipEntry)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1024 * 1024, FileOptions.SequentialScan);
        try
        {
            return Open(file, format, zipEntry);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Takes ownership of <paramref name="file"/> on success.</summary>
    internal static ImageReader Open(Stream file, ImageFormat format, string? zipEntry)
    {
        switch (format)
        {
            case ImageFormat.Raw:
                return new ImageReader(file, null, file, file.Length, null);

            case ImageFormat.Gzip:
                {
                    Span<byte> magic = stackalloc byte[2];
                    if (file.ReadAtLeast(magic, 2, throwOnEndOfStream: false) < 2 || magic[0] != 0x1F || magic[1] != 0x8B)
                    {
                        throw new ImageException(ImageError.NotGzip, "The file is named .gz but isn't gzip data.");
                    }

                    file.Position = 0;
                    return new ImageReader(file, null, new GZipStream(file, CompressionMode.Decompress, leaveOpen: true), null, null);
                }

            case ImageFormat.Zip:
                {
                    ZipArchive zip;
                    try
                    {
                        zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
                    }
                    catch (InvalidDataException)
                    {
                        throw new ImageException(ImageError.NotZip, "The file is named .zip but isn't a ZIP archive.");
                    }

                    try
                    {
                        var entry = zipEntry is null ? SingleImageEntry(zip) : zip.GetEntry(zipEntry)
                            ?? throw new ImageException(ImageError.ZipNoImage, $"The ZIP archive has no entry '{zipEntry}'.");
                        if (!IsImageEntry(entry))
                        {
                            throw new ImageException(ImageError.ZipNoImage, $"'{entry.FullName}' is not an image entry.");
                        }

                        Stream content;
                        try
                        {
                            content = entry.Open();
                        }
                        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
                        {
                            throw new ImageException(ImageError.Corrupt, "The ZIP entry can't be read: " + ex.Message);
                        }

                        return new ImageReader(file, zip, content, entry.Length, entry.FullName);
                    }
                    catch
                    {
                        zip.Dispose();
                        throw;
                    }
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, null);
        }
    }

    /// <summary>The one image entry of an archive.</summary>
    /// <exception cref="ImageException">None, or more than one.</exception>
    internal static ZipArchiveEntry SingleImageEntry(ZipArchive zip)
    {
        var images = zip.Entries.Where(IsImageEntry).Take(10).ToList();
        return images.Count switch
        {
            1 => images[0],
            0 => throw new ImageException(ImageError.ZipNoImage, "The ZIP archive contains no image (.img, .iso, .raw, .bin or .dd)."),
            _ => throw new ImageException(ImageError.ZipSeveralImages,
                $"The ZIP archive contains {images.Count} images; extract the one you want.", images.Count),
        };
    }

    private static bool IsImageEntry(ZipArchiveEntry e) =>
        !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\')
        && !e.FullName.StartsWith("__MACOSX/", StringComparison.Ordinal)
        && RawExtensions.Contains(Path.GetExtension(e.FullName).ToLowerInvariant());

    /// <summary>
    /// Fills <paramref name="buffer"/> as far as the image goes. Returns fewer bytes than asked only at the end of the image.
    /// </summary>
    /// <exception cref="ImageException">The compressed data is damaged.</exception>
    public int Read(Span<byte> buffer)
    {
        int n;
        try
        {
            n = _content.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }
        catch (InvalidDataException ex)
        {
            throw new ImageException(ImageError.Corrupt, "The image can't be decompressed: " + ex.Message);
        }

        _read += n;
        return n;
    }

    public void Dispose()
    {
        if (!ReferenceEquals(_content, _file))
        {
            _content.Dispose();
        }

        _zip?.Dispose();
        _file.Dispose();
    }
}
