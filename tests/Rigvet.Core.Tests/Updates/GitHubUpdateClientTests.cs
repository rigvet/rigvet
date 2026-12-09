using System.Net;
using System.Security.Cryptography;
using System.Text;
using Rigvet.Core.Updates;

namespace Rigvet.Core.Tests.Updates;

public sealed class GitHubUpdateClientTests : IDisposable
{
    private static readonly ReleaseVersion Current = new(0, 3, 0);

    private readonly string _temp = Path.Combine(Path.GetTempPath(), "rigvet-update-tests-" + Guid.NewGuid().ToString("N"));

    public GitHubUpdateClientTests() => Directory.CreateDirectory(_temp);

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private static GitHubUpdateClient Client(FakeHttpHandler handler) =>
        new(handler, "0.3.0", checkTimeout: TimeSpan.FromMilliseconds(200), stallTimeout: TimeSpan.FromMilliseconds(500));

    [Fact]
    public async Task Check_sends_one_get_with_only_the_expected_headers()
    {
        var handler = FakeHttpHandler.Json(HttpStatusCode.OK, ReleaseJson.For("v0.4.0"));
        using var client = Client(handler);
        var result = await client.CheckAsync(Current, TestContext.Current.CancellationToken);

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(new ReleaseVersion(0, 4, 0), result.Latest!.Version);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(new Uri("https://api.github.com/repos/rigvet/rigvet/releases/latest"), request.RequestUri);
        Assert.Equal("rigvet/0.3.0", request.Headers.UserAgent.ToString());
        Assert.Equal("application/vnd.github+json", request.Headers.Accept.ToString());
        Assert.Equal("2022-11-28", Assert.Single(request.Headers.GetValues("X-GitHub-Api-Version")));
        Assert.Equal(
            ["Accept", "User-Agent", "X-GitHub-Api-Version"],
            request.Headers.Select(h => h.Key).Order(StringComparer.Ordinal));
        Assert.Null(request.Content);
    }

