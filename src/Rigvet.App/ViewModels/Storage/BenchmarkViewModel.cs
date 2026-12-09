using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.App.Tasks;
using Rigvet.Core.Benchmark;
using Rigvet.Core.Models;
using Rigvet.Core.Reports;

namespace Rigvet.App.ViewModels.Storage;

/// <summary>A volume with a drive letter the benchmark can put its test file on.</summary>
public sealed class BenchVolumeChoice
{
    public BenchVolumeChoice(VolumeInfo volume, DiskInfo disk)
    {
        Volume = volume;
        Disk = disk;
        Letter = volume.DriveLetter!.Trim().TrimEnd(':').TrimEnd('\\').ToUpperInvariant();
    }

    public VolumeInfo Volume { get; }
    public DiskInfo Disk { get; }
    public string Letter { get; }

    /// <summary>"C:\" — where the hidden rigvet-bench folder is created.</summary>
    public string Root => Letter + @":\";

    private static Localizer L => Localizer.Instance;

    /// <summary>"C: Windows (NTFS, 312 GB free) · Samsung SSD 990 PRO 1TB"</summary>
    public string Display
    {
        get
        {
            var label = string.IsNullOrWhiteSpace(Volume.Label) ? L["Bench_NoLabel"] : Volume.Label.Trim();
            var free = Volume.FreeBytes is { } f ? ", " + L.Format("Bench_Free", Fmt.Bytes(f)) : "";
            var model = string.IsNullOrWhiteSpace(Disk.Model) ? "" : " · " + Disk.Model.Trim();
            return $"{Letter}: {label} ({Fmt.Text(Volume.FileSystem)}{free}){model}";
        }
    }

    public override string ToString() => Display;
}

public sealed class BenchSizeChoice
{
    public BenchSizeChoice(long bytes) => Bytes = bytes;

    public long Bytes { get; }
    public string Display => Fmt.Bytes(Bytes);

    public override string ToString() => Display;
}

/// <summary>One result row (a test) with its read and write cells.</summary>
public sealed partial class BenchRow : ObservableObject
{
    public BenchRow(BenchmarkTest test) => Test = test;

    public BenchmarkTest Test { get; }

    /// <summary>"SEQ1M Q8T1" (technical label, not translated).</summary>
    public string Name => Test.Name;

    public string Description => L.Format(Test.Pattern == BenchmarkPattern.Sequential ? "Bench_DescSeq" : "Bench_DescRnd", Test.QueueDepth);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadText), nameof(ReadIops), nameof(HasReadIops))]
    public partial BenchmarkMeasurement? Read { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WriteText), nameof(WriteIops), nameof(HasWriteIops))]
    public partial BenchmarkMeasurement? Write { get; set; }

    public string ReadText => MBps(Read);
    public string WriteText => MBps(Write);
    public string ReadIops => Iops(Read);
    public string WriteIops => Iops(Write);
    public bool HasReadIops => Read is not null && Test.Pattern == BenchmarkPattern.Random;
    public bool HasWriteIops => Write is not null && Test.Pattern == BenchmarkPattern.Random;

    private static Localizer L => Localizer.Instance;

    public static string MBps(BenchmarkMeasurement? m) =>
        m is null ? Fmt.Missing : L.Format("Bench_MBps", m.MegabytesPerSecond.ToString("0.00", L.Culture));

    public static string Iops(BenchmarkMeasurement? m) =>
        m is null ? Fmt.Missing : L.Format("Bench_Iops", m.Iops.ToString("N0", L.Culture));

    public void Set(BenchmarkMeasurement m)
    {
        if (m.Direction == BenchmarkDirection.Read)
        {
            Read = m;
        }
        else
        {
            Write = m;
        }
    }

    public void Clear()
    {
        Read = null;
        Write = null;
    }

    internal void Relocalize()
    {
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(ReadText));
        OnPropertyChanged(nameof(WriteText));
        OnPropertyChanged(nameof(ReadIops));
        OnPropertyChanged(nameof(WriteIops));
    }
}

/// <summary>Live state of one benchmark task; changed on the UI thread only (through <see cref="AppTask.Post"/>).</summary>
internal sealed class BenchmarkRun(string letter, long sizeBytes, int passes)
{
    public string Letter { get; } = letter;
    public long SizeBytes { get; } = sizeBytes;
    public int Passes { get; } = passes;
    public List<BenchmarkMeasurement> Measurements { get; } = [];
    public BenchmarkProgress? Live { get; set; }
    public string? TestFile { get; set; }
}

