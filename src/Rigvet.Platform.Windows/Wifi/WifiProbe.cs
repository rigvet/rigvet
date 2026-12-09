using System.Runtime.Versioning;
using System.Text;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.NetworkManagement.WiFi;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Rigvet.Core.Wifi;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.Wifi;

/// <summary>
/// Wi-Fi through the Native Wifi API (wlanapi). <see cref="GetAsync"/> only reads the adapter's cached data and sends nothing;
/// <see cref="RequestScanAsync"/> (only on the user's request) asks the adapter for a fresh scan.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed unsafe class WifiProbe : IProbe<WifiReport>, IWifiScanner
{
    private const uint ClientVersion = 2;
    private const uint ErrorSuccess = 0;
    private const uint ErrorAccessDenied = 5;
    private const uint ErrorServiceNotActive = 1062;

    public Task<ProbeResult<WifiReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Wi-Fi", _ => Read(), cancellationToken);

    public Task<bool> RequestScanAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => WithInterface((h, iface) =>
        {
            var guid = iface.InterfaceGuid;
            return PInvoke.WlanScan(h, &guid, null, null, null) == ErrorSuccess;
        }, onError: _ => false), cancellationToken);

    private static ProbeResult<WifiReport> Read() => WithInterface((h, iface) =>
    {
        var guid = iface.InterfaceGuid;
        var adapter = iface.strInterfaceDescription.ToString().TrimEnd('\0').Trim();
        var connection = iface.isState == WLAN_INTERFACE_STATE.wlan_interface_state_connected
            ? QueryConnection(h, guid)
            : (null, false);
        var (networks, bssDenied) = QueryNetworks(h, guid);
        var current = connection.Connection;
        if (current is not null)
        {
            current = Complete(current, h, guid, networks);
        }

        return ProbeResult<WifiReport>.Ok(new WifiReport(
            adapter.Length == 0 ? "Wi-Fi" : adapter,
            WifiMapper.StateName((int)iface.isState),
            current,
            networks,
            connection.Denied || bssDenied));
    }, onError: rc => rc == ErrorServiceNotActive
        ? ProbeResult<WifiReport>.Unavailable("The WLAN AutoConfig service is not running (no Wi-Fi adapter).")
        : ProbeResult<WifiReport>.Error($"Native Wifi API failed: error {rc}."),
        noInterface: () => ProbeResult<WifiReport>.Unavailable("No Wi-Fi adapter found."));

    /// <summary>Opens a client handle, picks the connected interface (or the first one) and runs <paramref name="body"/>.</summary>
    private static T WithInterface<T>(Func<HANDLE, WLAN_INTERFACE_INFO, T> body, Func<uint, T> onError, Func<T>? noInterface = null)
    {
        uint version;
        HANDLE h;
        var rc = PInvoke.WlanOpenHandle(ClientVersion, null, &version, &h);
        if (rc != ErrorSuccess)
        {
            return onError(rc);
        }

        try
        {
            WLAN_INTERFACE_INFO_LIST* list = null;
            rc = PInvoke.WlanEnumInterfaces(h, null, &list);
            if (rc != ErrorSuccess)
            {
                return onError(rc);
            }

            WLAN_INTERFACE_INFO chosen;
            try
            {
                var count = (int)list->dwNumberOfItems;
                if (count == 0)
                {
                    return noInterface is null ? onError(rc) : noInterface();
                }

                var items = list->InterfaceInfo.AsSpan(count);
                chosen = items[0];
                foreach (var item in items)
                {
                    if (item.isState == WLAN_INTERFACE_STATE.wlan_interface_state_connected)
                    {
                        chosen = item;
                        break;
                    }
                }
            }
            finally
            {
                PInvoke.WlanFreeMemory(list);
            }

            return body(h, chosen);
        }
        finally
        {
            PInvoke.WlanCloseHandle(h, null);
        }
    }

    private static (WifiConnection? Connection, bool Denied) QueryConnection(HANDLE h, Guid guid)
    {
        uint size;
        void* data = null;
        var rc = PInvoke.WlanQueryInterface(h, &guid, WLAN_INTF_OPCODE.wlan_intf_opcode_current_connection, null, &size, &data, null);
        var denied = rc == ErrorAccessDenied;
        if (rc != ErrorSuccess || data is null)
        {
            return (null, denied);
        }

        try
        {
            var attr = (WLAN_CONNECTION_ATTRIBUTES*)data;
            var assoc = &attr->wlanAssociationAttributes;
            var sec = &attr->wlanSecurityAttributes;
            var bssid = WifiMapper.FormatBssid(new ReadOnlySpan<byte>(assoc->dot11Bssid.Value, 6));
            var connection = new WifiConnection(
                WifiMapper.Ssid(new ReadOnlySpan<byte>(assoc->dot11Ssid.ucSSID.Value, 32), assoc->dot11Ssid.uSSIDLength),
                bssid,
                (int)assoc->wlanSignalQuality,
                null,
                null,
                WifiBand.Unknown,
                WifiMapper.PhyName((int)assoc->dot11PhyType),
                assoc->ulRxRate > 0 ? assoc->ulRxRate / 1000.0 : null,
                assoc->ulTxRate > 0 ? assoc->ulTxRate / 1000.0 : null,
                WifiMapper.SecurityName((int)sec->dot11AuthAlgorithm, sec->bSecurityEnabled));
            return (connection, denied);
        }
        finally
        {
            PInvoke.WlanFreeMemory(data);
        }
    }

    /// <summary>Adds RSSI, channel and band: from the matching scan entry if there is one, else from interface queries.</summary>
    private static WifiConnection Complete(WifiConnection c, HANDLE h, Guid guid, IReadOnlyList<WifiNetwork> networks)
    {
        var match = c.Bssid is null ? null : networks.FirstOrDefault(n => string.Equals(n.Bssid, c.Bssid, StringComparison.OrdinalIgnoreCase));
        var rssi = QueryInt(h, guid, WLAN_INTF_OPCODE.wlan_intf_opcode_rssi) ?? match?.RssiDbm;
        if (match is not null)
        {
            return c with { RssiDbm = rssi, Channel = match.Channel, Band = match.Band };
        }

        var channel = QueryInt(h, guid, WLAN_INTF_OPCODE.wlan_intf_opcode_channel_number);
        var ch = channel is > 0 ? channel : null;
        return c with { RssiDbm = rssi, Channel = ch, Band = ch is { } v ? WifiChannels.BandFromChannel(v) : WifiBand.Unknown };
    }

    private static int? QueryInt(HANDLE h, Guid guid, WLAN_INTF_OPCODE opcode)
    {
        uint size;
        void* data = null;
        if (PInvoke.WlanQueryInterface(h, &guid, opcode, null, &size, &data, null) != ErrorSuccess || data is null)
        {
            return null;
        }

        try
        {
            return size >= sizeof(int) ? *(int*)data : null;
        }
        finally
        {
            PInvoke.WlanFreeMemory(data);
        }
    }

    private static (List<WifiNetwork> Networks, bool Denied) QueryNetworks(HANDLE h, Guid guid)
    {
        WLAN_BSS_LIST* list = null;
        var rc = PInvoke.WlanGetNetworkBssList(h, &guid, null, DOT11_BSS_TYPE.dot11_BSS_type_any, false, null, &list);
        if (rc != ErrorSuccess || list is null)
        {
            return ([], rc == ErrorAccessDenied);
        }

        try
        {
            var count = (int)list->dwNumberOfItems;
            var result = new List<WifiNetwork>(count);
            foreach (ref readonly var e in list->wlanBssEntries.AsSpan(count))
            {
                fixed (WLAN_BSS_ENTRY* p = &e)
                {
                    var (channel, band) = WifiChannels.FromFrequencyKhz(p->ulChCenterFrequency);
                    result.Add(new WifiNetwork(
                        WifiMapper.Ssid(new ReadOnlySpan<byte>(p->dot11Ssid.ucSSID.Value, 32), p->dot11Ssid.uSSIDLength),
                        WifiMapper.FormatBssid(new ReadOnlySpan<byte>(p->dot11Bssid.Value, 6)) ?? string.Empty,
                        (int)p->uLinkQuality,
                        p->lRssi,
                        channel,
                        band,
                        WifiMapper.PhyName((int)p->dot11BssPhyType)));
                }
            }

            return (result, false);
        }
        finally
        {
            PInvoke.WlanFreeMemory(list);
        }
    }
}

