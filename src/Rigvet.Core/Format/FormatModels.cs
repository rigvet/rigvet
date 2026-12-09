using System.Text.Json.Serialization;
using Rigvet.Core.Safety;

namespace Rigvet.Core.Format;

public enum FormatFileSystem
{
    Fat32,
    ExFat,
    Ntfs,
}

public enum PartitionScheme
{
    /// <summary>One primary partition; most compatible (cameras, TVs, car radios, BIOS boot). Up to 2 TiB with 512-byte sectors.</summary>
    Mbr,

    /// <summary>Protective MBR + GPT; needed above 2 TiB, preferred by UEFI.</summary>
    Gpt,
}

/// <summary>Payload of <see cref="Helper.HelperCommands.FormatDisk"/>: erase the whole disk and create one partition.</summary>
/// <param name="Target">The disk the user confirmed (number + serial + size + model); the helper re-checks it.</param>
/// <param name="Advanced">The user turned on the advanced toggle (internal disks, disks over 2 TiB).</param>
/// <param name="Label">Volume label, already normalized (<see cref="FormatRules.NormalizeLabel"/>); may be empty.</param>
/// <param name="Full">Full format: zero-fill the whole disk first (<see cref="FullFormat"/>). False (quick) when missing.</param>
public sealed record FormatRequest(DiskIdentity Target, bool Advanced, FormatFileSystem FileSystem, PartitionScheme Scheme, string Label,
    bool Full = false);

/// <summary>What the helper did (or, in a dry run, would do).</summary>
/// <param name="CustomFat32">FAT32 above 32 GiB, written by Rigvet because Windows refuses to.</param>
/// <param name="DriveLetter">"E" if Windows assigned one; null if unknown or in a dry run.</param>
public sealed record FormatResult(
    FormatFileSystem FileSystem,
    PartitionScheme Scheme,
    string Label,
    long PartitionOffset,
    long PartitionBytes,
    bool CustomFat32,
    string? DriveLetter,
    bool DryRun);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(FormatRequest))]
[JsonSerializable(typeof(FormatResult))]
public sealed partial class FormatJsonContext : JsonSerializerContext;
