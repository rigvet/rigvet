using System.Globalization;
using Rigvet.Core.DeviceCheck;

namespace Rigvet.Core.Reports;

/// <summary>Colour scheme of an exported HTML report.</summary>
public enum ReportTheme
{
    /// <summary>Follows the viewer's system setting (<c>prefers-color-scheme</c>), dark when it has none.</summary>
    System,

    /// <summary>Always dark, like the app's dark theme.</summary>
    Dark,

    /// <summary>Always light, like the app's light theme.</summary>
    Light,
}

/// <summary>
/// How an HTML report looks and reads. The app passes its current theme and language, so the file matches what the user
/// sees; <see cref="Default"/> (system scheme, English, invariant numbers) is for tests and headless callers.
/// </summary>
public sealed record HtmlReportOptions
{
    public static HtmlReportOptions Default { get; } = new();

    public ReportTheme Theme { get; init; } = ReportTheme.System;

    /// <summary>
    /// Language of the labels (<c>ReportStrings{,.de,.ru}.resx</c>, English when not translated) and the format of numbers and
    /// dates. Invariant means English with invariant formats.
    /// </summary>
    public CultureInfo Culture { get; init; } = CultureInfo.InvariantCulture;

    /// <summary>Localized name of a device check item; null keeps the English <see cref="DeviceCheckItem.Name"/>.</summary>
    public Func<DeviceCheckItem, string>? CheckItemName { get; init; }

    /// <summary>Localized explanation of a device check item; null keeps the English <see cref="DeviceCheckItem.Explanation"/>.</summary>
    public Func<DeviceCheckItem, string>? CheckItemExplanation { get; init; }
}
