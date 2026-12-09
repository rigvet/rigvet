namespace Rigvet.Core.Updates;

/// <summary>
/// The only places the update check and download may talk to. Everything taken from GitHub's response (release page,
/// asset URLs) and every redirect is checked against these rules before it is opened or requested.
/// </summary>
public static class UpdateUrls
{
    public const string Owner = "rigvet";
    public const string Repo = "rigvet";

    /// <summary>GitHub REST endpoint for the latest published (non-draft, non-prerelease) release.</summary>
    public static readonly Uri LatestReleaseApi = new($"https://api.github.com/repos/{Owner}/{Repo}/releases/latest");

    /// <summary>Prefix every page we open in the browser must have.</summary>
    public const string RepoPrefix = $"https://github.com/{Owner}/{Repo}/";

    /// <summary>Hosts a release-asset download may be redirected to (GitHub's release-asset storage).</summary>
    public static readonly IReadOnlyList<string> AssetRedirectHosts =
        ["github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"];

    /// <summary>True for an HTTPS page of this repository on github.com (release notes, releases list).</summary>
    public static bool IsRepoPage(string? url) =>
        TryStrictHttps(url, out var uri)
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsoluteUri.StartsWith(RepoPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The download prefix for one release tag: <c>https://github.com/rigvet/rigvet/releases/download/vX.Y.Z/</c>.</summary>
    public static string DownloadPrefix(string tag) => $"{RepoPrefix}releases/download/{tag}/";

    /// <summary>True when <paramref name="url"/> is exactly the download URL of <paramref name="fileName"/> in release <paramref name="tag"/>.</summary>
    public static bool IsReleaseAsset(string? url, string tag, string fileName) =>
        TryStrictHttps(url, out var uri)
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrEmpty(uri.Query)
        && string.IsNullOrEmpty(uri.Fragment)
        && string.Equals(uri.AbsoluteUri, DownloadPrefix(tag) + Uri.EscapeDataString(fileName), StringComparison.Ordinal);

    /// <summary>True for a URL a release download may request or be redirected to: HTTPS, default port, one of <see cref="AssetRedirectHosts"/> (on github.com only this repository).</summary>
    public static bool IsAllowedAssetRedirect(Uri? uri) =>
        uri is { IsAbsoluteUri: true }
        && TryStrictHttps(uri.AbsoluteUri, out var u)
        && AssetRedirectHosts.Contains(u.Host, StringComparer.OrdinalIgnoreCase)
        && (!u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || u.AbsoluteUri.StartsWith(RepoPrefix, StringComparison.OrdinalIgnoreCase));

    private static bool TryStrictHttps(string? url, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (parsed.Scheme != Uri.UriSchemeHttps || !parsed.IsDefaultPort || parsed.UserInfo.Length > 0 || parsed.HostNameType != UriHostNameType.Dns)
        {
            return false;
        }

        uri = parsed;
        return true;
    }
}
