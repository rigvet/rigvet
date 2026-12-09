using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Cim;

/// <summary>Maps <c>MSFT_NetTCPConnection</c> / <c>MSFT_NetUDPEndpoint</c> rows to <see cref="NetEndpoint"/>s.</summary>
internal static class NetPortMapper
{
    public static IReadOnlyList<NetEndpoint> Map(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> tcp,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> udp,
        Func<int, string?> processName)
    {
        var list = new List<NetEndpoint>(tcp.Count + udp.Count);
        foreach (var row in tcp)
        {
            var pid = row.Int("OwningProcess");
            list.Add(new NetEndpoint(
                Protocol: NetProtocol.Tcp,
                LocalAddress: row.Str("LocalAddress") ?? "*",
                LocalPort: row.Int("LocalPort") ?? 0,
                RemoteAddress: row.Str("RemoteAddress"),
                RemotePort: row.Int("RemotePort"),
                State: TcpStateName(row.Int("State")),
                ProcessId: pid,
                ProcessName: pid is { } p ? processName(p) : null));
        }

        foreach (var row in udp)
        {
            var pid = row.Int("OwningProcess");
            list.Add(new NetEndpoint(
                Protocol: NetProtocol.Udp,
                LocalAddress: row.Str("LocalAddress") ?? "*",
                LocalPort: row.Int("LocalPort") ?? 0,
                RemoteAddress: null,
                RemotePort: null,
                State: null,
                ProcessId: pid,
                ProcessName: pid is { } p ? processName(p) : null));
        }

        return list
            .OrderBy(e => e.Protocol)
            .ThenBy(e => e.LocalPort)
            .ThenBy(e => e.LocalAddress, StringComparer.Ordinal)
            .ThenBy(e => e.RemoteAddress, StringComparer.Ordinal)
            .ThenBy(e => e.RemotePort)
            .ToList();
    }

    /// <summary><c>MSFT_NetTCPConnection.State</c> codes.</summary>
    internal static string? TcpStateName(int? code) => code switch
    {
        1 => "Closed",
        2 => "Listen",
        3 => "SynSent",
        4 => "SynReceived",
        5 => "Established",
        6 => "FinWait1",
        7 => "FinWait2",
        8 => "CloseWait",
        9 => "Closing",
        10 => "LastAck",
        11 => "TimeWait",
        12 => "DeleteTCB",
        100 => "Bound",
        null => null,
        _ => "Unknown",
    };
}
