using System.Collections.ObjectModel;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.App.Tasks;
using Rigvet.Core.Abstractions;
using Rigvet.Core.DeviceCheck;
using Rigvet.Core.Reports;

namespace Rigvet.App.ViewModels;

/// <summary>One finished check as shown on the page (localized name, value, verdict badge and reason).</summary>
public sealed class CheckItemViewModel
{
    public CheckItemViewModel(DeviceCheckItem item) => Item = item;

    public DeviceCheckItem Item { get; }

    private static Localizer L => Localizer.Instance;

    public string Name => DeviceCheckViewModel.ItemName(Item);
    public string Value => Item.Value;
    public bool HasValue => Item.Value is { Length: > 0 } v && v != "-";
    public string Explanation => DeviceCheckViewModel.Explain(Item);
    public string VerdictText => L["Check_V_" + Item.Verdict];
    public bool IsGood => Item.Verdict == CheckVerdict.Good;
    public bool IsAttention => Item.Verdict == CheckVerdict.Attention;
    public bool IsProblem => Item.Verdict == CheckVerdict.Problem;
}

/// <summary>A key on the on-screen keyboard; lights up once pressed. Matched by physical position, labelled like a US layout.</summary>
public sealed partial class KeyCapViewModel(PhysicalKey key, string label, double width = 1) : ObservableObject
{
    public PhysicalKey Key { get; } = key;
    public string Label { get; } = label;

    /// <summary>Width in pixels (one unit = 34 px).</summary>
    public double Width { get; } = (width * 34) + ((width - 1) * 4);

    [ObservableProperty]
    public partial bool IsPressed { get; set; }
}

/// <summary>Live state of a device check task, owned by the task and changed only on the UI thread (through AppTask.Post).</summary>
internal sealed class DeviceCheckRun
{
    public List<DeviceCheckItem> Items { get; } = [];
    public DeviceCheckStep? Step { get; set; }
    public double Fraction { get; set; }
    public CpuLoadSample? Sample { get; set; }

    /// <summary>Checks by hand, kept with the run so they survive leaving and reopening the page.</summary>
    public Dictionary<string, ManualResult> Manual { get; } = new(StringComparer.Ordinal);
}

/// <summary>A result group (Battery, Storage, ...).</summary>
public sealed class CheckCategoryViewModel(string title, IReadOnlyList<CheckItemViewModel> items)
{
    public string Title { get; } = title;
    public IReadOnlyList<CheckItemViewModel> Items { get; } = items;
}

/// <summary>An interactive check the user does by hand: Pass / Fail / Skip go into the report.</summary>
public sealed partial class ManualCheckViewModel : ObservableObject
{
    private readonly Action _changed;

    public ManualCheckViewModel(string id, Action changed)
    {
        Id = id;
        _changed = changed;
    }

    public string Id { get; }

    private static Localizer L => Localizer.Instance;

    public string Title => L["Check_N_" + Id];
    public string Hint => L["Check_Hint_" + Id];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultText), nameof(IsPass), nameof(IsFail), nameof(HasResult))]
    public partial ManualResult Result { get; set; }

    public bool IsPass => Result == ManualResult.Pass;
    public bool IsFail => Result == ManualResult.Fail;
    public bool HasResult => Result != ManualResult.NotDone;
    public string ResultText => L["Check_Manual_" + Result];

    [RelayCommand]
    private void Pass() => Set(ManualResult.Pass);

    [RelayCommand]
    private void Fail() => Set(ManualResult.Fail);

    [RelayCommand]
    private void Skip() => Set(ManualResult.Skip);

    private void Set(ManualResult result)
    {
        Result = result;
        _changed();
    }

    internal void Relocalize()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(ResultText));
    }
}

/// <summary>
/// Device check: a full test of the device for a buyer or seller. Read-only checks, a short disk speed test and an optional CPU load
/// test run in <see cref="DeviceCheckRunner"/> (Core); checks by hand (dead pixels, keyboard, speakers, touchpad) add Pass / Fail
/// results. Leaving the page cancels a running check. Sends nothing over the network.
/// </summary>
public sealed partial class DeviceCheckViewModel : PageViewModel
{
    private DeviceCheckReport? _report;

