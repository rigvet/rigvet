using System.Text.Json.Serialization;
using Rigvet.Core.Models;
using Rigvet.Core.Safety;

namespace Rigvet.Core.Flash;

/// <summary>App → helper payload of <see cref="Helper.HelperCommands.FlashImage"/>.</summary>
/// <param name="Target">The disk the user confirmed.</param>
/// <param name="Advanced">The user enabled the advanced toggle (internal / &gt;2 TB disks).</param>
/// <param name="ImagePath">Absolute path of the image file.</param>
/// <param name="ZipEntry">For <see cref="ImageFormat.Zip"/>: the image entry's full name.</param>
/// <param name="ExpectedSize">Image size the app inspected (null for gzip); the helper refuses if the file now differs.</param>
public sealed record FlashPayload(DiskIdentity Target, bool Advanced, string ImagePath, ImageFormat Format, string? ZipEntry, long? ExpectedSize);

/// <summary>Helper → app result.</summary>
/// <param name="ImageBytes">Size of the image (decompressed).</param>
/// <param name="BytesWritten">Image bytes written to the drive; 0 in a dry run.</param>
/// <param name="SourceSha256">SHA-256 of the image bytes, hashed while writing.</param>
/// <param name="ReadBackSha256">SHA-256 of the same number of bytes read back from the drive; null in a dry run.</param>
/// <param name="Match">The two hashes are equal (always false in a dry run, where nothing is read back).</param>
public sealed record FlashResult(long ImageBytes, long BytesWritten, string SourceSha256, string? ReadBackSha256, bool Match,
    double DurationSeconds, bool DryRun);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(FlashPayload))]
[JsonSerializable(typeof(FlashResult))]
public sealed partial class FlashJsonContext : JsonSerializerContext;

/// <summary>Checks shared by the app (to explain) and the helper (to refuse).</summary>
public static class FlashChecks
{
    private const int MaxPathLength = 32_767;

    /// <summary>The payload is well-formed; returns why not, or null. Does not touch the file system.</summary>
    public static string? Validate(FlashPayload? payload)
    {
        if (payload is null)
        {
            return "Missing flash request.";
        }

        if (payload.Target is not { Number: >= 0, SizeBytes: > 0 } || payload.Target.Model is null)
        {
            return "The flash request has no valid target disk.";
        }

        var path = payload.ImagePath;
        if (string.IsNullOrWhiteSpace(path) || path.Length > MaxPathLength || path.Contains('\0', StringComparison.Ordinal))
        {
            return "The image path is missing or invalid.";
        }

        if (path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal)
            || path.StartsWith("//./", StringComparison.Ordinal) || path.StartsWith("//?/", StringComparison.Ordinal))
        {
            return "Device paths can't be used as an image.";
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return "The image path must be absolute.";
        }

        if (!Enum.IsDefined(payload.Format))
        {
            return "Unknown image format.";
        }

        ImageFormat byName;
        try
        {
            byName = ImageReader.FormatFromName(path);
        }
        catch (ImageException ex)
        {
            return ex.Message;
        }

        if (byName != payload.Format)
        {
            return "The image format doesn't match the file name.";
        }

        if ((payload.Format == ImageFormat.Zip) != !string.IsNullOrEmpty(payload.ZipEntry)
            || payload.ZipEntry is { Length: > 1024 } || payload.ZipEntry?.Contains('\0', StringComparison.Ordinal) == true)
        {
            return "The ZIP entry name is missing or invalid.";
        }

        if (payload.Format == ImageFormat.Gzip ? payload.ExpectedSize is not null : payload.ExpectedSize is not > 0)
        {
            return "The expected image size is invalid.";
        }

        return null;
    }

    /// <summary>A known image size fits on the disk. Unknown (gzip) passes here and is checked while writing.</summary>
    public static bool Fits(long? imageSize, long diskSize) => imageSize is not { } s || s <= diskSize;

    /// <summary>
    /// The image file lives on one of the disk's lettered volumes. (The helper additionally compares volume GUIDs, which
    /// also catches folder mount points.)
    /// </summary>
    public static bool IsOnDisk(string imagePath, DiskInfo disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        if (DriveLetter(imagePath) is not { } letter)
        {
            return false;
        }

        return disk.Volumes.Any(v => DriveLetter(v.DriveLetter) == letter);
    }

    /// <summary>"E" from "E:\x.img", "e:", "E"; null for UNC or relative paths.</summary>
    internal static char? DriveLetter(string? path)
    {
        var t = path?.Trim();
        if (string.IsNullOrEmpty(t) || !char.IsAsciiLetter(t[0]))
        {
            return null;
        }

        return t.Length == 1 || t[1] == ':' ? char.ToUpperInvariant(t[0]) : null;
    }
}
