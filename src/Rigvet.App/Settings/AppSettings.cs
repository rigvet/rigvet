using System.Text.Json.Serialization;

namespace Rigvet.App.Settings;

/// <summary>User choices persisted in <c>settings.json</c>.</summary>
public sealed class AppSettings
{
    public const string DarkTheme = "Dark";
    public const string LightTheme = "Light";

    /// <summary>"Dark" or "Light".</summary>
    public string Theme { get; set; } = DarkTheme;

    /// <summary>"en", "de" or "ru".</summary>
    public string Language { get; set; } = "en";

    /// <summary>First-launch defaults (fresh install or new portable copy): dark theme, English. The user can switch both.</summary>
    public static AppSettings CreateDefault() => new() { Theme = DarkTheme, Language = "en" };

    /// <summary>Repairs values from a hand-edited or older file.</summary>
    public AppSettings Normalize()
    {
        Theme = string.Equals(Theme, LightTheme, StringComparison.OrdinalIgnoreCase) ? LightTheme : DarkTheme;
        Language = Language?.ToLowerInvariant() switch
        {
            "de" => "de",
            "ru" => "ru",
            _ => "en",
        };
        return this;
    }
}

[JsonSerializable(typeof(AppSettings))]
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true)]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
