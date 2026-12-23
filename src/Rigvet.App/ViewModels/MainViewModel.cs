using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.App.Tasks;

namespace Rigvet.App.ViewModels;

/// <summary>A sidebar page link.</summary>
public sealed partial class NavItem : ObservableObject
{
    public NavItem(PageKind kind, string titleKey, string iconKey)
    {
        Kind = kind;
        TitleKey = titleKey;
        IconKey = iconKey;
        Title = Localizer.Instance[titleKey];
    }

    public PageKind Kind { get; }
    public string TitleKey { get; }

    /// <summary>Key of a geometry in <c>Assets/Icons.axaml</c>.</summary>
    public string IconKey { get; }

    [ObservableProperty]
    public partial string Title { get; set; }

    /// <summary>A task of this tool runs: the sidebar shows a small marker.</summary>
    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    public void Relocalize() => Title = Localizer.Instance[TitleKey];
}

/// <summary>
/// A collapsible sidebar section (Diagnostics, Tools). Each group keeps its own selection; only the group holding the
/// current page has one, the others are cleared by <see cref="MainViewModel.Navigate"/>.
/// </summary>
public sealed partial class NavGroup : ObservableObject
{
    private readonly Action<NavItem> _onSelected;

    /// <param name="titleKey">Section header; null for a standalone link without a header (Home).</param>
    public NavGroup(string? titleKey, IReadOnlyList<NavItem> items, Action<NavItem> onSelected, string? noteKey = null)
    {
        TitleKey = titleKey;
        NoteKey = noteKey;
        Note = noteKey is null ? null : Localizer.Instance[noteKey];
        Title = titleKey is null ? string.Empty : Localizer.Instance[titleKey];
        Items = items;
        _onSelected = onSelected;
        // Sections start collapsed at launch; the header-less Home link is always shown.
        IsExpanded = titleKey is null;
    }

    public string? TitleKey { get; }

    /// <summary>False for the standalone Home link: no header, never collapses.</summary>
    public bool HasHeader => TitleKey is not null;
    public string? NoteKey { get; }
    public IReadOnlyList<NavItem> Items { get; }

    [ObservableProperty]
    public partial string Title { get; set; }

    /// <summary>Optional short status after the title ("in progress"); null hides it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    public partial string? Note { get; set; }

    public bool HasNote => Note is not null;

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    /// <summary>Bound to the group's list; null when the current page is in another group.</summary>
    [ObservableProperty]
    public partial NavItem? Selected { get; set; }

    partial void OnSelectedChanged(NavItem? value)
    {
        if (value is not null)
        {
            _onSelected(value);
        }
    }

    public void Relocalize()
    {
        Title = TitleKey is null ? string.Empty : Localizer.Instance[TitleKey];
        Note = NoteKey is null ? null : Localizer.Instance[NoteKey];
        foreach (var item in Items)
        {
            item.Relocalize();
        }
    }
}

