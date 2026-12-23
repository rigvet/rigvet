using Rigvet.Core.Models;
using Rigvet.Platform.Windows.OsTools;
using static Rigvet.Platform.Windows.Tests.Fixture;

namespace Rigvet.Platform.Windows.Tests;

public class OsToolsMapperTests
{
    private static readonly DateOnly Today = new(2026, 12, 23);

    [Fact]
    public void OsInfo_maps_caption_build_ubr_workgroup_activation_support_and_antivirus()
    {
        var r = OsToolsMappers.MapOsInfo(
            Row(("Caption", "Microsoft Windows 11 Pro"), ("Version", "10.0.26200"), ("BuildNumber", "26200"), ("OSArchitecture", "64-bit"),
                ("InstallDate", "20250301101500.000000+060"), ("LastBootUpTime", "20261220080000.000000+060"), ("CSName", "DESKTOP-7Q2K")),
            Row(("Name", "DESKTOP-7Q2K"), ("PartOfDomain", false), ("Workgroup", "WORKGROUP"), ("Domain", "WORKGROUP")),
            [Row(("LicenseStatus", 1L))],
            [Row(("displayName", "Windows Defender"), ("productState", 397568L))],
            "Professional", "25H2", 7462, "en-US", "W. Europe Standard Time", Today);

        Assert.Equal("Windows 11 Pro", r.ProductName);
        Assert.Equal("10.0.26200.7462", r.Version);
        Assert.Equal(26200, r.Build);
        Assert.Equal("25H2", r.DisplayVersion);
        Assert.Equal("WORKGROUP", r.Workgroup);
        Assert.Null(r.Domain);
        Assert.Equal(WindowsActivation.Licensed, r.Activation);
        Assert.Equal(WindowsSupportState.Supported, r.Support.State);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.FromHours(1)), r.LastBootTime);
        var av = Assert.Single(r.Antivirus);
        Assert.True(av.Enabled);
        Assert.True(av.UpToDate);
    }

    [Fact]
    public void OsInfo_domain_joined_and_missing_rows()
    {
        var r = OsToolsMappers.MapOsInfo(
            Row(("Caption", "Microsoft Windows 10 Enterprise"), ("Version", "10.0.19045")),
            Row(("PartOfDomain", true), ("Domain", "corp.contoso.com"), ("Workgroup", null)),
            [], [], "Enterprise", null, null, null, null, Today);
        Assert.Equal("corp.contoso.com", r.Domain);
        Assert.Null(r.Workgroup);
        Assert.Equal(19045, r.Build); // from Version when BuildNumber is missing
        Assert.Equal(WindowsActivation.Unknown, r.Activation);
        Assert.Equal(WindowsSupportState.Ended, r.Support.State);
        Assert.Empty(r.Antivirus);
    }

    [Theory]
    [InlineData(397568L, true, true)]   // 0x061100: Defender on, up to date
    [InlineData(393472L, false, true)]  // 0x060100: off, up to date
    [InlineData(397584L, true, false)]  // 0x061110: on, out of date
    [InlineData(266240L, true, true)]   // 0x041000: third-party on, up to date
    public void Antivirus_product_state_is_decoded(long state, bool enabled, bool upToDate)
    {
        var av = OsToolsMappers.MapAntivirus(Row(("displayName", "AV"), ("productState", state)))!;
        Assert.Equal(enabled, av.Enabled);
        Assert.Equal(upToDate, av.UpToDate);
    }

    [Fact]
    public void Antivirus_without_name_is_skipped() => Assert.Null(OsToolsMappers.MapAntivirus(Row(("productState", 397568L))));

    [Theory]
    [InlineData("12/10/2026", 2026, 12, 10)]
    [InlineData("1/5/2025", 2025, 1, 5)]
    [InlineData("2026-03-04", 2026, 3, 4)]
    [InlineData("01dabc1234567800", 2024, 7, 15)]
    public void Qfe_dates_parse(string raw, int y, int m, int d)
    {
        var parsed = OsToolsMappers.ParseQfeDate(raw);
        Assert.NotNull(parsed);
        if (raw.Length == 16)
        {
            Assert.Equal(DateTime.FromFileTimeUtc(Convert.ToInt64(raw, 16)).Date, parsed.Value.Date);
        }
        else
        {
            Assert.Equal(new DateTime(y, m, d), parsed.Value.Date);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a date")]
    [InlineData(null)]
    public void Qfe_bad_dates_are_null(string? raw) => Assert.Null(OsToolsMappers.ParseQfeDate(raw));

    [Fact]
    public void Updates_are_newest_first_deduplicated_and_skip_placeholders()
    {
        var list = OsToolsMappers.MapUpdates(
        [
            Row(("HotFixID", "KB5043080"), ("Description", "Update"), ("InstalledOn", "9/12/2026")),
            Row(("HotFixID", "KB5048667"), ("Description", "Security Update"), ("InstalledOn", "12/10/2026")),
            Row(("HotFixID", "kb5048667"), ("Description", "Security Update"), ("InstalledOn", "12/10/2026")),
            Row(("HotFixID", "File 1"), ("Description", "Update"), ("InstalledOn", "")),
            Row(("HotFixID", "KB5000001"), ("Description", "Update"), ("InstalledOn", null)),
        ]);
        Assert.Equal(["KB5048667", "KB5043080", "KB5000001"], list.Select(u => u.Id));
        Assert.Null(list[2].InstalledOn);
    }

    [Fact]
    public void Pause_takes_the_latest_end_time() =>
        Assert.Equal(new DateTimeOffset(2027, 1, 5, 8, 0, 0, TimeSpan.Zero),
            OsToolsMappers.PausedUntil("2026-12-29T08:00:00Z", null, "2027-01-05T08:00:00Z", "garbage"));

    [Fact]
    public void Visual_studio_state_json_is_read()
    {
        const string json = """
            { "installationName": "VisualStudio/17.12.3+35527.113", "installationPath": "C:\\Program Files\\Microsoft Visual Studio\\2022\\Community",
              "installationVersion": "17.12.35527.113", "product": { "id": "Microsoft.VisualStudio.Product.Community" },
              "localizedResources": [ { "language": "en-us", "title": "Visual Studio Community 2022" } ] }
            """;
        var vs = OsToolsMappers.MapVisualStudio(json)!;
        Assert.Equal("Visual Studio Community 2022", vs.Name);
        Assert.Equal("17.12.35527.113", vs.Version);
        Assert.EndsWith("Community", vs.Path, StringComparison.Ordinal);
        Assert.Null(OsToolsMappers.MapVisualStudio("{ not json"));
        Assert.Equal("Microsoft.VisualStudio.Product.BuildTools", OsToolsMappers.MapVisualStudio("""{ "product": { "id": "Microsoft.VisualStudio.Product.BuildTools" } }""")!.Name);
    }
}

/// <summary>Runs the OS tools probes on the machine running the tests: they must work without admin rights.</summary>
public class OsToolsSmokeTests(ITestOutputHelper output)
{
    private static readonly WindowsPlatformBackend Backend = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OsInfo()
    {
        var r = await Backend.OsInfo.GetAsync(Ct);
        Assert.Equal(ProbeStatus.Ok, r.Status);
        Assert.NotNull(r.Data!.Build);
        Assert.False(string.IsNullOrEmpty(r.Data.ProductName));
        output.WriteLine((r.Data with { ComputerName = "<redacted>" }).ToString());
        output.WriteLine(r.Data.Support.ToString());
    }

    [Fact]
    public async Task Updates()
    {
        var r = await Backend.Updates.GetAsync(Ct);
        Assert.Equal(ProbeStatus.Ok, r.Status);
        output.WriteLine($"{r.Data!.Updates.Count} updates, reboot: {string.Join(",", r.Data.RebootReasons)}, service {r.Data.ServiceState}/{r.Data.ServiceStartMode}");
    }

    [Fact]
    public async Task DevTools()
    {
        var r = await Backend.DevTools.GetAsync(Ct);
        Assert.Equal(ProbeStatus.Ok, r.Status);
        Assert.NotEmpty(r.Data!.Path);
        // Windows always has these on PATH.
        Assert.Contains(r.Data.Tools, t => t.Id == "curl" && t.Found);
        foreach (var t in r.Data.Tools.Where(t => t.Found))
        {
            output.WriteLine($"{t.Name}: {t.Version} ({(t.IsAppAlias ? "alias" : "file")})");
        }

        output.WriteLine($"SDKs: {string.Join(", ", r.Data.DotnetSdks)}; WSL: {r.Data.Wsl.Count}; PATH {r.Data.PathLength} chars");
    }
}
