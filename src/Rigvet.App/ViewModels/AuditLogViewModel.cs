using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Safety;

namespace Rigvet.App.ViewModels;

/// <summary>One entry of a filter combo box; <see cref="Value"/> null means "all".</summary>
public sealed class AuditFilterChoice(string? value, string display)
{
    public string? Value { get; } = value;
    public string Display { get; } = display;

    public override string ToString() => Display;
}

/// <summary>One audit log line as shown in the list.</summary>
public sealed class AuditRow(AuditEntry entry)
{
    private static Localizer L => Localizer.Instance;

    public AuditEntry Entry { get; } = entry;

    /// <summary>Local time, culture-formatted.</summary>
    public string TimeText => Entry.Time.ToLocalTime().ToString("G", L.Culture);

    public string ActionText => AuditLogViewModel.ActionLabel(Entry.Action);
    public string ResultText => AuditLogViewModel.ResultLabel(Entry.Result);

    public string TargetText => string.IsNullOrWhiteSpace(Entry.Target) ? Fmt.Missing : Entry.Target;

    /// <summary>"Disk 2 · SanDisk Ultra · serial 4C53… · 32 GB", or nothing when no disk was involved.</summary>
    public string? DiskText => Entry.Disk is { } d
        ? L.Format("Audit_DiskLine", d.Number, string.IsNullOrWhiteSpace(d.Model) ? Fmt.Missing : d.Model,
            string.IsNullOrWhiteSpace(d.SerialNumber) ? Fmt.Missing : d.SerialNumber, Fmt.Bytes(d.SizeBytes))
        : null;

    public bool HasDisk => Entry.Disk is not null;
    public bool HasDetail => !string.IsNullOrWhiteSpace(Entry.Detail);
    public bool IsDryRun => Entry.DryRun;

    public bool IsSuccess => Is("ok");
    public bool IsDanger => Is("failed") || Is("refused");
    public bool IsWarning => Is("cancelled");

    private bool Is(string result) => string.Equals(Entry.Result, result, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Read-only view of the local audit log (<c>%LOCALAPPDATA%\rigvet\audit.log</c>) written by format, flash and cleanup.
/// The only write is "Clear log", which deletes the user's own local file after a confirmation.
/// </summary>
public sealed partial class AuditLogViewModel : PageViewModel
{
    private readonly AuditLog _log;
    private readonly Func<string, bool> _openFolder;
    private AuditLogSnapshot _snapshot = AuditLogSnapshot.Missing;
    private bool _loaded;
    private bool _rebuildingFilters;

    public AuditLogViewModel(AppServices services) : this(services, new AuditLog(AuditLog.DefaultPath()), null)
    {
    }

    /// <summary>Tests pass a temporary log and a fake "open folder".</summary>
    internal AuditLogViewModel(AppServices services, AuditLog log, Func<string, bool>? openFolder) : base(services, PageKind.AuditLog)
    {
        _log = log;
        _openFolder = openFolder ?? OpenInShell;
        RebuildFilters();
    }

    protected override string TitleKey => "Nav_AuditLog";

    public override string? Subtitle => L["Audit_Subtitle"];

    public string LogPath => _log.Path;

    public ObservableCollection<AuditRow> Rows { get; } = [];
    public ObservableCollection<AuditFilterChoice> ActionChoices { get; } = [];
    public ObservableCollection<AuditFilterChoice> ResultChoices { get; } = [];

    [ObservableProperty]
    public partial AuditFilterChoice? SelectedAction { get; set; }

    [ObservableProperty]
    public partial AuditFilterChoice? SelectedResult { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClear))]
    [NotifyCanExecuteChangedFor(nameof(AskClearCommand))]
    public partial bool IsConfirmOpen { get; set; }

    /// <summary>All entries read (before filtering).</summary>
    public int TotalCount => _snapshot.Entries.Count;

    public bool HasEntries => TotalCount > 0;
    public bool IsEmpty => _loaded && !HasEntries && !HasReadError;
    public bool HasNoMatches => HasEntries && Rows.Count == 0;
    public bool HasReadError => _snapshot.Error is not null;
    public string? ReadErrorText => _snapshot.Error is { } e ? L.Format("Audit_ReadFailed", e) : null;

    public string CountText => Rows.Count == TotalCount
        ? L.Format("Audit_Count", TotalCount)
        : L.Format("Audit_CountFiltered", Rows.Count, TotalCount);

