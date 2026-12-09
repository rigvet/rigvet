using System.Text.Json;
using Rigvet.Core.Format;
using Rigvet.Core.Safety;

namespace Rigvet.Core.Tests.Format;

public sealed class FormatRulesTests
{
    private const long Gb = 1_000_000_000;

    private static readonly DiskIdentity Disk = new(3, "4C530001", 61_530_439_680, "SanDisk Ultra");

    private static FormatRequest Request(FormatFileSystem fs = FormatFileSystem.ExFat, string label = "STICK",
        PartitionScheme scheme = PartitionScheme.Mbr) => new(Disk, false, fs, scheme, label);

    [Theory]
    [InlineData(8 * Gb, FormatFileSystem.Fat32)]
    [InlineData(32 * Gb, FormatFileSystem.Fat32)] // a "32 GB" stick is below 32 GiB
    [InlineData(34_359_738_368, FormatFileSystem.Fat32)]
    [InlineData(34_359_738_369, FormatFileSystem.ExFat)]
    [InlineData(64 * Gb, FormatFileSystem.ExFat)]
    public void Default_file_system_by_size(long size, FormatFileSystem expected) =>
        Assert.Equal(expected, FormatRules.DefaultFileSystem(size));

    [Fact]
    public void Default_scheme_is_mbr_unless_too_big() =>
        Assert.Equal((PartitionScheme.Mbr, PartitionScheme.Gpt),
            (FormatRules.DefaultScheme(2_000_398_934_016), FormatRules.DefaultScheme(3_000_592_982_016)));

    [Theory]
    [InlineData(FormatFileSystem.Fat32, "", null)]
    [InlineData(FormatFileSystem.Fat32, "MY STICK 01", null)]
    [InlineData(FormatFileSystem.Fat32, "MY STICK 012", LabelProblem.TooLong)]
    [InlineData(FormatFileSystem.Fat32, "Stick", LabelProblem.Lowercase)]
    [InlineData(FormatFileSystem.Fat32, "A.B", LabelProblem.InvalidCharacter)]
    [InlineData(FormatFileSystem.Fat32, "A+B", LabelProblem.InvalidCharacter)]
    [InlineData(FormatFileSystem.Fat32, "A[B]", LabelProblem.InvalidCharacter)]
    [InlineData(FormatFileSystem.Fat32, "ÄPFEL", LabelProblem.InvalidCharacter)]
    [InlineData(FormatFileSystem.Fat32, " LEAD", LabelProblem.InvalidCharacter)]
    [InlineData(FormatFileSystem.ExFat, "Camera Card 123", null)]
    [InlineData(FormatFileSystem.ExFat, "Camera Card 1234", LabelProblem.TooLong)]
    [InlineData(FormatFileSystem.ExFat, "Флешка.данные", null)]
    [InlineData(FormatFileSystem.ExFat, "a/b", LabelProblem.InvalidCharacter)]
    [InlineData(FormatFileSystem.Ntfs, "Backup drive for photos, 2026!!", null)]
    [InlineData(FormatFileSystem.Ntfs, "Backup drive for photos, 2026!!!!", LabelProblem.TooLong)]
    [InlineData(FormatFileSystem.Ntfs, "tab\there", LabelProblem.InvalidCharacter)]
    public void Label_rules_per_file_system(FormatFileSystem fs, string label, LabelProblem? expected) =>
        Assert.Equal(expected, FormatRules.CheckLabel(fs, label));

    [Fact]
    public void Fat32_labels_are_normalized_to_upper_case()
    {
        Assert.Equal("MY STICK", FormatRules.NormalizeLabel(FormatFileSystem.Fat32, "  my stick "));
        Assert.Equal("My Stick", FormatRules.NormalizeLabel(FormatFileSystem.ExFat, " My Stick"));
        Assert.Null(FormatRules.CheckLabel(FormatFileSystem.Fat32, FormatRules.NormalizeLabel(FormatFileSystem.Fat32, "photos 2026")));
    }

    [Fact]
    public void Custom_fat32_only_above_32_GiB() =>
        Assert.Equal((false, true, false),
            (FormatRules.UsesCustomFat32(FormatFileSystem.Fat32, 32L << 30),
             FormatRules.UsesCustomFat32(FormatFileSystem.Fat32, (32L << 30) + 512),
             FormatRules.UsesCustomFat32(FormatFileSystem.ExFat, 64L << 30)));

    [Fact]
    public void Valid_request_passes() => Assert.Null(FormatRules.Validate(Request()));

    [Fact]
    public void Bad_requests_are_refused()
    {
        Assert.NotNull(FormatRules.Validate(null));
        Assert.NotNull(FormatRules.Validate(Request() with { Target = null! }));
        Assert.NotNull(FormatRules.Validate(Request() with { Target = Disk with { Number = -1 } }));
        Assert.NotNull(FormatRules.Validate(Request() with { Target = Disk with { SizeBytes = 0 } }));
        Assert.NotNull(FormatRules.Validate(Request() with { FileSystem = (FormatFileSystem)7 }));
        Assert.NotNull(FormatRules.Validate(Request() with { Scheme = (PartitionScheme)9 }));
        Assert.NotNull(FormatRules.Validate(Request() with { Label = null! }));
        Assert.Contains("11", FormatRules.Validate(Request(FormatFileSystem.Fat32, "TOO LONG LABEL")), StringComparison.Ordinal);
        Assert.NotNull(FormatRules.Validate(Request(FormatFileSystem.Fat32, "lower")));
        Assert.NotNull(FormatRules.Validate(Request(FormatFileSystem.Ntfs, "a|b")));
    }

    [Fact]
    public void Payload_round_trips_with_string_enums()
    {
        var request = Request(FormatFileSystem.Fat32, "PHOTOS", PartitionScheme.Gpt) with { Advanced = true };
        var element = JsonSerializer.SerializeToElement(request, FormatJsonContext.Default.FormatRequest);
        Assert.Equal("Fat32", element.GetProperty("fileSystem").GetString());
        Assert.Equal("Gpt", element.GetProperty("scheme").GetString());
        Assert.Equal(3, element.GetProperty("target").GetProperty("number").GetInt32());
        Assert.Equal(request, element.Deserialize(FormatJsonContext.Default.FormatRequest));

        var result = new FormatResult(FormatFileSystem.ExFat, PartitionScheme.Mbr, "X", 1 << 20, 5, false, "E", true);
        Assert.Equal(result, JsonSerializer.SerializeToElement(result, FormatJsonContext.Default.FormatResult).Deserialize(FormatJsonContext.Default.FormatResult));
    }

    [Fact]
    public void Unknown_enum_names_fail_to_parse_and_numbers_fail_validation()
    {
        const string unknown = """{"target":{"number":3,"serialNumber":"X","sizeBytes":100000000,"model":"M"},"advanced":false,"fileSystem":"Ext4","scheme":"Mbr","label":""}""";
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize(unknown, FormatJsonContext.Default.FormatRequest));

        var numeric = unknown.Replace("\"Ext4\"", "42", StringComparison.Ordinal);
        var parsed = JsonSerializer.Deserialize(numeric, FormatJsonContext.Default.FormatRequest);
        Assert.NotNull(FormatRules.Validate(parsed));
    }
}