/// <summary>
/// Non-destructive, CrystalDiskMark-style disk benchmark on a temporary file (no administrator rights). The run is an app
/// task: it keeps going when the user opens another page, and this page shows it again when reopened. The test file is
/// deleted when the run ends, fails or is cancelled.
/// </summary>
public sealed partial class BenchmarkViewModel : PageViewModel
{
    private BenchmarkProgress? _live;
    private string? _stepKey = "Bench_StepReady";
    private bool _volumesLoaded;
    private BenchmarkReport? _report;
    private string? _ownError;
    private string? _preferredLetter;

    public BenchmarkViewModel(AppServices services) : base(services, PageKind.Benchmark)
    {
        Sizes = [.. BenchmarkOptions.SizeChoices.Select(b => new BenchSizeChoice(b))];
        SelectedSize = Sizes.First(s => s.Bytes == BenchmarkOptions.DefaultSize);
        PassChoices = [.. Enumerable.Range(BenchmarkOptions.MinPasses, BenchmarkOptions.MaxPasses - BenchmarkOptions.MinPasses + 1)];
        SelectedPasses = BenchmarkOptions.DefaultPasses;
        Rows = [.. BenchmarkTest.Standard.Select(t => new BenchRow(t))];
        if (Services.Tasks.Latest(Kind) is { Data: BenchmarkRun run } task)
        {
            // Reopened during (or after) a run: show the options it was started with.
            _preferredLetter = run.Letter;
            SelectedSize = Sizes.FirstOrDefault(s => s.Bytes == run.SizeBytes) ?? SelectedSize;
            SelectedPasses = run.Passes;
            AttachTask(task);
        }
    }

    protected override string TitleKey => "Tools_BenchmarkTitle";

    public override string? Subtitle => L["Bench_Subtitle"];

    public override bool CanRefresh => IsSupported;

    /// <summary>JSON/HTML export of the last finished run; empty (button hidden) before a run finishes and while one runs.</summary>
    public override IReadOnlyList<ExportOption> ExportOptions => _report is null || IsRunning
        ? []
        :
        [
            JsonOption("Export_AsFormat", () => ExportReportAsync(ReportSchemas.Benchmark, _report, ExportFormat.Json)),
            HtmlOption("Export_AsFormat", () => ExportReportAsync(ReportSchemas.Benchmark, _report, ExportFormat.Html)),
        ];

    /// <summary>The report of the last finished run, if any.</summary>
    internal BenchmarkReport? LastReport => _report;

    public bool IsSupported => Services.Backend.BenchmarkIo.IsSupported;
    public bool IsNotSupported => !IsSupported;

    public ObservableCollection<BenchVolumeChoice> Volumes { get; } = [];
    public ObservableCollection<BenchSizeChoice> Sizes { get; }
    public IReadOnlyList<int> PassChoices { get; }
    public IReadOnlyList<BenchRow> Rows { get; }

