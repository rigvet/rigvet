namespace Rigvet.Core.Updates;

public enum UpdateCheckStatus
{
    /// <summary>The latest release is the running version.</summary>
    UpToDate,

    /// <summary>A newer release exists.</summary>
    UpdateAvailable,

    /// <summary>The running version is newer than the latest release (a development build).</summary>
    NewerThanLatest,

    /// <summary>GitHub has no published release (404, or only drafts/prereleases).</summary>
    NoRelease,

    /// <summary>GitHub could not be reached (no network, DNS, TLS, connection refused).</summary>
    Offline,

    /// <summary>No answer in time.</summary>
    Timeout,

    /// <summary>HTTP 403/429: GitHub's anonymous API limit (60 requests per hour per IP).</summary>
    RateLimited,

    /// <summary>Any other status code, a malformed body or a URL outside the allow-list.</summary>
    BadResponse,
}

/// <summary>The verified, downloadable installer of a release (only when the release carries both it and <c>SHA256SUMS</c>).</summary>
public sealed record UpdatePackage(string FileName, Uri InstallerUrl, long Size, Uri ChecksumsUrl);

/// <summary>What the latest release offers. All URLs have passed <see cref="UpdateUrls"/>.</summary>
public sealed record LatestRelease(ReleaseVersion Version, string Tag, DateTimeOffset? PublishedAt, Uri ReleasePage, UpdatePackage? Installer);

public sealed record UpdateCheckResult(UpdateCheckStatus Status, ReleaseVersion Current, LatestRelease? Latest = null, int? HttpStatus = null)
{
    public bool Succeeded => Status is UpdateCheckStatus.UpToDate or UpdateCheckStatus.UpdateAvailable or UpdateCheckStatus.NewerThanLatest;
}

/// <summary>Pure decision logic: turns GitHub's release JSON into an <see cref="UpdateCheckResult"/>.</summary>
public static class UpdateEvaluator
{
    public const string ChecksumsFileName = "SHA256SUMS";

    /// <summary>Upper bound for the installer download; the real setup is far smaller.</summary>
    public const long MaxInstallerBytes = 200L * 1024 * 1024;

    /// <summary>Upper bound for <c>SHA256SUMS</c>.</summary>
    public const int MaxChecksumsBytes = 64 * 1024;

    /// <summary>Installer asset name produced by <c>release.yml</c> for a version.</summary>
    public static string InstallerFileName(ReleaseVersion version) => $"rigvet-{version}-win-x64-setup.exe";

    public static UpdateCheckResult Evaluate(GitHubRelease? release, ReleaseVersion current)
    {
        if (release is null || release.Draft || release.Prerelease)
        {
            return new UpdateCheckResult(UpdateCheckStatus.NoRelease, current);
        }

        if (!ReleaseVersion.TryParse(release.TagName, out var latest) || latest.IsPrerelease
            || !UpdateUrls.IsRepoPage(release.HtmlUrl))
        {
            return new UpdateCheckResult(UpdateCheckStatus.BadResponse, current);
        }

        var info = new LatestRelease(latest, release.TagName!, release.PublishedAt, new Uri(release.HtmlUrl!), FindInstaller(release, latest));
        var c = current.CompareTo(latest);
        var status = c < 0 ? UpdateCheckStatus.UpdateAvailable : c == 0 ? UpdateCheckStatus.UpToDate : UpdateCheckStatus.NewerThanLatest;
        return new UpdateCheckResult(status, current, info);
    }

    /// <summary>
    /// The setup asset plus <c>SHA256SUMS</c>, both exactly at <c>…/releases/download/vX.Y.Z/&lt;name&gt;</c> of this
    /// repository, with a plausible size. Null when anything doesn't fit, so the app never offers an unverifiable update.
    /// </summary>
    public static UpdatePackage? FindInstaller(GitHubRelease release, ReleaseVersion version)
    {
        var tag = release.TagName;
        if (tag is null || tag != "v" + version || release.Assets is not { } assets)
        {
            return null;
        }

        var name = InstallerFileName(version);
        var setup = assets.Where(a => a.Name == name).ToList();
        var sums = assets.Where(a => a.Name == ChecksumsFileName).ToList();
        if (setup is not [var s] || sums is not [var h])
        {
            return null;
        }

        if (s.Size <= 0 || s.Size > MaxInstallerBytes
            || !UpdateUrls.IsReleaseAsset(s.BrowserDownloadUrl, tag, name)
            || !UpdateUrls.IsReleaseAsset(h.BrowserDownloadUrl, tag, ChecksumsFileName))
        {
            return null;
        }

        return new UpdatePackage(name, new Uri(s.BrowserDownloadUrl!), s.Size, new Uri(h.BrowserDownloadUrl!));
    }
}
