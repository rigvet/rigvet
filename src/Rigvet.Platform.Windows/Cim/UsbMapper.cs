using System.Text.RegularExpressions;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Cim;

/// <summary>What a hub port reported about the device attached to it.</summary>
internal sealed record UsbPortInfo(string HubInstanceId, int PortNumber, UsbSpeed LinkSpeed, UsbSpeed? MaxSupportedSpeed);

/// <summary>Maps <c>Win32_USBController</c> / <c>Win32_PnPEntity</c> rows plus hub-port speed data to the USB report.</summary>
internal static partial class UsbMapper
{
    // USB_NODE_CONNECTION_INFORMATION_EX_V2_FLAGS bits.
    internal const uint OperatingAtSuperSpeedOrHigher = 0x1;
    internal const uint SuperSpeedCapableOrHigher = 0x2;
    internal const uint OperatingAtSuperSpeedPlusOrHigher = 0x4;
    internal const uint SuperSpeedPlusCapableOrHigher = 0x8;

    public static IReadOnlyList<UsbController> MapControllers(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows) =>
        rows.Select(r => new UsbController(r.Str("Name") ?? "USB controller", r.Str("Manufacturer"), r.Str("DeviceID") ?? r.Str("PNPDeviceID"))).ToList();

    /// <param name="rows">Win32_PnPEntity rows whose PNPDeviceID starts with <c>USB\</c> (hubs and root hubs included).</param>
    /// <param name="ports">Device instance id (upper-case) → hub port data.</param>
    /// <param name="parentOf">Parent device instance id lookup (for interfaces of composite devices); may return null.</param>
    public static IReadOnlyList<UsbDevice> MapDevices(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows,
        IReadOnlyDictionary<string, UsbPortInfo> ports,
        Func<string, string?> parentOf)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            if (r.Str("PNPDeviceID") is { } id && r.Str("Name") is { } n)
            {
                names[id] = n;
            }
        }

        var devices = new List<UsbDevice>();
        foreach (var r in rows)
        {
            var id = r.Str("PNPDeviceID");
            if (id is null || IsRootHub(id))
            {
                continue;
            }

            var port = FindPort(id, ports, parentOf);
            devices.Add(new UsbDevice(
                Name: r.Str("Name") ?? r.Str("Description") ?? id,
                Manufacturer: r.Str("Manufacturer"),
                VendorProductId: ParseVidPid(id),
                DeviceClass: IsHub(r) ? "USB hub" : r.Str("PNPClass"),
                HubName: port is null ? null : names.GetValueOrDefault(port.HubInstanceId) ?? port.HubInstanceId,
                PortNumber: port?.PortNumber,
                LinkSpeed: port?.LinkSpeed ?? UsbSpeed.Unknown,
                MaxSupportedSpeed: port?.MaxSupportedSpeed,
                DeviceId: id,
                Status: r.Str("Status")));
        }

        return devices
            .OrderBy(d => d.HubName is null)
            .ThenBy(d => d.HubName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.PortNumber)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static UsbPortInfo? FindPort(string id, IReadOnlyDictionary<string, UsbPortInfo> ports, Func<string, string?> parentOf)
    {
        if (ports.TryGetValue(id.ToUpperInvariant(), out var direct))
        {
            return direct;
        }

        // Interfaces of a composite device (…&MI_02\…) inherit the link of the composite parent, which sits on the port.
        var current = id;
        for (var depth = 0; depth < 2 && current.Contains("&MI_", StringComparison.OrdinalIgnoreCase); depth++)
        {
            var parent = parentOf(current);
            if (parent is null)
            {
                break;
            }

            if (ports.TryGetValue(parent.ToUpperInvariant(), out var inherited))
            {
                return inherited;
            }

            current = parent;
        }

        return null;
    }

    internal static bool IsRootHub(string pnpDeviceId) => pnpDeviceId.Contains("ROOT_HUB", StringComparison.OrdinalIgnoreCase);

    internal static bool IsHub(IReadOnlyDictionary<string, object?> row)
    {
        var service = row.Str("Service");
        if (service is not null && service.StartsWith("USBHUB", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(row.Str("PNPClass"), "USB", StringComparison.OrdinalIgnoreCase)
            && (row.Str("Name")?.Contains("hub", StringComparison.OrdinalIgnoreCase) ?? false);
    }

    /// <summary><c>USB\VID_046D&amp;PID_C52B&amp;MI_00\…</c> → <c>VID_046D&amp;PID_C52B</c>.</summary>
    internal static string? ParseVidPid(string? pnpDeviceId)
    {
        if (pnpDeviceId is null)
        {
            return null;
        }

        var m = VidPidRegex().Match(pnpDeviceId);
        return m.Success ? $"VID_{m.Groups[1].Value.ToUpperInvariant()}&PID_{m.Groups[2].Value.ToUpperInvariant()}" : null;
    }

    /// <summary>
    /// Link and max speed from <c>USB_NODE_CONNECTION_INFORMATION_EX.Speed</c> (0 Low, 1 Full, 2 High, 3 Super)
    /// and, when available, the <c>_EX_V2</c> flags (which distinguish SuperSpeed and SuperSpeedPlus).
    /// </summary>
    /// <remarks>
    /// A USB 3 hub enumerates twice: a SuperSpeed hub and a USB 2 hub. The USB 2 half reports "SuperSpeed capable" but always
    /// links at high speed by design, so for hubs below SuperSpeed the max is the link (no false "slow link" warning).
    /// </remarks>
    internal static (UsbSpeed Link, UsbSpeed? Max) ResolveSpeeds(byte? exSpeed, uint? v2Flags, bool isHub = false)
    {
        var (link, max) = ResolveSpeedsCore(exSpeed, v2Flags);
        return isHub && link is > UsbSpeed.Unknown and < UsbSpeed.Super ? (link, link) : (link, max);
    }

    private static (UsbSpeed Link, UsbSpeed? Max) ResolveSpeedsCore(byte? exSpeed, uint? v2Flags)
    {
        var link = exSpeed switch
        {
            0 => UsbSpeed.Low,
            1 => UsbSpeed.Full,
            2 => UsbSpeed.High,
            3 => UsbSpeed.Super,
            _ => UsbSpeed.Unknown,
        };

        if (v2Flags is not { } flags)
        {
            return (link, link >= UsbSpeed.High ? link : null);
        }

        if ((flags & OperatingAtSuperSpeedPlusOrHigher) != 0)
        {
            link = UsbSpeed.SuperPlus;
        }
        else if ((flags & OperatingAtSuperSpeedOrHigher) != 0)
        {
            link = UsbSpeed.Super;
        }

        UsbSpeed? max;
        if ((flags & SuperSpeedPlusCapableOrHigher) != 0)
        {
            max = UsbSpeed.SuperPlus;
        }
        else if ((flags & SuperSpeedCapableOrHigher) != 0)
        {
            max = UsbSpeed.Super;
        }
        else
        {
            // Not SuperSpeed capable: a USB 2 device. A high-speed link is its maximum; for low/full speed
            // we can't tell whether it could do high speed (many HID devices claim bcdUSB 2.0 but are full speed only).
            max = link >= UsbSpeed.High ? link : null;
        }

        if (max is { } m && link != UsbSpeed.Unknown && m < link)
        {
            max = link;
        }

        return (link, max);
    }

    [GeneratedRegex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidPidRegex();
}
