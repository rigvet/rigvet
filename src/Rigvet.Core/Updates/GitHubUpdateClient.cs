using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rigvet.Core.Updates;

/// <summary>Download progress: bytes received of the expected total.</summary>
public readonly record struct UpdateDownloadProgress(long Received, long Total);

/// <summary>Talks to GitHub for the update check and the installer download. Created when the user clicks, disposed after.</summary>
public interface IUpdateClient : IDisposable
{
    /// <summary>One GET of the latest-release endpoint. Never throws for network or response problems; only for cancellation.</summary>
    Task<UpdateCheckResult> CheckAsync(ReleaseVersion current, CancellationToken cancellationToken);

    /// <summary>
    /// Downloads <c>SHA256SUMS</c> and the installer into a new folder under <paramref name="tempRoot"/>, hashing while it
    /// streams, and returns the installer path only after size and SHA-256 both match. On any failure or cancellation
    /// the folder is deleted and an <see cref="UpdateException"/> (or <see cref="OperationCanceledException"/>) is thrown.
    /// </summary>
    Task<string> DownloadInstallerAsync(UpdatePackage package, string tempRoot, IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="IUpdateClient"/> over <see cref="HttpClient"/>. Sends only a generic <c>User-Agent: rigvet/&lt;version&gt;</c>
/// and the GitHub API headers. Redirects are followed manually and only to <see cref="UpdateUrls.AssetRedirectHosts"/>.
/// </summary>
public sealed class GitHubUpdateClient : IUpdateClient
{
    public static readonly TimeSpan DefaultCheckTimeout = TimeSpan.FromSeconds(10);

    /// <summary>A download is abandoned when no data arrives for this long.</summary>
    public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(30);

    private const int MaxRedirects = 5;
    private const int MaxReleaseJsonBytes = 1024 * 1024;

    private readonly HttpClient _http;
    private readonly TimeSpan _checkTimeout;
    private readonly TimeSpan _stallTimeout;

    public GitHubUpdateClient(HttpMessageHandler handler, string appVersion, TimeSpan? checkTimeout = null, TimeSpan? stallTimeout = null)
    {
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("rigvet", appVersion));
        _checkTimeout = checkTimeout ?? DefaultCheckTimeout;
        _stallTimeout = stallTimeout ?? DefaultStallTimeout;
    }

    /// <summary>The real client: its own handler with redirects off (we follow them after checking the host) and no cookies.</summary>
    public static GitHubUpdateClient Create(string appVersion) =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        }, appVersion);

    public void Dispose() => _http.Dispose();

    public async Task<UpdateCheckResult> CheckAsync(ReleaseVersion current, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_checkTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, UpdateUrls.LatestReleaseApi);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return new UpdateCheckResult(UpdateCheckStatus.RateLimited, current, HttpStatus: code);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(UpdateCheckStatus.NoRelease, current, HttpStatus: code);
            }

            if (response.StatusCode != HttpStatusCode.OK)
            {
                return new UpdateCheckResult(UpdateCheckStatus.BadResponse, current, HttpStatus: code);
            }

            var body = await ReadCappedAsync(response.Content, MaxReleaseJsonBytes, timeout.Token).ConfigureAwait(false);
            if (body is null)
            {
                return new UpdateCheckResult(UpdateCheckStatus.BadResponse, current, HttpStatus: code);
            }

            var release = JsonSerializer.Deserialize(body, UpdatesJsonContext.Default.GitHubRelease);
            return UpdateEvaluator.Evaluate(release, current);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Timeout, current);
        }
        catch (HttpRequestException)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Offline, current);
        }
        catch (JsonException)
        {
            return new UpdateCheckResult(UpdateCheckStatus.BadResponse, current);
        }
    }

    public async Task<string> DownloadInstallerAsync(
        UpdatePackage package, string tempRoot, IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        // Re-check the package even though UpdateEvaluator built it: this is the last gate before bytes hit the disk.
        if (package.Size <= 0 || package.Size > UpdateEvaluator.MaxInstallerBytes)
        {
            throw new UpdateException(UpdateDownloadError.SizeMismatch, "Installer size out of range.");
        }

        if (!UpdateUrls.IsAllowedAssetRedirect(package.InstallerUrl) || !UpdateUrls.IsAllowedAssetRedirect(package.ChecksumsUrl)
            || package.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || package.FileName != Path.GetFileName(package.FileName))
        {
            throw new UpdateException(UpdateDownloadError.DisallowedUrl, "Installer URL not allowed.");
        }

        string folder;
        try
        {
            folder = Path.Combine(tempRoot, "rigvet-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateDownloadError.WriteFailed, ex.Message, ex);
        }

        try
        {
            var sumsBytes = await DownloadSmallAsync(package.ChecksumsUrl, UpdateEvaluator.MaxChecksumsBytes, cancellationToken).ConfigureAwait(false);
            if (!Sha256Sums.TryFind(Encoding.UTF8.GetString(sumsBytes), package.FileName, out var expected))
            {
                throw new UpdateException(UpdateDownloadError.ChecksumMissing, "SHA256SUMS has no entry for the installer.");
            }

            var path = Path.Combine(folder, package.FileName);
            var actual = await DownloadToFileAsync(package, path, progress, cancellationToken).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(actual, expected))
            {
                throw new UpdateException(UpdateDownloadError.ChecksumMismatch, "SHA-256 mismatch.");
            }

            return path;
        }
        catch
        {
            TryDelete(folder);
            throw;
        }
    }

    /// <summary>Deletes a download folder this client created (used by the app if launching the installer fails).</summary>
    public static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private async Task<byte[]> DownloadSmallAsync(Uri url, int maxBytes, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(_stallTimeout);
        try
        {
            using var response = await GetFollowingRedirectsAsync(url, stall.Token).ConfigureAwait(false);
            return await ReadCappedAsync(response.Content, maxBytes, stall.Token).ConfigureAwait(false)
                ?? throw new UpdateException(UpdateDownloadError.SizeMismatch, "SHA256SUMS is too large.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException(UpdateDownloadError.Timeout, "Timed out.");
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException(UpdateDownloadError.Offline, ex.Message, ex);
        }
    }

    private async Task<byte[]> DownloadToFileAsync(UpdatePackage package, string path, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(_stallTimeout);
        try
        {
            using var response = await GetFollowingRedirectsAsync(package.InstallerUrl, stall.Token).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is { } announced && announced != package.Size)
            {
                throw new UpdateException(UpdateDownloadError.SizeMismatch, "Content-Length differs from the asset size.");
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            await using (source.ConfigureAwait(false))
            {
                FileStream file;
                try
                {
                    file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new UpdateException(UpdateDownloadError.WriteFailed, ex.Message, ex);
                }

                await using (file.ConfigureAwait(false))
                {
                    var buffer = new byte[81920];
                    long received = 0;
                    progress?.Report(new UpdateDownloadProgress(0, package.Size));
                    while (true)
                    {
                        var n = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                        if (n == 0)
                        {
                            break;
                        }

                        received += n;
                        if (received > package.Size)
                        {
                            throw new UpdateException(UpdateDownloadError.SizeMismatch, "Download larger than announced.");
                        }

                        hash.AppendData(buffer, 0, n);
                        try
                        {
                            await file.WriteAsync(buffer.AsMemory(0, n), stall.Token).ConfigureAwait(false);
                        }
                        catch (IOException ex)
                        {
                            throw new UpdateException(UpdateDownloadError.WriteFailed, ex.Message, ex);
                        }

                        stall.CancelAfter(_stallTimeout);
                        progress?.Report(new UpdateDownloadProgress(received, package.Size));
                    }

                    if (received != package.Size)
                    {
                        throw new UpdateException(UpdateDownloadError.SizeMismatch, "Download shorter than announced.");
                    }
                }
            }

            return hash.GetHashAndReset();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException(UpdateDownloadError.Timeout, "Timed out.");
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException(UpdateDownloadError.Offline, ex.Message, ex);
        }
    }

    /// <summary>GET with manual redirects: every hop must be HTTPS to an allow-listed host. Returns a 200 response or throws.</summary>
    private async Task<HttpResponseMessage> GetFollowingRedirectsAsync(Uri url, CancellationToken ct)
    {
        var current = url;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!UpdateUrls.IsAllowedAssetRedirect(current))
            {
                throw new UpdateException(UpdateDownloadError.DisallowedUrl, "Download URL not allowed: " + current.Host);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.Accept.ParseAdd("application/octet-stream");
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location is null)
                {
                    throw new UpdateException(UpdateDownloadError.HttpStatus, "Redirect without a location.");
                }

                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }

            if (response.StatusCode != HttpStatusCode.OK)
            {
                response.Dispose();
                throw new UpdateException(UpdateDownloadError.HttpStatus, $"HTTP {code}");
            }

            return response;
        }

        throw new UpdateException(UpdateDownloadError.DisallowedUrl, "Too many redirects.");
    }

    /// <summary>Reads at most <paramref name="maxBytes"/>; null when the body is larger.</summary>
    private static async Task<byte[]?> ReadCappedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength > maxBytes)
        {
            return null;
        }

        var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var ms = new MemoryStream();
            var buffer = new byte[16384];
            int n;
            while ((n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (ms.Length + n > maxBytes)
                {
                    return null;
                }

                ms.Write(buffer, 0, n);
            }

            return ms.ToArray();
        }
    }
}
