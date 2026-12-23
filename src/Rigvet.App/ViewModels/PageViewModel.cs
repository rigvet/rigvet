using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.App.Tasks;
using Rigvet.Core.Models;
using Rigvet.Core.Reports;

namespace Rigvet.App.ViewModels;

public enum PageKind
{
    // Start page: what Rigvet is, what it can do, about.
    Home,

    // Full device check (read-only probes, short benchmarks, checks by hand): next to Home, top of the sidebar.
    DeviceCheck,

    // Diagnostics (read-only)
    Dashboard,
    Battery,
    Cpu,
    Gpu,
    Memory,
    Storage,
    Ports,
    Temperatures,
    Displays,
    Startup,
    Crashes,

    // Storage tools: write to disks or delete files, behind Rigvet.Core/Safety and the elevated helper.
    Benchmark,
    Format,
    Flash,
    CleanupComputer,
    CleanupDrives,
    AuditLog,

    // Network tools: no admin rights; network traffic only when the user starts a test.
    SpeedTest,
    Ping,
    Traceroute,
    DnsLookup,
    PortCheck,
    NetworkAdapters,
    WiFi,

    // Driver tools (to be decided): placeholder page.
    DriverUpdates,

    // OS tools: read-only views of the operating system; their buttons only open the OS's own settings.
    OsInfo,
    OsUpdates,
    DevTools,

    // Not in the sidebar: reached from the top bar's History button and the Audit log page.
    History,
}

/// <summary>
/// Base for every page. A page is created the first time it is opened and disposed when the user leaves it.
/// It loads its data on first activation; only the visible page may poll.
/// </summary>
public abstract partial class PageViewModel : ObservableObject, IDisposable
{
    private CancellationTokenSource? _loadCts;
    private bool _loadedOnce;
    private bool _disposed;

    protected PageViewModel(AppServices services, PageKind kind)
    {
        Services = services;
        Kind = kind;
        Localizer.Instance.LanguageChanged += OnLanguageChangedHandler;
    }

    protected AppServices Services { get; }
    protected static Localizer L => Localizer.Instance;

    public PageKind Kind { get; }

    /// <summary>Resource key of the page heading.</summary>
    protected abstract string TitleKey { get; }

    public string Title => L[TitleKey];