    /// <summary>How long each pass runs. Tests shorten it.</summary>
    internal TimeSpan PassDuration { get; set; } = BenchmarkOptions.DefaultPassDuration;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpaceWarning), nameof(HasSpaceWarning))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial BenchVolumeChoice? SelectedVolume { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpaceWarning), nameof(HasSpaceWarning))]
    public partial BenchSizeChoice? SelectedSize { get; set; }

    private long SizeBytes => SelectedSize?.Bytes ?? BenchmarkOptions.DefaultSize;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScoreText))]
    public partial int SelectedPasses { get; set; }

    /// <summary>The attached task is running (possibly started before this page was opened).</summary>
    public bool IsRunning => RunTask?.IsRunning == true;

    public bool IsIdle => !IsRunning;

    /// <summary>0–100 across the whole run.</summary>
    public double Progress => RunTask switch
    {
        null => 0,
        { State: TaskState.Running } t => 100 * (t.Progress ?? 0),
        { State: TaskState.Succeeded } => 100,
        _ => 0,
    };

    public string? Error => _ownError ?? RunTask?.Error;

    public bool HasError => !string.IsNullOrEmpty(Error);

    public bool HasNoVolumes => IsSupported && _volumesLoaded && Volumes.Count == 0;

    /// <summary>What the benchmark is doing now, or the state when idle.</summary>
    public string Step => _live is { Stage: BenchmarkStage.Measuring, Test: { } t, Direction: { } d } p && IsRunning
        ? L.Format(d == BenchmarkDirection.Read ? "Bench_StepRead" : "Bench_StepWrite", t.Name, p.Pass, p.Passes)
        : _live is { Stage: BenchmarkStage.Filling } && IsRunning
            ? L.Format("Bench_StepFilling", Fmt.Bytes(SizeBytes))
            : _stepKey is { } key ? L[key] : string.Empty;

    public string ScoreText => L.Format("Bench_ScoreBest", SelectedPasses);

    public string? SpaceWarning => SelectedVolume?.Volume.FreeBytes is { } free && !BenchmarkStatistics.HasRoom(free, SizeBytes)
        ? L.Format("Bench_NoSpace", Fmt.Bytes(BenchmarkStatistics.RequiredFreeBytes(SizeBytes)), Fmt.Bytes(free))
        : null;

    public bool HasSpaceWarning => SpaceWarning is not null;

    /// <summary>Path of the last test file (already deleted), for the "where" caption.</summary>
    public string? TestFile => (RunTask?.Data as BenchmarkRun)?.TestFile;

    public string? TestFileText => TestFile is { } f ? L.Format("Bench_TestFileDeleted", f) : null;

    public bool HasTestFile => !string.IsNullOrEmpty(TestFile);

    private bool CanStart => IsIdle && IsSupported && SelectedVolume is not null;

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (!IsSupported)
        {
            return;
        }

        var keep = SelectedVolume?.Letter ?? _preferredLetter;
        var result = await Services.Backend.Disks.GetAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Volumes.Clear();
        if (result.Data is { } report)
        {
            foreach (var choice in report.Disks
                .Where(d => !d.IsOffline)
                .SelectMany(d => d.Volumes
                    .Where(v => !string.IsNullOrWhiteSpace(v.DriveLetter) && !string.IsNullOrWhiteSpace(v.FileSystem))
                    .Select(v => new BenchVolumeChoice(v, d)))
                .Where(c => c.Letter.Length == 1 && char.IsAsciiLetter(c.Letter[0]))
                .OrderBy(c => c.Letter, StringComparer.Ordinal))
            {
                Volumes.Add(choice);
            }
        }
        else if (!IsRunning)
        {
            SetOwnError(L.Format("Bench_VolumesFailed", result.Message ?? string.Empty));
        }

        SelectedVolume = Volumes.FirstOrDefault(v => v.Letter == keep) ?? Volumes.FirstOrDefault();
        _volumesLoaded = true;
        OnPropertyChanged(nameof(HasNoVolumes));
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (SelectedVolume is not { } volume)
        {
            return;
        }

        SetOwnError(null);
        var options = new BenchmarkOptions(SizeBytes, Math.Clamp(SelectedPasses, BenchmarkOptions.MinPasses, BenchmarkOptions.MaxPasses), PassDuration);
        var run = new BenchmarkRun(volume.Letter, options.TestSizeBytes, options.Passes);
        var io = Services.Backend.BenchmarkIo;
        var info = BenchmarkVolumeInfo.From(volume.Volume, volume.Disk, volume.Letter);
        var root = volume.Root;
        var title = string.IsNullOrWhiteSpace(volume.Disk.Model) ? volume.Letter + ":" : $"{volume.Letter}: {volume.Disk.Model.Trim()}";
        var task = StartTask(title, (t, ct) => RunAsync(t, run, io, root, info, options, ct), run);
        await task.Completion;
    }

    /// <summary>The benchmark itself, on the thread pool; reports only through the task.</summary>
    private static async Task RunAsync(AppTask task, BenchmarkRun run, IBenchmarkIo io, string root, BenchmarkVolumeInfo info,
        BenchmarkOptions options, CancellationToken token)
    {
        var progress = task.CreateProgress<BenchmarkProgress>(p =>
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            run.Live = p;
            if (p.Completed is { } m)
            {
                run.Measurements.Add(m);
            }

            task.SetProgress(p.Fraction);
        });

        try
        {
            var result = await new BenchmarkRunner(io).RunAsync(root, options, progress, token).ConfigureAwait(false);
            var report = BenchmarkReport.Create(info, result, options.PassDuration);
            task.Post(() =>
            {
                run.Live = null;
                run.Measurements.Clear();
                run.Measurements.AddRange(result.Measurements);
                run.TestFile = result.TestFilePath;
            });
            var first = result.Measurements.Where(m => m.Test == BenchmarkTest.Standard[0]).ToList();
            task.SetResult(report, L.Format("Tasks_SummaryBenchmark", BenchmarkTest.Standard[0].Name,
                BenchRow.MBps(first.FirstOrDefault(m => m.Direction == BenchmarkDirection.Read)),
                BenchRow.MBps(first.FirstOrDefault(m => m.Direction == BenchmarkDirection.Write))));
        }
        catch (BenchmarkException ex)
        {
            task.Fail(Describe(ex));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            task.Fail(L.Format("Bench_Failed", ex.Message));
        }
        finally
        {
            task.Post(() => run.Live = null);
        }
    }

    protected override void OnTaskChanged()
    {
        var task = RunTask;
        var run = task?.Data as BenchmarkRun;
        _live = task is { IsRunning: true } ? run?.Live : null;
        _report = task is { State: TaskState.Succeeded } ? task.Result as BenchmarkReport : null;
        _stepKey = task?.State switch
        {
            null => "Bench_StepReady",
            TaskState.Running => null,
            TaskState.Succeeded => "Bench_StepDone",
            TaskState.Cancelled => "Bench_StepCancelled",
            _ => "Bench_StepFailed",
        };
        foreach (var row in Rows)
        {
            var read = run?.Measurements.LastOrDefault(m => m.Test == row.Test && m.Direction == BenchmarkDirection.Read);
            var write = run?.Measurements.LastOrDefault(m => m.Test == row.Test && m.Direction == BenchmarkDirection.Write);
            row.Read = read;
            row.Write = write;
        }

        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(TestFile));
        OnPropertyChanged(nameof(HasTestFile));
        OnPropertyChanged(nameof(TestFileText));
        OnPropertyChanged(nameof(Step));
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        NotifyExport();
    }

    private void SetOwnError(string? error)
    {
        _ownError = error;
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
    }

    private void NotifyExport()
    {
        OnPropertyChanged(nameof(ExportOptions));
        OnPropertyChanged(nameof(HasExport));
    }

    /// <summary>Cancels the task (also when it was started before this page was opened).</summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop() => RunTask?.Cancel();

    internal static string Describe(BenchmarkException ex) => ex.Error switch
    {
        BenchmarkError.NotSupported => L["Bench_NotSupported"],
        BenchmarkError.InsufficientSpace => L.Format("Bench_NoSpace", Fmt.Bytes(ex.RequiredBytes), Fmt.Bytes(ex.FreeBytes)),
        BenchmarkError.VolumeUnavailable => L.Format("Bench_VolumeUnavailable", ex.Message),
        BenchmarkError.CannotCreateFile => L.Format("Bench_CannotCreate", ex.Message),
        BenchmarkError.UnsupportedSectorSize => L["Bench_SectorSize"],
        _ => L.Format("Bench_Failed", ex.Message),
    };

    protected override void Relocalize()
    {
        foreach (var row in Rows)
        {
            row.Relocalize();
        }

        // ComboBox items show Display; re-create them so the new language appears.
        var volume = SelectedVolume?.Letter;
        var items = Volumes.Select(v => new BenchVolumeChoice(v.Volume, v.Disk)).ToList();
        Volumes.Clear();
        foreach (var item in items)
        {
            Volumes.Add(item);
        }

        SelectedVolume = Volumes.FirstOrDefault(v => v.Letter == volume);

        var size = SizeBytes;
        Sizes.Clear();
        foreach (var bytes in BenchmarkOptions.SizeChoices)
        {
            Sizes.Add(new BenchSizeChoice(bytes));
        }

        SelectedSize = Sizes.First(s => s.Bytes == size);
        OnPropertyChanged(nameof(Step));
        OnPropertyChanged(nameof(ScoreText));
        OnPropertyChanged(nameof(TestFileText));
        OnPropertyChanged(nameof(SpaceWarning));
        OnPropertyChanged(nameof(HasSpaceWarning));
    }

}
