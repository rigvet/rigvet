namespace Rigvet.Core.Models;

public enum NetProtocol { Tcp, Udp }

public sealed record NetPortReport(IReadOnlyList<NetEndpoint> Endpoints, bool IncludesAllUsersProcesses);

public sealed record NetEndpoint(
    NetProtocol Protocol,
    string LocalAddress,
    int LocalPort,
    string? RemoteAddress,
    int? RemotePort,
    /// <summary>TCP state (Listen, Established, ...) or null for UDP.</summary>
    string? State,
    int? ProcessId,
    string? ProcessName);
