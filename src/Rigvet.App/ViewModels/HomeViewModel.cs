using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Services;
using Rigvet.Core.Abstractions;

namespace Rigvet.App.ViewModels;

/// <summary>A page link in the Home feature tree; clicking it opens the page.</summary>
public sealed class HomeEntry(string title, string description, IRelayCommand open)
{
    public string Title { get; } = title;
    public string Description { get; } = description;
    public IRelayCommand Open { get; } = open;
}

/// <summary>One branch of the Home feature tree (a sidebar section), with an optional status tag.</summary>
public sealed record HomeBranch(string Title, string? Tag, IReadOnlyList<HomeEntry> Entries)
{
    public bool HasTag => Tag is not null;
}

/// <summary>
/// Start page: what Rigvet is, a feature tree built from the sidebar sections (so it never drifts from the real
/// navigation), a version/update card and an About block. It has no data to load, nothing polls, and the update
/// check runs only when the user presses its button.
/// </summary>
public sealed partial class HomeViewModel : PageViewModel
{
    public const string WebsiteUrl = "https://rigvet.github.io/";
    public const string AuthorUrl = "https://kochetovmike.github.io/";
    public const string SourceUrl = "https://github.com/rigvet/rigvet";
    public const string PrivacyUrl = "https://github.com/rigvet/rigvet/blob/main/PRIVACY.md";

    private readonly IReadOnlyList<NavGroup> _groups;
    private readonly Action<PageKind> _navigate;

    /// <param name="updates">Update-check dependencies; null uses the real GitHub client (tests pass fakes).</param>
    public HomeViewModel(AppServices services, IReadOnlyList<NavGroup> groups, Action<PageKind> navigate, UpdateEnvironment? updates = null)
        : base(services, PageKind.Home)
    {
        _groups = groups;
        _navigate = navigate;
        Branches = Build();
        Update = new UpdateCardViewModel(updates ?? UpdateEnvironment.CreateDefault());
    }

    /// <summary>Version and "Check for updates" card. Makes no request until its button is pressed.</summary>
    public UpdateCardViewModel Update { get; }

    /// <summary>False in the store edition: the store updates the app (EditionFeatures).</summary>
    public bool ShowUpdateCheck => Services.Edition.ShowsUpdateCheck();

    /// <summary>The store edition's note that this is not the full version.</summary>
    public bool ShowEditionNote => Services.Edition.ShowsEditionNote();

    protected override string TitleKey => "Home_Title";

    public override string? Subtitle => L["Home_Subtitle"];

    public override bool CanRefresh => false;

    public IReadOnlyList<string> Highlights { get; private set; } = [];

    public IReadOnlyList<HomeBranch> Branches { get; private set; }

    public string VersionText => L.Format("Home_Version", AppServices.AppVersion);

    public static string Website => WebsiteUrl;
    public static string AuthorSite => AuthorUrl;
    public static string Source => SourceUrl;
    public static string Privacy => PrivacyUrl;

    protected override Task LoadAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    protected override void Relocalize()
    {
        Branches = Build();
        OnPropertyChanged(nameof(Highlights));
        OnPropertyChanged(nameof(Branches));
        OnPropertyChanged(nameof(VersionText));
        Update.Relocalize();
    }

    protected override void DisposeCore() => Update.Dispose();

    private IReadOnlyList<HomeBranch> Build()
    {
        Highlights = [L["Home_Point1"], L["Home_Point2"], L["Home_Point3"], L["Home_Point4"],
            L[Services.Edition == AppEdition.Limited ? "Home_Point5Limited" : "Home_Point5"]];
        // Pages next to Home (Device check) get their own branch; Home itself is this page.
        return
        [
            .. _groups.Select(g => (Group: g, Items: g.Items.Where(i => i.Kind != PageKind.Home).ToList()))
                .Where(x => x.Items.Count > 0)
                .Select(x => new HomeBranch(
                    x.Group.TitleKey is { } key ? L[key] : L["Check_HomeBranch"],
                    x.Group.Note,
                    [.. x.Items.Select(i => new HomeEntry(L[i.TitleKey], L["HomeDesc_" + i.Kind], new RelayCommand(() => _navigate(i.Kind))))])),
        ];
    }
}
