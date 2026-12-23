using System.Globalization;
using System.Text.Json;
using Rigvet.Core.Models;
using Rigvet.Core.OsTools;
using Rigvet.Platform.Windows.Cim;
using Rigvet.Platform.Windows.DeviceCheck;

namespace Rigvet.Platform.Windows.OsTools;

/// <summary>Pure CIM/registry → model mapping for the OS tools probes (unit-tested with fixture rows).</summary>
internal static class OsToolsMappers
{
    public static OsInfoReport MapOsInfo(
        IReadOnlyDictionary<string, object?>? os,
        IReadOnlyDictionary<string, object?>? computerSystem,
        IEnumerable<IReadOnlyDictionary<string, object?>> licensing,
        IEnumerable<IReadOnlyDictionary<string, object?>> antivirus,
        string? editionId,
        string? displayVersion,
        int? updateBuildRevision,
        string? uiLanguage,
        string? timeZone,
        DateOnly today)
    {
        var caption = os.Str("Caption");
        if (caption?.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase) == true)
        {
            caption = caption["Microsoft ".Length..];
        }

        var version = os.Str("Version");
        int? build = int.TryParse(os.Str("BuildNumber"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) ? b : null;
        if (build is null && Version.TryParse(version, out var parsed) && parsed.Build > 0)
        {
            build = parsed.Build;
        }

        if (version is not null && updateBuildRevision is { } ubr)
        {
            version += "." + ubr.ToString(CultureInfo.InvariantCulture);
        }

        var partOfDomain = computerSystem.Bool("PartOfDomain") == true;
        var edition = string.IsNullOrWhiteSpace(editionId) ? null : editionId.Trim();
        return new OsInfoReport(
            caption,
            edition,
            string.IsNullOrWhiteSpace(displayVersion) ? null : displayVersion.Trim(),
            version,
            build,
            os.Str("OSArchitecture"),
            os.Date("InstallDate"),
            os.Date("LastBootUpTime"),
            os.Str("CSName") ?? computerSystem.Str("Name"),
            partOfDomain ? null : computerSystem.Str("Workgroup"),
            partOfDomain ? computerSystem.Str("Domain") : null,
            string.IsNullOrWhiteSpace(uiLanguage) ? null : uiLanguage,
            string.IsNullOrWhiteSpace(timeZone) ? null : timeZone,
            DeviceCheckMappers.Activation(licensing.Select(r => r.Long("LicenseStatus"))),
            WindowsLifecycle.Evaluate(build, edition, today),
            [.. antivirus.Select(MapAntivirus).OfType<AntivirusProduct>()]);
    }

    /// <summary>
    /// Security Center's <c>productState</c>: bits 12–15 = 1 when real-time protection is on, bits 4–7 = 0 when signatures
    /// are up to date (the decoding Windows Security and every inventory tool use; Microsoft doesn't document it).
    /// </summary>
    public static AntivirusProduct? MapAntivirus(IReadOnlyDictionary<string, object?> row)
    {
        var name = row.Str("displayName");
        if (name is null)
        {
            return null;
        }

        var state = row.Long("productState");
        return new AntivirusProduct(
            name,
            state is { } s ? ((s >> 12) & 0xF) == 1 : null,
            state is { } u ? ((u >> 4) & 0xF) == 0 : null);
    }

    /// <summary>
    /// Win32_QuickFixEngineering rows, newest first. <c>InstalledOn</c> is a string: "M/d/yyyy" on most systems, but some
    /// write a hex FILETIME or a localized date; anything unreadable stays null.
    /// </summary>
    public static IReadOnlyList<InstalledUpdate> MapUpdates(IEnumerable<IReadOnlyDictionary<string, object?>> qfe) =>
        [.. qfe
            .Select(r => (Id: r.Str("HotFixID"), Description: r.Str("Description"), Date: ParseQfeDate(r.Str("InstalledOn"))))
            .Where(x => x.Id is not null && !x.Id.Equals("File 1", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(x => x.Date ?? DateTimeOffset.MinValue)
            .ThenByDescending(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .Select(x => new InstalledUpdate(x.Id!, x.Description, x.Date))];

    public static DateTimeOffset? ParseQfeDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var v = value.Trim();
        if (v.Length == 16 && long.TryParse(v, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var fileTime) && fileTime > 0)
        {
            try
            {
                return new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime).Date, TimeSpan.Zero);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        string[] formats = ["M/d/yyyy", "MM/dd/yyyy", "yyyy-MM-dd", "d.M.yyyy", "dd.MM.yyyy", "yyyyMMdd"];
        return DateTime.TryParseExact(v, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? new DateTimeOffset(d.Date, TimeSpan.Zero)
            : null;
    }

    /// <summary>Latest of the pause end times Settings writes (ISO 8601 strings), or null.</summary>
    public static DateTimeOffset? PausedUntil(params string?[] isoTimes)
    {
        DateTimeOffset? latest = null;
        foreach (var t in isoTimes)
        {
            if (DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) && (latest is null || d > latest))
            {
                latest = d;
            }
        }

        return latest;
    }

    /// <summary>Visual Studio instance from its installer <c>state.json</c> (ProgramData\Microsoft\VisualStudio\Packages\_Instances).</summary>
    public static VisualStudioInstance? MapVisualStudio(string stateJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(stateJson);
            var root = doc.RootElement;
            string? Get(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

            var name = root.TryGetProperty("localizedResources", out var res) && res.ValueKind == JsonValueKind.Array
                ? res.EnumerateArray().Select(r => Get(r, "title")).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t))
                : null;
            var product = root.TryGetProperty("product", out var prod) ? Get(prod, "id") : null;
            name ??= product;
            var version = Get(root, "installationVersion");
            var path = Get(root, "installationPath");
            return name is null && version is null ? null : new VisualStudioInstance(name ?? "Visual Studio", version, path);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
