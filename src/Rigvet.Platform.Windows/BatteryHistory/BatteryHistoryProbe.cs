using System.Diagnostics;
using System.Runtime.Versioning;
using System.Xml;
using Rigvet.Core.Abstractions;
using Rigvet.Core.BatteryHistory;
using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.BatteryHistory;

/// <summary>
/// Capacity history and recent drain from <c>powercfg /batteryreport /xml</c> (works without admin rights). powercfg runs
/// out-of-process from System32 and writes to a unique temp file, which is deleted right after it is read.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class BatteryHistoryProbe : IProbe<BatteryHistoryReport>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public Task<ProbeResult<BatteryHistoryReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Battery history", ct =>
        {
            var exe = Path.Combine(Environment.SystemDirectory, "powercfg.exe");
            if (!File.Exists(exe))
            {
                return ProbeResult<BatteryHistoryReport>.Unavailable("powercfg.exe was not found.");
            }

            var output = Path.Combine(Path.GetTempPath(), $"rigvet-batteryreport-{Guid.NewGuid():N}.xml");
            try
            {
                var (exitCode, text) = Run(exe, output, ct);
                if (exitCode != 0 || !File.Exists(output))
                {
                    return ProbeResult<BatteryHistoryReport>.Unavailable($"powercfg /batteryreport failed (exit code {exitCode}): {text.Trim()}");
                }

                return Map(File.ReadAllText(output));
            }
            finally
            {
                TryDelete(output);
            }
        }, cancellationToken);

    /// <summary>Report XML → probe result (no battery → Unavailable).</summary>
    internal static ProbeResult<BatteryHistoryReport> Map(string xml)
    {
        try
        {
            return BatteryReportXmlParser.Parse(xml) is { } report
                ? ProbeResult<BatteryHistoryReport>.Ok(report)
                : ProbeResult<BatteryHistoryReport>.Unavailable("No battery found.");
        }
        catch (XmlException ex)
        {
            return ProbeResult<BatteryHistoryReport>.Error($"The battery report could not be read: {ex.Message}");
        }
    }

    private static (int ExitCode, string Output) Run(string exe, string output, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("/batteryreport");
        psi.ArgumentList.Add("/xml");
        psi.ArgumentList.Add("/output");
        psi.ArgumentList.Add(output);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("powercfg.exe could not be started.");
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            ct.ThrowIfCancellationRequested();
            return (-1, "timed out");
        }

        return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
