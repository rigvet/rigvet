using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Models;

namespace Rigvet.App.ViewModels;

public sealed record StartupEntryItem(string Name, string Command, string Details, Badge State, bool IsDisabled);

public sealed record ProcessItem(string Name, string Pid, string Cpu, string Memory);

/// <summary>
/// Startup programs (read-only: shows, doesn't change) and a snapshot of the heaviest processes.
/// No polling: the snapshot is taken when the page opens and on Refresh.
/// </summary>
public sealed partial class StartupViewModel : PageViewModel
{
    private StartupReport? _report;

    public StartupViewModel(AppServices services) : base(services, PageKind.Startup)
    {
        Section = new ProbeSection(services);
    }

    protected override string TitleKey => "Nav_Startup";

    public override string? Subtitle => L["Startup_Subtitle"];

    public ProbeSection Section { get; }

    public bool CanOpenTaskManager => OperatingSystem.IsWindows();

    [ObservableProperty]
    public partial IReadOnlyList<StartupEntryItem> Entries { get; set; } = [];

    [ObservableProperty]
    public partial string EntriesHeader { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EntriesSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasNoEntries { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ProcessItem> TopByCpu { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ProcessItem> TopByMemory { get; set; } = [];

    [ObservableProperty]
    public partial string ProcessesNote { get; set; } = string.Empty;

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        _report = await RunProbeAsync(Section, c => Services.Backend.Startup.GetAsync(c), cancellationToken);
        Rebuild();
    }

    protected override void Relocalize()
    {
        Section.Relocalize();
        Rebuild();
    }

    private void Rebuild()
    {
        var entries = _report?.Entries ?? [];
        Entries = entries
            .OrderBy(e => e.Enabled == false)
            .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(e =>
            {
                var disabled = e.Enabled == false;
                var state = disabled ? new Badge(L["Startup_Disabled"]) : new Badge(L["Startup_Enabled"], Tone.Success);
                var details = string.Join(" · ", new[] { Location(e.Location), e.Publisher }.Where(s => !string.IsNullOrWhiteSpace(s)));
                return new StartupEntryItem(e.Name, e.Command, details, state, disabled);
            })
            .ToList();
        var disabledCount = entries.Count(e => e.Enabled == false);
        EntriesHeader = L.Format("Startup_EntriesHeader", entries.Count);
        EntriesSummary = L.Format("Startup_EntriesSummary", entries.Count - disabledCount, disabledCount);
        HasNoEntries = _report is not null && entries.Count == 0;

        var snap = _report?.Processes;
        TopByCpu = (snap?.TopByCpu ?? []).Select(Item).ToList();
        TopByMemory = (snap?.TopByMemory ?? []).Select(Item).ToList();
        if (snap is null)
        {
            ProcessesNote = string.Empty;
            return;
        }

        var seconds = (snap.SampleMilliseconds / 1000.0).ToString("0.#", L.Culture);
        ProcessesNote = L.Format("Startup_ProcessesNote", snap.ProcessCount, seconds);
        if (snap.CpuUnreadableCount > 0)
        {
            ProcessesNote += " " + L.Format("Startup_CpuUnreadable", snap.CpuUnreadableCount);
        }
    }

    private static ProcessItem Item(ProcessUsage p) => new(
        p.Name,
        p.Pid.ToString(CultureInfo.InvariantCulture),
        p.CpuPercent is { } c ? Fmt.Percent(c, 1) : Fmt.Missing,
        Fmt.Bytes(p.MemoryBytes));

    private static string Location(StartupLocation location) => L[location switch
    {
        StartupLocation.RunUser => "Startup_LocRunUser",
        StartupLocation.RunOnceUser => "Startup_LocRunOnceUser",
        StartupLocation.RunMachine => "Startup_LocRunMachine",
        StartupLocation.RunOnceMachine => "Startup_LocRunOnceMachine",
        StartupLocation.RunMachine32 => "Startup_LocRunMachine32",
        StartupLocation.StartupFolderUser => "Startup_LocFolderUser",
        _ => "Startup_LocFolderCommon",
    }];

    /// <summary>Opens Task Manager on its Startup apps page; any change there is the user's own action.</summary>
    [RelayCommand]
    private void OpenTaskManager()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo("taskmgr.exe", "/0 /startup") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowNotice(L.Format("Startup_TaskManagerFailed", ex.Message), isError: true);
        }
    }
}
