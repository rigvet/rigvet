using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Rigvet.App.Localization;
using Rigvet.App.Settings;
using Rigvet.App.Tasks;
using Rigvet.App.ViewModels;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Reports;

namespace Rigvet.App.Services;

/// <summary>Manual composition root: everything a view model may need, created once at startup.</summary>
public sealed class AppServices
{
    /// <param name="edition">Defaults to <see cref="Edition"/> (build-time value, or <c>--limited</c>); tests pass it.</param>
    public AppServices(IPlatformBackend backend, SettingsStore settingsStore, AppSettings settings, AppEdition? edition = null)
    {
        Edition = edition ?? CurrentEdition;
        // The limited edition never sees the real elevation or helper: nothing behind Services.Backend can reach them.
        Backend = Edition.AllowsElevation() || backend is LimitedPlatformBackend ? backend : new LimitedPlatformBackend(backend);
        SettingsStore = settingsStore;
        Settings = settings;
        Tasks = new TaskManager(new HistoryStore(HistoryStore.ResolvePath(settingsStore.FilePath,
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))));
    }

    public IPlatformBackend Backend { get; }

    /// <summary>Full or Limited (store builds); see docs/limited-edition.md and <see cref="EditionFeatures"/>.</summary>
    public AppEdition Edition { get; }

    /// <summary>The edition this exe was built as (<c>-p:RigvetEdition=Limited</c>), stamped as assembly metadata.</summary>
    public static AppEdition BuildEdition { get; } = AppEditionExtensions.Parse(
        typeof(AppServices).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "RigvetEdition")?.Value);

    /// <summary>
    /// The edition this run uses: <see cref="BuildEdition"/>, or Limited when a Full build is started with <c>--limited</c>
    /// (to preview the store build). A Limited build can't become Full.
    /// </summary>
    public static AppEdition CurrentEdition { get; set; } = BuildEdition;
    public SettingsStore SettingsStore { get; }
    public AppSettings Settings { get; }
    public Localizer L => Localizer.Instance;

    /// <summary>Long runs of the tool pages; they outlive the page that started them.</summary>
    public TaskManager Tasks { get; }

    /// <summary>Opens a page (set by the main window's view model); pages use it for links such as Audit log -> History.</summary>
    public Action<PageKind>? Navigate { get; set; }

    /// <summary>Set by the main window once it has a TopLevel (save dialogs need one).</summary>
    public IFileSaver? FileSaver { get; set; }

    public static string AppVersion { get; } =
        typeof(AppServices).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    /// <summary>
    /// <c>--dry-run</c>: destructive tools go through every check and log each step, but the helper writes and deletes nothing.
    /// </summary>
    public static bool DryRun { get; set; }

    /// <summary>Picks the platform backend for this OS (manual DI, no container).</summary>
    public static IPlatformBackend CreatePlatformBackend()
    {
        var backend = CreateOsBackend();
        return CurrentEdition.AllowsElevation() ? backend : new LimitedPlatformBackend(backend);
    }

    private static IPlatformBackend CreateOsBackend()
    {
#if RIGVET_WINDOWS
        if (OperatingSystem.IsWindows())
        {
            return new Rigvet.Platform.Windows.WindowsPlatformBackend();
        }
#endif
        return new UnsupportedPlatformBackend();
    }

    public bool IsDarkTheme => Settings.Theme == AppSettings.DarkTheme;

    /// <summary>HTML exports look like the app right now: same theme, same language and number format.</summary>
    public HtmlReportOptions ReportOptions() => new()
    {
        Theme = IsDarkTheme ? ReportTheme.Dark : ReportTheme.Light,
        Culture = L.Culture,
        CheckItemName = DeviceCheckViewModel.ItemName,
        CheckItemExplanation = DeviceCheckViewModel.Explain,
    };

    /// <summary>Applies the stored theme and language to the running application.</summary>
    public void ApplySettings()
    {
        ApplyTheme();
        L.SetLanguage(Settings.Language);
    }

    public void SetTheme(bool dark)
    {
        Settings.Theme = dark ? AppSettings.DarkTheme : AppSettings.LightTheme;
        ApplyTheme();
        SettingsStore.Save(Settings);
    }

    public void SetLanguage(string language)
    {
        Settings.Language = language;
        Settings.Normalize();
        L.SetLanguage(Settings.Language);
        SettingsStore.Save(Settings);
    }

    private void ApplyTheme()
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = IsDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;
        }
    }

    /// <summary>Starts an elevated instance (UAC) and shuts this one down if that worked.</summary>
    public bool RestartElevated()
    {
        if (!Backend.Elevation.CanRestartElevated || !Backend.Elevation.TryRestartElevated())
        {
            return false;
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }

        return true;
    }
}
