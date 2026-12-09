using System.Text.Json;
using Rigvet.Core.Flash;
using Rigvet.Core.Helper;
using Rigvet.Core.Safety;
using Rigvet.Platform.Windows.Flash;

namespace Rigvet.Platform.Windows.Tests.Sandbox;

/// <summary>
/// The handler's refusals that happen before any disk is touched (bad payloads, missing or odd image files).
/// These run everywhere; the writing paths are in <see cref="FlashSandboxTests"/>.
/// </summary>
public sealed class FlashHandlerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rigvet-flash-tests", Guid.NewGuid().ToString("N"));

    public FlashHandlerTests() => Directory.CreateDirectory(_dir);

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

    private Task<JsonElement?> Run(JsonElement? payload) =>
        new FlashImageHandler(new AuditLog(AuditPath)).HandleAsync(new HelperRequest("t", HelperCommands.FlashImage, payload),
            new FlashTestReporter(), TestContext.Current.CancellationToken);

    private static JsonElement Payload(string path, ImageFormat format = ImageFormat.Raw, long? size = 1000) =>
        JsonSerializer.SerializeToElement(new FlashPayload(new DiskIdentity(99, "SN", 16_000_000_000, "Stick"), false, path, format, null, size),
            FlashJsonContext.Default.FlashPayload);

    [Fact]
    public async Task Malformed_or_missing_payloads_are_refused_and_audited()
    {
        await Assert.ThrowsAsync<HelperCommandException>(() => Run(null));
        await Assert.ThrowsAsync<HelperCommandException>(() => Run(JsonDocument.Parse("""{"target":5}""").RootElement));
        await Assert.ThrowsAsync<HelperCommandException>(() => Run(Payload(@"\\.\PhysicalDrive0")));
        await Assert.ThrowsAsync<HelperCommandException>(() => Run(Payload("relative.img")));
        Assert.Contains("\"result\":\"refused\"", await File.ReadAllTextAsync(AuditPath, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_files_and_folders_are_refused_before_any_disk_is_touched()
    {
        var missing = await Assert.ThrowsAsync<HelperCommandException>(() => Run(Payload(Path.Combine(_dir, "nope.img"))));
        Assert.Contains("not found", missing.Message, StringComparison.Ordinal);

        var folder = Path.Combine(_dir, "folder.img");
        Directory.CreateDirectory(folder);
        var dir = await Assert.ThrowsAsync<HelperCommandException>(() => Run(Payload(folder)));
        Assert.Contains("not a file", dir.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"\\?\Volume{0e5a3b1c-1111-2222-3333-444455556666}\", "volume{0e5a3b1c-1111-2222-3333-444455556666}")]
    [InlineData(@"\\.\Volume{0E5A3B1C-1111-2222-3333-444455556666}", "volume{0e5a3b1c-1111-2222-3333-444455556666}")]
    [InlineData(@"C:\", null)]
    [InlineData(null, null)]
    public void Volume_ids_compare_across_path_forms(string? path, string? expected) =>
        Assert.Equal(expected, ImageLocation.VolumeId(path));

    [Fact]
    public void A_local_file_has_a_volume_guid()
    {
        var file = Path.Combine(_dir, "x.img");
        File.WriteAllBytes(file, new byte[16]);
        Assert.StartsWith("volume{", ImageLocation.VolumeOf(file), StringComparison.Ordinal);
    }
}
