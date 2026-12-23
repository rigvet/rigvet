using System.Text.Json;
using Json.Schema;
using Rigvet.Core.Models;
using Rigvet.Core.Reports;
using Rigvet.Core.Tests.Benchmark;
using Rigvet.Core.Tests.Fakes;

namespace Rigvet.Core.Tests;

/// <summary>Validates real exporter output against <c>schemas/*.schema.json</c> (copied to the test output folder).</summary>
public sealed class SchemaValidationTests
{
    private static readonly string SchemaDir = Path.Combine(AppContext.BaseDirectory, "schemas");
    private static readonly FakeBackend Backend = new();
    private static readonly Lazy<Dictionary<string, JsonSchema>> Schemas = new(LoadSchemas);

    private static Dictionary<string, JsonSchema> LoadSchemas()
    {
        var options = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
        var result = new Dictionary<string, JsonSchema>(StringComparer.Ordinal);
        // The system schema references the others, so load it last.
        foreach (var file in Directory.GetFiles(SchemaDir, "*.schema.json").OrderBy(f => f.EndsWith("system.schema.json", StringComparison.Ordinal)))
        {
            var key = Path.GetFileName(file)[..^".schema.json".Length];
            result[key] = JsonSchema.FromText(File.ReadAllText(file), options);
        }

        return result;
    }

