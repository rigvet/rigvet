using System.Text.Json;
using Rigvet.Core.Format;
using Rigvet.Core.Helper;
using Rigvet.Core.Safety;
using Rigvet.Platform.Windows.Format;

namespace Rigvet.Platform.Windows.Tests.Sandbox;

/// <summary>Collects what a handler reports, for tests that call it in-process.</summary>
internal sealed class FakeReporter : IHelperReporter
{
    private readonly Lock _gate = new();

    public List<string> Logs { get; } = [];
    public List<double> Fractions { get; } = [];

    public void Progress(double fraction, string? text = null)
    {
        lock (_gate)
        {
            Fractions.Add(fraction);
        }
    }

    public void Log(string text)
    {
        lock (_gate)
        {
            Logs.Add(text);
        }
    }
}

/// <summary>Payload validation of the format handler. Nothing here touches a disk.</summary>
public sealed class FormatHandlerTests : IDisposable
{
    private readonly string _auditPath = Path.Combine(Path.GetTempPath(), "rigvet-tests", $"audit-format-{Guid.NewGuid():N}.log");

    private static HelperRequest Request(JsonElement? payload, bool dryRun = false) => new("t1", HelperCommands.FormatDisk, payload, dryRun);

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static JsonElement Payload(FormatRequest r) => JsonSerializer.SerializeToElement(r, FormatJsonContext.Default.FormatRequest);

    private static readonly DiskIdentity Disk = new(9, "SN", 64_000_000_000, "Stick");

    [Fact]
    public void Handler_is_registered_for_format_disk()
    {
        var handler = new FormatDiskHandler(new AuditLog(_auditPath));
        Assert.Equal(HelperCommands.FormatDisk, handler.Command);
        Assert.Contains(Helper.HelperHandlers.Create(new AuditLog(_auditPath)), h => h is FormatDiskHandler);
    }

    [Fact]
    public void Valid_payload_parses()
    {
        var r = new FormatRequest(Disk, true, FormatFileSystem.Fat32, PartitionScheme.Gpt, "PHOTOS");
        Assert.Equal(r, FormatDiskHandler.ParsePayload(Request(Payload(r))));
    }

    [Fact]
    public void Bad_payloads_are_refused()
    {
        Assert.Throws<HelperCommandException>(() => FormatDiskHandler.ParsePayload(Request(null)));
        Assert.Throws<HelperCommandException>(() => FormatDiskHandler.ParsePayload(Request(Json("[1,2]"))));
        Assert.Throws<HelperCommandException>(() => FormatDiskHandler.ParsePayload(Request(Json(
            """{"target":{"number":9,"serialNumber":"SN","sizeBytes":64000000000,"model":"Stick"},"advanced":false,"fileSystem":"Btrfs","scheme":"Mbr","label":""}"""))));
        Assert.Throws<HelperCommandException>(() => FormatDiskHandler.ParsePayload(Request(Json(
            """{"target":{"number":9,"serialNumber":"SN","sizeBytes":64000000000,"model":"Stick"},"advanced":false,"fileSystem":5,"scheme":"Mbr","label":""}"""))));
        Assert.Throws<HelperCommandException>(() => FormatDiskHandler.ParsePayload(Request(Json(
            """{"advanced":false,"fileSystem":"Fat32","scheme":"Mbr","label":""}"""))));
        Assert.Throws<HelperCommandException>(() => FormatDiskHandler.ParsePayload(Request(Payload(
            new FormatRequest(Disk, false, FormatFileSystem.Fat32, PartitionScheme.Mbr, "lowercase")))));
        Assert.Throws<HelperCommandException>(() => FormatDiskHandler.ParsePayload(Request(Payload(
            new FormatRequest(Disk, false, FormatFileSystem.ExFat, PartitionScheme.Mbr, "much too long for exfat")))));
    }

    [Fact]
    public async Task Refused_payload_is_audited_and_touches_nothing()
    {
        var handler = new FormatDiskHandler(new AuditLog(_auditPath));
        await Assert.ThrowsAsync<HelperCommandException>(() =>
            handler.HandleAsync(Request(Json("{}")), new FakeReporter(), TestContext.Current.CancellationToken));
        var line = Assert.Single(File.ReadAllLines(_auditPath));
        Assert.Contains("\"action\":\"format\"", line, StringComparison.Ordinal);
        Assert.Contains("\"result\":\"refused\"", line, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        try
        {
            File.Delete(_auditPath);
        }
        catch (IOException)
        {
        }
    }
}
