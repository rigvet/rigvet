using System.Diagnostics;
using System.Text;
using Rigvet.App.Services;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;

namespace Rigvet.App;

/// <summary>
/// <c>rigvet.exe --self-test &lt;report-file&gt;</c>: runs every probe of the real backend without showing UI,
/// writes one line per probe to the report file, and exits 1 if any probe errored or threw.
/// CI runs this against the published (trimmed, single-file) exe, where packaging bugs show up.
/// Unavailable / NeedsElevation are fine (e.g. no battery on a CI runner).
/// </summary>
internal static class SelfTest
{
    public const string Flag = "--self-test";

    public static int Run(string reportPath)
    {
        var backend = AppServices.CreatePlatformBackend();
        var sb = new StringBuilder();
        sb.AppendLine($"Rigvet self-test {ReportVersion()} on {backend.OsName} {backend.OsVersion}");
        // CI checks this line: the MSIX must contain the limited build (test-msix.ps1).
        sb.AppendLine($"edition: {AppServices.CurrentEdition}");
        var failed = 0;

        void Check<T>(string name, IProbe<T> probe) where T : class
        {
            var sw = Stopwatch.StartNew();
            string line;
            try
            {
                var result = probe.GetAsync().GetAwaiter().GetResult();
                var bad = result.Status == ProbeStatus.Error;
                if (bad)
                {
                    failed++;
                }

                line = $"{(bad ? "FAIL" : "ok  ")} {name,-10} {result.Status}{(result.Message is null ? "" : ": " + result.Message)}";
            }
            catch (Exception ex)
            {
                failed++;
                line = $"FAIL {name,-10} threw {ex.GetType().Name}: {ex.Message}";
            }

            sb.AppendLine($"{line} ({sw.ElapsedMilliseconds} ms)");
        }

        Check("battery", backend.Battery);
        Check("cpu", backend.Cpu);
        Check("gpu", backend.Gpu);
        Check("memory", backend.Memory);
        Check("disks", backend.Disks);
        Check("smart", backend.Smart);
        Check("usb", backend.Usb);
        Check("netports", backend.NetPorts);
        Check("sensors", backend.Sensors);
        Check("displays", backend.Displays);
        Check("startup", backend.Startup);
        Check("wifi", backend.Wifi);
        Check("crashes", backend.Crashes);
        Check("bathist", backend.BatteryHistory);
        Check("identity", backend.SystemIdentity);
        Check("security", backend.Security);
        Check("os", backend.OsInfo);
        Check("updates", backend.Updates);
        Check("devtools", backend.DevTools);

        try
        {
            var live = backend.Live.SampleAsync().GetAwaiter().GetResult();
            sb.AppendLine($"ok   live       cpu={live.CpuLoadPercent?.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) ?? "n/a"}% mem={live.MemoryUsedBytes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "n/a"}");
        }
        catch (Exception ex)
        {
            failed++;
            sb.AppendLine($"FAIL live       threw {ex.GetType().Name}: {ex.Message}");
        }

        // Network tools, offline only (loopback): proves Ping, sockets, DNS and HttpClient survive trimming.
        void Step(string name, Func<string> run)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                sb.AppendLine($"ok   {name,-10} {run()} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex)
            {
                failed++;
                sb.AppendLine($"FAIL {name,-10} threw {ex.GetType().Name}: {ex.Message}");
            }
        }

#if RIGVET_WINDOWS
        // The elevated helper, started unelevated here: proves the pipe, the handshake and the helper's JSON survive trimming.
        // The store edition has none; there the check is that the backend refuses it.
        if (!AppServices.CurrentEdition.AllowsElevation())
        {
            Step("helper", () => backend.Helper.IsSupported || backend.Elevation.CanRestartElevated
                ? throw new InvalidOperationException("The limited edition must not offer the helper or elevation.")
                : "not in this edition (refused, as it should be)");
        }
        else if (OperatingSystem.IsWindowsVersionAtLeast(6, 0, 6000))
        {
            Step("helper", () =>
            {
                var launcher = new Rigvet.Platform.Windows.Helper.WindowsHelperLauncher(elevate: false);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var client = launcher.StartAsync(cts.Token).GetAwaiter().GetResult();
                try
                {
                    var ping = client.PingAsync(cts.Token).GetAwaiter().GetResult();
                    return $"pid {ping.ProcessId} v{ping.Version} elevated={ping.IsElevated}";
                }
                finally
                {
                    client.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            });
        }

#endif
        Step("adapters", () => $"{Rigvet.Core.Network.NetworkAdapterReader.Read().Count} adapter(s)");
        Step("ping", () =>
        {
            var replies = new List<Rigvet.Core.Network.PingReply>();
            var e = Rigvet.Core.Network.NetDiagnostics.PingAsync(System.Net.IPAddress.Loopback, 1, TimeSpan.FromSeconds(2), TimeSpan.Zero)
                .GetAsyncEnumerator();
            while (e.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                replies.Add(e.Current);
            }

            return replies.Single().Outcome == Rigvet.Core.Network.PingOutcome.Reply ? "loopback replied" : throw new InvalidOperationException("no reply");
        });
        Step("portcheck", () =>
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                var r = Rigvet.Core.Network.NetDiagnostics.CheckPortAsync(System.Net.IPAddress.Loopback, port, TimeSpan.FromSeconds(3), default)
                    .GetAwaiter().GetResult();
                return r.State == Rigvet.Core.Network.PortState.Open ? "loopback open" : throw new InvalidOperationException(r.State.ToString());
            }
            finally
            {
                listener.Stop();
            }
        });
        Step("dns", () => $"localhost: {Rigvet.Core.Network.NetDiagnostics.LookupAsync("localhost", default).GetAwaiter().GetResult().Count} answer(s)");
        Step("http", () =>
        {
            using var client = Rigvet.Core.Network.SpeedTest.CreateClient("rigvet/self-test");
            return "client ready (no request sent)";
        });

        sb.AppendLine(failed == 0 ? "PASS" : $"FAILED: {failed} probe(s)");
        File.WriteAllText(reportPath, sb.ToString());
        return failed == 0 ? 0 : 1;
    }

    private static string ReportVersion() => Rigvet.Core.Reports.ReportExporter.AppVersion;
}
