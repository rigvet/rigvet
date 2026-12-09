using System.Text.Json;

namespace Rigvet.Platform.Windows.Tests;

/// <summary>Loads recorded CIM output from tests/fixtures/windows (PowerShell ConvertTo-Json; serials anonymised).</summary>
internal static class Fixture
{
    public static JsonElement Load(string file)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "windows", file);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    /// <summary>A section as rows. ConvertTo-Json writes a single row as an object and no rows as null.</summary>
    public static IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows(JsonElement root, string section)
    {
        if (!root.TryGetProperty(section, out var el))
        {
            return [];
        }

        return el.ValueKind switch
        {
            JsonValueKind.Array => el.EnumerateArray().Select(ToRow).ToList(),
            JsonValueKind.Object => [ToRow(el)],
            _ => [],
        };
    }

    public static IReadOnlyDictionary<string, object?> Row(params (string Key, object? Value)[] values)
    {
        var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in values)
        {
            d[k] = v;
        }

        return d;
    }

    private static IReadOnlyDictionary<string, object?> ToRow(JsonElement obj)
    {
        var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in obj.EnumerateObject())
        {
            d[p.Name] = p.Value;
        }

        return d;
    }
}
