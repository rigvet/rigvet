using System.Buffers.Binary;

namespace Rigvet.Core.Flash;

/// <summary>Looks at an image before it is written: format, size and what kind of image it is (hybrid ISO, plain ISO, disk image).</summary>
public static class ImageInspector
{
    /// <summary>How much of the start is read: enough for the ISO 9660 descriptor at 0x8001 and GPT on 4 KiB sectors.</summary>
    internal const int HeaderBytes = 64 * 1024;

    private const int IsoDescriptorOffset = 0x8001;

    /// <exception cref="ImageException">Unsupported, damaged or empty image.</exception>
    /// <exception cref="IOException">The file can't be read.</exception>
    public static FlashImageInfo Inspect(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var full = Path.GetFullPath(path);
        var format = ImageReader.FormatFromName(full);
        using var reader = ImageReader.Open(full, format, zipEntry: null);
        return Inspect(reader, full, new FileInfo(full).Length, format);
    }

    /// <summary>Inspects an open image (the stream-based path the tests use).</summary>
    internal static FlashImageInfo Inspect(Stream file, string path, ImageFormat format)
    {
        var fileSize = file.Length;
        using var reader = ImageReader.Open(file, format, zipEntry: null);
        return Inspect(reader, path, fileSize, format);
    }

    private static FlashImageInfo Inspect(ImageReader reader, string path, long fileSize, ImageFormat format)
    {
        var header = new byte[HeaderBytes];
        var n = reader.Read(header);
        if (n == 0 || reader.Length == 0)
        {
            throw new ImageException(ImageError.Empty, "The image is empty.");
        }

        return new FlashImageInfo(path, fileSize, format, reader.ZipEntry, reader.Length, Detect(header.AsSpan(0, n)));
    }

    /// <summary>Recognises ISO 9660 / UDF, MBR and GPT in the first bytes of an image.</summary>
    public static ImageContent Detect(ReadOnlySpan<byte> header) => new(IsOptical(header), HasMbr(header), HasGpt(header));

    internal static bool IsOptical(ReadOnlySpan<byte> h)
    {
        if (h.Length < IsoDescriptorOffset + 5)
        {
            return false;
        }

        var id = h.Slice(IsoDescriptorOffset, 5);
        return id.SequenceEqual("CD001"u8) || id.SequenceEqual("BEA01"u8) || id.SequenceEqual("NSR02"u8) || id.SequenceEqual("NSR03"u8);
    }

    /// <summary>Boot signature plus at least one plausible partition entry (status 0x00/0x80, non-zero type and length).</summary>
    internal static bool HasMbr(ReadOnlySpan<byte> h)
    {
        if (h.Length < 512 || h[510] != 0x55 || h[511] != 0xAA)
        {
            return false;
        }

        for (var i = 0; i < 4; i++)
        {
            var e = h.Slice(446 + (16 * i), 16);
            if (e[0] is 0x00 or 0x80 && e[4] != 0 && BinaryPrimitives.ReadUInt32LittleEndian(e[12..]) != 0)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool HasGpt(ReadOnlySpan<byte> h) =>
        (h.Length >= 520 && h.Slice(512, 8).SequenceEqual("EFI PART"u8))
        || (h.Length >= 4104 && h.Slice(4096, 8).SequenceEqual("EFI PART"u8));
}
