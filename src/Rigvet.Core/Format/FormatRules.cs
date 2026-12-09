using System.Globalization;

namespace Rigvet.Core.Format;

public enum LabelProblem
{
    TooLong,
    InvalidCharacter,

    /// <summary>FAT32 labels are stored in upper case; <see cref="FormatRules.NormalizeLabel"/> fixes this.</summary>
    Lowercase,
}

/// <summary>Option defaults and validation shared by the Format page and the helper (which must not trust the page).</summary>
public static class FormatRules
{
    /// <summary>Windows refuses to create FAT32 volumes above this size (32 GiB); Rigvet writes those itself.</summary>
    public const long WindowsFat32LimitBytes = 32L * 1024 * 1024 * 1024;

    /// <summary>Characters FAT does not allow in a volume label (fatgen103 short-name rules, plus '.').</summary>
    private const string FatForbidden = "\"*+,./:;<=>?[\\]|";

    /// <summary>Characters Windows refuses in exFAT and NTFS labels.</summary>
    private const string OtherForbidden = "\"*/:<>?\\|";

    /// <summary>FAT32 up to 32 GiB (works everywhere), exFAT above.</summary>
    public static FormatFileSystem DefaultFileSystem(long diskBytes) =>
        diskBytes <= WindowsFat32LimitBytes ? FormatFileSystem.Fat32 : FormatFileSystem.ExFat;

    /// <summary>MBR unless the disk is too big for it.</summary>
    public static PartitionScheme DefaultScheme(long diskBytes) =>
        diskBytes / 512 > uint.MaxValue ? PartitionScheme.Gpt : PartitionScheme.Mbr;

    public static int MaxLabelLength(FormatFileSystem fileSystem) => fileSystem switch
    {
        FormatFileSystem.Fat32 => 11,
        FormatFileSystem.ExFat => 15,
        FormatFileSystem.Ntfs => 32,
        _ => 0,
    };

    /// <summary>Trims, and upper-cases for FAT32 (which stores labels in upper case).</summary>
    public static string NormalizeLabel(FormatFileSystem fileSystem, string? label)
    {
        var t = (label ?? "").Trim();
        return fileSystem == FormatFileSystem.Fat32 ? t.ToUpperInvariant() : t;
    }

    /// <returns>Null when the label is fine for <paramref name="fileSystem"/> (an empty label is fine).</returns>
    public static LabelProblem? CheckLabel(FormatFileSystem fileSystem, string? label)
    {
        label ??= "";
        if (label.Length > MaxLabelLength(fileSystem))
        {
            return LabelProblem.TooLong;
        }

        if (label.Length > 0 && (char.IsWhiteSpace(label[0]) || char.IsWhiteSpace(label[^1])))
        {
            return LabelProblem.InvalidCharacter;
        }

        foreach (var c in label)
        {
            if (char.IsControl(c) || char.IsSurrogate(c))
            {
                return LabelProblem.InvalidCharacter;
            }

            if (fileSystem == FormatFileSystem.Fat32)
            {
                // Stored in the OEM code page; plain ASCII is the only safe subset.
                if (c is < ' ' or > '~' || FatForbidden.Contains(c, StringComparison.Ordinal))
                {
                    return LabelProblem.InvalidCharacter;
                }

                if (char.IsLower(c))
                {
                    return LabelProblem.Lowercase;
                }
            }
            else if (OtherForbidden.Contains(c, StringComparison.Ordinal))
            {
                return LabelProblem.InvalidCharacter;
            }
        }

        return null;
    }

    /// <summary>FAT32 above 32 GiB is written by Rigvet; everything else is formatted by Windows.</summary>
    public static bool UsesCustomFat32(FormatFileSystem fileSystem, long partitionBytes) =>
        fileSystem == FormatFileSystem.Fat32 && partitionBytes > WindowsFat32LimitBytes;

    /// <summary>Checks every field of a payload from the app. Size-dependent limits are checked by <see cref="FormatPlanner"/>.</summary>
    /// <returns>Null if valid, otherwise an English message for the user.</returns>
    public static string? Validate(FormatRequest? request)
    {
        if (request is null)
        {
            return "The format request is empty.";
        }

        if (request.Target is not { } t || t.Number < 0 || t.Number > 4096 || t.SizeBytes <= 0 || t.Model is null)
        {
            return "The format request does not name a valid disk.";
        }

        if (!Enum.IsDefined(request.FileSystem))
        {
            return string.Create(CultureInfo.InvariantCulture, $"Unknown file system ({(int)request.FileSystem}).");
        }

        if (!Enum.IsDefined(request.Scheme))
        {
            return string.Create(CultureInfo.InvariantCulture, $"Unknown partition scheme ({(int)request.Scheme}).");
        }

        if (request.Label is null)
        {
            return "The volume label is missing.";
        }

        return CheckLabel(request.FileSystem, request.Label) switch
        {
            null => null,
            LabelProblem.TooLong => string.Create(CultureInfo.InvariantCulture,
                $"The label is longer than {MaxLabelLength(request.FileSystem)} characters, the limit for {Name(request.FileSystem)}."),
            LabelProblem.Lowercase => "FAT32 labels must be upper case.",
            _ => $"The label contains a character {Name(request.FileSystem)} does not allow.",
        };
    }

    /// <summary>Technical name, never translated.</summary>
    public static string Name(FormatFileSystem fileSystem) => fileSystem switch
    {
        FormatFileSystem.Fat32 => "FAT32",
        FormatFileSystem.ExFat => "exFAT",
        FormatFileSystem.Ntfs => "NTFS",
        _ => fileSystem.ToString(),
    };

    public static string Name(PartitionScheme scheme) => scheme == PartitionScheme.Gpt ? "GPT" : "MBR";
}
