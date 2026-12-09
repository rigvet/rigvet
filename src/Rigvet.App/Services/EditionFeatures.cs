using Rigvet.App.ViewModels;
using Rigvet.Core.Abstractions;

namespace Rigvet.App.Services;

/// <summary>
/// What each <see cref="AppEdition"/> shows (docs/limited-edition.md). The limited edition's backend already refuses
/// elevation and the helper; this only keeps the UI from offering what can't work there.
/// </summary>
public static class EditionFeatures
{
    /// <summary>Pages that only make sense with the elevated helper.</summary>
    private static readonly HashSet<PageKind> AdminPages = [PageKind.Format, PageKind.Flash, PageKind.AuditLog];

    public static bool IsPageAvailable(this AppEdition edition, PageKind kind) => edition.AllowsElevation() || !AdminPages.Contains(kind);

    /// <summary>Clean up items that the elevated helper deletes (system folders).</summary>
    public static bool ShowsAdminCleanup(this AppEdition edition) => edition.AllowsElevation();

    /// <summary>The Home page's "Check for updates" (downloads and runs the installer).</summary>
    public static bool ShowsUpdateCheck(this AppEdition edition) => edition.AllowsSelfUpdate();

    /// <summary>The Home page's note that this is the store edition and where the full version is.</summary>
    public static bool ShowsEditionNote(this AppEdition edition) => edition == AppEdition.Limited;
}
