using System.Text.Json;
using Rigvet.Core.Updates;

namespace Rigvet.Core.Tests.Updates;

public sealed class UpdateEvaluatorTests
{
    private static readonly ReleaseVersion Current = new(0, 3, 0);

    private static GitHubRelease Parse(string json) => JsonSerializer.Deserialize(json, UpdatesJsonContext.Default.GitHubRelease)!;

    [Fact]
    public void Parses_github_release_json()
    {
        var r = Parse(ReleaseJson.For("v0.3.1"));
        Assert.Equal("v0.3.1", r.TagName);
        Assert.Equal("rigvet 0.3.1", r.Name);
        Assert.Equal("https://github.com/rigvet/rigvet/releases/tag/v0.3.1", r.HtmlUrl);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 12, 34, 56, TimeSpan.Zero), r.PublishedAt);
        Assert.False(r.Prerelease);
        Assert.False(r.Draft);
        Assert.Equal(3, r.Assets!.Count);
        Assert.Equal(12345678, r.Assets[1].Size);
        Assert.EndsWith("/v0.3.1/SHA256SUMS", r.Assets[2].BrowserDownloadUrl, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("v0.3.1", UpdateCheckStatus.UpdateAvailable)]
    [InlineData("v1.0.0", UpdateCheckStatus.UpdateAvailable)]
    [InlineData("v0.3.0", UpdateCheckStatus.UpToDate)]
    [InlineData("0.3.0", UpdateCheckStatus.UpToDate)]
    [InlineData("v0.2.8", UpdateCheckStatus.NewerThanLatest)]
    public void Compares_with_running_version(string tag, UpdateCheckStatus expected)
    {
        var result = UpdateEvaluator.Evaluate(Parse(ReleaseJson.For(tag)), Current);
        Assert.Equal(expected, result.Status);
        Assert.True(result.Succeeded);
        Assert.Equal(new Uri($"https://github.com/rigvet/rigvet/releases/tag/{tag}"), result.Latest!.ReleasePage);
    }

    [Fact]
    public void Drafts_and_prereleases_are_ignored()
    {
        Assert.Equal(UpdateCheckStatus.NoRelease, UpdateEvaluator.Evaluate(Parse(ReleaseJson.For("v9.0.0", prerelease: true)), Current).Status);
        Assert.Equal(UpdateCheckStatus.NoRelease, UpdateEvaluator.Evaluate(Parse(ReleaseJson.For("v9.0.0", draft: true)), Current).Status);
        Assert.Equal(UpdateCheckStatus.NoRelease, UpdateEvaluator.Evaluate(null, Current).Status);

        // A prerelease tag on a release not flagged as prerelease is still not offered.
        Assert.Equal(UpdateCheckStatus.BadResponse, UpdateEvaluator.Evaluate(Parse(ReleaseJson.For("v9.0.0-rc.1")), Current).Status);
    }

    [Theory]
    [InlineData("nightly")]
    [InlineData("v1.2")]
    public void Garbage_tag_is_a_bad_response(string tag) =>
        Assert.Equal(UpdateCheckStatus.BadResponse, UpdateEvaluator.Evaluate(Parse(ReleaseJson.For(tag)), Current).Status);

    [Theory]
    [InlineData("https://evil.example/rigvet/rigvet/releases/tag/v1.0.0")]
    [InlineData("http://github.com/rigvet/rigvet/releases/tag/v1.0.0")]
    [InlineData("https://github.com/someoneelse/rigvet/releases/tag/v1.0.0")]
    [InlineData("https://github.com.evil.example/rigvet/rigvet/")]
    [InlineData("javascript:alert(1)")]
    public void Release_page_outside_the_repo_is_rejected(string htmlUrl) =>
        Assert.Equal(UpdateCheckStatus.BadResponse, UpdateEvaluator.Evaluate(Parse(ReleaseJson.For("v1.0.0", htmlUrl: htmlUrl)), Current).Status);

    [Fact]
    public void Picks_setup_and_checksums_for_the_installer()
    {
        var result = UpdateEvaluator.Evaluate(Parse(ReleaseJson.For("v0.3.1")), Current);
        var p = result.Latest!.Installer!;
        Assert.Equal("rigvet-0.3.1-win-x64-setup.exe", p.FileName);
        Assert.Equal(new Uri("https://github.com/rigvet/rigvet/releases/download/v0.3.1/rigvet-0.3.1-win-x64-setup.exe"), p.InstallerUrl);
        Assert.Equal(new Uri("https://github.com/rigvet/rigvet/releases/download/v0.3.1/SHA256SUMS"), p.ChecksumsUrl);
        Assert.Equal(12345678, p.Size);
    }

    [Theory]
    // Setup asset from a different tag's folder.
    [InlineData("""[{"name":"rigvet-0.3.1-win-x64-setup.exe","size":10,"browser_download_url":"https://github.com/rigvet/rigvet/releases/download/v0.3.0/rigvet-0.3.1-win-x64-setup.exe"},{"name":"SHA256SUMS","size":1,"browser_download_url":"https://github.com/rigvet/rigvet/releases/download/v0.3.1/SHA256SUMS"}]""")]
    // Foreign host.
    [InlineData("""[{"name":"rigvet-0.3.1-win-x64-setup.exe","size":10,"browser_download_url":"https://evil.example/rigvet/rigvet/releases/download/v0.3.1/rigvet-0.3.1-win-x64-setup.exe"},{"name":"SHA256SUMS","size":1,"browser_download_url":"https://github.com/rigvet/rigvet/releases/download/v0.3.1/SHA256SUMS"}]""")]
    // No SHA256SUMS.
    [InlineData("""[{"name":"rigvet-0.3.1-win-x64-setup.exe","size":10,"browser_download_url":"https://github.com/rigvet/rigvet/releases/download/v0.3.1/rigvet-0.3.1-win-x64-setup.exe"}]""")]
    // Too large.
    [InlineData("""[{"name":"rigvet-0.3.1-win-x64-setup.exe","size":999999999,"browser_download_url":"https://github.com/rigvet/rigvet/releases/download/v0.3.1/rigvet-0.3.1-win-x64-setup.exe"},{"name":"SHA256SUMS","size":1,"browser_download_url":"https://github.com/rigvet/rigvet/releases/download/v0.3.1/SHA256SUMS"}]""")]
    // Query string smuggled into the URL.
    [InlineData("""[{"name":"rigvet-0.3.1-win-x64-setup.exe","size":10,"browser_download_url":"https://github.com/rigvet/rigvet/releases/download/v0.3.1/rigvet-0.3.1-win-x64-setup.exe?x=1"},{"name":"SHA256SUMS","size":1,"browser_download_url":"https://github.com/rigvet/rigvet/releases/download/v0.3.1/SHA256SUMS"}]""")]
    // Only the portable exe.
    [InlineData("""[{"name":"rigvet-0.3.1-win-x64-portable.exe","size":10,"browser_download_url":"https://github.com/rigvet/rigvet/releases/download/v0.3.1/rigvet-0.3.1-win-x64-portable.exe"},{"name":"SHA256SUMS","size":1,"browser_download_url":"https://github.com/rigvet/rigvet/releases/download/v0.3.1/SHA256SUMS"}]""")]
    // No assets at all.
    [InlineData("[]")]
    public void No_installer_offered_unless_everything_checks_out(string assets)
    {
        var result = UpdateEvaluator.Evaluate(Parse(ReleaseJson.For("v0.3.1", assetsJson: assets)), Current);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Null(result.Latest!.Installer);
    }

    [Theory]
    [InlineData("https://github.com/rigvet/rigvet/releases/download/v1.0.0/x.exe", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/123?sig=abc", true)]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/123/abc?x=1", true)]
    [InlineData("http://objects.githubusercontent.com/x", false)]
    [InlineData("https://objects.githubusercontent.com:8443/x", false)]
    [InlineData("https://user@objects.githubusercontent.com/x", false)]
    [InlineData("https://evil.githubusercontent.com/x", false)]
    [InlineData("https://githubusercontent.com.evil.example/x", false)]
    [InlineData("https://github.com/other/repo/releases/download/v1/x.exe", false)]
    [InlineData("https://140.82.121.3/rigvet/rigvet/", false)]
    public void Asset_hosts_are_allow_listed(string url, bool allowed) =>
        Assert.Equal(allowed, UpdateUrls.IsAllowedAssetRedirect(new Uri(url)));

    [Fact]
    public void Sha256sums_finds_the_exact_file()
    {
        var a = new string('a', 64);
        var b = new string('b', 64);
        var text = $"{a}  rigvet-0.3.1-win-x64-portable.exe\r\n{b} *rigvet-0.3.1-win-x64-setup.exe\n";
        Assert.True(Sha256Sums.TryFind(text, "rigvet-0.3.1-win-x64-setup.exe", out var hash));
        Assert.Equal(Convert.FromHexString(b), hash);
        Assert.True(Sha256Sums.TryFind(text, "rigvet-0.3.1-win-x64-portable.exe", out hash));
        Assert.Equal(Convert.FromHexString(a), hash);
        Assert.False(Sha256Sums.TryFind(text, "rigvet-0.3.1-win-x64-setup", out _));
        Assert.False(Sha256Sums.TryFind(text, "setup.exe", out _));
    }

    [Fact]
    public void Sha256sums_rejects_conflicts_and_bad_hex()
    {
        var a = new string('a', 64);
        var b = new string('b', 64);
        Assert.False(Sha256Sums.TryFind($"{a}  f.exe\n{b}  f.exe\n", "f.exe", out _));
        Assert.True(Sha256Sums.TryFind($"{a}  f.exe\n{a}  f.exe\n", "f.exe", out _));
        Assert.False(Sha256Sums.TryFind($"{new string('z', 64)}  f.exe\n", "f.exe", out _));
        Assert.False(Sha256Sums.TryFind(string.Empty, "f.exe", out _));
    }
}