    public DeviceCheckViewModel(AppServices services) : base(services, PageKind.DeviceCheck)
    {
        ManualChecks = [.. DeviceCheckRules.ManualIds.Select(id => new ManualCheckViewModel(id, OnManualChanged))];
        KeyboardRows = BuildKeyboard();
        if (Services.Tasks.Latest(Kind) is { Data: DeviceCheckRun run } task)
        {
            // Reopened during or after a run: show its live progress or result, and the checks by hand made so far.
            foreach (var m in ManualChecks)
            {
                m.Result = run.Manual.GetValueOrDefault(m.Id);
            }

            AttachTask(task);
        }
    }

    protected override string TitleKey => "Nav_DeviceCheck";

    public override string? Subtitle => L["Check_Subtitle"];

    public override bool CanRefresh => false;

    public override IReadOnlyList<ExportOption> ExportOptions => _report is null || IsRunning
        ? []
        :
        [
            JsonOption("Export_AsFormat", () => ExportReportAsync(ReportSchemas.DeviceCheck, ReportForExport(), ExportFormat.Json)),
            HtmlOption("Export_AsFormat", () => ExportReportAsync(ReportSchemas.DeviceCheck, ReportForExport(), ExportFormat.Html)),
        ];

    // ---- Start screen -------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstimateText))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool IncludeReadOnly { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstimateText))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool IncludeDiskSpeed { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstimateText))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool IncludeCpuLoad { get; set; }

    /// <summary>Test hooks: shorter runs in headless tests.</summary>
    internal TimeSpan CpuLoadDuration { get; set; } = TimeSpan.FromSeconds(30);
    internal TimeSpan CpuSampleInterval { get; set; } = TimeSpan.FromSeconds(2);
    internal TimeSpan DiskPassDuration { get; set; } = TimeSpan.FromSeconds(3);
    internal long DiskTestSizeBytes { get; set; } = 256L * 1024 * 1024;
    internal string? DiskRoot { get; set; }
    internal int? CpuThreads { get; set; }

    public string EstimateText
    {
        get
        {
            var seconds = BuildOptions().EstimatedSeconds;
            return seconds < 90
                ? L.Format("Check_EstimateSeconds", (int)Math.Round(seconds / 5.0) * 5)
                : L.Format("Check_EstimateMinutes", (int)Math.Ceiling(seconds / 60.0));
        }
    }

    [RelayCommand]
    private void SelectQuick()
    {
        IncludeReadOnly = true;
        IncludeDiskSpeed = true;
        IncludeCpuLoad = false;
    }

    [RelayCommand]
    private void SelectThorough()
    {
        IncludeReadOnly = true;
        IncludeDiskSpeed = true;
        IncludeCpuLoad = true;
    }

    internal DeviceCheckOptions BuildOptions() => new()
    {
        ReadOnlyChecks = IncludeReadOnly,
        DiskSpeedTest = IncludeDiskSpeed,
        CpuLoadTest = IncludeCpuLoad,
        CpuLoadDuration = CpuLoadDuration,
        CpuSampleInterval = CpuSampleInterval,
        DiskPassDuration = DiskPassDuration,
        DiskTestSizeBytes = DiskTestSizeBytes,
        DiskRoot = DiskRoot,
    };

    // ---- Run state (owned by the app task, so leaving the page doesn't stop the check) -------

    private DeviceCheckRun? Run => RunTask?.Data as DeviceCheckRun;

    public bool IsRunning => RunTask?.IsRunning == true;

    public bool IsIdle => !IsRunning;

    /// <summary>The start screen: options, estimate and Start.</summary>
    public bool ShowStart => !IsRunning && _report is null;

    public bool ShowResults => !IsRunning && _report is not null;