/// <summary>
/// Shell state: sidebar groups, the current page (created lazily, disposed on leave), theme and language switches.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private bool _windowVisible = true;

    public MainViewModel(AppServices services)
    {
        _services = services;
        NavGroup[] groups =
        [
            new(null,
            [
                new(PageKind.Home, "Nav_Home", "Icon.Home"),
                new(PageKind.DeviceCheck, "Nav_DeviceCheck", "Icon.Checklist"),
            ], OnNavItemSelected),
            new("NavGroup_Diagnostics",
            [
                new(PageKind.Dashboard, "Nav_Dashboard", "Icon.Dashboard"),
                new(PageKind.Battery, "Nav_Battery", "Icon.Battery"),
                new(PageKind.Cpu, "Nav_Cpu", "Icon.Cpu"),
                new(PageKind.Gpu, "Nav_Gpu", "Icon.Gpu"),
                new(PageKind.Memory, "Nav_Memory", "Icon.Memory"),
                new(PageKind.Storage, "Nav_Storage", "Icon.Storage"),
                new(PageKind.Ports, "Nav_Ports", "Icon.Ports"),
                new(PageKind.Temperatures, "Nav_Temperatures", "Icon.Thermometer"),
                new(PageKind.Displays, "Nav_Displays", "Icon.Monitor"),
                new(PageKind.Startup, "Nav_Startup", "Icon.List"),
                new(PageKind.Crashes, "Nav_Crashes", "Icon.Warning"),
            ], OnNavItemSelected),
            new("NavGroup_NetworkTools",
            [
                new(PageKind.SpeedTest, "Nav_SpeedTest", "Icon.Gauge"),
                new(PageKind.Ping, "Nav_Ping", "Icon.Signal"),
                new(PageKind.Traceroute, "Nav_Traceroute", "Icon.Route"),
                new(PageKind.DnsLookup, "Nav_DnsLookup", "Icon.Globe"),
                new(PageKind.PortCheck, "Nav_PortCheck", "Icon.Plug"),
                new(PageKind.NetworkAdapters, "Nav_NetworkAdapters", "Icon.Network"),
                new(PageKind.WiFi, "Nav_WiFi", "Icon.Wifi"),
            ], OnNavItemSelected),
            new("NavGroup_StorageTools",
            [
                new(PageKind.Benchmark, "Nav_Benchmark", "Icon.Speedometer"),
                new(PageKind.Format, "Nav_Format", "Icon.Eraser"),
                new(PageKind.Flash, "Nav_Flash", "Icon.Flash"),
                new(PageKind.CleanupComputer, "Nav_CleanupComputer", "Icon.Broom"),
                new(PageKind.CleanupDrives, "Nav_CleanupDrives", "Icon.Stick"),
                new(PageKind.AuditLog, "Nav_AuditLog", "Icon.Shield"),
            ], OnNavItemSelected),
            new("NavGroup_DriverTools",
            [
                new(PageKind.DriverUpdates, "Nav_DriverUpdates", "Icon.Driver"),
            ], OnNavItemSelected, "NavGroup_Tbd"),
            new("NavGroup_OsTools",
            [
                new(PageKind.OsInfo, "Nav_OsInfo", "Icon.OsWindow"),
                new(PageKind.OsUpdates, "Nav_OsUpdates", "Icon.Update"),
                new(PageKind.DevTools, "Nav_DevTools", "Icon.Code"),
            ], OnNavItemSelected),
        ];
        // The limited (store) edition leaves out the pages that need the elevated helper (EditionFeatures).
        var edition = services.Edition;
        NavGroups = [.. groups
            .Select(g => g.Items.All(i => edition.IsPageAvailable(i.Kind))
                ? g
                : new NavGroup(g.TitleKey, [.. g.Items.Where(i => edition.IsPageAvailable(i.Kind))], OnNavItemSelected, g.NoteKey))
            .Where(g => g.Items.Count > 0)];
        Tabs = [.. NavGroups.SelectMany(g => g.Items)];

        Localizer.Instance.LanguageChanged += OnLanguageChanged;
        _services.Tasks.RunningChanged += OnRunningChanged;
        _services.Navigate = Navigate;
        UpdateBusy();
        SelectedTab = Tabs[0];
    }

    // ---- Background tasks ---------------------------------------------------------------------------------------

    /// <summary>Count shown on the History button while tasks run.</summary>
    public int RunningCount => _services.Tasks.RunningCount;

    public bool HasRunningTasks => RunningCount > 0;

    public string HistoryTip => RunningCount > 0 ? Localizer.Instance.Format("History_ButtonTipRunning", RunningCount) : Localizer.Instance["History_ButtonTip"];

    [RelayCommand]
    private void OpenHistory() => Navigate(PageKind.History);

    private void OnRunningChanged(object? sender, EventArgs e) => UpdateBusy();

    private void UpdateBusy()
    {
        foreach (var item in Tabs)
        {
            item.IsBusy = _services.Tasks.IsRunning(item.Kind);
        }

        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(HasRunningTasks));
        OnPropertyChanged(nameof(HistoryTip));
        if (IsClosePromptOpen)
        {
            UpdateClosePrompt();
        }
    }

    // ---- Closing with running tasks -----------------------------------------------------------------------------

    private bool _exitConfirmed;

    /// <summary>The "tasks are still running" prompt is shown instead of closing.</summary>
    [ObservableProperty]
    public partial bool IsClosePromptOpen { get; private set; }

    /// <summary>One line per running task: "Format: SanDisk Ultra (32 GB)".</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> ClosePromptLines { get; private set; } = [];

    /// <summary>A running task writes to a drive or deletes files: the prompt warns that stopping can leave it unusable.</summary>
    [ObservableProperty]
    public partial bool CloseHasDestructive { get; private set; }

    [ObservableProperty]
    public partial bool IsClosing { get; private set; }

    /// <summary>Raised after the user confirmed and the tasks were cancelled; the window then closes.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// The window asks before it closes. True: close now (nothing runs, or the user already confirmed). False: the prompt
    /// opens and the window stays.
    /// </summary>
    public bool RequestClose()
    {
        if (_exitConfirmed || !_services.Tasks.HasRunning)
        {
            return true;
        }

        UpdateClosePrompt();
        IsClosePromptOpen = true;
        return false;
    }

    private void UpdateClosePrompt()
    {
        var running = _services.Tasks.Running;
        ClosePromptLines = [.. running.Select(t => $"{ToolName(t.Kind)}: {t.Title}")];
        CloseHasDestructive = running.Any(t => t.IsDestructive);
        if (running.Count == 0 && IsClosePromptOpen && !IsClosing)
        {
            IsClosePromptOpen = false; // everything finished while the prompt was open
        }
    }

    [RelayCommand]
    private void CancelClose() => IsClosePromptOpen = false;

    /// <summary>Stops every task (waits up to 15 s for them to end cleanly), then closes the window.</summary>
    [RelayCommand]
    private async Task ConfirmCloseAsync()
    {
        IsClosing = true;
        _exitConfirmed = true;
        _services.Tasks.CancelAll();
        await _services.Tasks.WaitAllAsync(TimeSpan.FromSeconds(15));
        IsClosePromptOpen = false;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Localized name of a tool page.</summary>
    public static string ToolName(PageKind kind) => Localizer.Instance["Nav_" + kind];

    /// <summary>Sidebar sections in display order.</summary>
    public IReadOnlyList<NavGroup> NavGroups { get; }

    /// <summary>Every page link, across groups.</summary>
    public IReadOnlyList<NavItem> Tabs { get; }

    [ObservableProperty]
    public partial NavItem? SelectedTab { get; set; }

    [ObservableProperty]
    public partial PageViewModel? CurrentPage { get; private set; }

    public string WindowTitle => Localizer.Instance["App_WindowTitle"];

    // ---- Theme switch -------------------------------------------------------------------------

    public bool IsDarkTheme => _services.IsDarkTheme;

    /// <summary>Tooltip says what the click does.</summary>
    public string ThemeToggleTip => Localizer.Instance[IsDarkTheme ? "Theme_SwitchToLight" : "Theme_SwitchToDark"];

    [RelayCommand]
    private void ToggleTheme()
    {
        _services.SetTheme(!IsDarkTheme);
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(ThemeToggleTip));
    }

    // ---- Language switch ----------------------------------------------------------------------

    public string LanguageCode => Localizer.Instance.Language.ToUpperInvariant();
    public bool IsEnglish => Localizer.Instance.Language == "en";
    public bool IsGerman => Localizer.Instance.Language == "de";
    public bool IsRussian => Localizer.Instance.Language == "ru";

    [RelayCommand]
    private void SetLanguage(string language) => _services.SetLanguage(language);

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var group in NavGroups)
        {
            group.Relocalize();
        }

        OnPropertyChanged(nameof(LanguageCode));
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(IsGerman));
        OnPropertyChanged(nameof(IsRussian));
        OnPropertyChanged(nameof(ThemeToggleTip));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(HistoryTip));
        if (IsClosePromptOpen)
        {
            UpdateClosePrompt();
        }
    }

    // ---- Navigation ---------------------------------------------------------------------------

    partial void OnSelectedTabChanged(NavItem? value)
    {
        if (value is not null)
        {
            Navigate(value.Kind);
        }
    }

    public void Navigate(PageKind kind)
    {
        if (CurrentPage?.Kind == kind || !_services.Edition.IsPageAvailable(kind))
        {
            return;
        }

        // Release the page we leave: stops its polling and pending loads, and lets the GC reclaim it.
        var old = CurrentPage;
        var page = CreatePage(kind);
        CurrentPage = page;
        old?.Dispose();
        page.SetActive(_windowVisible);

        if (SelectedTab?.Kind != kind)
        {
            // Null for pages outside the sidebar (History).
            SelectedTab = Tabs.FirstOrDefault(t => t.Kind == kind);
        }

        // Mirror the selection into the sidebar: one highlighted link, in an expanded group.
        foreach (var group in NavGroups)
        {
            var item = group.Items.FirstOrDefault(i => i.Kind == kind);
            group.Selected = item;
            if (item is not null)
            {
                group.IsExpanded = true;
            }
        }
    }

    private void OnNavItemSelected(NavItem item) => Navigate(item.Kind);

    private PageViewModel CreatePage(PageKind kind) => kind switch
    {
        PageKind.Dashboard => new DashboardViewModel(_services),
        PageKind.Battery => new BatteryViewModel(_services),
        PageKind.Cpu => new CpuViewModel(_services),
        PageKind.Gpu => new GpuViewModel(_services),
        PageKind.Memory => new MemoryViewModel(_services),
        PageKind.Storage => new StorageViewModel(_services),
        PageKind.Ports => new PortsViewModel(_services),
        PageKind.Home => new HomeViewModel(_services, NavGroups, Navigate),
        PageKind.DeviceCheck => new DeviceCheckViewModel(_services),
        PageKind.SpeedTest => new SpeedTestViewModel(_services),
        PageKind.Ping or PageKind.Traceroute or PageKind.DnsLookup or PageKind.PortCheck => new NetToolViewModel(_services, kind),
        PageKind.NetworkAdapters => new NetworkAdaptersViewModel(_services),
        PageKind.Temperatures => new TemperaturesViewModel(_services),
        PageKind.Displays => new DisplaysViewModel(_services),
        PageKind.Startup => new StartupViewModel(_services),
        PageKind.Crashes => new CrashesViewModel(_services),
        PageKind.WiFi => new WiFiViewModel(_services),
        PageKind.AuditLog => new AuditLogViewModel(_services),
        PageKind.History => new HistoryViewModel(_services),
        PageKind.Benchmark => new Storage.BenchmarkViewModel(_services),
        PageKind.Format => new Storage.FormatViewModel(_services),
        PageKind.Flash => new Storage.FlashViewModel(_services),
        PageKind.CleanupComputer or PageKind.CleanupDrives => new Storage.CleanupViewModel(_services, kind),
        PageKind.OsInfo => new OsInfoViewModel(_services),
        PageKind.OsUpdates => new OsUpdatesViewModel(_services),
        PageKind.DevTools => new DevToolsViewModel(_services),
        _ when ToolPageViewModel.IsPlaceholder(kind) => new ToolPageViewModel(_services, kind),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>Called by the window when it is minimized or restored; only a visible page may poll.</summary>
    public void SetWindowVisible(bool visible)
    {
        if (_windowVisible == visible)
        {
            return;
        }

        _windowVisible = visible;
        CurrentPage?.SetActive(visible);
    }

    public void Dispose()
    {
        Localizer.Instance.LanguageChanged -= OnLanguageChanged;
        _services.Tasks.RunningChanged -= OnRunningChanged;
        if (_services.Navigate == (Action<PageKind>)Navigate)
        {
            _services.Navigate = null;
        }

        CurrentPage?.Dispose();
        CurrentPage = null;
    }
}
