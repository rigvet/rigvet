using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace Rigvet.Core.Network;

public enum PingOutcome { Reply, TimedOut, Unreachable, Failed }

/// <summary>One echo request. <see cref="Address"/> is who answered (the target, or a router reporting an error).</summary>
public sealed record PingReply(int Sequence, PingOutcome Outcome, string? Address, long? RoundTripMs, int? Ttl, string? Detail = null);

public sealed record PingSummary(int Sent, int Received, long? MinMs, long? AvgMs, long? MaxMs)
{
    public int LossPercent => Sent == 0 ? 0 : (int)Math.Round(100.0 * (Sent - Received) / Sent);
}

/// <summary>One traceroute hop; <see cref="Address"/> is null when the hop didn't answer in time.</summary>
public sealed record TraceHop(int Hop, string? Address, long? RoundTripMs, bool ReachedTarget);

/// <summary>A DNS answer: <c>A</c>, <c>AAAA</c> or <c>PTR</c>.</summary>
public sealed record DnsAnswer(string Type, string Value);

public enum PortState { Open, Closed, TimedOut, Unreachable }

public sealed record PortCheckResult(PortState State, string Address, long ElapsedMs);

/// <summary>
/// Ping, traceroute, DNS lookup and TCP port check. None of them needs administrator rights: ICMP goes through the
/// OS's echo API (<see cref="Ping"/>), DNS through the system resolver, the port check is a plain TCP connect.
/// Everything here runs only when the user starts it and talks only to the host the user entered.
/// </summary>
public static class NetDiagnostics
{
    private static readonly byte[] PingPayload = new byte[32];

    /// <summary>Resolves a host name or IP literal, preferring IPv4 (what most routers answer ICMP on).</summary>
    public static async Task<IPAddress> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var literal))
        {
            return literal;
        }

        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        return addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
            ?? addresses.FirstOrDefault()
            ?? throw new SocketException((int)SocketError.HostNotFound);
    }

    public static async IAsyncEnumerable<PingReply> PingAsync(
        IPAddress target, int count, TimeSpan timeout, TimeSpan interval,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var ping = new Ping();
        for (var i = 1; i <= count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i > 1)
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }

            PingReply result;
            try
            {
                var reply = await ping.SendPingAsync(target, timeout, PingPayload, new PingOptions(128, true), cancellationToken)
                    .ConfigureAwait(false);
                result = reply.Status switch
                {
                    IPStatus.Success => new PingReply(i, PingOutcome.Reply, reply.Address.ToString(), reply.RoundtripTime,
                        reply.Options?.Ttl),
                    IPStatus.TimedOut => new PingReply(i, PingOutcome.TimedOut, null, null, null),
                    _ => new PingReply(i, PingOutcome.Unreachable, NullIfAny(reply.Address), null, null, reply.Status.ToString()),
                };
            }
            catch (PingException ex)
            {
                result = new PingReply(i, PingOutcome.Failed, null, null, null, (ex.InnerException ?? ex).Message);
            }

            yield return result;
        }
    }

    public static PingSummary Summarize(IReadOnlyCollection<PingReply> replies)
    {
        var times = replies.Where(r => r.Outcome == PingOutcome.Reply && r.RoundTripMs is not null)
            .Select(r => r.RoundTripMs!.Value).ToList();
        return times.Count == 0
            ? new PingSummary(replies.Count, 0, null, null, null)
            : new PingSummary(replies.Count, times.Count, times.Min(), (long)Math.Round(times.Average()), times.Max());
    }

    /// <summary>
    /// Traceroute with ICMP echo and rising TTL (like Windows <c>tracert</c>, one probe per hop).
    /// The time is measured locally because the OS reports 0 ms for "TTL expired" replies.
    /// </summary>
    public static async IAsyncEnumerable<TraceHop> TraceRouteAsync(
        IPAddress target, int maxHops, TimeSpan timeout,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var ping = new Ping();
        for (var ttl = 1; ttl <= maxHops; ttl++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            System.Net.NetworkInformation.PingReply? reply = null;
            try
            {
                reply = await ping.SendPingAsync(target, timeout, PingPayload, new PingOptions(ttl, true), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (PingException)
            {
                // Treated like a hop that didn't answer.
            }

            sw.Stop();
            var answered = reply is { Status: IPStatus.Success or IPStatus.TtlExpired or IPStatus.TimeExceeded };
            var reached = reply?.Status == IPStatus.Success;
            yield return new TraceHop(ttl, answered ? reply!.Address.ToString() : null,
                answered ? (reached && reply!.RoundtripTime > 0 ? reply.RoundtripTime : sw.ElapsedMilliseconds) : null, reached);
            if (reached)
            {
                yield break;
            }
        }
    }

    /// <summary>Host name → A/AAAA records; IP address → PTR (reverse) name.</summary>
    public static async Task<IReadOnlyList<DnsAnswer>> LookupAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var ip))
        {
            var entry = await Dns.GetHostEntryAsync(ip.ToString(), cancellationToken).ConfigureAwait(false);
            return [new DnsAnswer("PTR", entry.HostName)];
        }

        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        return addresses
            .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .Select(a => new DnsAnswer(a.AddressFamily == AddressFamily.InterNetworkV6 ? "AAAA" : "A", a.ToString()))
            .Distinct()
            .ToList();
    }

    /// <summary>Tries a TCP connection. Nothing is sent; the connection is closed right after it opens.</summary>
    public static async Task<PortCheckResult> CheckPortAsync(IPAddress target, int port, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

        using var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        var sw = Stopwatch.StartNew();
        try
        {
            await socket.ConnectAsync(target, port, cts.Token).ConfigureAwait(false);
            return new PortCheckResult(PortState.Open, target.ToString(), sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new PortCheckResult(PortState.TimedOut, target.ToString(), sw.ElapsedMilliseconds);
        }
        catch (SocketException ex)
        {
            var state = ex.SocketErrorCode is SocketError.ConnectionRefused ? PortState.Closed
                : ex.SocketErrorCode is SocketError.TimedOut ? PortState.TimedOut
                : PortState.Unreachable;
            return new PortCheckResult(state, target.ToString(), sw.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// Cleans user input: trims, drops a URL scheme, path or port suffix ("https://example.com/x" → "example.com"),
    /// and accepts only IP literals or names made of letters, digits, '-' and '.'.
    /// </summary>
    public static bool TryNormalizeHost(string? input, out string host)
    {
        host = string.Empty;
        var s = input?.Trim() ?? string.Empty;
        var scheme = s.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            s = s[(scheme + 3)..];
        }

        var slash = s.IndexOfAny(['/', '?', '#']);
        if (slash >= 0)
        {
            s = s[..slash];
        }

        if (s.StartsWith('[') && s.IndexOf(']') is var close and > 0)
        {
            s = s[1..close]; // [IPv6]:port
        }
        else if (s.Count(c => c == ':') == 1)
        {
            s = s[..s.IndexOf(':')]; // name:port
        }

        if (s.Length is 0 or > 253)
        {
            return false;
        }

        if (IPAddress.TryParse(s, out var ip))
        {
            host = ip.ToString();
            return true;
        }

        var labels = s.TrimEnd('.').Split('.');
        if (labels.Any(l => l.Length is 0 or > 63 || l.StartsWith('-') || l.EndsWith('-') || !l.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')))
        {
            return false;
        }

        host = s.TrimEnd('.').ToLowerInvariant();
        return true;
    }

    private static string? NullIfAny(IPAddress? address) =>
        address is null || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ? null : address.ToString();
}