    /// <summary>0-100.</summary>
    public double Progress => RunTask is { State: TaskState.Succeeded } ? 100 : 100 * (Run?.Fraction ?? 0);

    public string StepText => Run?.Step is { } s && IsRunning ? L["Check_Step_" + s] : string.Empty;

    /// <summary>Latest CPU load sample while the load test runs ("Load 100 %, clock 87 % of base, 78 °C").</summary>
    public string? LiveSample => Run?.Sample is { } s
        ? L.Format("Check_LiveSample", Fmt.Percent(s.LoadPercent), Fmt.Percent(s.PerformancePercent),
            s.TemperatureCelsius is { } t ? t.ToString("0", L.Culture) + " °C" : Fmt.Missing)
        : null;

    public bool HasLiveSample => IsRunning && !string.IsNullOrEmpty(LiveSample);

    /// <summary>Items as they finish during a run, in check order.</summary>
    public ObservableCollection<CheckItemViewModel> LiveItems { get; } = [];

    public string? Error => RunTask is { State: TaskState.Failed } t ? L.Format("Check_Failed", t.Error ?? string.Empty) : null;

    public bool HasError => !string.IsNullOrEmpty(Error);

    private bool CanStart => !IsRunning && (IncludeReadOnly || IncludeDiskSpeed || IncludeCpuLoad);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        var run = new DeviceCheckRun();
        foreach (var m in ManualChecks)
        {
            run.Manual[m.Id] = m.Result;
        }

