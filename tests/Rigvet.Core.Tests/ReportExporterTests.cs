using System.Globalization;
using System.Resources;
using System.Text.Json;
using Rigvet.Core.Models;
using Rigvet.Core.Reports;
using Rigvet.Core.Serialization;
using Rigvet.Core.Tests.Fakes;

namespace Rigvet.Core.Tests;

public sealed class ReportExporterTests
{
    private static readonly FakeBackend Backend = new();

    [Fact]
    public void Wrap_FillsEnvelope()
    {
        var before = DateTimeOffset.Now.AddSeconds(-1);
        var env = ReportExporter.Wrap(ReportSchemas.Battery, SampleData.Battery(), Backend);

        Assert.Equal("battery", env.Schema);
        Assert.Equal(1, env.SchemaVersion);
        Assert.False(string.IsNullOrWhiteSpace(env.AppVersion));
        Assert.DoesNotContain('+', env.AppVersion);
        Assert.InRange(env.CapturedAt, before, DateTimeOffset.Now.AddSeconds(1));
        Assert.Equal("Windows", env.Os);
        Assert.Equal("10.0.26100", env.OsVersion);
        Assert.Equal(Environment.MachineName, env.MachineName);
    }

    [Fact]
    public void Json_IsCamelCase_WithStringEnums_AndRoundTrips()
    {
        var env = ReportExporter.Wrap(ReportSchemas.Smart, SampleData.Smart(), Backend);
        var json = ReportExporter.ToJson(env);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("smart", root.GetProperty("schema").GetString());
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.True(root.TryGetProperty("machineName", out _));
        var disk = root.GetProperty("data").GetProperty("disks")[1];
        Assert.Equal("Failing", disk.GetProperty("verdict").GetString());
        Assert.Equal("Smartctl", disk.GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.True, disk.GetProperty("attributes")[3].GetProperty("failingNow").ValueKind);
        Assert.Equal("NotAvailableThroughAdapter", root.GetProperty("data").GetProperty("disks")[3].GetProperty("verdict").GetString());
        Assert.Contains("\n  ", json, StringComparison.Ordinal); // indented

        var back = JsonSerializer.Deserialize(json, RigvetJsonContext.Default.ReportEnvelopeSmartReport);
        Assert.NotNull(back);
        Assert.Equal(env.Data.Disks.Count, back.Data.Disks.Count);
        Assert.Equal(env.Data.Disks[1].Verdict, back.Data.Disks[1].Verdict);
        Assert.Equal(env.Data.Disks[1].Attributes.Count, back.Data.Disks[1].Attributes.Count);
        Assert.Equal(env.CapturedAt, back.CapturedAt);
    }

