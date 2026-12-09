using CommunityToolkit.Mvvm.ComponentModel;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Crashes;
using Rigvet.Core.Models;

namespace Rigvet.App.ViewModels;

/// <summary>Crash history: blue screens, unexpected shutdowns and app crashes/hangs from the event logs, grouped.</summary>
public sealed partial class CrashesViewModel : PageViewModel
{
    private CrashReport? _data;

    public CrashesViewModel(AppServices services) : base(services, PageKind.Crashes)
    {
        Section = new ProbeSection(services);
    }

    protected override string TitleKey => "Nav_Crashes";

    public override string? Subtitle => L["Crash_Subtitle"];

    public ProbeSection Section { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSystemGroups))]
    public partial IReadOnlyList<CrashGroupItem> SystemGroups { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppGroups))]
    public partial IReadOnlyList<CrashGroupItem> AppGroups { get; set; } = [];

    [ObservableProperty]
    public partial string? Summary { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial bool IsTruncated { get; set; }

    public bool HasSystemGroups => SystemGroups.Count > 0;
    public bool HasAppGroups => AppGroups.Count > 0;

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        _data = await RunProbeAsync(Section, ct => Services.Backend.Crashes.GetAsync(ct), cancellationToken);
        Rebuild();
    }

    protected override void Relocalize()
    {
        Section.Relocalize();
        Rebuild();
    }

    private void Rebuild()
    {
        var d = _data;
        var groups = d?.Groups ?? [];
        SystemGroups = groups.Where(g => g.Kind is CrashKind.BlueScreen or CrashKind.UnexpectedShutdown).Select(ToItem).ToList();
        AppGroups = groups.Where(g => g.Kind is CrashKind.AppCrash or CrashKind.AppHang).Select(ToItem).ToList();
        IsEmpty = d is not null && groups.Count == 0;
        IsTruncated = d?.Truncated == true;

        Summary = d is null
            ? null
            : L.Format("Crash_Summary",
                Count(groups, CrashKind.BlueScreen), Count(groups, CrashKind.UnexpectedShutdown),
                Count(groups, CrashKind.AppCrash) + Count(groups, CrashKind.AppHang), d.Days);
    }

    private static int Count(IReadOnlyList<CrashGroup> groups, CrashKind kind) => groups.Where(g => g.Kind == kind).Sum(g => g.Count);

    internal static CrashGroupItem ToItem(CrashGroup g)
    {
        var title = g.Kind switch
        {
            CrashKind.BlueScreen => g.BugCheckName is { } n ? $"{n} ({g.Name})" : L.Format("Crash_BlueScreenCode", g.Name),
            CrashKind.UnexpectedShutdown => L["Crash_UnexpectedShutdown"],
            _ => Fmt.Text(g.Name),
        };

        var kind = g.Kind switch
        {
            CrashKind.BlueScreen => L["Crash_KindBlueScreen"],
            CrashKind.UnexpectedShutdown => L["Crash_KindShutdown"],
            CrashKind.AppCrash => L["Crash_KindAppCrash"],
            _ => L["Crash_KindAppHang"],
        };

        var details = L.Format("Crash_Details", kind, g.Count, g.LastSeen.LocalDateTime.ToString("g", L.Culture));
        if (g.Modules.Count > 0)
        {
            details += " · " + L.Format("Crash_Modules", string.Join(", ", g.Modules));
        }

        return new CrashGroupItem(title, details, Explain(g), g.Kind == CrashKind.BlueScreen);
    }

    private static string? Explain(CrashGroup g)
    {
        if (g.Kind == CrashKind.UnexpectedShutdown)
        {
            return L["Crash_ShutdownExplanation"];
        }

        if (g.BugCheckCode is not { } code)
        {
            return null;
        }

        var localized = L["Crash_Bug_" + BugCheckCodes.Format(code)[2..]];
        return !localized.StartsWith('[') ? localized : g.Explanation ?? L["Crash_UnknownBugCheck"];
    }
}

public sealed record CrashGroupItem(string Title, string Details, string? Explanation, bool IsBlueScreen)
{
    public bool HasExplanation => !string.IsNullOrWhiteSpace(Explanation);
}
