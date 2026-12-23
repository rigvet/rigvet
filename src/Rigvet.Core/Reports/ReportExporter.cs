using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Rigvet.Core.Serialization;

namespace Rigvet.Core.Reports;

/// <summary>Exports reports to local JSON/HTML files only. Never uploads anything.</summary>
public static class ReportExporter
{
    /// <summary>Version of the envelope/report layout described by <c>schemas/*.schema.json</c>.</summary>
    public const int SchemaVersion = 1;

    private static readonly Lazy<string> LazyAppVersion = new(ResolveAppVersion);

    /// <summary>
    /// The app version from the entry assembly's (or Core's) informational version, without the <c>+commit</c> suffix.
    /// </summary>
    public static string AppVersion => LazyAppVersion.Value;

    /// <summary>Wraps report data in an envelope. <paramref name="schema"/> is a key from <see cref="ReportSchemas"/>.</summary>
    public static ReportEnvelope<T> Wrap<T>(string schema, T data, IPlatformBackend backend) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(backend);
        return new ReportEnvelope<T>(
            schema,
            SchemaVersion,
            AppVersion,
            DateTimeOffset.Now,
            backend.OsName,
            backend.OsVersion,
            Environment.MachineName,
            data);
    }

    /// <summary>Indented JSON (camelCase, enums as strings), trim/AOT-safe via source generation.</summary>
    public static string ToJson<T>(ReportEnvelope<T> envelope) where T : class
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return System.Text.Json.JsonSerializer.Serialize(envelope, TypeInfo<ReportEnvelope<T>>());
    }

    /// <summary>
    /// Self-contained HTML page (inline CSS, no scripts, no external resources). <paramref name="options"/> sets the theme and
    /// language; without them the page follows the viewer's colour scheme and is in English.
    /// </summary>
    public static string ToHtml<T>(ReportEnvelope<T> envelope, HtmlReportOptions? options = null) where T : class =>
        HtmlReportWriter.Single(envelope, options);

    /// <summary>One combined HTML page for a full system report. Sections whose probe failed show the status message.</summary>
    public static string ToHtml(FullSystemReport report, HtmlReportOptions? options = null) => HtmlReportWriter.Full(report, options);

    /// <summary>JSON for the full system report.</summary>
    public static string ToJson(FullSystemReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return System.Text.Json.JsonSerializer.Serialize(report, RigvetJsonContext.Default.FullSystemReport);
    }

    /// <summary>Collects every read-only probe from the backend into one report (probes run in parallel).</summary>
    /// <remarks>A probe that throws becomes <see cref="ProbeStatus.Error"/> for its own section only.</remarks>
    public static async Task<FullSystemReport> CollectAsync(IPlatformBackend backend, string appVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backend);
        var capturedAt = DateTimeOffset.Now;

        var battery = Run(() => backend.Battery, cancellationToken);
        var cpu = Run(() => backend.Cpu, cancellationToken);
        var gpu = Run(() => backend.Gpu, cancellationToken);
        var memory = Run(() => backend.Memory, cancellationToken);
        var disks = Run(() => backend.Disks, cancellationToken);
        var smart = Run(() => backend.Smart, cancellationToken);
        var usb = Run(() => backend.Usb, cancellationToken);
        var net = Run(() => backend.NetPorts, cancellationToken);

        await Task.WhenAll(battery, cpu, gpu, memory, disks, smart, usb, net).ConfigureAwait(false);

        return new FullSystemReport(
            string.IsNullOrWhiteSpace(appVersion) ? AppVersion : appVersion,
            capturedAt,
            SafeString(() => backend.OsName),
            SafeString(() => backend.OsVersion),
            Environment.MachineName,
            battery.Result,
            cpu.Result,
            gpu.Result,
            memory.Result,
            disks.Result,
            smart.Result,
            usb.Result,
            net.Result);
    }

    private static Task<ProbeResult<T>> Run<T>(Func<IProbe<T>> probe, CancellationToken cancellationToken) where T : class =>
        // Task.Run so a probe that blocks synchronously (e.g. WMI) does not serialize the others.
        Task.Run(async () =>
        {
            try
            {
                var result = await probe().GetAsync(cancellationToken).ConfigureAwait(false);
                return result ?? ProbeResult<T>.Error("The probe returned no result.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return ProbeResult<T>.Error(string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
            }
        }, CancellationToken.None);

    private static string SafeString(Func<string> get)
    {
        try
        {
            return get() ?? "Unknown";
        }
        catch (Exception)
        {
            return "Unknown";
        }
    }

    private static JsonTypeInfo<TValue> TypeInfo<TValue>() =>
        RigvetJsonContext.Default.GetTypeInfo(typeof(TValue)) as JsonTypeInfo<TValue>
        ?? throw new NotSupportedException(
            $"{typeof(TValue).Name} is not registered in {nameof(RigvetJsonContext)}. Add a [JsonSerializable] attribute for it.");

    private static string ResolveAppVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(ReportExporter).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? typeof(ReportExporter).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? assembly.GetName().Version?.ToString(3)
                      ?? "0.0.0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? version[..plus] : version;
    }
}

/// <summary>Schema keys; each matches <c>schemas/&lt;key&gt;.schema.json</c>.</summary>
public static class ReportSchemas
{
    public const string Battery = "battery";
    public const string Cpu = "cpu";
    public const string Gpu = "gpu";
    public const string Memory = "memory";
    public const string Disks = "disks";
    public const string Smart = "smart";
    public const string UsbPorts = "usb-ports";
    public const string NetPorts = "net-ports";
    public const string System = "system";
    public const string Benchmark = "benchmark";
    public const string DeviceCheck = "device-check";
    public const string OsInfo = "os-info";
    public const string Updates = "updates";
    public const string DevTools = "dev-tools";
}

/// <summary>Every report section; each one carries its own probe status.</summary>
public sealed record FullSystemReport(
    string AppVersion,
    DateTimeOffset CapturedAt,
    string Os,
    string OsVersion,
    string MachineName,
    ProbeResult<BatteryReport> Battery,
    ProbeResult<CpuReport> Cpu,
    ProbeResult<GpuReport> Gpu,
    ProbeResult<MemoryReport> Memory,
    ProbeResult<DiskReport> Disks,
    ProbeResult<SmartReport> Smart,
    ProbeResult<UsbReport> Usb,
    ProbeResult<NetPortReport> NetPorts)
{
    /// <summary>Schema key (<c>schemas/system.schema.json</c>), written first in the JSON export.</summary>
    [JsonPropertyOrder(-2)]
    public string Schema => ReportSchemas.System;

    /// <summary>Layout version of the full report.</summary>
    [JsonPropertyOrder(-1)]
    public int SchemaVersion => ReportExporter.SchemaVersion;
}