    private static void AssertValid(string schemaKey, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var results = Schemas.Value[schemaKey].Evaluate(doc.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List, RequireFormatValidation = true });
        if (!results.IsValid)
        {
            var errors = (results.Details ?? [])
                .Where(d => d.Errors is { Count: > 0 })
                .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation} ({d.EvaluationPath}): {e.Key}: {e.Value}"));
            Assert.Fail($"{schemaKey}: JSON does not match the schema:\n{string.Join("\n", errors)}\n\n{json}");
        }
    }

    [Fact]
    public void AllPlannedSchemasExist()
    {
        string[] expected = ["battery", "cpu", "gpu", "memory", "disks", "smart", "usb-ports", "net-ports", "system", "benchmark", "cleanup-plan", "device-check", "os-info", "updates", "dev-tools"];
        Assert.Equal(expected.Order(StringComparer.Ordinal), Schemas.Value.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void SchemaKeys_MatchSchemaFiles()
    {
        foreach (var key in new[] { ReportSchemas.Battery, ReportSchemas.Cpu, ReportSchemas.Gpu, ReportSchemas.Memory, ReportSchemas.Disks,
                     ReportSchemas.Smart, ReportSchemas.UsbPorts, ReportSchemas.NetPorts, ReportSchemas.System, ReportSchemas.Benchmark, ReportSchemas.DeviceCheck,
                     ReportSchemas.OsInfo, ReportSchemas.Updates, ReportSchemas.DevTools })
        {
            Assert.True(File.Exists(Path.Combine(SchemaDir, key + ".schema.json")), key);
        }
    }

    [Fact] public void Battery() => AssertValid("battery", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.Battery, SampleData.Battery(), Backend)));
    [Fact] public void Cpu() => AssertValid("cpu", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.Cpu, SampleData.Cpu(), Backend)));
    [Fact] public void Gpu() => AssertValid("gpu", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.Gpu, SampleData.Gpu(), Backend)));
    [Fact] public void Memory() => AssertValid("memory", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.Memory, SampleData.Memory(), Backend)));
    [Fact] public void Disks() => AssertValid("disks", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.Disks, SampleData.Disks(), Backend)));
    [Fact] public void Smart() => AssertValid("smart", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.Smart, SampleData.Smart(), Backend)));
    [Fact] public void UsbPorts() => AssertValid("usb-ports", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.UsbPorts, SampleData.Usb(), Backend)));
    [Fact] public void OsInfo() => AssertValid("os-info", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.OsInfo, SampleData.OsInfo(), Backend)));
    [Fact] public void Updates() => AssertValid("updates", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.Updates, SampleData.Updates(), Backend)));
    [Fact] public void DevTools() => AssertValid("dev-tools", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.DevTools, SampleData.DevTools(), Backend)));

    [Fact]
    public void OsTools_EmptyAndUnknown_AreValid()
    {
        var os = new OsInfoReport(null, null, null, null, null, null, null, null, null, null, null, null, null, WindowsActivation.Unknown,
            new WindowsSupport(WindowsSupportState.Unknown, WindowsServicingChannel.Unknown, null, null, false), []);
        AssertValid("os-info", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.OsInfo, os, Backend)));
        var updates = new UpdateReport([], [], null, false, null, null, null, null, null, null, null);
        AssertValid("updates", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.Updates, updates, Backend)));
        var dev = new DevToolsReport([], [], [], [], [], new DevSettings(null, null, null, null, null, null), [], 0, []);
        AssertValid("dev-tools", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.DevTools, dev, Backend)));
    }

    [Fact] public void NetPorts() => AssertValid("net-ports", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.NetPorts, SampleData.NetPorts(), Backend)));

    [Fact]
    public async Task DeviceCheck()
    {
        var time = new Rigvet.Core.Tests.Benchmark.ManualTimeProvider();
        var backend = new FakeBackend { BenchmarkIo = new Rigvet.Core.Tests.Benchmark.FakeBenchmarkIo(time) };
        var options = new Rigvet.Core.DeviceCheck.DeviceCheckOptions { DiskRoot = @"C:\", DiskTestSizeBytes = 8 * 1024 * 1024, DiskPassDuration = TimeSpan.FromMilliseconds(20) };
        var report = await new Rigvet.Core.DeviceCheck.DeviceCheckRunner(backend, time).RunAsync(options, null, TestContext.Current.CancellationToken);
        report = report with
        {
            CpuLoad = Rigvet.Core.DeviceCheck.CpuLoadTest.Summarize(30, 8, 3000, [new(0, 3, 110, 45), new(6, 100, 95, null)]),
        };
        AssertValid("device-check", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.DeviceCheck, report, Backend)));
        AssertValid("device-check", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.DeviceCheck, report.WithoutSerialNumbers(), Backend)));
        Assert.Contains("Device check", ReportExporter.ToHtml(ReportExporter.Wrap(ReportSchemas.DeviceCheck, report, Backend)), StringComparison.Ordinal);
    }

    [Fact] public void Benchmark() => AssertValid("benchmark", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.Benchmark, BenchmarkReportTests.Sample(), Backend)));

    [Fact]
    public void Benchmark_UnknownDiskAndEmptyTests_AreValid()
    {
        var report = new BenchmarkReport(new BenchmarkVolumeInfo("D", null, null, null, null, null, null),
            new BenchmarkSettings(64 * 1024 * 1024, 1, 0.5, Rigvet.Core.Benchmark.BenchmarkScore.Median), []);
        AssertValid("benchmark", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.Benchmark, report, Backend)));
    }

    [Fact]
    public void AllNullOptionalFields_AreValid()
    {
        var battery = new BatteryReport([new BatteryInfo("B", null, null, null, null, null, null, null, null, null)]);
        AssertValid("battery", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.Battery, battery, Backend)));
        var gpu = new GpuReport([new GpuInfo("G", null, null, null, null, null, null, null, null, null, null)]);
        AssertValid("gpu", ReportExporter.ToJson(ReportExporter.Wrap(ReportSchemas.Gpu, gpu, Backend)));
    }

    [Fact]
    public async Task System_AllOk()
    {
        var report = await ReportExporter.CollectAsync(Backend, "0.1.0", TestContext.Current.CancellationToken);
        AssertValid("system", ReportExporter.ToJson(report));
    }

    [Fact]
    public async Task System_WithFailedSections()
    {
        var backend = new FakeBackend();
        backend.GpuProbe.Throws = new InvalidOperationException("boom");
        backend.BatteryProbe.Result = ProbeResult<BatteryReport>.Unavailable("No battery.");
        backend.SmartProbe.Result = ProbeResult<SmartReport>.NeedsElevation("Run as administrator.");
        var report = await ReportExporter.CollectAsync(backend, "0.1.0", TestContext.Current.CancellationToken);
        AssertValid("system", ReportExporter.ToJson(report));
    }

    [Fact]
    public void Schema_RejectsWrongShape()
    {
        const string bad = """
            { "schema": "battery", "schemaVersion": 1, "appVersion": "0.1.0", "capturedAt": "2026-01-01T00:00:00+00:00",
              "os": "Windows", "osVersion": "10", "machineName": "PC", "data": { "Batteries": [] } }
            """;
        using var doc = JsonDocument.Parse(bad);
        Assert.False(Schemas.Value["battery"].Evaluate(doc.RootElement).IsValid);
    }
}