    public bool HasSkipped => _snapshot.SkippedLines > 0;
    public string SkippedText => L.Format("Audit_Skipped", _snapshot.SkippedLines);
    public bool IsTruncated => _snapshot.Truncated;
    public string TruncatedText => L.Format("Audit_Truncated", TotalCount);

    public bool CanClear => _snapshot.Exists && !IsConfirmOpen;

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        var snapshot = await Task.Run(() => _log.Read(), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _snapshot = snapshot;
        _loaded = true;
        RebuildFilters();
        ApplyFilter();
    }

    partial void OnSelectedActionChanged(AuditFilterChoice? value)
    {
        if (!_rebuildingFilters)
        {
            ApplyFilter();
        }
    }

    partial void OnSelectedResultChanged(AuditFilterChoice? value)
    {
        if (!_rebuildingFilters)
        {
            ApplyFilter();
        }
    }

    private void RebuildFilters()
    {
        _rebuildingFilters = true;
        try
        {
            var action = SelectedAction?.Value;
            var result = SelectedResult?.Value;
            Fill(ActionChoices, AuditLogReader.DistinctValues(_snapshot.Entries, e => e.Action), ActionLabel);
            Fill(ResultChoices, AuditLogReader.DistinctValues(_snapshot.Entries, e => e.Result), ResultLabel);
            SelectedAction = Find(ActionChoices, action);
            SelectedResult = Find(ResultChoices, result);
        }
        finally
        {
            _rebuildingFilters = false;
        }

        static void Fill(ObservableCollection<AuditFilterChoice> target, IReadOnlyList<string> values, Func<string, string> label)
        {
            target.Clear();
            target.Add(new AuditFilterChoice(null, L["Audit_All"]));
            foreach (var v in values)
            {
                target.Add(new AuditFilterChoice(v, label(v)));
            }
        }

        static AuditFilterChoice Find(ObservableCollection<AuditFilterChoice> choices, string? value) =>
            choices.FirstOrDefault(c => string.Equals(c.Value, value, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
    }

    private void ApplyFilter()
    {
        Rows.Clear();
        foreach (var entry in AuditLogReader.Filter(_snapshot.Entries, SelectedAction?.Value, SelectedResult?.Value))
        {
            Rows.Add(new AuditRow(entry));
        }

        foreach (var name in new[]
                 {
                     nameof(TotalCount), nameof(HasEntries), nameof(IsEmpty), nameof(HasNoMatches), nameof(HasReadError),
                     nameof(ReadErrorText), nameof(CountText), nameof(HasSkipped), nameof(SkippedText), nameof(IsTruncated),
                     nameof(TruncatedText), nameof(CanClear),
                 })
        {
            OnPropertyChanged(name);
        }

        AskClearCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void OpenFolder()
    {
        var folder = Path.GetDirectoryName(_log.Path);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            ShowNotice(L["Audit_NoFolder"], isError: true);
            return;
        }

        if (!_openFolder(folder))
        {
            ShowNotice(L.Format("Audit_OpenFailed", folder), isError: true);
        }
    }

    /// <summary>History lists these runs next to the other tools' tasks.</summary>
    [RelayCommand]
    private void OpenHistory() => Services.Navigate?.Invoke(PageKind.History);

    [RelayCommand(CanExecute = nameof(CanClear))]
    private void AskClear() => IsConfirmOpen = true;

    [RelayCommand]
    private void CancelClear() => IsConfirmOpen = false;

    [RelayCommand]
    private async Task ConfirmClearAsync()
    {
        IsConfirmOpen = false;
        var cleared = _log.Clear();
        await RefreshAsync();
        ShowNotice(cleared ? L["Audit_Cleared"] : L["Audit_ClearFailed"], isError: !cleared);
    }

    internal static string ActionLabel(string action) => Known("Audit_Action_" + action.ToLowerInvariant(), action);

    internal static string ResultLabel(string result) => Known("Audit_Result_" + result.ToLowerInvariant(), result);

    /// <summary>The localized name of a known value, or the raw value for anything newer than this build.</summary>
    private static string Known(string key, string raw)
    {
        var text = L[key];
        return text == "[" + key + "]" ? raw : text;
    }

    private static bool OpenInShell(string folder)
    {
        try
        {
            var info = OperatingSystem.IsWindows()
                ? new ProcessStartInfo("explorer.exe") { ArgumentList = { folder }, UseShellExecute = false }
                : new ProcessStartInfo(folder) { UseShellExecute = true };
            using var process = Process.Start(info);
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    protected override void Relocalize()
    {
        RebuildFilters();
        ApplyFilter();
    }
}
