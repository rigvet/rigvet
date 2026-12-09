using System.Text.Json;
using Rigvet.Core.Cleanup;
using Rigvet.Core.Helper;
using Rigvet.Core.Safety;
using Rigvet.Platform.Windows.Cleanup;

namespace Rigvet.Platform.Windows.Tests.Cleanup;

/// <summary>
/// Known-folder resolution on the real machine (read-only), and the elevated handler's re-validation run in-process (no
/// elevation) against temp folders through the platform's test-only folder override. Nothing outside the temp dirs is touched.
/// </summary>
public sealed class CleanupWindowsTests : IDisposable
{
    private readonly string _root;
    private readonly string _windows;
    private readonly string _programData;
    private readonly string _outside;
    private readonly AuditLog _audit;
    private readonly WindowsCleanupPlatform _platform;

    public CleanupWindowsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "rigvet-cleanup-win-tests", Guid.NewGuid().ToString("N"));
        _windows = Directory.CreateDirectory(Path.Combine(_root, "Windows")).FullName;
        _programData = Directory.CreateDirectory(Path.Combine(_root, "ProgramData")).FullName;
        _outside = Directory.CreateDirectory(Path.Combine(_root, "Outside")).FullName;
        _audit = new AuditLog(Path.Combine(_root, "audit.log"));
        _platform = new WindowsCleanupPlatform(new Dictionary<CleanupFolder, string>
        {
            [CleanupFolder.Windows] = _windows,
            [CleanupFolder.ProgramData] = _programData,
            [CleanupFolder.SystemDrive] = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))!,
        });
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static readonly DateTime Old = DateTime.UtcNow.AddDays(-3);

    private static string File(string path, DateTime? written = null, int bytes = 10)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, new byte[bytes]);
        if (written is { } w)
        {
            System.IO.File.SetLastWriteTimeUtc(path, w);
        }

        return path;
    }

    private CleanPathsHandler Handler() => new(_audit, _platform, null);

    private static HelperRequest Request(CleanPathsPayload payload, bool dryRun = false) =>
        new("1", HelperCommands.CleanPaths, JsonSerializer.SerializeToElement(payload, CleanupJsonContext.Default.CleanPathsPayload), dryRun);

    private static CleanupRunResult Result(JsonElement? e) => e!.Value.Deserialize(CleanupJsonContext.Default.CleanupRunResult)!;

    private string AuditText => System.IO.File.Exists(_audit.Path) ? System.IO.File.ReadAllText(_audit.Path) : "";

    [Fact]
    public void Real_known_folders_resolve()
    {
        var p = new WindowsCleanupPlatform();
        var windows = p.GetFolder(CleanupFolder.Windows);
        Assert.True(Directory.Exists(windows));
        Assert.True(Directory.Exists(p.GetFolder(CleanupFolder.LocalAppData)));
        Assert.True(Directory.Exists(p.GetFolder(CleanupFolder.ProgramData)));
        Assert.True(Directory.Exists(p.GetFolder(CleanupFolder.Temp)));
        Assert.Equal(Path.GetPathRoot(windows), p.GetFolder(CleanupFolder.SystemDrive));
        Assert.Contains(p.ProtectedFolders, f => string.Equals(f, windows, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(p.ProtectedFolders, f => string.Equals(f, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase));

        // Resolution only: nothing is scanned or deleted here.
        var temp = CleanupCatalog.ResolveRoots(CleanupCategory.UserTemp, p);
        Assert.Null(temp.Problem);
        Assert.Equal(CleanupPaths.NormalizeRoot(Path.GetTempPath()), Assert.Single(temp.Roots), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(CleanupProblem.SystemDrive, CleanupCatalog.ResolveRoots(CleanupCategory.MacLeftovers, p, Path.GetPathRoot(windows)).Problem);
    }

    [Fact]
    public void Drive_roots_are_only_plain_drive_letters()
    {
        var p = new WindowsCleanupPlatform();
        var system = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))!;
        Assert.Equal(system, p.NormalizeDriveRoot(system[..1].ToLowerInvariant()));
        Assert.Equal(system, p.NormalizeDriveRoot(system[..2]));
        Assert.Null(p.NormalizeDriveRoot(system + "Windows"));
        Assert.Null(p.NormalizeDriveRoot(@"\\server\share"));
        Assert.Null(p.NormalizeDriveRoot(@"\\.\C:"));
        Assert.Null(p.NormalizeDriveRoot("1:"));
        Assert.Null(p.NormalizeDriveRoot(""));
    }

    [Fact]
    public void Recycle_bin_can_be_queried()
    {
        // Read-only query; the real Recycle Bin is never emptied by a test.
        var info = new WindowsCleanupPlatform().QueryRecycleBin();
        Assert.NotNull(info);
        Assert.True(info.Bytes >= 0 && info.Items >= 0);
    }

    [Fact]
    public async Task Rescan_mode_deletes_only_old_items_of_the_admin_roots()
    {
        var old = File(Path.Combine(_windows, "Temp", "old.log"), Old);
        var fresh = File(Path.Combine(_windows, "Temp", "fresh.log"));
        var report = File(Path.Combine(_programData, "Microsoft", "Windows", "WER", "ReportQueue", "r1", "Report.wer"));
        var outside = File(Path.Combine(_outside, "keep.txt"), Old);
        var payload = new CleanPathsPayload(DateTimeOffset.UtcNow.AddSeconds(5),
            [new(CleanupCategory.WindowsTemp, null), new(CleanupCategory.ErrorReports, null)]);
        var reporter = new Reporter();

        var result = Result(await Handler().HandleAsync(Request(payload), reporter, CancellationToken.None));

        Assert.False(System.IO.File.Exists(old));
        Assert.True(System.IO.File.Exists(fresh));
        Assert.False(System.IO.File.Exists(report));
        Assert.True(System.IO.File.Exists(outside));
        Assert.Equal(2, result.Categories.Count);
        Assert.Contains("\"started\"", AuditText, StringComparison.Ordinal);
        Assert.Equal(2, AuditText.Split('\n').Count(l => l.Contains("\"ok\"", StringComparison.Ordinal)));
        Assert.NotEmpty(reporter.Logs);
    }

    [Fact]
    public async Task Listed_items_outside_the_roots_refuse_the_whole_request()
    {
        var inside = File(Path.Combine(_windows, "Temp", "a.log"), Old);
        var victim = File(Path.Combine(_outside, "precious.txt"), Old);
        CleanupItem Item(string p) => new(p, 10, System.IO.File.GetLastWriteTimeUtc(p).Ticks, CleanupItemKind.File);
        var payload = new CleanPathsPayload(DateTimeOffset.UtcNow, [new(CleanupCategory.WindowsTemp, [Item(inside), Item(victim)])]);

        await Assert.ThrowsAsync<HelperCommandException>(() => Handler().HandleAsync(Request(payload), new Reporter(), CancellationToken.None));

        Assert.True(System.IO.File.Exists(inside));
        Assert.True(System.IO.File.Exists(victim));
        Assert.Contains("\"refused\"", AuditText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Listed_items_only_the_list_is_deleted()
    {
        var listed = File(Path.Combine(_windows, "SoftwareDistribution", "Download", "a.cab"));
        var other = File(Path.Combine(_windows, "SoftwareDistribution", "Download", "b.cab"));
        var payload = new CleanPathsPayload(DateTimeOffset.UtcNow.AddSeconds(5),
            [new(CleanupCategory.WindowsUpdateCache, [new(listed, 10, System.IO.File.GetLastWriteTimeUtc(listed).Ticks, CleanupItemKind.File)])]);

        var r = Assert.Single(Result(await Handler().HandleAsync(Request(payload), new Reporter(), CancellationToken.None)).Categories);

        Assert.Equal(1, r.Deleted);
        Assert.False(System.IO.File.Exists(listed));
        Assert.True(System.IO.File.Exists(other));
    }

    [Theory]
    [InlineData(CleanupCategory.UserTemp)]
    [InlineData(CleanupCategory.RecycleBin)]
    [InlineData(CleanupCategory.MacLeftovers)]
    public async Task Non_admin_categories_are_refused(CleanupCategory id)
    {
        var payload = new CleanPathsPayload(DateTimeOffset.UtcNow, [new(id, null)]);
        await Assert.ThrowsAsync<HelperCommandException>(() => Handler().HandleAsync(Request(payload), new Reporter(), CancellationToken.None));
        Assert.Contains("\"refused\"", AuditText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Malformed_or_missing_payloads_are_refused()
    {
        var bad = new HelperRequest("1", HelperCommands.CleanPaths, JsonDocument.Parse("{\"cutoff\":42}").RootElement);
        await Assert.ThrowsAsync<HelperCommandException>(() => Handler().HandleAsync(bad, new Reporter(), CancellationToken.None));
        await Assert.ThrowsAsync<HelperCommandException>(() =>
            Handler().HandleAsync(new HelperRequest("1", HelperCommands.CleanPaths), new Reporter(), CancellationToken.None));
    }

    [Fact]
    public async Task Dry_run_reports_and_deletes_nothing()
    {
        var old = File(Path.Combine(_windows, "Temp", "old.log"), Old, 77);
        var payload = new CleanPathsPayload(DateTimeOffset.UtcNow.AddSeconds(5), [new(CleanupCategory.WindowsTemp, null)]);

        var result = Result(await Handler().HandleAsync(Request(payload, dryRun: true), new Reporter(), CancellationToken.None));

        Assert.True(result.DryRun);
        Assert.Equal(77, result.FreedBytes);
        Assert.True(System.IO.File.Exists(old));
        Assert.Contains("\"dryRun\":true", AuditText, StringComparison.Ordinal);
    }

    private sealed class Reporter : IHelperReporter
    {
        public List<string> Logs { get; } = [];

        public void Progress(double fraction, string? text = null)
        {
        }

        public void Log(string text) => Logs.Add(text);
    }
}
