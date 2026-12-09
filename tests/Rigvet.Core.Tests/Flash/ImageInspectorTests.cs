using Rigvet.Core.Flash;

namespace Rigvet.Core.Tests.Flash;

public sealed class ImageInspectorTests
{
    private static FlashImageInfo Inspect(byte[] file, string name, ImageFormat format) =>
        ImageInspector.Inspect(new MemoryStream(file), @"C:\images\" + name, format);

    [Fact]
    public void Raw_image_with_mbr_reports_size_and_layout()
    {
        var info = Inspect(TestImages.Make(40_000, mbr: true), "disk.img", ImageFormat.Raw);
        Assert.Equal(40_000, info.ImageSize);
        Assert.Equal(40_000, info.FileSize);
        Assert.Equal("disk.img", info.FileName);
        Assert.True(info.Content.HasMbr);
        Assert.False(info.Content.HasGpt);
        Assert.False(info.Content.IsOptical);
        Assert.Empty(info.Warnings);
    }

    [Fact]
    public void Gpt_image_is_recognised_on_512_and_4096_byte_sectors()
    {
        Assert.True(Inspect(TestImages.Make(40_000, gpt: true), "disk.img", ImageFormat.Raw).Content.HasGpt);

        var fourK = TestImages.Make(40_000);
        "EFI PART"u8.CopyTo(fourK.AsSpan(4096));
        Assert.True(ImageInspector.Detect(fourK).HasGpt);
    }

    [Fact]
    public void Hybrid_iso_has_no_warning_but_plain_iso_does()
    {
        var hybrid = Inspect(TestImages.Make(40_000, mbr: true, iso: true), "linux.iso", ImageFormat.Raw);
        Assert.True(hybrid.Content.IsHybridIso);
        Assert.False(hybrid.Content.IsPlainIso);
        Assert.Empty(hybrid.Warnings);

        var plain = Inspect(TestImages.Make(40_000, iso: true), "windows.iso", ImageFormat.Raw);
        Assert.True(plain.Content.IsOptical);
        Assert.True(plain.Content.IsPlainIso);
        Assert.Equal([ImageWarning.PlainIso], plain.Warnings);
    }

    [Fact]
    public void Udf_only_iso_counts_as_optical()
    {
        var data = TestImages.Make(40_000);
        "BEA01"u8.CopyTo(data.AsSpan(0x8001));
        Assert.True(ImageInspector.Detect(data).IsPlainIso);
    }

    [Fact]
    public void Unknown_data_gets_a_warning()
    {
        var info = Inspect(TestImages.Make(4096), "blob.bin", ImageFormat.Raw);
        Assert.False(info.Content.HasPartitionTable);
        Assert.Equal([ImageWarning.NoPartitionTable], info.Warnings);
    }

    [Fact]
    public void Boot_signature_without_partition_entries_is_not_an_mbr()
    {
        var data = TestImages.Make(1024);
        data[510] = 0x55;
        data[511] = 0xAA;
        Assert.False(ImageInspector.Detect(data).HasMbr);
    }

    [Fact]
    public void Gzip_is_inspected_through_decompression_and_size_is_unknown()
    {
        var content = TestImages.Make(50_000, mbr: true, iso: true);
        var gz = TestImages.Gzip(content);
        var info = Inspect(gz, "linux.img.gz", ImageFormat.Gzip);
        Assert.Null(info.ImageSize);
        Assert.Equal(gz.Length, info.FileSize);
        Assert.True(info.Content.IsHybridIso);
        Assert.Equal([ImageWarning.SizeUnknown], info.Warnings);
    }

    [Fact]
    public void Gz_name_without_gzip_data_is_refused()
    {
        var ex = Assert.Throws<ImageException>(() => Inspect(TestImages.Make(1000), "fake.img.gz", ImageFormat.Gzip));
        Assert.Equal(ImageError.NotGzip, ex.Code);
    }

    [Fact]
    public void Zip_with_one_image_uses_that_entry()
    {
        var content = TestImages.Make(45_000, gpt: true);
        var zip = TestImages.Zip(("README.txt", "hello"u8.ToArray()), ("sub/os.img", content));
        var info = Inspect(zip, "os.zip", ImageFormat.Zip);
        Assert.Equal("sub/os.img", info.ZipEntry);
        Assert.Equal(45_000, info.ImageSize);
        Assert.Equal(zip.Length, info.FileSize);
        Assert.True(info.Content.HasGpt);
    }

    [Fact]
    public void Zip_with_several_or_no_images_is_refused()
    {
        var several = TestImages.Zip(("a.img", TestImages.Make(1000)), ("b.iso", TestImages.Make(1000)));
        var ex = Assert.Throws<ImageException>(() => Inspect(several, "two.zip", ImageFormat.Zip));
        Assert.Equal(ImageError.ZipSeveralImages, ex.Code);
        Assert.Equal(2, ex.Count);

        var none = TestImages.Zip(("readme.txt", TestImages.Make(1000)));
        Assert.Equal(ImageError.ZipNoImage, Assert.Throws<ImageException>(() => Inspect(none, "none.zip", ImageFormat.Zip)).Code);

        Assert.Equal(ImageError.NotZip, Assert.Throws<ImageException>(() => Inspect(TestImages.Make(1000), "bad.zip", ImageFormat.Zip)).Code);
    }

    [Fact]
    public void Empty_images_are_refused()
    {
        Assert.Equal(ImageError.Empty, Assert.Throws<ImageException>(() => Inspect([], "empty.img", ImageFormat.Raw)).Code);
        Assert.Equal(ImageError.Empty, Assert.Throws<ImageException>(() => Inspect(TestImages.Zip(("e.img", [])), "empty.zip", ImageFormat.Zip)).Code);
    }

    [Theory]
    [InlineData("a.img", ImageFormat.Raw)]
    [InlineData("a.ISO", ImageFormat.Raw)]
    [InlineData("a.raw", ImageFormat.Raw)]
    [InlineData("a.bin", ImageFormat.Raw)]
    [InlineData("a.dd", ImageFormat.Raw)]
    [InlineData("a.img.gz", ImageFormat.Gzip)]
    [InlineData("a.zip", ImageFormat.Zip)]
    public void Format_follows_the_extension(string name, ImageFormat expected) =>
        Assert.Equal(expected, ImageReader.FormatFromName(name));

    [Theory]
    [InlineData("a.img.xz", ImageError.UnsupportedCompression)]
    [InlineData("a.img.bz2", ImageError.UnsupportedCompression)]
    [InlineData("a.7z", ImageError.UnsupportedCompression)]
    [InlineData("a.exe", ImageError.UnsupportedType)]
    [InlineData("noextension", ImageError.UnsupportedType)]
    public void Unsupported_extensions_are_refused(string name, ImageError expected) =>
        Assert.Equal(expected, Assert.Throws<ImageException>(() => ImageReader.FormatFromName(name)).Code);

    [Fact]
    public void Inspect_reads_a_real_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rigvet-flash-{Guid.NewGuid():N}.img");
        File.WriteAllBytes(path, TestImages.Make(70_000, mbr: true));
        try
        {
            var info = ImageInspector.Inspect(path);
            Assert.Equal(path, info.Path);
            Assert.Equal(70_000, info.ImageSize);
            Assert.True(info.Content.HasMbr);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