/// <summary>Pure conversions of Native Wifi values to display text (unit-tested).</summary>
internal static class WifiMapper
{
    internal static string Ssid(ReadOnlySpan<byte> buffer, uint length)
    {
        var n = (int)Math.Min(length, (uint)buffer.Length);
        return n == 0 ? string.Empty : Encoding.UTF8.GetString(buffer[..n]);
    }

    /// <summary>"aa:bb:cc:dd:ee:ff"; null for an all-zero address (not reported).</summary>
    internal static string? FormatBssid(ReadOnlySpan<byte> mac)
    {
        if (mac.Length < 6 || !mac[..6].ContainsAnyExcept((byte)0))
        {
            return null;
        }

        return Convert.ToHexStringLower(mac[..6]) is var hex
            ? string.Join(':', Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)))
            : null;
    }

    internal static string? PhyName(int phy) => phy switch
    {
        2 => "802.11 (DSSS)",
        4 => "802.11a",
        5 => "802.11b",
        6 => "802.11g",
        7 => "802.11n (Wi-Fi 4)",
        8 => "802.11ac (Wi-Fi 5)",
        9 => "802.11ad",
        10 => "802.11ax (Wi-Fi 6/6E)",
        11 => "802.11be (Wi-Fi 7)",
        _ => null,
    };

    internal static string SecurityName(int auth, bool securityEnabled) => auth switch
    {
        1 => securityEnabled ? "WEP" : "Open",
        2 => "WEP (shared key)",
        3 => "WPA-Enterprise",
        4 => "WPA-Personal",
        6 => "WPA2-Enterprise",
        7 => "WPA2-Personal",
        8 => "WPA3-Enterprise 192-bit",
        9 => "WPA3-Personal",
        10 => "OWE (Enhanced Open)",
        11 => "WPA3-Enterprise",
        _ => securityEnabled ? "Secured" : "Open",
    };

    internal static string StateName(int state) => state switch
    {
        0 => "Not ready",
        1 => "Connected",
        2 => "Ad hoc network formed",
        3 => "Disconnecting",
        4 => "Disconnected",
        5 => "Associating",
        6 => "Discovering",
        7 => "Authenticating",
        _ => "Unknown",
    };
}
