using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Rigvet.Core.Flash;
using Rigvet.Core.Helper;
using Rigvet.Core.Models;
using Rigvet.Core.Safety;
using Rigvet.Platform.Windows.Flash;

namespace Rigvet.Platform.Windows.Tests.Sandbox;

/// <summary>
/// Flash end to end against a VHDX (never a real disk): the handler runs in-process, writes, reads back and compares.
/// Skipped unless the disk sandbox is enabled (elevated + RIGVET_DISK_SANDBOX=1, as in CI).
/// </summary>
public sealed class FlashSandboxTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rigvet-flash-tests", Guid.NewGuid().ToString("N"));

    public FlashSandboxTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string AuditPath => Path.Combine(_dir, "audit.log");

    /// <summary>Random bytes without an MBR signature or partition entries, so Windows mounts nothing afterwards.</summary>
    private static byte[] Image(int size, int seed)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        data.AsSpan(446, 66).Clear();
        data.AsSpan(512, 8).Clear();
        return data;
    }

    private static async Task<DiskInfo> DiskOf(VirtualDisk vhd)
    {
        var report = await new WindowsPlatformBackend().Disks.GetAsync(TestContext.Current.CancellationToken);
        return Assert.Single(report.Data!.Disks, d => d.Number == vhd.Number);
    }

    private async Task<(FlashResult? Result, FlashTestReporter Reporter)> RunAsync(DiskInfo disk, string path, ImageFormat format,
        string? entry, long? size, bool dryRun = false)
    {
        var payload = new FlashPayload(DiskIdentity.From(disk), Advanced: true, path, format, entry, size);
        var request = new HelperRequest("test", HelperCommands.FlashImage,
            JsonSerializer.SerializeToElement(payload, FlashJsonContext.Default.FlashPayload), dryRun);
        var reporter = new FlashTestReporter();
        var json = await new FlashImageHandler(new AuditLog(AuditPath)).HandleAsync(request, reporter, TestContext.Current.CancellationToken);
        return (json?.Deserialize(FlashJsonContext.Default.FlashResult), reporter);
    }

    [Fact]
    public async Task Raw_image_is_written_and_verified()
    {
        VirtualDisk.RequireSandbox();
        using var vhd = VirtualDisk.Create(64, "fat32", "RIGVETRAW"); // a mounted volume: the handler must lock and dismount it
        var disk = await DiskOf(vhd);
        var image = Image((5 * 1024 * 1024) + 1234, seed: 11); // more than one 4 MiB buffer, partial last sector
        var path = Path.Combine(_dir, "test.img");
        await File.WriteAllBytesAsync(path, image, TestContext.Current.CancellationToken);

        var (result, reporter) = await RunAsync(disk, path, ImageFormat.Raw, null, image.Length);

        Assert.NotNull(result);
        Assert.True(result.Match);
        Assert.False(result.DryRun);
        Assert.Equal(image.Length, result.BytesWritten);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(image)), result.SourceSha256);
        Assert.Equal(result.SourceSha256, result.ReadBackSha256);
        Assert.Equal(image, vhd.ReadStart(image.Length));
        Assert.Contains(reporter.Progress, p => FlashProgress.FromWire(p.Text)?.Phase == FlashPhase.Verify);
        var audit = await File.ReadAllTextAsync(AuditPath, TestContext.Current.CancellationToken);
        Assert.Contains("\"result\":\"started\"", audit, StringComparison.Ordinal);
        Assert.Contains("\"result\":\"ok\"", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gzip_image_is_decompressed_written_and_verified()
    {
        VirtualDisk.RequireSandbox();
        using var vhd = VirtualDisk.Create(64, "fat32", "RIGVETGZ");
        var disk = await DiskOf(vhd);
        var image = Image((3 * 1024 * 1024) + 512, seed: 12);
        var path = Path.Combine(_dir, "test.img.gz");
        await using (var file = File.Create(path))
        await using (var gz = new GZipStream(file, CompressionLevel.Fastest))
        {
            await gz.WriteAsync(image, TestContext.Current.CancellationToken);
        }

        var (result, _) = await RunAsync(disk, path, ImageFormat.Gzip, null, null);

        Assert.NotNull(result);
        Assert.True(result.Match);
        Assert.Equal(image.Length, result.BytesWritten);
        Assert.Equal(image, vhd.ReadStart(image.Length));
    }

    [Fact]
    public async Task Dry_run_reads_the_image_but_writes_nothing()
    {
        VirtualDisk.RequireSandbox();
        using var vhd = VirtualDisk.Create(64, "fat32", "RIGVETDRY");
        var disk = await DiskOf(vhd);
        var before = vhd.ReadStart(64 * 1024);
        var image = Image(256 * 1024, seed: 13);
        var path = Path.Combine(_dir, "dry.img");
        await File.WriteAllBytesAsync(path, image, TestContext.Current.CancellationToken);

        var (result, _) = await RunAsync(disk, path, ImageFormat.Raw, null, image.Length, dryRun: true);

        Assert.NotNull(result);
        Assert.True(result.DryRun);
        Assert.Equal(0, result.BytesWritten);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(image)), result.SourceSha256);
        Assert.Equal(before, vhd.ReadStart(64 * 1024));
    }

    [Fact]
    public async Task Image_larger_than_the_disk_is_refused_before_writing()
    {
        VirtualDisk.RequireSandbox();
        using var vhd = VirtualDisk.Create(64, "fat32", "RIGVETBIG");
        var disk = await DiskOf(vhd);
        var before = vhd.ReadStart(4096);
        var path = Path.Combine(_dir, "big.img");
        await using (var f = File.Create(path))
        {
            f.SetLength(vhd.SizeBytes + (1024 * 1024));
        }

        var ex = await Assert.ThrowsAsync<HelperCommandException>(() => RunAsync(disk, path, ImageFormat.Raw, null, vhd.SizeBytes + (1024 * 1024)));
        Assert.Contains("larger than the disk", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, vhd.ReadStart(4096));
    }

    [Fact]
    public async Task Image_stored_on_the_target_disk_is_refused()
    {
        VirtualDisk.RequireSandbox();
        using var vhd = VirtualDisk.Create(64, "fat32", "RIGVETFLASH");
        var disk = await DiskOf(vhd);
        var letter = Assert.Single(disk.Volumes, v => !string.IsNullOrEmpty(v.DriveLetter)).DriveLetter!.TrimEnd(':');
        var path = $@"{letter}:\on-target.img";
        await File.WriteAllBytesAsync(path, Image(64 * 1024, seed: 14), TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<HelperCommandException>(() => RunAsync(disk, path, ImageFormat.Raw, null, 64 * 1024));
        Assert.Contains("on the disk you want to write to", ex.Message, StringComparison.Ordinal);
        Assert.Contains("\"result\":\"refused\"", await File.ReadAllTextAsync(AuditPath, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }
}