    [Fact]
    public void Json_WritesNullsAndDerivedProperties()
    {
        var json = ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.UsbPorts, SampleData.Usb(), Backend));
        using var doc = JsonDocument.Parse(json);
        var devices = doc.RootElement.GetProperty("data").GetProperty("devices");
        Assert.Equal("High", devices[0].GetProperty("linkSpeed").GetString());
        Assert.Equal("SuperPlus", devices[0].GetProperty("maxSupportedSpeed").GetString());
        Assert.True(devices[0].GetProperty("isLinkSlowerThanDevice").GetBoolean());
        Assert.Equal(JsonValueKind.Null, devices[1].GetProperty("maxSupportedSpeed").ValueKind);
    }

    [Fact]
    public async Task FullReport_Json_HasSchemaKeyAndSections()
    {
        var report = await ReportExporter.CollectAsync(Backend, "9.9.9", TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(ReportExporter.ToJson(report));
        var root = doc.RootElement;

        Assert.Equal("system", root.GetProperty("schema").GetString());
        Assert.Equal("9.9.9", root.GetProperty("appVersion").GetString());
        Assert.Equal("Ok", root.GetProperty("battery").GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Array, root.GetProperty("netPorts").GetProperty("data").GetProperty("endpoints").ValueKind);
        Assert.Equal("schema", root.EnumerateObject().First().Name);
    }

    [Fact]
    public async Task CollectAsync_ThrowingProbe_BecomesErrorForThatSectionOnly()
    {
        var backend = new FakeBackend();
        backend.GpuProbe.Throws = new InvalidOperationException("WMI exploded");
        backend.BatteryProbe.Result = ProbeResult<BatteryReport>.Unavailable("No battery.");

        var report = await ReportExporter.CollectAsync(backend, "1.2.3", TestContext.Current.CancellationToken);

        Assert.Equal(ProbeStatus.Error, report.Gpu.Status);
        Assert.Equal("WMI exploded", report.Gpu.Message);
        Assert.Null(report.Gpu.Data);
        Assert.Equal(ProbeStatus.Unavailable, report.Battery.Status);
        Assert.True(report.Cpu.IsOk);
        Assert.True(report.Memory.IsOk);
        Assert.True(report.Disks.IsOk);
        Assert.True(report.Smart.IsOk);
        Assert.True(report.Usb.IsOk);
        Assert.True(report.NetPorts.IsOk);
        Assert.Equal("1.2.3", report.AppVersion);
        Assert.Equal("Windows", report.Os);
        Assert.Equal(1, backend.CpuProbe.Calls);

        var html = ReportExporter.ToHtml(report);
        Assert.Contains("WMI exploded", html, StringComparison.Ordinal);
        Assert.Contains("No battery.", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CollectAsync_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var backend = new FakeBackend();
        backend.CpuProbe.Throws = new OperationCanceledException(cts.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReportExporter.CollectAsync(backend, "1.0.0", cts.Token));
    }

    public static TheoryData<string> AllSingleHtml() => new(
        ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Battery, SampleData.Battery(), Backend)),
        ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Cpu, SampleData.Cpu(), Backend)),
        ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Gpu, SampleData.Gpu(), Backend)),
        ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Memory, SampleData.Memory(), Backend)),
        ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Disks, SampleData.Disks(), Backend)),
        ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Smart, SampleData.Smart(), Backend)),
        ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.UsbPorts, SampleData.Usb(), Backend)),
        ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.NetPorts, SampleData.NetPorts(), Backend)),
        ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.OsInfo, SampleData.OsInfo(), Backend)),
        ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Updates, SampleData.Updates(), Backend)),
        ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.DevTools, SampleData.DevTools(), Backend)),
        ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Battery, new BatteryReport([]), Backend)));

    [Theory]
    [MemberData(nameof(AllSingleHtml))]
    public void Html_IsSelfContained(string html)
    {
        AssertSelfContained(html, "Generated locally by Rigvet. This file was not uploaded anywhere.");
        Assert.Contains("prefers-color-scheme", html, StringComparison.Ordinal); // no options: follows the viewer's scheme
    }

    private static void AssertSelfContained(string html, string footer)
    {
        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http://", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<link", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@import", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("url(", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(footer, html, StringComparison.Ordinal);
        Assert.Contains(Environment.MachineName, html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FullHtml_IsSelfContained()
    {
        var html = ReportExporter.ToHtml(await ReportExporter.CollectAsync(Backend, "0.1.0", TestContext.Current.CancellationToken));
        Html_IsSelfContained(html);
        Assert.Contains("Drive health (SMART)", html, StringComparison.Ordinal);
        Assert.Contains("Health not available through this adapter", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_EncodesModelStrings()
    {
        var html = ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Disks, SampleData.Disks(), Backend));
        Assert.Contains("Generic &lt;USB&gt; &amp; Flash", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<USB>", html, StringComparison.Ordinal);

        var evil = new BatteryReport([new BatteryInfo("<script>alert(1)</script>", "A&B \"quoted\"", null, null, null, null, null, null, null, null)]);
        var html2 = ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Battery, evil, Backend));
        Assert.DoesNotContain("<script", html2, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html2, StringComparison.Ordinal);
        Assert.Contains("A&amp;B &quot;quoted&quot;", html2, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_ColoursVerdicts_AndHumanisesBytes()
    {
        var html = ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Smart, SampleData.Smart(), Backend));
        Assert.Contains("<span class=\"badge danger\">Failing</span>", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"badge ok\">Healthy</span>", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"badge warn\">Warning</span>", html, StringComparison.Ordinal);

        var disks = ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Disks, SampleData.Disks(), Backend));
        Assert.Contains("932 GB", disks, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(0L, "0 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(17_179_869_184L, "16 GB")]
    [InlineData(1_000_204_886_016L, "932 GB")]
    [InlineData(2_000_398_934_016L, "1.8 TB")]
    public void Bytes_AreHumanised(long? bytes, string? expected) =>
        Assert.Equal(expected, HtmlReportWriter.Bytes(bytes, CultureInfo.InvariantCulture));

    [Fact]
    public void Bytes_UseTheReportCulture()
    {
        Assert.Equal("1,8 TB", HtmlReportWriter.Bytes(2_000_398_934_016L, CultureInfo.GetCultureInfo("de-DE")));
        Assert.Equal("1,8 ТБ", HtmlReportWriter.Bytes(2_000_398_934_016L, CultureInfo.GetCultureInfo("ru-RU")));
    }

    [Theory]
    [InlineData(ReportTheme.Dark, "#0F0F0F", "#FFFFFF")]
    [InlineData(ReportTheme.Light, "#FFFFFF", "#000000")]
    public void Html_PinsTheAppTheme(ReportTheme theme, string background, string text)
    {
        var html = ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Battery, SampleData.Battery(), Backend),
            new HtmlReportOptions { Theme = theme });
        Assert.DoesNotContain("prefers-color-scheme", html, StringComparison.Ordinal);
        Assert.Contains(":root{--bg:" + background + ";--border:", html, StringComparison.Ordinal);
        Assert.Contains("--text:" + text + ";", html, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"color-scheme\" content=\"" + (theme == ReportTheme.Dark ? "dark" : "light") + "\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Html_UsesTheAppLanguage()
    {
        var de = new HtmlReportOptions { Theme = ReportTheme.Light, Culture = CultureInfo.GetCultureInfo("de-DE") };
        var html = ReportExporter.ToHtml(await ReportExporter.CollectAsync(Backend, "0.1.0", TestContext.Current.CancellationToken), de);
        AssertSelfContained(html, "Lokal von Rigvet erstellt. Diese Datei wurde nirgendwo hochgeladen.");
        Assert.Contains("<html lang=\"de\">", html, StringComparison.Ordinal);
        Assert.Contains("Systembericht", html, StringComparison.Ordinal);
        Assert.Contains("Laufwerkszustand (SMART)", html, StringComparison.Ordinal);
        Assert.Contains("Zustand über diesen Adapter nicht verfügbar", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Drive health", html, StringComparison.Ordinal);

        var ru = new HtmlReportOptions { Culture = CultureInfo.GetCultureInfo("ru-RU") };
        var smart = ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Smart, SampleData.Smart(), Backend), ru);
        Assert.Contains("<html lang=\"ru\">", smart, StringComparison.Ordinal);
        Assert.Contains("<span class=\"badge danger\">Отказывает</span>", smart, StringComparison.Ordinal);
        Assert.Contains("Серийный номер", smart, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportStrings_HaveTheSameKeysInEveryLanguage()
    {
        var manager = new ResourceManager("Rigvet.Core.Reports.ReportStrings", typeof(ReportExporter).Assembly);
        var english = Keys(CultureInfo.InvariantCulture);
        Assert.NotEmpty(english);
        foreach (var language in new[] { "de", "ru" })
        {
            Assert.Equal(english, Keys(CultureInfo.GetCultureInfo(language)));
        }

        SortedSet<string> Keys(CultureInfo culture) =>
            [.. manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key)];
    }

    [Fact]
    public async Task WriteSampleReports_WhenRequested()
    {
        // Set RIGVET_SAMPLE_OUT to a folder to get sample HTML/JSON files for a visual check.
        var dir = Environment.GetEnvironmentVariable("RIGVET_SAMPLE_OUT");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(dir), "RIGVET_SAMPLE_OUT not set.");

        var backend = new FakeBackend();
        backend.GpuProbe.Throws = new InvalidOperationException("Sample probe failure.");
        backend.NetProbe.Result = ProbeResult<NetPortReport>.NeedsElevation("Run as administrator to list process names.");
        var report = await ReportExporter.CollectAsync(backend, ReportExporter.AppVersion, TestContext.Current.CancellationToken);
        Directory.CreateDirectory(dir!);
        await File.WriteAllTextAsync(Path.Combine(dir!, "system.html"), ReportExporter.ToHtml(report), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(dir!, "system.json"), ReportExporter.ToJson(report), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(dir!, "smart.html"),
            ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.Smart, SampleData.Smart(), backend)), TestContext.Current.CancellationToken);

        // As the app exports them: pinned theme, app language.
        await File.WriteAllTextAsync(Path.Combine(dir!, "system.de.light.html"),
            ReportExporter.ToHtml(report, new HtmlReportOptions { Theme = ReportTheme.Light, Culture = CultureInfo.GetCultureInfo("de-DE") }),
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(dir!, "system.ru.dark.html"),
            ReportExporter.ToHtml(report, new HtmlReportOptions { Theme = ReportTheme.Dark, Culture = CultureInfo.GetCultureInfo("ru-RU") }),
            TestContext.Current.CancellationToken);
    }
}
