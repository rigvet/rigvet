using System.Security.Cryptography;
using System.Text.Json;
using Rigvet.Core.Flash;
using Rigvet.Core.Models;
using Rigvet.Core.Safety;

namespace Rigvet.Core.Tests.Flash;

public sealed class FlashChecksTests
{
    private static readonly DiskIdentity Target = new(2, "SN1", 16_000_000_000, "Stick");

    private static FlashPayload Payload(string path = @"D:\images\os.img", ImageFormat format = ImageFormat.Raw, string? entry = null, long? size = 1000) =>
        new(Target, false, path, format, entry, size);

    private static DiskInfo Disk(params string?[] letters) =>
        new(2, "Stick", "SN1", null, 16_000_000_000, DiskBusType.Usb, DiskMediaType.Unknown, "MBR", false, false, true, false, false, "Healthy",
            [.. letters.Select(l => new VolumeInfo(l, "STICK", "FAT32", 1, 1, "Healthy"))]);

    [Fact]
    public void Valid_payloads_pass()
    {
        Assert.Null(FlashChecks.Validate(Payload()));
        Assert.Null(FlashChecks.Validate(Payload(@"D:\x.img.gz", ImageFormat.Gzip, size: null)));
        Assert.Null(FlashChecks.Validate(Payload(@"D:\x.zip", ImageFormat.Zip, "a/x.img")));
        Assert.Null(FlashChecks.Validate(Payload(@"\\server\share\x.iso")));
    }

    [Theory]
    [InlineData("os.img")]
    [InlineData(@"images\os.img")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"\\?\C:\os.img")]
    [InlineData(@"C:\os.exe")]
    [InlineData("")]
    public void Bad_paths_are_refused(string path) => Assert.NotNull(FlashChecks.Validate(Payload(path)));

    [Fact]
    public void Inconsistent_payloads_are_refused()
    {
        Assert.NotNull(FlashChecks.Validate(null));
        Assert.NotNull(FlashChecks.Validate(Payload(format: ImageFormat.Gzip)));                       // .img named as gzip
        Assert.NotNull(FlashChecks.Validate(Payload(@"D:\x.img.gz", ImageFormat.Gzip, size: 100)));    // gzip size is never known
        Assert.NotNull(FlashChecks.Validate(Payload(@"D:\x.zip", ImageFormat.Zip, entry: null)));      // zip needs an entry
        Assert.NotNull(FlashChecks.Validate(Payload(entry: "x.img")));                                  // raw has none
        Assert.NotNull(FlashChecks.Validate(Payload(size: 0)));
        Assert.NotNull(FlashChecks.Validate(Payload(size: null)));
        Assert.NotNull(FlashChecks.Validate(Payload(format: (ImageFormat)42)));
        Assert.NotNull(FlashChecks.Validate(Payload() with { Target = Target with { Number = -1 } }));
        Assert.NotNull(FlashChecks.Validate(Payload() with { Target = Target with { SizeBytes = 0 } }));
    }

    [Fact]
    public void Payload_and_result_round_trip_as_camel_case_json_with_string_enums()
    {
        var p = Payload(@"D:\x.zip", ImageFormat.Zip, "x.img");
        var json = JsonSerializer.SerializeToElement(p, FlashJsonContext.Default.FlashPayload);
        Assert.Equal("Zip", json.GetProperty("format").GetString());
        Assert.Equal(2, json.GetProperty("target").GetProperty("number").GetInt32());
        Assert.Equal(p, json.Deserialize(FlashJsonContext.Default.FlashPayload));

        var r = new FlashResult(10, 10, "aa", "aa", true, 1.5, false);
        Assert.Equal(r, JsonSerializer.SerializeToElement(r, FlashJsonContext.Default.FlashResult).Deserialize(FlashJsonContext.Default.FlashResult));
    }

    [Fact]
    public void Size_check_allows_unknown_and_equal_sizes()
    {
        Assert.True(FlashChecks.Fits(null, 1000));
        Assert.True(FlashChecks.Fits(1000, 1000));
        Assert.False(FlashChecks.Fits(1001, 1000));
    }

    [Fact]
    public void Image_on_a_volume_of_the_target_is_detected_by_letter()
    {
        Assert.True(FlashChecks.IsOnDisk(@"E:\os.img", Disk("E")));
        Assert.True(FlashChecks.IsOnDisk(@"e:\dir\os.img", Disk("E:")));
        Assert.False(FlashChecks.IsOnDisk(@"D:\os.img", Disk("E", null)));
        Assert.False(FlashChecks.IsOnDisk(@"\\server\share\os.img", Disk("E")));
        Assert.False(FlashChecks.IsOnDisk(@"C:\os.img", Disk()));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("  0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  ubuntu.iso", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef *ubuntu.iso", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("SHA256 (x.img) = 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("0123456789abcdef", null)]
    [InlineData("zz23456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", null)]
    [InlineData("", null)]
    public void Expected_sha256_is_normalized(string input, string? expected) => Assert.Equal(expected, FileHash.NormalizeSha256(input));

    [Fact]
    public async Task File_hash_matches_sha256()
    {
        var data = TestImages.Make(3 * 1024 * 1024 + 17);
        var reports = new List<double>();
        var hash = await FileHash.Sha256Async(new MemoryStream(data), new SyncProgress(reports), TestContext.Current.CancellationToken);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)), hash);
        Assert.Equal(1, reports[^1], 6);
    }

    private sealed class SyncProgress(List<double> list) : IProgress<double>
    {
        public void Report(double value) => list.Add(value);
    }
}
