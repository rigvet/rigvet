using System.Net;
using System.Text;

namespace Rigvet.Core.Tests.Updates;

/// <summary>Answers requests from a delegate and records them; tests never touch the network.</summary>
internal sealed class FakeHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    public static FakeHttpHandler Json(HttpStatusCode code, string body) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return respond(request, cancellationToken);
    }
}

internal static class ReleaseJson
{
    /// <summary>Shaped like GitHub's real "latest release" response (trimmed, extra fields kept to prove they're ignored).</summary>
    public static string For(string tag, bool prerelease = false, bool draft = false, string? htmlUrl = null, string? assetsJson = null)
    {
        var v = tag.TrimStart('v');
        htmlUrl ??= $"https://github.com/rigvet/rigvet/releases/tag/{tag}";
        assetsJson ??= $$"""
            [
              { "url": "https://api.github.com/repos/rigvet/rigvet/releases/assets/1", "id": 1, "name": "rigvet-{{v}}-win-x64-portable.exe",
                "content_type": "application/x-msdownload", "state": "uploaded", "size": 41234567,
                "browser_download_url": "https://github.com/rigvet/rigvet/releases/download/{{tag}}/rigvet-{{v}}-win-x64-portable.exe" },
              { "id": 2, "name": "rigvet-{{v}}-win-x64-setup.exe", "size": 12345678,
                "browser_download_url": "https://github.com/rigvet/rigvet/releases/download/{{tag}}/rigvet-{{v}}-win-x64-setup.exe" },
              { "id": 3, "name": "SHA256SUMS", "size": 250,
                "browser_download_url": "https://github.com/rigvet/rigvet/releases/download/{{tag}}/SHA256SUMS" }
            ]
            """;
        return $$"""
            {
              "url": "https://api.github.com/repos/rigvet/rigvet/releases/1",
              "html_url": "{{htmlUrl}}",
              "id": 123,
              "author": { "login": "kochetovmike", "id": 1 },
              "tag_name": "{{tag}}",
              "target_commitish": "main",
              "name": "rigvet {{v}}",
              "draft": {{(draft ? "true" : "false")}},
              "prerelease": {{(prerelease ? "true" : "false")}},
              "created_at": "2026-11-30T10:00:00Z",
              "published_at": "2026-12-01T12:34:56Z",
              "assets": {{assetsJson}},
              "body": "## Changes\n- things"
            }
            """;
    }
}
