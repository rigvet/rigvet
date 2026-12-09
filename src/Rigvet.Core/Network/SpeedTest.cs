using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;

namespace Rigvet.Core.Network;

/// <summary>One transfer phase: total length, parallel streams, and the request size range (doubled while requests are fast).</summary>
public sealed record TransferPlan(TimeSpan Duration, int Streams, long StartBytes, long MaxBytes);

/// <summary>
/// Settings of the speed test. Defaults match kochetovmike.github.io/netspeedtest: 20 latency samples,
/// 10 s download with 6 streams (1 MB → 100 MB requests), 10 s upload with 4 streams (0.5 MB → 50 MB),
/// and the first 25 % of each transfer left out of the result (TCP ramp-up).
/// </summary>
public sealed record SpeedTestOptions
{
    public Uri Endpoint { get; init; } = new("https://speed.cloudflare.com");
    public int LatencySamples { get; init; } = 20;
    public double WarmupFraction { get; init; } = 0.25;
    public TimeSpan LiveWindow { get; init; } = TimeSpan.FromMilliseconds(800);
    public TimeSpan SampleInterval { get; init; } = TimeSpan.FromMilliseconds(100);
    public TransferPlan Download { get; init; } = new(TimeSpan.FromSeconds(10), 6, 1_000_000, 100_000_000);
    public TransferPlan Upload { get; init; } = new(TimeSpan.FromSeconds(10), 4, 500_000, 50_000_000);
}

public enum SpeedTestPhase { Latency, Download, Upload }

/// <summary>Live state for the UI: <see cref="Fraction"/> is 0–1 within the current phase.</summary>
public sealed record SpeedTestProgress(SpeedTestPhase Phase, double Fraction, double? LiveMbps, long Bytes, LatencyStats? Latency);

public sealed record LatencyStats(double PingMs, double JitterMs);

/// <summary>Where the test ran, from Cloudflare's <c>cf-meta-*</c> response headers (no extra lookup service).</summary>
public sealed record SpeedTestServer(string? Colo, string? City, string? Country, string? Asn, string? PublicIp);

public sealed record SpeedTestResult(
    LatencyStats Latency, double DownloadMbps, double UploadMbps, long DownloadBytes, long UploadBytes, SpeedTestServer Server);

public sealed class SpeedTestException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Download/upload speed and latency against Cloudflare's speed endpoints (<c>/__down?bytes=N</c>, <c>/__up</c>).
/// Runs only when the user starts it. Bytes are counted as they arrive or leave, so the live value is real throughput.
/// </summary>
public sealed class SpeedTest
{
    private const int BufferSize = 64 * 1024;
    private readonly HttpClient _client;
    private readonly SpeedTestOptions _options;

    public SpeedTest(HttpClient client, SpeedTestOptions? options = null)
    {
        _client = client;
        _options = options ?? new SpeedTestOptions();
    }

    /// <summary>An HTTP client suited to the test: enough connections for the parallel streams, no caching, no decompression.</summary>
    public static HttpClient CreateClient(string userAgent)
    {
        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = 8,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            UseCookies = false,
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        client.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        return client;
    }

    public async Task<SpeedTestResult> RunAsync(IProgress<SpeedTestProgress>? progress, CancellationToken cancellationToken)
    {
        var (latency, server) = await MeasureLatencyAsync(progress, cancellationToken).ConfigureAwait(false);
        var (down, downBytes) = await TransferAsync(SpeedTestPhase.Download, _options.Download, latency, progress, cancellationToken)
            .ConfigureAwait(false);
        var (up, upBytes) = await TransferAsync(SpeedTestPhase.Upload, _options.Upload, latency, progress, cancellationToken)
            .ConfigureAwait(false);
        return new SpeedTestResult(latency, down, up, downBytes, upBytes, server);
    }

    private Uri Down(long bytes) => new(_options.Endpoint, $"/__down?bytes={bytes}");

    private Uri Up => new(_options.Endpoint, "/__up");

    private async Task<(LatencyStats, SpeedTestServer)> MeasureLatencyAsync(IProgress<SpeedTestProgress>? progress, CancellationToken ct)
    {
        var samples = new List<double>();
        var server = new SpeedTestServer(null, null, null, null, null);
        var n = Math.Max(1, _options.LatencySamples);
        for (var i = 0; i <= n; i++)
        {
            var sw = Stopwatch.StartNew();
            HttpResponseMessage response;
            try
            {
                response = await _client.GetAsync(Down(0), ct).ConfigureAwait(false);
                await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new SpeedTestException($"{_options.Endpoint.Host} is unreachable: {ex.Message}", ex);
            }

            sw.Stop();
            using (response)
            {
                if (i == 0)
                {
                    server = ReadServer(response); // the first request pays for DNS, TCP and TLS setup
                    continue;
                }
            }

            samples.Add(sw.Elapsed.TotalMilliseconds);
            progress?.Report(new SpeedTestProgress(SpeedTestPhase.Latency, (double)i / n, null, 0, SummarizeLatency(samples)));
        }

        return (SummarizeLatency(samples), server);
    }

    /// <summary>Ping = median; jitter = mean absolute difference between consecutive samples.</summary>
    internal static LatencyStats SummarizeLatency(IReadOnlyList<double> samples)
    {
        if (samples.Count == 0)
        {
            return new LatencyStats(0, 0);
        }

        var sorted = samples.Order().ToList();
        var ping = sorted[(sorted.Count - 1) / 2];
        double jitter = 0;
        for (var i = 1; i < samples.Count; i++)
        {
            jitter += Math.Abs(samples[i] - samples[i - 1]);
        }

        return new LatencyStats(ping, samples.Count > 1 ? jitter / (samples.Count - 1) : 0);
    }

