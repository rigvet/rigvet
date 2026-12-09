using System.Net;
using System.Net.Sockets;
using Rigvet.Core.Network;
using Xunit;
using NetworkInterfaceType = System.Net.NetworkInformation.NetworkInterfaceType;
using OperationalStatus = System.Net.NetworkInformation.OperationalStatus;

namespace Rigvet.Core.Tests;

public sealed class NetworkTests
{
    [Theory]
    [InlineData("example.com", "example.com")]
    [InlineData("  Example.COM.  ", "example.com")]
    [InlineData("https://example.com/path?q=1", "example.com")]
    [InlineData("example.com:8080", "example.com")]
    [InlineData("1.1.1.1", "1.1.1.1")]
    [InlineData("[2606:4700:4700::1111]:443", "2606:4700:4700::1111")]
    [InlineData("2606:4700:4700::1111", "2606:4700:4700::1111")]
    [InlineData("my-host.local", "my-host.local")]
    public void Host_input_is_normalized(string input, string expected)
    {
        Assert.True(NetDiagnostics.TryNormalizeHost(input, out var host));
        Assert.Equal(expected, host);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("exa mple.com")]
    [InlineData("-bad.com")]
    [InlineData("bad..com")]
    [InlineData("rm -rf /")]
    [InlineData("a;b")]
    public void Bad_host_input_is_rejected(string input) => Assert.False(NetDiagnostics.TryNormalizeHost(input, out _));

    [Fact]
    public void Latency_is_median_and_jitter_is_mean_consecutive_difference()
    {
        var stats = SpeedTest.SummarizeLatency([10, 30, 20, 20, 40]);
        Assert.Equal(20, stats.PingMs);
        Assert.Equal((20 + 10 + 0 + 20) / 4.0, stats.JitterMs);
        Assert.Equal(new LatencyStats(0, 0), SpeedTest.SummarizeLatency([]));
    }

    [Fact]
    public void Mbps_is_megabits_per_second() =>
        Assert.Equal(100, SpeedTest.Mbps(12_500_000, TimeSpan.FromSeconds(1)), 6);

    [Fact]
    public void Ping_summary_counts_loss_and_times()
    {
        PingReply[] replies =
        [
            new(1, PingOutcome.Reply, "1.1.1.1", 10, 57),
            new(2, PingOutcome.TimedOut, null, null, null),
            new(3, PingOutcome.Reply, "1.1.1.1", 20, 57),
            new(4, PingOutcome.Reply, "1.1.1.1", 30, 57),
        ];
        var s = NetDiagnostics.Summarize(replies);
        Assert.Equal((4, 3, 25, 10L, 20L, 30L), (s.Sent, s.Received, s.LossPercent, s.MinMs, s.AvgMs, s.MaxMs));
    }

    [Fact]
    public async Task Speed_test_measures_against_the_endpoints_and_reads_server_info()
    {
        var handler = new FakeSpeedServer();
        using var client = new HttpClient(handler);
        var options = new SpeedTestOptions
        {
            Endpoint = new Uri("https://speed.test"),
            LatencySamples = 3,
            SampleInterval = TimeSpan.FromMilliseconds(20),
            Download = new TransferPlan(TimeSpan.FromMilliseconds(400), 2, 10_000, 100_000),
            Upload = new TransferPlan(TimeSpan.FromMilliseconds(400), 2, 10_000, 100_000),
        };
        var phases = new List<SpeedTestPhase>();
        var result = await new SpeedTest(client, options).RunAsync(new SyncProgress(p => phases.Add(p.Phase)), TestContext.Current.CancellationToken);

        Assert.True(result.DownloadMbps > 0);
        Assert.True(result.UploadMbps > 0);
        Assert.True(result.DownloadBytes > 0);
        Assert.True(result.UploadBytes > 0);
        Assert.Equal(new SpeedTestServer("VIE", "Vienna", "AT", "1234", "203.0.113.7"), result.Server);
        Assert.Contains(SpeedTestPhase.Latency, phases);
        Assert.Contains(SpeedTestPhase.Download, phases);
        Assert.Contains(SpeedTestPhase.Upload, phases);
        Assert.Equal(4, handler.LatencyRequests); // 1 warm-up + 3 samples
        Assert.True(handler.UploadedBytes > 0);
    }