    /// <summary>Optional one-line explanation under the heading.</summary>
    public virtual string? Subtitle => null;

    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);

    public virtual bool CanRefresh => true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; set; }

    [ObservableProperty]
    public partial bool NoticeIsError { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    public bool HasNotice => !string.IsNullOrEmpty(Notice);

    /// <summary>Entries of the Export menu; empty hides the button.</summary>
    public virtual IReadOnlyList<ExportOption> ExportOptions => [];

    public bool HasExport => ExportOptions.Count > 0;

    /// <summary>Called when the page becomes visible (or the window is restored) and when it is hidden (left, minimized).</summary>
    public void SetActive(bool active)
    {
        if (_disposed)
        {
            return;
        }

        if (active && !_loadedOnce)
        {
            _loadedOnce = true;
            _ = RefreshAsync();
        }

        OnActiveChanged(active);
    }

    protected virtual void OnActiveChanged(bool active)
    {
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_disposed)
        {
            return;
        }

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = _loadCts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            await LoadAsync(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>Loads (or reloads) the page data. Must not throw for probe failures; sections carry their own status.</summary>
    protected abstract Task LoadAsync(CancellationToken cancellationToken);

    /// <summary>Rebuilds every localized display string (called after a language switch).</summary>
    protected virtual void Relocalize()
    {
    }

    /// <summary>Runs a probe and stores its status in <paramref name="section"/>. Unexpected exceptions become an Error status.</summary>
    protected static async Task<T?> RunProbeAsync<T>(ProbeSection section, Func<CancellationToken, Task<ProbeResult<T>>> probe, CancellationToken ct)
        where T : class
    {
        section.Begin();
        try
        {
            var result = await probe(ct);
            ct.ThrowIfCancellationRequested();
            section.Set(result);
            return result.IsOk ? result.Data : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            section.SetError(ex);
            return null;
        }
    }

    [RelayCommand]
    private void DismissNotice() => Notice = null;

    // ---- Background task ------------------------------------------------------------------------------------------

    /// <summary>
    /// The task this page shows: the one it started, or (when the page was opened) the running or last finished task of
    /// its kind. Leaving the page never cancels it.
    /// </summary>
    protected AppTask? RunTask { get; private set; }

    /// <summary>Shows <paramref name="task"/> (or nothing) and follows its changes until the page is left.</summary>
    protected void AttachTask(AppTask? task)
    {
        if (!ReferenceEquals(RunTask, task))
        {
            if (RunTask is { } old)
            {
                old.PropertyChanged -= OnRunTaskChanged;
            }

            RunTask = task;
            if (task is not null)
            {
                task.PropertyChanged += OnRunTaskChanged;
            }
        }

        OnTaskChanged();
    }

    /// <summary>Starts this page's long run as an app task (or returns the one already running) and attaches to it.</summary>
    protected AppTask StartTask(string title, Func<AppTask, CancellationToken, Task> work, object? data = null, bool destructive = false)
    {
        var task = Services.Tasks.Start(Kind, title, work, data, destructive);
        AttachTask(task);
        return task;
    }

    /// <summary>Called on the UI thread whenever the attached task changes (and once when attached).</summary>
    protected virtual void OnTaskChanged()
    {
    }

    private void OnRunTaskChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_disposed && ReferenceEquals(sender, RunTask))
        {
            OnTaskChanged();
        }
    }

    protected void ShowNotice(string text, bool isError)
    {
        NoticeIsError = isError;
        Notice = text;
    }

    /// <summary>Exports one probe report through <see cref="ReportExporter"/> to a local file chosen by the user.</summary>
    protected Task ExportReportAsync<T>(string schema, T? data, ExportFormat format) where T : class
    {
        if (data is null)
        {
            ShowNotice(L["Export_NothingToExport"], isError: true);
            return Task.CompletedTask;
        }

        return SaveAsync(schema, format, () =>
        {
            var envelope = ReportExporter.Wrap(schema, data, Services.Backend);
            return format == ExportFormat.Json ? ReportExporter.ToJson(envelope) : ReportExporter.ToHtml(envelope, Services.ReportOptions());
        });
    }

    /// <summary>Builds content (may throw while exporters are incomplete), asks for a path and writes it. All failures become a notice.</summary>
    protected async Task SaveAsync(string name, ExportFormat format, Func<string> buildContent)
    {
        try
        {
            if (Services.FileSaver is not { } saver)
            {
                throw new InvalidOperationException("No window available for the save dialog.");
            }

            var content = buildContent();
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
            var ext = format == ExportFormat.Json ? "json" : "html";
            var path = await saver.SaveAsync($"rigvet-{name}-{stamp}.{ext}", format, content);
            if (path is not null)
            {
                ShowNotice(L.Format("Export_Saved", path), isError: false);
            }
        }
        catch (Exception ex)
        {
            ShowNotice(L.Format("Export_Failed", ex.Message), isError: true);
        }
    }

    protected ExportOption JsonOption(string labelKey, Func<Task> run) => new(L.Format(labelKey, "JSON"), run);
    protected ExportOption HtmlOption(string labelKey, Func<Task> run) => new(L.Format(labelKey, "HTML"), run);

    private void OnLanguageChangedHandler(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        Notice = null;
        Relocalize();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        OnActiveChanged(false);
        Localizer.Instance.LanguageChanged -= OnLanguageChangedHandler;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        if (RunTask is { } task)
        {
            task.PropertyChanged -= OnRunTaskChanged;
        }

        DisposeCore();
        GC.SuppressFinalize(this);
    }

    protected virtual void DisposeCore()
    {
    }
}