    internal static SpeedTestServer ReadServer(HttpResponseMessage response)
    {
        string? Meta(string name) =>
            response.Headers.TryGetValues("cf-meta-" + name, out var v) ? v.FirstOrDefault() : null;

        var colo = Meta("colo");
        if (colo is null && response.Headers.TryGetValues("cf-ray", out var ray) && ray.FirstOrDefault() is { } r && r.LastIndexOf('-') is var dash and > 0)
        {
            colo = r[(dash + 1)..]; // "a65d4ea50a6890c5-VIE"
        }

        return new SpeedTestServer(colo, Meta("city"), Meta("country"), Meta("asn"), Meta("ip"));
    }

    /// <summary>Megabits per second for <paramref name="bytes"/> over <paramref name="elapsed"/>.</summary>
    internal static double Mbps(long bytes, TimeSpan elapsed) =>
        elapsed <= TimeSpan.Zero ? 0 : bytes * 8 / elapsed.TotalSeconds / 1_000_000;

    private async Task<(double Mbps, long Bytes)> TransferAsync(
        SpeedTestPhase phase, TransferPlan plan, LatencyStats latency, IProgress<SpeedTestProgress>? progress, CancellationToken ct)
    {
        long total = 0;
        var errors = 0;
        var clock = Stopwatch.StartNew();
        using var phaseCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        phaseCts.CancelAfter(plan.Duration);
        var phaseToken = phaseCts.Token;
        var samples = new List<(TimeSpan T, long Bytes)> { (TimeSpan.Zero, 0) };

        async Task StreamAsync(int index)
        {
            try
            {
                await Task.Delay(index * 60, phaseToken).ConfigureAwait(false);
                var size = plan.StartBytes;
                var buffer = new byte[BufferSize];
                while (!phaseToken.IsCancellationRequested)
                {
                    var t0 = clock.Elapsed;
                    try
                    {
                        if (phase == SpeedTestPhase.Download)
                        {
                            using var response = await _client.GetAsync(Down(size), HttpCompletionOption.ResponseHeadersRead, phaseToken)
                                .ConfigureAwait(false);
                            response.EnsureSuccessStatusCode();
                            var stream = await response.Content.ReadAsStreamAsync(phaseToken).ConfigureAwait(false);
                            await using (stream.ConfigureAwait(false))
                            {
                                int read;
                                while ((read = await stream.ReadAsync(buffer, phaseToken).ConfigureAwait(false)) > 0)
                                {
                                    Interlocked.Add(ref total, read);
                                }
                            }
                        }
                        else
                        {
                            using var content = new CountingUploadContent(size, UploadBlock, n => Interlocked.Add(ref total, n));
                            using var response = await _client.PostAsync(Up, content, phaseToken).ConfigureAwait(false);
                            response.EnsureSuccessStatusCode();
                        }
                    }
                    catch (HttpRequestException) when (!phaseToken.IsCancellationRequested)
                    {
                        if (Interlocked.Increment(ref errors) > 20)
                        {
                            return;
                        }

                        await Task.Delay(250, phaseToken).ConfigureAwait(false);
                    }

                    if (clock.Elapsed - t0 < TimeSpan.FromMilliseconds(1500))
                    {
                        size = Math.Min(size * 2, plan.MaxBytes);
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The phase ended mid-request; bytes received so far still count.
            }
            catch (IOException) when (phaseToken.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                // Aborting a transfer can surface as an IO error.
            }
        }

        var streams = Enumerable.Range(0, Math.Max(1, plan.Streams)).Select(StreamAsync).ToList();
        var all = Task.WhenAll(streams);
        while (!all.IsCompleted)
        {
            await Task.WhenAny(all, Task.Delay(_options.SampleInterval, CancellationToken.None)).ConfigureAwait(false);
            var now = clock.Elapsed;
            var bytes = Interlocked.Read(ref total);
            samples.Add((now, bytes));
            var reference = samples.LastOrDefault(s => now - s.T >= _options.LiveWindow, samples[0]);
            progress?.Report(new SpeedTestProgress(phase, Math.Min(1, now / plan.Duration),
                Mbps(bytes - reference.Bytes, now - reference.T), bytes, latency));
        }

        await all.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var end = clock.Elapsed;
        var finalBytes = Interlocked.Read(ref total);
        if (finalBytes == 0)
        {
            throw new SpeedTestException(
                $"{(phase == SpeedTestPhase.Download ? "Download" : "Upload")} failed: {_options.Endpoint.Host} is unreachable.");
        }

        var warmupEnd = plan.Duration * _options.WarmupFraction;
        var warm = samples.FirstOrDefault(s => s.T >= warmupEnd, samples[0]);
        if (end - warm.T < plan.Duration / 4)
        {
            warm = samples[0]; // too short to drop the ramp-up
        }

        return (Mbps(finalBytes - warm.Bytes, end - warm.T), finalBytes);
    }

    private static readonly Lazy<byte[]> UploadBlockLazy = new(() =>
    {
        var block = new byte[BufferSize];
        Random.Shared.NextBytes(block); // incompressible, so no middlebox can shrink it
        return block;
    });

    private static byte[] UploadBlock => UploadBlockLazy.Value;

    /// <summary>Request body of <c>size</c> bytes made from one repeated block; reports each written chunk.</summary>
    private sealed class CountingUploadContent : HttpContent
    {
        private readonly long _size;
        private readonly byte[] _block;
        private readonly Action<int> _written;

        public CountingUploadContent(long size, byte[] block, Action<int> written)
        {
            _size = size;
            _block = block;
            _written = written;
            Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            var left = _size;
            while (left > 0)
            {
                var n = (int)Math.Min(left, _block.Length);
                await stream.WriteAsync(_block.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                _written(n);
                left -= n;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _size;
            return true;
        }
    }
}
