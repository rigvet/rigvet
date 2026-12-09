using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.App.Tasks;
using Rigvet.Core.Network;

namespace Rigvet.App.ViewModels;

/// <summary>Live state of a speed test task (changed on the UI thread only).</summary>
internal sealed class SpeedTestRun
{
    public SpeedTestProgress? Live { get; set; }
}

/// <summary>
/// Internet speed test (ping, jitter, download, upload) against Cloudflare's speed endpoints, the same method as
/// kochetovmike.github.io/netspeedtest. Nothing is sent until the user presses Start. The test runs as an app task: it
/// keeps going on other pages until it ends or the user presses Stop.
/// </summary>
public sealed partial class SpeedTestViewModel : PageViewModel
{
    public SpeedTestViewModel(AppServices services) : base(services, PageKind.SpeedTest) => AttachTask(Services.Tasks.Latest(Kind));

    private SpeedTestResult? FinishedResult => RunTask is { State: TaskState.Succeeded } t ? t.Result as SpeedTestResult : null;

    private SpeedTestProgress? LiveProgress => RunTask is { IsRunning: true, Data: SpeedTestRun run } ? run.Live : null;

    protected override string TitleKey => "Speed_Title";

    public override string? Subtitle => L["Speed_Subtitle"];

    public override bool CanRefresh => false;

    public bool IsRunning => RunTask?.IsRunning == true;

    public bool IsIdle => !IsRunning;

    /// <summary>0–100 across the whole test (latency 10 %, download 45 %, upload 45 %).</summary>
    public double Progress => RunTask switch
    {
        { State: TaskState.Succeeded } => 100,
        { IsRunning: true } t => 100 * (t.Progress ?? 0),
        _ => 0,
    };

    public string? Error => RunTask?.Error;

    public bool HasError => !string.IsNullOrEmpty(Error);

    public string Status => IsRunning && LiveProgress is { } p
        ? L[p.Phase switch
        {
            SpeedTestPhase.Latency => "Speed_PhaseLatency",
            SpeedTestPhase.Download => "Speed_PhaseDownload",
            _ => "Speed_PhaseUpload",
        }]
        : FinishedResult is not null ? L["Speed_Done"] : L["Speed_Ready"];

    public string Ping => Fmt.Ms(FinishedResult?.Latency.PingMs ?? LiveProgress?.Latency?.PingMs, 1);
    public string Jitter => Fmt.Ms(FinishedResult?.Latency.JitterMs ?? LiveProgress?.Latency?.JitterMs, 1);

    public string Download => FinishedResult is { } r ? Fmt.Throughput(r.DownloadMbps)
        : LiveProgress is { Phase: SpeedTestPhase.Download } p ? Fmt.Throughput(p.LiveMbps) : Fmt.Missing;

    public string Upload => FinishedResult is { } r ? Fmt.Throughput(r.UploadMbps)
        : LiveProgress is { Phase: SpeedTestPhase.Upload } p ? Fmt.Throughput(p.LiveMbps) : Fmt.Missing;

    public string DataUsed => FinishedResult is { } r ? Fmt.Bytes(r.DownloadBytes + r.UploadBytes)
        : LiveProgress is { Bytes: > 0 } p ? Fmt.Bytes(p.Bytes) : Fmt.Missing;

    public string Server => FinishedResult?.Server is { } s
        ? string.Join(" · ", new[] { s.Colo, s.City, s.Country }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } text
            ? L.Format("Speed_ServerFormat", text) : Fmt.Missing
        : Fmt.Missing;

    public string PublicIp => Fmt.Text(FinishedResult?.Server.PublicIp);
    public string Network => FinishedResult?.Server.Asn is { Length: > 0 } asn ? "AS" + asn : Fmt.Missing;

    public bool HasResult => FinishedResult is not null;

    protected override Task LoadAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task StartAsync()
    {
        var task = StartTask("speed.cloudflare.com", RunAsync, new SpeedTestRun());
        await task.Completion;
    }

    /// <summary>The test, on the thread pool; reports only through the task.</summary>
    private static async Task RunAsync(AppTask task, CancellationToken token)
    {
        try
        {
            using var client = SpeedTest.CreateClient($"rigvet/{AppServices.AppVersion}");
            var test = new SpeedTest(client);
            var progress = task.CreateProgress<SpeedTestProgress>(p =>
            {
                if (token.IsCancellationRequested || task.Data is not SpeedTestRun run)
                {
                    return;
                }

                run.Live = p;
                task.SetProgress(p.Phase switch
                {
                    SpeedTestPhase.Latency => 0.1 * p.Fraction,
                    SpeedTestPhase.Download => 0.1 + 0.45 * p.Fraction,
                    _ => 0.55 + 0.45 * p.Fraction,
                });
            });
            var result = await test.RunAsync(progress, token).ConfigureAwait(false);
            task.SetResult(result, L.Format("Tasks_SummarySpeed", Fmt.Throughput(result.DownloadMbps), Fmt.Throughput(result.UploadMbps),
                Fmt.Ms(result.Latency.PingMs, 1)));
        }
        catch (Exception ex) when (ex is SpeedTestException or HttpRequestException or IOException)
        {
            task.Fail(L.Format("Speed_Failed", ex.Message));
        }
    }

    /// <summary>Stops the test (also one started before this page was opened).</summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop() => RunTask?.Cancel();

    protected override void Relocalize() => Refresh();

    protected override void OnTaskChanged()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        Refresh();
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(Ping));
        OnPropertyChanged(nameof(Jitter));
        OnPropertyChanged(nameof(Download));
        OnPropertyChanged(nameof(Upload));
        OnPropertyChanged(nameof(DataUsed));
        OnPropertyChanged(nameof(Server));
        OnPropertyChanged(nameof(PublicIp));
        OnPropertyChanged(nameof(Network));
        OnPropertyChanged(nameof(HasResult));
    }
}
