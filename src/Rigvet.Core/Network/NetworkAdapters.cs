using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Rigvet.Core.Network;

public enum AdapterKind { Ethernet, WiFi, MobileBroadband, Other }

/// <summary>One network adapter as the OS reports it. Read-only; nothing is sent over the network.</summary>
public sealed record NetworkAdapterInfo(
    string Name,
    string Description,
    AdapterKind Kind,
    bool IsUp,
    long? SpeedBitsPerSecond,
    string? MacAddress,
    IReadOnlyList<string> IPv4,
    IReadOnlyList<string> IPv6,
    IReadOnlyList<string> Gateways,
    IReadOnlyList<string> DnsServers,
    string? DnsSuffix);

/// <summary>Lists network adapters through <see cref="NetworkInterface"/> (no admin rights needed, no OS-specific calls).</summary>
public static class NetworkAdapterReader
{
    /// <summary>Real adapters, connected ones first. See <see cref="IsListed"/> for what is skipped.</summary>
    public static IReadOnlyList<NetworkAdapterInfo> Read()
    {
        var result = new List<NetworkAdapterInfo>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            var mac = nic.GetPhysicalAddress().GetAddressBytes();
            if (!IsListed(nic.Name, nic.NetworkInterfaceType, nic.OperationalStatus, mac.Length))
            {
                continue;
            }

            IPInterfaceProperties? props = null;
            try
            {
                props = nic.GetIPProperties();
            }
            catch (NetworkInformationException)
            {
                // Adapter vanished or isn't queryable; show it without addresses.
            }

            var unicast = props?.UnicastAddresses.Select(a => a.Address).ToList() ?? [];
            var isUp = nic.OperationalStatus == OperationalStatus.Up;
            long? speed = null;
            try
            {
                speed = isUp && nic.Speed > 0 ? nic.Speed : null;
            }
            catch (PlatformNotSupportedException)
            {
            }

            result.Add(new NetworkAdapterInfo(
                nic.Name,
                nic.Description,
                KindOf(nic.NetworkInterfaceType),
                isUp,
                speed,
                mac.Length == 0 ? null : string.Join('-', mac.Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture))),
                [.. unicast.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString())],
                [.. unicast.Where(a => a.AddressFamily == AddressFamily.InterNetworkV6).Select(a => a.ToString())],
                [.. props?.GatewayAddresses.Select(g => g.Address.ToString()).Where(g => g is not "0.0.0.0" and not "::") ?? []],
                [.. props?.DnsAddresses.Select(d => d.ToString()).Distinct() ?? []],
                string.IsNullOrWhiteSpace(props?.DnsSuffix) ? null : props.DnsSuffix));
        }

        return [.. result.OrderByDescending(a => a.IsUp).ThenByDescending(a => a.Gateways.Count > 0).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Skips loopback, tunnel and PPP interfaces, adapters that are not present, interfaces without a hardware
    /// address (WAN miniports, virtual-switch extensions) and Windows NDIS filter bindings, which repeat a real
    /// adapter under a name like "Wi-Fi-QoS Packet Scheduler-0000".
    /// </summary>
    internal static bool IsListed(string name, NetworkInterfaceType type, OperationalStatus status, int macLength) =>
        type is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
        && status != OperationalStatus.NotPresent
        && macLength > 0
        && !IsFilterBinding(name);

    private static bool IsFilterBinding(string name) =>
        name.Length > 5 && name[^5] == '-' && name[^4..].All(char.IsAsciiDigit);

    internal static AdapterKind KindOf(NetworkInterfaceType type) => type switch
    {
        NetworkInterfaceType.Wireless80211 => AdapterKind.WiFi,
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.Ethernet3Megabit or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.GigabitEthernet => AdapterKind.Ethernet,
        NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => AdapterKind.MobileBroadband,
        _ => AdapterKind.Other,
    };
}
