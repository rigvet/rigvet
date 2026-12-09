using System.Security.Cryptography;
using Rigvet.Core.Flash;

namespace Rigvet.Core.Tests.Flash;

public sealed class FlashEngineTests
{
    private const int Sector = 512;

    /// <summary>A fixed-size "disk" that only accepts whole-sector reads and writes, like a raw device handle.</summary>
    private sealed class SectorDisk : MemoryStream
    {
        private readonly int sector;

        public SectorDisk(long size, int sector) : base(new byte[size], 0, (int)size, writable: true, publiclyVisible: true) => this.sector = sector;

        public override void Write(byte[] buffer, int offset, int count)
        {
            Assert.True(count % sector == 0 && Position % sector == 0, "unaligned write");
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Assert.True(buffer.Length % sector == 0 && Position % sector == 0, "unaligned write");
            base.Write(buffer);
        }

        public override int Read(Span<byte> buffer)
        {
            Assert.True(buffer.Length % sector == 0 && Position % sector == 0, "unaligned read");
            return base.Read(buffer);
        }
    }

    private static ImageReader Reader(byte[] file, ImageFormat format, string? entry = null) =>
        ImageReader.Open(new MemoryStream(file), format, entry);

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    [Fact]
    public void Writes_pads_the_last_sector_and_reads_back_the_same_hash()
    {
        var image = TestImages.Make((FlashEngine.BufferSize / 4) + 1234, mbr: true);
        using var disk = new SectorDisk(8L * 1024 * 1024, Sector);
        new Random(7).NextBytes(disk.GetBuffer());
        var buffer = new byte[64 * 1024];
        var progress = new List<FlashProgress>();

        using var reader = Reader(image, ImageFormat.Raw);
        var written = FlashEngine.Write(reader, disk, disk.Length, Sector, buffer, progress.Add, TestContext.Current.CancellationToken);

        Assert.Equal(image.Length, written.Bytes);
        Assert.Equal(Sha(image), written.Sha256);
        var raw = disk.GetBuffer();
        Assert.Equal(image, raw[..image.Length]);
        var padEnd = (int)FlashEngine.AlignUp(image.Length, Sector);
        Assert.All(raw[image.Length..padEnd], b => Assert.Equal(0, b));
        Assert.Equal(1, progress[^1].Fraction, 3);
        Assert.Equal(FlashPhase.Write, progress[^1].Phase);

        var readBack = FlashEngine.ReadBack(disk, written.Bytes, Sector, buffer, null, TestContext.Current.CancellationToken);
        Assert.Equal(written.Sha256, readBack);
    }

    [Fact]
    public void Read_back_detects_a_changed_byte()
    {
        var image = TestImages.Make(10_000);
        using var disk = new SectorDisk(1024 * 1024, Sector);
        var buffer = new byte[4096];
        using var reader = Reader(image, ImageFormat.Raw);
        var written = FlashEngine.Write(reader, disk, disk.Length, Sector, buffer, null, TestContext.Current.CancellationToken);
        disk.GetBuffer()[9_999] ^= 0xFF;
        Assert.NotEqual(written.Sha256, FlashEngine.ReadBack(disk, written.Bytes, Sector, buffer, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Gzip_and_zip_images_are_decompressed_while_writing()
    {
        var image = TestImages.Make(300_000, gpt: true, seed: 3);
        var buffer = new byte[64 * 1024];
        foreach (var (file, format) in new[] { (TestImages.Gzip(image), ImageFormat.Gzip), (TestImages.Zip(("x.img", image)), ImageFormat.Zip) })
        {
            using var disk = new SectorDisk(1024 * 1024, Sector);
            using var reader = Reader(file, format);
            var written = FlashEngine.Write(reader, disk, disk.Length, Sector, buffer, null, TestContext.Current.CancellationToken);
            Assert.Equal(image.Length, written.Bytes);
            Assert.Equal(Sha(image), written.Sha256);
            Assert.Equal(image, disk.GetBuffer()[..image.Length]);
        }
    }

    [Fact]
    public void An_image_larger_than_the_disk_fails()
    {
        var image = TestImages.Make(20_000);
        using var disk = new SectorDisk(16 * 1024, Sector);
        using var reader = Reader(TestImages.Gzip(image), ImageFormat.Gzip);
        Assert.Throws<FlashException>(() =>
            FlashEngine.Write(reader, disk, disk.Length, Sector, new byte[4096], null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Write_stops_when_cancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var disk = new SectorDisk(64 * 1024, Sector);
        using var reader = Reader(TestImages.Make(8192), ImageFormat.Raw);
        Assert.Throws<OperationCanceledException>(() => FlashEngine.Write(reader, disk, disk.Length, Sector, new byte[4096], null, cts.Token));
    }

    [Fact]
    public void Tail_wipe_zeroes_the_last_mebibyte_unless_the_image_covers_it()
    {
        const long size = 3L * 1024 * 1024;
        using var disk = new SectorDisk(size, Sector);
        Array.Fill(disk.GetBuffer(), (byte)0xAB);
        var wiped = FlashEngine.WipeTail(disk, size, Sector, 1000, new byte[64 * 1024], TestContext.Current.CancellationToken);
        Assert.Equal(FlashEngine.TailWipeBytes, wiped);
        var raw = disk.GetBuffer();
        Assert.All(raw[(int)(size - FlashEngine.TailWipeBytes)..], b => Assert.Equal(0, b));
        Assert.Equal(0xAB, raw[(int)(size - FlashEngine.TailWipeBytes) - 1]);

        Assert.Null(FlashEngine.TailWipeStart(size, Sector, size));
        Assert.Equal(size - FlashEngine.TailWipeBytes, FlashEngine.TailWipeStart(size, Sector, null));
        Assert.Equal(0, FlashEngine.TailWipeStart(4096, Sector, 100));
    }

    [Fact]
    public void Dry_run_hash_reads_the_whole_image()
    {
        var image = TestImages.Make(200_000, seed: 9);
        using var reader = Reader(TestImages.Gzip(image), ImageFormat.Gzip);
        var result = FlashEngine.Hash(reader, new byte[16 * 1024], null, TestContext.Current.CancellationToken);
        Assert.Equal(image.Length, result.Bytes);
        Assert.Equal(Sha(image), result.Sha256);
    }

    [Fact]
    public void Damaged_gzip_is_reported_as_an_image_error()
    {
        var gz = TestImages.Gzip(TestImages.Make(200_000, seed: 5));
        for (var i = 20; i < gz.Length - 20; i += 7)
        {
            gz[i] ^= 0x5A;
        }

        using var reader = Reader(gz, ImageFormat.Gzip);
        var ex = Assert.Throws<ImageException>(() => FlashEngine.Hash(reader, new byte[16 * 1024], null, TestContext.Current.CancellationToken));
        Assert.Equal(ImageError.Corrupt, ex.Code);
    }

    [Fact]
    public void Progress_round_trips_through_its_wire_text()
    {
        var p = new FlashProgress(FlashPhase.Verify, 123_456_789, 987_654_321, 25_300_000, 0.125);
        var back = FlashProgress.FromWire(p.ToWire());
        Assert.Equal(p, back);
        Assert.Equal(0.5625, back!.Overall, 6);
        Assert.Null(FlashProgress.FromWire(new FlashProgress(FlashPhase.Write, 1, null, 0, 0).ToWire())!.Total);
        Assert.Null(FlashProgress.FromWire("Locked and dismounted volume."));
        Assert.Null(FlashProgress.FromWire("flash:Nope:1:2:3:4"));
    }
}
