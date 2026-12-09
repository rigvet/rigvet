using Rigvet.Core.Models;

namespace Rigvet.App.ViewModels;

/// <summary>Colour role of a value or badge. Maps to the Success/Warning/Danger tokens; Normal uses regular text.</summary>
public enum Tone { Normal, Muted, Success, Warning, Danger }

/// <summary>A label/value row in a report card. Both strings are already localized and formatted.</summary>
public sealed record ReportField(string Label, string Value, Tone Tone = Tone.Normal)
{
    public bool IsSuccess => Tone == Tone.Success;
    public bool IsWarning => Tone == Tone.Warning;
    public bool IsDanger => Tone == Tone.Danger;
}

/// <summary>A small pill next to a title ("System", "NVMe", "Healthy", ...).</summary>
public sealed record Badge(string Text, Tone Tone = Tone.Normal)
{
    public bool IsSuccess => Tone == Tone.Success;
    public bool IsWarning => Tone == Tone.Warning;
    public bool IsDanger => Tone == Tone.Danger;
}

/// <summary>A titled card of fields, used by the Battery/CPU/GPU/Memory pages and the dashboard summary.</summary>
public sealed record ReportCard(string Title, IReadOnlyList<ReportField> Fields, IReadOnlyList<Badge>? Badges = null, string? Note = null)
{
    public IReadOnlyList<Badge> BadgeList => Badges ?? [];
    public bool HasBadges => Badges is { Count: > 0 };
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);
}

/// <summary>An entry of a page's Export menu.</summary>
public sealed record ExportOption(string Label, Func<Task> Execute);

public static class ToneExtensions
{
    public static Tone ToTone(this HealthVerdict verdict) => verdict switch
    {
        HealthVerdict.Healthy => Tone.Success,
        HealthVerdict.Warning => Tone.Warning,
        HealthVerdict.Failing => Tone.Danger,
        HealthVerdict.NotAvailableThroughAdapter => Tone.Muted,
        _ => Tone.Muted,
    };
}
