using System.Globalization;
using System.Text.Json;

namespace Rigvet.Platform.Windows.Cim;

/// <summary>A CIM instance flattened to a case-insensitive property bag (also what the JSON fixtures deserialize to).</summary>
internal sealed class Row : Dictionary<string, object?>
{
    public Row() : base(StringComparer.OrdinalIgnoreCase) { }

    public Row(IEnumerable<KeyValuePair<string, object?>> values) : this()
    {
        foreach (var kv in values)
        {
            this[kv.Key] = kv.Value;
        }
    }
}

/// <summary>
/// Lenient conversions for CIM property values. Values may be CLR primitives (from MMI), <see cref="JsonElement"/>s (from fixtures),
/// arrays, or null. Every getter returns null rather than throwing.
/// </summary>
internal static class Props
{
    public static object? Raw(this IReadOnlyDictionary<string, object?>? row, string name)
    {
        if (row is null || !row.TryGetValue(name, out var value))
        {
            return null;
        }

        if (value is JsonElement je)
        {
            return je.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.String => je.GetString(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => je.TryGetInt64(out var l) ? l : je.GetDouble(),
                JsonValueKind.Array => je.EnumerateArray().Select(e => e.ValueKind switch
                {
                    JsonValueKind.String => (object?)e.GetString(),
                    JsonValueKind.Number => e.TryGetInt64(out var l2) ? l2 : e.GetDouble(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null,
                }).ToArray(),
                _ => je.GetRawText(),
            };
        }

        return value;
    }

    /// <summary>Trimmed string, or null when missing/blank.</summary>
    public static string? Str(this IReadOnlyDictionary<string, object?>? row, string name)
    {
        var value = row.Raw(name);
        var s = value switch
        {
            null => null,
            string str => str,
            char c => c == '\0' ? null : c.ToString(),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
        s = s?.Trim().TrimEnd('\0').Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    public static long? Long(this IReadOnlyDictionary<string, object?>? row, string name) => ToLong(row.Raw(name));

    public static int? Int(this IReadOnlyDictionary<string, object?>? row, string name)
    {
        var l = row.Long(name);
        return l is >= int.MinValue and <= int.MaxValue ? (int)l.Value : null;
    }

    public static double? Double(this IReadOnlyDictionary<string, object?>? row, string name)
    {
        var value = row.Raw(name);
        return value switch
        {
            null => null,
            double d => d,
            float f => f,
            string s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null,
            IConvertible c when value is not bool => SafeConvert(() => c.ToDouble(CultureInfo.InvariantCulture)),
            _ => null,
        };
    }

    public static bool? Bool(this IReadOnlyDictionary<string, object?>? row, string name)
    {
        var value = row.Raw(name);
        return value switch
        {
            null => null,
            bool b => b,
            string s when bool.TryParse(s, out var b) => b,
            string => null,
            _ => ToLong(value) is { } l ? l != 0 : null,
        };
    }

    public static DateTimeOffset? Date(this IReadOnlyDictionary<string, object?>? row, string name)
    {
        var value = row.Raw(name);
        switch (value)
        {
            case DateTime dt:
                return dt.Kind == DateTimeKind.Unspecified ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)) : new DateTimeOffset(dt);
            case DateTimeOffset dto:
                return dto;
            case string s when !string.IsNullOrWhiteSpace(s):
                if (TryParseDmtf(s, out var dmtf))
                {
                    return dmtf;
                }

                return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
            default:
                return null;
        }
    }

    public static IReadOnlyList<string> Strings(this IReadOnlyDictionary<string, object?>? row, string name)
    {
        var value = row.Raw(name);
        return value switch
        {
            null => [],
            string s => string.IsNullOrWhiteSpace(s) ? [] : [s],
            System.Collections.IEnumerable e => e.Cast<object?>().Select(o => o?.ToString()).Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o!).ToArray(),
            _ => [value.ToString() ?? string.Empty],
        };
    }

    public static long? ToLong(object? value) => value switch
    {
        null => null,
        bool => null,
        long l => l,
        int i => i,
        uint u => u,
        ulong ul => ul <= long.MaxValue ? (long)ul : null,
        short s => s,
        ushort us => us,
        byte b => b,
        sbyte sb => sb,
        char c => c,
        double d when !double.IsNaN(d) && d is >= long.MinValue and <= long.MaxValue => (long)d,
        float f when !float.IsNaN(f) => (long)f,
        decimal m => (long)m,
        string s => long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : null,
        _ => null,
    };

    /// <summary>Parses a WMI DMTF datetime such as <c>20260617000000.000000-000</c> (offset in minutes).</summary>
    public static bool TryParseDmtf(string s, out DateTimeOffset result)
    {
        result = default;
        if (s.Length < 14 || !s[..14].All(char.IsAsciiDigit))
        {
            return false;
        }

        if (!DateTime.TryParseExact(s[..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            return false;
        }

        var offset = TimeSpan.Zero;
        if (s.Length >= 25 && (s[21] == '+' || s[21] == '-') && int.TryParse(s[22..25], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
        {
            offset = TimeSpan.FromMinutes(s[21] == '-' ? -minutes : minutes);
        }

        result = new DateTimeOffset(dt, offset);
        return true;
    }

    private static double? SafeConvert(Func<double> f)
    {
        try
        {
            return f();
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }
}