        var options = BuildOptions();
        var backend = Services.Backend;
        var threads = CpuThreads;
        var task = StartTask(L["Nav_DeviceCheck"], (t, ct) => RunAsync(t, run, backend, options, threads, ct), run);
        await task.Completion;
    }

    /// <summary>The whole check, on the thread pool; reports only through the task.</summary>
    private static async Task RunAsync(AppTask task, DeviceCheckRun run, IPlatformBackend backend, DeviceCheckOptions options,
        int? threads, CancellationToken token)
    {
        var progress = task.CreateProgress<DeviceCheckProgress>(p =>
        {
            run.Fraction = p.Fraction;
            run.Step = p.Step;
            run.Items.AddRange(p.NewItems);
            if (p.CpuSample is { Seconds: > 0 } s)
            {
                run.Sample = s;
            }

            task.SetProgress(p.Fraction, L["Check_Step_" + p.Step]);
        });
        var report = await new DeviceCheckRunner(backend) { CpuLoadThreads = threads }.RunAsync(options, progress, token).ConfigureAwait(false);
        task.SetResult(report, L.Format("Check_TaskSummary", report.Summary.Good, report.Summary.Attention, report.Summary.Problem));
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel() => RunTask?.Cancel();

    /// <summary>Back to the start screen (the last result stays in History).</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void NewCheck() => AttachTask(null);

    protected override void OnTaskChanged()
    {
        var task = RunTask;
        _report = task is { State: TaskState.Succeeded } ? task.Result as DeviceCheckReport : null;
        var items = Run?.Items ?? [];
        if (LiveItems.Count > items.Count)
        {
            LiveItems.Clear();
        }

        for (var i = LiveItems.Count; i < items.Count; i++)
        {
            LiveItems.Add(new CheckItemViewModel(items[i]));
        }

        if (task is { State: TaskState.Cancelled } && Notice is null)
        {
            ShowNotice(L["Check_Cancelled"], isError: false);
        }

        RebuildResults();
        foreach (var name in new[]
                 {
                     nameof(IsRunning), nameof(IsIdle), nameof(ShowStart), nameof(ShowResults), nameof(Progress), nameof(StepText),
                     nameof(LiveSample), nameof(HasLiveSample), nameof(Error), nameof(HasError),
                 })
        {
            OnPropertyChanged(name);
        }

        StartCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        NewCheckCommand.NotifyCanExecuteChanged();
        NotifyExport();
    }

    // ---- Results --------------------------------------------------------------------------------

    /// <summary>The finished report including the current checks by hand.</summary>
    internal DeviceCheckReport? Report => _report?.WithItems(ManualItems());

    /// <summary>Export without serial numbers unless the user unticks it.</summary>
    [ObservableProperty]
    public partial bool HideSerials { get; set; } = true;

    public int GoodCount { get; private set; }
    public int AttentionCount { get; private set; }
    public int ProblemCount { get; private set; }
    public string GoodText => L.Format("Check_CountGood", GoodCount);
    public string AttentionText => L.Format("Check_CountAttention", AttentionCount);
    public string ProblemText => L.Format("Check_CountProblem", ProblemCount);
    public string OtherText { get; private set; } = string.Empty;

    /// <summary>Up to three issues in plain words, worst first.</summary>
    public IReadOnlyList<string> TopIssues { get; private set; } = [];

    public bool HasTopIssues => TopIssues.Count > 0;
    public bool HasNoIssues => _report is not null && TopIssues.Count == 0;

    public IReadOnlyList<CheckCategoryViewModel> Categories { get; private set; } = [];

    public IReadOnlyList<ManualCheckViewModel> ManualChecks { get; }

    private IEnumerable<DeviceCheckItem> ManualItems() =>
        ManualChecks.Select(m => DeviceCheckRules.Manual(m.Id, m.Result)).Concat(DeviceCheckRules.ManualHints());

    private DeviceCheckReport? ReportForExport() => Report is { } r ? (HideSerials ? r.WithoutSerialNumbers() : r) : null;

    private void OnManualChanged()
    {
        if (Run is { } run)
        {
            foreach (var m in ManualChecks)
            {
                run.Manual[m.Id] = m.Result;
            }
        }

        RebuildResults();
    }

    private void RebuildResults()
    {
        var report = Report;
        var items = report?.Items ?? [];
        GoodCount = items.Count(i => i.Verdict == CheckVerdict.Good);
        AttentionCount = items.Count(i => i.Verdict == CheckVerdict.Attention);
        ProblemCount = items.Count(i => i.Verdict == CheckVerdict.Problem);
        var other = items.Count(i => i.Verdict is CheckVerdict.NotAvailable or CheckVerdict.NeedsElevation);
        OtherText = L.Format("Check_CountOther", other);
        TopIssues = [.. DeviceCheckReport.TopIssues(items).Select(i => ItemName(i) + ": " + Explain(i))];
        Categories = [.. items
            .Where(i => i.Category != CheckCategory.Manual)
            .GroupBy(i => i.Category)
            .Select(g => new CheckCategoryViewModel(L["Check_Cat_" + g.Key], [.. g.Select(i => new CheckItemViewModel(i))]))];
        foreach (var name in new[]
                 {
                     nameof(GoodCount), nameof(AttentionCount), nameof(ProblemCount), nameof(GoodText), nameof(AttentionText), nameof(ProblemText),
                     nameof(OtherText), nameof(TopIssues), nameof(HasTopIssues), nameof(HasNoIssues), nameof(Categories),
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private void NotifyExport()
    {
        OnPropertyChanged(nameof(ExportOptions));
        OnPropertyChanged(nameof(HasExport));
    }

    internal static string ItemName(DeviceCheckItem item)
    {
        var name = Localizer.Instance["Check_N_" + item.Id];
        return item.Subject is null ? name : name + " - " + item.Subject;
    }

    /// <summary>Localized reason; falls back to the English text from Core if a key is missing.</summary>
    internal static string Explain(DeviceCheckItem item)
    {
        var key = "Check_R_" + item.ReasonKey;
        var pattern = Localizer.Instance[key];
        return pattern == $"[{key}]" ? item.Explanation : Localizer.Instance.FormatPattern(pattern, [.. item.ReasonArgs]);
    }

    // ---- Checks by hand -------------------------------------------------------------------------

    public bool CanPlaySound => Services.Backend.Sound.IsSupported;

    [RelayCommand]
    private void PlayTone(string channel)
    {
        var which = channel switch
        {
            "Left" => SpeakerChannel.Left,
            "Right" => SpeakerChannel.Right,
            _ => SpeakerChannel.Both,
        };
        if (!Services.Backend.Sound.Play(ToneGenerator.Wav(which, which == SpeakerChannel.Right ? 660 : 440)))
        {
            ShowNotice(L["Check_SoundFailed"], isError: true);
        }
    }

    public ManualCheckViewModel DeadPixels => ManualChecks[0];
    public ManualCheckViewModel Keyboard => ManualChecks[1];
    public ManualCheckViewModel Speakers => ManualChecks[2];
    public ManualCheckViewModel Touchpad => ManualChecks[3];

    /// <summary>The on-screen keyboard, row by row.</summary>
    public IReadOnlyList<IReadOnlyList<KeyCapViewModel>> KeyboardRows { get; }

    private int _keysPressed;

    [ObservableProperty]
    public partial bool KeyboardTestOpen { get; set; }

    [ObservableProperty]
    public partial bool TouchpadTestOpen { get; set; }

    [RelayCommand]
    private void ToggleKeyboardTest()
    {
        KeyboardTestOpen = !KeyboardTestOpen;
        if (KeyboardTestOpen)
        {
            foreach (var cap in KeyboardRows.SelectMany(r => r))
            {
                cap.IsPressed = false;
            }

            _keysPressed = 0;
            OnPropertyChanged(nameof(KeyCountText));
        }
    }

    [RelayCommand]
    private void ToggleTouchpadTest()
    {
        TouchpadTestOpen = !TouchpadTestOpen;
        if (TouchpadTestOpen)
        {
            TouchpadLog = null;
            LeftClicked = RightClicked = MiddleClicked = ScrolledUp = ScrolledDown = false;
        }
    }

    /// <summary>Lights the key at this physical position. Returns false for keys not on the drawn layout.</summary>
    internal bool KeyPressed(PhysicalKey key)
    {
        var cap = KeyboardRows.SelectMany(r => r).FirstOrDefault(c => c.Key == key);
        if (cap is null)
        {
            return false;
        }

        if (!cap.IsPressed)
        {
            cap.IsPressed = true;
            _keysPressed++;
            OnPropertyChanged(nameof(KeyCountText));
        }

        return true;
    }

    public string KeyCountText => L.Format("Check_KeysPressed", _keysPressed, KeyboardRows.Sum(r => r.Count));

    private static IReadOnlyList<IReadOnlyList<KeyCapViewModel>> BuildKeyboard()
    {
        static KeyCapViewModel K(PhysicalKey key, string label, double width = 1) => new(key, label, width);
        return
        [
            [K(PhysicalKey.Escape, "Esc"), K(PhysicalKey.F1, "F1"), K(PhysicalKey.F2, "F2"), K(PhysicalKey.F3, "F3"), K(PhysicalKey.F4, "F4"),
             K(PhysicalKey.F5, "F5"), K(PhysicalKey.F6, "F6"), K(PhysicalKey.F7, "F7"), K(PhysicalKey.F8, "F8"), K(PhysicalKey.F9, "F9"),
             K(PhysicalKey.F10, "F10"), K(PhysicalKey.F11, "F11"), K(PhysicalKey.F12, "F12"), K(PhysicalKey.Delete, "Del", 1.5)],
            [K(PhysicalKey.Backquote, "`"), K(PhysicalKey.Digit1, "1"), K(PhysicalKey.Digit2, "2"), K(PhysicalKey.Digit3, "3"), K(PhysicalKey.Digit4, "4"),
             K(PhysicalKey.Digit5, "5"), K(PhysicalKey.Digit6, "6"), K(PhysicalKey.Digit7, "7"), K(PhysicalKey.Digit8, "8"), K(PhysicalKey.Digit9, "9"),
             K(PhysicalKey.Digit0, "0"), K(PhysicalKey.Minus, "-"), K(PhysicalKey.Equal, "="), K(PhysicalKey.Backspace, "Backspace", 2)],
            [K(PhysicalKey.Tab, "Tab", 1.5), K(PhysicalKey.Q, "Q"), K(PhysicalKey.W, "W"), K(PhysicalKey.E, "E"), K(PhysicalKey.R, "R"),
             K(PhysicalKey.T, "T"), K(PhysicalKey.Y, "Y"), K(PhysicalKey.U, "U"), K(PhysicalKey.I, "I"), K(PhysicalKey.O, "O"), K(PhysicalKey.P, "P"),
             K(PhysicalKey.BracketLeft, "["), K(PhysicalKey.BracketRight, "]"), K(PhysicalKey.Backslash, "\\", 1.5)],
            [K(PhysicalKey.CapsLock, "Caps", 1.75), K(PhysicalKey.A, "A"), K(PhysicalKey.S, "S"), K(PhysicalKey.D, "D"), K(PhysicalKey.F, "F"),
             K(PhysicalKey.G, "G"), K(PhysicalKey.H, "H"), K(PhysicalKey.J, "J"), K(PhysicalKey.K, "K"), K(PhysicalKey.L, "L"),
             K(PhysicalKey.Semicolon, ";"), K(PhysicalKey.Quote, "'"), K(PhysicalKey.Enter, "Enter", 2.25)],
            [K(PhysicalKey.ShiftLeft, "Shift", 1.25), K(PhysicalKey.IntlBackslash, "<"), K(PhysicalKey.Z, "Z"), K(PhysicalKey.X, "X"), K(PhysicalKey.C, "C"),
             K(PhysicalKey.V, "V"), K(PhysicalKey.B, "B"), K(PhysicalKey.N, "N"), K(PhysicalKey.M, "M"), K(PhysicalKey.Comma, ","),
             K(PhysicalKey.Period, "."), K(PhysicalKey.Slash, "/"), K(PhysicalKey.ShiftRight, "Shift", 2.75)],
            [K(PhysicalKey.ControlLeft, "Ctrl", 1.5), K(PhysicalKey.MetaLeft, "Win", 1.25), K(PhysicalKey.AltLeft, "Alt", 1.25),
             K(PhysicalKey.Space, "Space", 5.5), K(PhysicalKey.AltRight, "Alt", 1.25), K(PhysicalKey.ControlRight, "Ctrl", 1.25),
             K(PhysicalKey.ArrowLeft, "<-"), K(PhysicalKey.ArrowUp, "^"), K(PhysicalKey.ArrowDown, "v"), K(PhysicalKey.ArrowRight, "->")],
        ];
    }

    [ObservableProperty]
    public partial bool LeftClicked { get; set; }

    [ObservableProperty]
    public partial bool RightClicked { get; set; }

    [ObservableProperty]
    public partial bool MiddleClicked { get; set; }

    [ObservableProperty]
    public partial bool ScrolledUp { get; set; }

    [ObservableProperty]
    public partial bool ScrolledDown { get; set; }

    [ObservableProperty]
    public partial string? TouchpadLog { get; set; }

    /// <summary>Raised by Open dead-pixel test; the view opens the full-screen window.</summary>
    public event EventHandler? DeadPixelTestRequested;

    [RelayCommand]
    private void OpenDeadPixelTest() => DeadPixelTestRequested?.Invoke(this, EventArgs.Empty);

    protected override Task LoadAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    protected override void Relocalize()
    {
        foreach (var m in ManualChecks)
        {
            m.Relocalize();
        }

        RebuildResults();
        OnPropertyChanged(nameof(EstimateText));
        OnPropertyChanged(nameof(StepText));
        OnPropertyChanged(nameof(KeyCountText));
        var items = LiveItems.Select(i => i.Item).ToList();
        LiveItems.Clear();
        foreach (var item in items)
        {
            LiveItems.Add(new CheckItemViewModel(item));
        }
    }

    /// <summary>Leaving the page keeps a running check going (it is an app task); only the test tone stops.</summary>
    protected override void DisposeCore() => Services.Backend.Sound.Stop();
}