    [Fact]
    public async Task Check_same_version_is_up_to_date()
    {
        using var client = Client(FakeHttpHandler.Json(HttpStatusCode.OK, ReleaseJson.For("v0.3.0")));
        Assert.Equal(UpdateCheckStatus.UpToDate, (await client.CheckAsync(Current, TestContext.Current.CancellationToken)).Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, UpdateCheckStatus.RateLimited)]
    [InlineData(HttpStatusCode.TooManyRequests, UpdateCheckStatus.RateLimited)]
    [InlineData(HttpStatusCode.NotFound, UpdateCheckStatus.NoRelease)]
    [InlineData(HttpStatusCode.InternalServerError, UpdateCheckStatus.BadResponse)]
    [InlineData(HttpStatusCode.Found, UpdateCheckStatus.BadResponse)]
    public async Task Check_maps_http_errors(HttpStatusCode code, UpdateCheckStatus expected)
    {
        using var client = Client(FakeHttpHandler.Json(code, "{\"message\":\"API rate limit exceeded\"}"));
        var result = await client.CheckAsync(Current, TestContext.Current.CancellationToken);
        Assert.Equal(expected, result.Status);
        Assert.Equal((int)code, result.HttpStatus);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"tag_name\": 5}")]
    [InlineData("[]")]
    [InlineData("")]
    public async Task Check_malformed_json_is_a_bad_response(string body)
    {
        using var client = Client(FakeHttpHandler.Json(HttpStatusCode.OK, body));
        Assert.Equal(UpdateCheckStatus.BadResponse, (await client.CheckAsync(Current, TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task Check_offline_and_timeout()
    {
        using (var offline = Client(new FakeHttpHandler((_, _) => throw new HttpRequestException("No such host is known."))))
        {
            Assert.Equal(UpdateCheckStatus.Offline, (await offline.CheckAsync(Current, TestContext.Current.CancellationToken)).Status);
        }

        using var slow = Client(new FakeHttpHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        Assert.Equal(UpdateCheckStatus.Timeout, (await slow.CheckAsync(Current, TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task Check_cancelled_by_user_throws()
    {
        using var cts = new CancellationTokenSource();
        using var client = new GitHubUpdateClient(new FakeHttpHandler(async (_, ct) =>
        {
            await cts.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }), "0.3.0");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CheckAsync(Current, cts.Token));
    }

    // ---- download ----

    private static readonly byte[] Setup = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("installer-bytes;", 20000)));

    private static UpdatePackage Package(long? size = null) => new(
        "rigvet-0.4.0-win-x64-setup.exe",
        new Uri("https://github.com/rigvet/rigvet/releases/download/v0.4.0/rigvet-0.4.0-win-x64-setup.exe"),
        size ?? Setup.Length,
        new Uri("https://github.com/rigvet/rigvet/releases/download/v0.4.0/SHA256SUMS"));

    private static string Sums(byte[] data) =>
        $"{new string('0', 64)}  rigvet-0.4.0-win-x64-portable.exe\n{Convert.ToHexStringLower(SHA256.HashData(data))}  rigvet-0.4.0-win-x64-setup.exe\n";

    /// <summary>GitHub-like: both assets redirect to the asset CDN, which serves the bytes.</summary>
    private static FakeHttpHandler Cdn(string sums, byte[] setup, string redirectHost = "release-assets.githubusercontent.com") =>
        new((req, _) =>
        {
            var url = req.RequestUri!;
            if (url.Host == "github.com")
            {
                var r = new HttpResponseMessage(HttpStatusCode.Found);
                r.Headers.Location = new Uri($"https://{redirectHost}/asset/{Path.GetFileName(url.AbsolutePath)}?sig=1");
                return Task.FromResult(r);
            }

            var body = url.AbsolutePath.EndsWith("SHA256SUMS", StringComparison.Ordinal) ? Encoding.ASCII.GetBytes(sums) : setup;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        });

    private string[] Leftovers() => Directory.GetFileSystemEntries(_temp);

    [Fact]
    public async Task Download_follows_allowed_redirects_and_verifies()
    {
        var handler = Cdn(Sums(Setup), Setup);
        using var client = Client(handler);
        var reports = new List<UpdateDownloadProgress>();
        var path = await client.DownloadInstallerAsync(Package(), _temp, new SyncProgress(reports.Add), TestContext.Current.CancellationToken);

        Assert.Equal(Setup, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal("rigvet-0.4.0-win-x64-setup.exe", Path.GetFileName(path));
        Assert.StartsWith("rigvet-update-", Path.GetFileName(Path.GetDirectoryName(path)), StringComparison.Ordinal);
        Assert.Equal(_temp, Path.GetDirectoryName(Path.GetDirectoryName(path)));
        Assert.Equal(Setup.Length, reports[^1].Received);
        Assert.Equal(4, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.Equal("https", r.RequestUri!.Scheme));
    }

    [Fact]
    public async Task Download_refuses_redirect_to_foreign_host_and_cleans_up()
    {
        using var client = Client(Cdn(Sums(Setup), Setup, redirectHost: "evil.example"));
        var ex = await Assert.ThrowsAsync<UpdateException>(() =>
            client.DownloadInstallerAsync(Package(), _temp, null, TestContext.Current.CancellationToken));
        Assert.Equal(UpdateDownloadError.DisallowedUrl, ex.Error);
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task Download_with_wrong_hash_is_deleted()
    {
        var tampered = (byte[])Setup.Clone();
        tampered[100] ^= 1;
        using var client = Client(Cdn(Sums(Setup), tampered));
        var ex = await Assert.ThrowsAsync<UpdateException>(() =>
            client.DownloadInstallerAsync(Package(), _temp, null, TestContext.Current.CancellationToken));
        Assert.Equal(UpdateDownloadError.ChecksumMismatch, ex.Error);
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task Download_without_checksum_line_never_fetches_the_installer()
    {
        var handler = Cdn($"{new string('0', 64)}  something-else.exe\n", Setup);
        using var client = Client(handler);
        var ex = await Assert.ThrowsAsync<UpdateException>(() =>
            client.DownloadInstallerAsync(Package(), _temp, null, TestContext.Current.CancellationToken));
        Assert.Equal(UpdateDownloadError.ChecksumMissing, ex.Error);
        Assert.DoesNotContain(handler.Requests, r => r.RequestUri!.AbsolutePath.EndsWith(".exe", StringComparison.Ordinal));
        Assert.Empty(Leftovers());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(+1)]
    public async Task Download_with_wrong_size_is_rejected(int delta)
    {
        using var client = Client(Cdn(Sums(Setup), Setup));
        var ex = await Assert.ThrowsAsync<UpdateException>(() =>
            client.DownloadInstallerAsync(Package(Setup.Length + delta), _temp, null, TestContext.Current.CancellationToken));
        Assert.Equal(UpdateDownloadError.SizeMismatch, ex.Error);
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task Oversized_checksums_file_is_rejected()
    {
        using var client = Client(Cdn(new string('x', UpdateEvaluator.MaxChecksumsBytes + 1), Setup));
        var ex = await Assert.ThrowsAsync<UpdateException>(() =>
            client.DownloadInstallerAsync(Package(), _temp, null, TestContext.Current.CancellationToken));
        Assert.Equal(UpdateDownloadError.SizeMismatch, ex.Error);
    }

    [Fact]
    public async Task Package_with_foreign_url_is_refused_before_any_request()
    {
        var handler = Cdn(Sums(Setup), Setup);
        using var client = Client(handler);
        var bad = Package() with { InstallerUrl = new Uri("https://evil.example/rigvet-0.4.0-win-x64-setup.exe") };
        var ex = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadInstallerAsync(bad, _temp, null, TestContext.Current.CancellationToken));
        Assert.Equal(UpdateDownloadError.DisallowedUrl, ex.Error);
        Assert.Empty(handler.Requests);
        Assert.Empty(Leftovers());

        var traversal = Package() with { FileName = "..\\evil.exe" };
        await Assert.ThrowsAsync<UpdateException>(() => client.DownloadInstallerAsync(traversal, _temp, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Cancelled_download_cleans_up()
    {
        using var cts = new CancellationTokenSource();
        var handler = new FakeHttpHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Sums(Setup)) };
            }

            await cts.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = Client(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.DownloadInstallerAsync(Package(), _temp, null, cts.Token));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task Stalled_download_times_out_and_cleans_up()
    {
        var handler = new FakeHttpHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = Client(handler);
        var ex = await Assert.ThrowsAsync<UpdateException>(() =>
            client.DownloadInstallerAsync(Package(), _temp, null, TestContext.Current.CancellationToken));
        Assert.Equal(UpdateDownloadError.Timeout, ex.Error);
        Assert.Empty(Leftovers());
    }

    /// <summary>Reports synchronously (Progress&lt;T&gt; would post to the thread pool and race the asserts).</summary>
    private sealed class SyncProgress(Action<UpdateDownloadProgress> report) : IProgress<UpdateDownloadProgress>
    {
        public void Report(UpdateDownloadProgress value) => report(value);
    }
}
