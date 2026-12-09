using Rigvet.Core.Updates;

namespace Rigvet.Core.Tests.Updates;

public sealed class ReleaseVersionTests
{
    [Theory]
    [InlineData("0.3.0", 0, 3, 0, "")]
    [InlineData("v0.3.0", 0, 3, 0, "")]
    [InlineData("V1.20.300", 1, 20, 300, "")]
    [InlineData(" v2.0.1 ", 2, 0, 1, "")]
    [InlineData("1.0.0-beta.1", 1, 0, 0, "beta.1")]
    [InlineData("v1.0.0-rc.2+build.5", 1, 0, 0, "rc.2")]
    [InlineData("1.0.0+20261206", 1, 0, 0, "")]
    public void Parses_semver_with_optional_v(string text, int major, int minor, int patch, string pre)
    {
        Assert.True(ReleaseVersion.TryParse(text, out var v));
        Assert.Equal(new ReleaseVersion(major, minor, patch, pre), v);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("v")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("01.2.3")]
    [InlineData("1.2.x")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3-beta..1")]
    [InlineData("1.2.3-01")]
    [InlineData("1.2.3+")]
    [InlineData("-1.2.3")]
    [InlineData("1.2.99999999999")]
    [InlineData("vv1.2.3")]
    [InlineData("release-2026")]
    public void Rejects_garbage(string? text) => Assert.False(ReleaseVersion.TryParse(text, out _));

    [Theory]
    [InlineData("0.3.0", "0.3.1")]
    [InlineData("0.3.9", "0.4.0")]
    [InlineData("0.9.0", "0.10.0")]
    [InlineData("0.99.99", "1.0.0")]
    [InlineData("1.0.0-alpha", "1.0.0")]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1")]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta")]
    [InlineData("1.0.0-alpha.beta", "1.0.0-beta")]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11")]
    [InlineData("1.0.0-beta.11", "1.0.0-rc.1")]
    public void Orders_by_semver_precedence(string lower, string higher)
    {
        Assert.True(ReleaseVersion.TryParse(lower, out var a));
        Assert.True(ReleaseVersion.TryParse(higher, out var b));
        Assert.True(a < b);
        Assert.True(b > a);
        Assert.True(a.CompareTo(b) < 0 && b.CompareTo(a) > 0);
    }

    [Fact]
    public void Build_metadata_and_v_prefix_do_not_change_equality()
    {
        Assert.True(ReleaseVersion.TryParse("v1.2.3+abc", out var a));
        Assert.True(ReleaseVersion.TryParse("1.2.3", out var b));
        Assert.Equal(0, a.CompareTo(b));
        Assert.Equal("1.2.3", a.ToString());
        Assert.Equal("1.0.0-rc.1", new ReleaseVersion(1, 0, 0, "rc.1").ToString());
    }
}
