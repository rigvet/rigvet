namespace Rigvet.Core.Flash;

/// <summary>How the image file is stored. Compressed images are decompressed on the fly while writing.</summary>
public enum ImageFormat
{
    /// <summary>.img, .iso, .raw, .bin, .dd: written as-is.</summary>
    Raw,

    /// <summary>.gz (GZipStream). The uncompressed size is not known in advance.</summary>
    Gzip,

    /// <summary>.zip with exactly one image entry (ZipArchive).</summary>
    Zip,
}

/// <summary>What the start of the (decompressed) image looks like.</summary>
/// <param name="IsOptical">ISO 9660 ("CD001") or UDF ("BEA01"/"NSR0x") volume descriptor at byte 0x8001.</param>
/// <param name="HasMbr">An MBR with the 0x55AA signature and at least one partition entry.</param>
/// <param name="HasGpt">A GPT header ("EFI PART") at LBA 1 (512- or 4096-byte sectors).</param>
public sealed record ImageContent(bool IsOptical, bool HasMbr, bool HasGpt)
{
    public bool HasPartitionTable => HasMbr || HasGpt;

    /// <summary>An ISO with a partition table too (isohybrid, most Linux ISOs): boots from USB when written raw.</summary>
    public bool IsHybridIso => IsOptical && HasPartitionTable;

    /// <summary>A plain ISO (most Windows installer ISOs): written raw it usually won't boot from USB.</summary>
    public bool IsPlainIso => IsOptical && !HasPartitionTable;
}

/// <summary>Something the user should know before writing; none of these block the write.</summary>
public enum ImageWarning
{
    /// <summary>ISO without MBR/GPT: won't boot from USB when written raw.</summary>
    PlainIso,

    /// <summary>Neither a partition table nor an ISO volume descriptor at the start.</summary>
    NoPartitionTable,

    /// <summary>gzip: the size is checked while writing.</summary>
    SizeUnknown,
}

/// <summary>An inspected image file.</summary>
/// <param name="Path">Full path of the file.</param>
/// <param name="FileSize">Size of the file itself (compressed size for .gz / .zip).</param>
/// <param name="ZipEntry">The image entry's full name inside a .zip.</param>
/// <param name="ImageSize">Bytes that will be written; null when unknown (gzip).</param>
public sealed record FlashImageInfo(string Path, long FileSize, ImageFormat Format, string? ZipEntry, long? ImageSize, ImageContent Content)
{
    public string FileName => System.IO.Path.GetFileName(Path);

    public IReadOnlyList<ImageWarning> Warnings
    {
        get
        {
            var list = new List<ImageWarning>();
            if (Content.IsPlainIso)
            {
                list.Add(ImageWarning.PlainIso);
            }
            else if (!Content.IsOptical && !Content.HasPartitionTable)
            {
                list.Add(ImageWarning.NoPartitionTable);
            }

            if (ImageSize is null)
            {
                list.Add(ImageWarning.SizeUnknown);
            }

            return list;
        }
    }
}

/// <summary>Why an image can't be used. The app shows a localized sentence per code; the helper uses the English message.</summary>
public enum ImageError
{
    UnsupportedType,
    UnsupportedCompression,
    NotGzip,
    NotZip,
    ZipNoImage,
    ZipSeveralImages,
    Corrupt,
    Empty,
}

/// <summary>The image can't be flashed; <see cref="Exception.Message"/> is English, <see cref="Code"/> is for localization.</summary>
public sealed class ImageException(ImageError code, string message, int count = 0) : Exception(message)
{
    public ImageError Code { get; } = code;

    /// <summary>Number of image entries, for <see cref="ImageError.ZipSeveralImages"/>.</summary>
    public int Count { get; } = count;
}

/// <summary>Writing or verifying failed for a reason the user should see (image larger than the drive, read-back short).</summary>
public sealed class FlashException(string message) : Exception(message);