    [Fact]
    public async Task Speed_test_reports_an_unreachable_server()
    {
        using var client = new HttpClient(new FailingHandler());
        var ex = await Assert.ThrowsAsync<SpeedTestException>(() =>
            new SpeedTest(client, new SpeedTestOptions { Endpoint = new Uri("https://speed.test") })
                .RunAsync(null, TestContext.Current.CancellationToken));
        Assert.Contains("speed.test", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Port_check_tells_open_from_closed()
    {
        var ct = TestContext.Current.CancellationToken;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            var open = await NetDiagnostics.CheckPortAsync(IPAddress.Loopback, port, TimeSpan.FromSeconds(3), ct);
            Assert.Equal(PortState.Open, open.State);
        }
        finally
        {
            listener.Stop();
        }

        var closed = await NetDiagnostics.CheckPortAsync(IPAddress.Loopback, port, TimeSpan.FromSeconds(3), ct);
        Assert.Contains(closed.State, new[] { PortState.Closed, PortState.TimedOut });
    }

    [Fact]
    public async Task Dns_lookup_resolves_localhost_and_reverse_looks_up_an_address()
    {
        var ct = TestContext.Current.CancellationToken;
        var forward = await NetDiagnostics.LookupAsync("localhost", ct);
        Assert.NotEmpty(forward);
        Assert.All(forward, a => Assert.Contains(a.Type, new[] { "A", "AAAA" }));

        var reverse = await NetDiagnostics.LookupAsync("127.0.0.1", ct);
        Assert.Equal("PTR", Assert.Single(reverse).Type);
    }

    [Fact]
    public async Task Ping_and_traceroute_reach_loopback_without_admin_rights()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "ICMP without privileges is guaranteed on Windows only.");
        var ct = TestContext.Current.CancellationToken;
        var replies = new List<PingReply>();
        await foreach (var r in NetDiagnostics.PingAsync(IPAddress.Loopback, 2, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(10), ct))
        {
            replies.Add(r);
        }

        Assert.All(replies, r => Assert.Equal(PingOutcome.Reply, r.Outcome));

        var hops = new List<TraceHop>();
        await foreach (var h in NetDiagnostics.TraceRouteAsync(IPAddress.Loopback, 5, TimeSpan.FromSeconds(2), ct))
        {
            hops.Add(h);
        }

        Assert.True(Assert.Single(hops).ReachedTarget);
    }

    [Fact]
    public void Adapters_are_listed_without_loopback()
    {
        var adapters = NetworkAdapterReader.Read();
        Assert.DoesNotContain(adapters, a => a.IPv4.Contains("127.0.0.1"));
        Assert.All(adapters, a => Assert.False(string.IsNullOrEmpty(a.Name)));
    }

    [Theory]
    [InlineData("Wi-Fi", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, 6, true)]
    [InlineData("Ethernet", NetworkInterfaceType.Ethernet, OperationalStatus.Down, 6, true)]
    [InlineData("Wi-Fi-QoS Packet Scheduler-0000", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, 6, false)]
    [InlineData("Local Area Connection* 7", NetworkInterfaceType.Ethernet, OperationalStatus.Up, 0, false)]
    [InlineData("Ethernet 3", NetworkInterfaceType.Ethernet, OperationalStatus.NotPresent, 6, false)]
    [InlineData("Teredo Tunneling Pseudo-Interface", NetworkInterfaceType.Tunnel, OperationalStatus.Up, 6, false)]
    [InlineData("Local Area Connection* 6", NetworkInterfaceType.Ppp, OperationalStatus.Down, 6, false)]
    public void Adapter_filter_hides_filter_bindings_and_virtual_miniports(string name, NetworkInterfaceType type, OperationalStatus status, int mac, bool listed) =>
        Assert.Equal(listed, NetworkAdapterReader.IsListed(name, type, status, mac));

    /// <summary>Reports synchronously, so the test sees every phase without a synchronization context.</summary>
    private sealed class SyncProgress(Action<SpeedTestProgress> report) : IProgress<SpeedTestProgress>
    {
        public void Report(SpeedTestProgress value) => report(value);
    }

    private sealed class FakeSpeedServer : HttpMessageHandler
    {
        private long _uploaded;
        private int _latency;

        public long UploadedBytes => Interlocked.Read(ref _uploaded);
        public int LatencyRequests => _latency;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(5, cancellationToken);
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/__up")
            {
                var body = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
                Interlocked.Add(ref _uploaded, body.Length);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            var bytes = int.Parse(uri.Query.Split('=')[1], System.Globalization.CultureInfo.InvariantCulture);
            if (bytes == 0)
            {
                Interlocked.Increment(ref _latency);
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[bytes]) };
            response.Headers.Add("cf-meta-colo", "VIE");
            response.Headers.Add("cf-meta-city", "Vienna");
            response.Headers.Add("cf-meta-country", "AT");
            response.Headers.Add("cf-meta-asn", "1234");
            response.Headers.Add("cf-meta-ip", "203.0.113.7");
            return response;
        }
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No such host is known.");
    }
}
