using System.Collections.ObjectModel;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.App.Tasks;
using Rigvet.Core.Network;

namespace Rigvet.App.ViewModels;

/// <summary>One result row; up to four columns, matching the page's column headers (H1–H4).</summary>
public sealed record NetRow(string C1, string C2, string C3, string C4, Tone Tone = Tone.Normal)
{
    public bool IsSuccess => Tone == Tone.Success;
    public bool IsWarning => Tone == Tone.Warning;
    public bool IsDanger => Tone == Tone.Danger;
    public bool IsMuted => Tone == Tone.Muted;
}

/// <summary>Rows and summary of one network tool task (changed on the UI thread only).</summary>
internal sealed class NetRun(string host, decimal? port)
{
    public string Host { get; } = host;
    public decimal? Port { get; } = port;
    public ObservableCollection<NetRow> Rows { get; } = [];
    public Func<string>? Summary { get; set; }
}

/// <summary>
/// Ping, Traceroute, DNS lookup and Port check share one page layout: a host field (plus a port for Port check),
/// Start/Stop, a result table and a summary line. No admin rights needed; traffic goes only to the host entered,
/// and only after Start.
/// </summary>
public sealed partial class NetToolViewModel : PageViewModel
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private static readonly ObservableCollection<NetRow> NoRows = [];
    private string? _ownError;

    public NetToolViewModel(AppServices services, PageKind kind) : base(services, kind)
    {
        Host = kind is PageKind.DnsLookup or PageKind.PortCheck ? "github.com" : "1.1.1.1";
        if (Services.Tasks.Latest(kind) is { Data: NetRun run } task)
        {
            // Reopened during (or after) a run: show its host and rows again.
            Host = run.Host;
            Port = run.Port;
            AttachTask(task);
        }
    }

    private NetRun? Run => RunTask?.Data as NetRun;

    private Func<string>? SummaryText => Run?.Summary;

    protected override string TitleKey => Kind switch
    {
        PageKind.Ping => "Net_PingTitle",
        PageKind.Traceroute => "Net_TraceTitle",
        PageKind.DnsLookup => "Net_DnsTitle",
        _ => "Net_PortTitle",
    };

    public override string? Subtitle => L[TitleKey.Replace("Title", "Text", StringComparison.Ordinal)];

    public override bool CanRefresh => false;

    public bool HasPort => Kind == PageKind.PortCheck;

    [ObservableProperty]
    public partial string Host { get; set; }

    [ObservableProperty]
    public partial decimal? Port { get; set; } = 443;

    public bool IsRunning => RunTask?.IsRunning == true;

    public bool IsIdle => !IsRunning;

    public string? Error => _ownError ?? RunTask?.Error;

    public bool HasError => !string.IsNullOrEmpty(Error);

    public ObservableCollection<NetRow> Rows => Run?.Rows ?? NoRows;

    public bool HasRows => Rows.Count > 0;

    public string Summary => SummaryText?.Invoke() ?? string.Empty;

    public bool HasSummary => SummaryText is not null;

    public string H1 => Headers[0];
    public string H2 => Headers[1];
    public string H3 => Headers[2];
    public string H4 => Headers[3];

    private IReadOnlyList<string> Headers => Kind switch
    {
        PageKind.Ping => [L["Net_ColSeq"], L["Net_ColReplyFrom"], L["Net_ColTime"], L["Net_ColTtl"]],
        PageKind.Traceroute => [L["Net_ColHop"], L["Net_ColAddress"], L["Net_ColTime"], string.Empty],
        PageKind.DnsLookup => [L["Net_ColType"], L["Net_ColValue"], string.Empty, string.Empty],
        _ => [L["Net_ColAddress"], L["Net_ColPort"], L["Net_ColState"], L["Net_ColTime"]],
    };

    protected override Task LoadAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task StartAsync()
    {
        SetOwnError(null);
        AttachTask(null);
        if (!NetDiagnostics.TryNormalizeHost(Host, out var host))
        {
            SetOwnError(L["Net_BadHost"]);
            return;
        }

        Host = host;
        var port = 0;
        if (Kind == PageKind.PortCheck)
        {
            if (Port is not { } p || p < 1 || p > 65535 || p != decimal.Truncate(p))
            {
                SetOwnError(L["Net_BadPort"]);
                return;
            }

            port = (int)p;
        }

        var kind = Kind;
        var title = kind == PageKind.PortCheck ? $"{host}:{port}" : host;
        var task = StartTask(title, (t, ct) => RunAsync(t, kind, host, port, ct), new NetRun(host, Port));
        await task.Completion;
    }

    /// <summary>The tool run, on the thread pool; rows and summary go to the task.</summary>
    private static async Task RunAsync(AppTask task, PageKind kind, string host, int port, CancellationToken ct)
    {
        try
        {
            switch (kind)
            {
                case PageKind.Ping:
                    await RunPingAsync(task, host, ct).ConfigureAwait(false);
                    break;
                case PageKind.Traceroute:
                    await RunTraceAsync(task, host, ct).ConfigureAwait(false);
                    break;
                case PageKind.DnsLookup:
                    await RunDnsAsync(task, host, ct).ConfigureAwait(false);
                    break;
                default:
                    await RunPortAsync(task, host, port, ct).ConfigureAwait(false);
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            SetSummary(task, () => L["Net_Stopped"]);
            throw;
        }
        catch (SocketException ex)
        {
            task.Fail(ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain
                ? L.Format("Net_NotFound", host)
                : L.Format("Net_Failed", ex.Message));
        }
        catch (Exception ex) when (ex is System.Net.NetworkInformation.PingException or InvalidOperationException or IOException)
        {
            task.Fail(L.Format("Net_Failed", (ex.InnerException ?? ex).Message));
        }
    }

    /// <summary>Stops the run (also one started before this page was opened).</summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop() => RunTask?.Cancel();

    private static async Task RunPingAsync(AppTask task, string host, CancellationToken ct)
    {
        var target = await NetDiagnostics.ResolveAsync(host, ct).ConfigureAwait(false);
        var replies = new List<PingReply>();
        await foreach (var r in NetDiagnostics.PingAsync(target, 4, Timeout, TimeSpan.FromSeconds(1), ct))
        {
            replies.Add(r);
            AddRow(task, new NetRow(
                r.Sequence.ToString(L.Culture),
                r.Outcome switch
                {
                    PingOutcome.Reply => r.Address ?? Fmt.Missing,
                    PingOutcome.TimedOut => L["Net_TimedOut"],
                    PingOutcome.Unreachable => r.Address is { } a ? L.Format("Net_UnreachableFrom", a) : L["Net_Unreachable"],
                    _ => r.Detail ?? L["Net_Unreachable"],
                },
                r.RoundTripMs is { } ms ? Fmt.Ms(ms) : Fmt.Missing,
                r.Ttl is { } ttl ? ttl.ToString(L.Culture) : Fmt.Missing,
                r.Outcome == PingOutcome.Reply ? Tone.Normal : Tone.Warning));
        }

        var s = NetDiagnostics.Summarize(replies);
        SetSummary(task, () => s.Received == 0
            ? L.Format("Net_PingSummaryNone", s.Sent, target)
            : L.Format("Net_PingSummary", s.Sent, s.Received, s.LossPercent, Fmt.Ms(s.MinMs), Fmt.Ms(s.AvgMs), Fmt.Ms(s.MaxMs), target));
    }

    private static async Task RunTraceAsync(AppTask task, string host, CancellationToken ct)
    {
        var target = await NetDiagnostics.ResolveAsync(host, ct).ConfigureAwait(false);
        var reached = false;
        var hops = 0;
        await foreach (var hop in NetDiagnostics.TraceRouteAsync(target, 30, Timeout, ct))
        {
            hops = hop.Hop;
            reached = hop.ReachedTarget;
            AddRow(task, new NetRow(
                hop.Hop.ToString(L.Culture),
                hop.Address ?? L["Net_NoAnswer"],
                hop.RoundTripMs is { } ms ? Fmt.Ms(ms) : Fmt.Missing,
                string.Empty,
                hop.Address is null ? Tone.Muted : Tone.Normal));
        }

        SetSummary(task, () => reached ? L.Format("Net_TraceReached", target, hops) : L.Format("Net_TraceNotReached", target, hops));
    }

    private static async Task RunDnsAsync(AppTask task, string host, CancellationToken ct)
    {
        var answers = await NetDiagnostics.LookupAsync(host, ct).ConfigureAwait(false);
        foreach (var a in answers)
        {
            AddRow(task, new NetRow(a.Type, a.Value, string.Empty, string.Empty));
        }

        var servers = NetworkAdapterReader.Read().Where(n => n.IsUp).SelectMany(n => n.DnsServers).Distinct().ToList();
        SetSummary(task, () => L.Format("Net_DnsSummary", answers.Count, servers.Count == 0 ? Fmt.Missing : string.Join(", ", servers)));
    }

    private static async Task RunPortAsync(AppTask task, string host, int port, CancellationToken ct)
    {
        var target = await NetDiagnostics.ResolveAsync(host, ct).ConfigureAwait(false);
        var r = await NetDiagnostics.CheckPortAsync(target, port, TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
        var (stateKey, tone) = r.State switch
        {
            PortState.Open => ("Net_PortOpen", Tone.Success),
            PortState.Closed => ("Net_PortClosed", Tone.Warning),
            PortState.TimedOut => ("Net_PortTimedOut", Tone.Warning),
            _ => ("Net_PortUnreachable", Tone.Danger),
        };
        AddRow(task, new NetRow(r.Address, port.ToString(L.Culture), L[stateKey], Fmt.Ms(r.ElapsedMs), tone));
        SetSummary(task, () => L.Format(stateKey + "Summary", host, port));
    }

    private static void AddRow(AppTask task, NetRow row) => task.Post(() => (task.Data as NetRun)?.Rows.Add(row));

    /// <summary>Shows the summary on the page; History keeps the text in the language of the moment.</summary>
    private static void SetSummary(AppTask task, Func<string> summary)
    {
        task.Post(() =>
        {
            if (task.Data is NetRun run)
            {
                run.Summary = summary;
            }
        });
        task.SetSummary(summary());
    }

    protected override void OnTaskChanged()
    {
        foreach (var name in new[]
                 {
                     nameof(IsRunning), nameof(IsIdle), nameof(Error), nameof(HasError), nameof(Rows), nameof(HasRows), nameof(Summary),
                     nameof(HasSummary),
                 })
        {
            OnPropertyChanged(name);
        }

        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    private void SetOwnError(string? error)
    {
        _ownError = error;
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
    }

    protected override void Relocalize()
    {
        OnPropertyChanged(nameof(H1));
        OnPropertyChanged(nameof(H2));
        OnPropertyChanged(nameof(H3));
        OnPropertyChanged(nameof(H4));
        OnPropertyChanged(nameof(Summary));
    }
}
