namespace Rigvet.Core.Models;

/// <summary>How a monitor is connected (from <c>DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY</c> / <c>VideoOutputTechnology</c>).</summary>
public enum DisplayConnection
{
    Unknown,
    Vga,
    SVideo,
    Composite,
    Component,
    Dvi,
    Hdmi,
    DisplayPort,
    /// <summary>DisplayPort tunnelled over USB4/Thunderbolt or USB-C alt mode.</summary>
    UsbCDisplayPort,
    /// <summary>Built-in panel (LVDS, eDP, embedded UDI, or "internal").</summary>
    Internal,
    Miracast,
    /// <summary>Indirect display driver over a cable (e.g. a USB docking station).</summary>
    IndirectWired,
    /// <summary>Virtual display (remote desktop, software display).</summary>
    Virtual,
    Other,
}

/// <summary>Monitors attached to the desktop, as Windows sees them. Only active displays are listed.</summary>
public sealed record DisplayReport(IReadOnlyList<DisplayInfo> Displays);

public sealed record DisplayInfo(
    /// <summary>EDID friendly name, or null for panels that don't report one.</summary>
    string? Name,
    /// <summary>Three-letter PNP manufacturer id from EDID (e.g. "DEL").</summary>
    string? ManufacturerId,
    /// <summary>Manufacturer name for known ids, else null.</summary>
    string? Manufacturer,
    string? ProductCode,
    int? YearOfManufacture,
    /// <summary>GDI device name such as <c>\\.\DISPLAY1</c>.</summary>
    string? DeviceName,
    int? Width,
    int? Height,
    double? RefreshRateHz,
    /// <summary>Physical image size from EDID in cm (0 or null for projectors/TVs that don't report it).</summary>
    int? WidthCm,
    int? HeightCm,
    double? DiagonalInches,
    DisplayConnection Connection,
    /// <summary>null = Windows did not say.</summary>
    bool? HdrSupported,
    bool? HdrEnabled,
    bool IsPrimary,
    /// <summary>Effective scaling in percent (96 DPI = 100 %).</summary>
    int? ScalingPercent);

/// <summary>Pure decoding helpers for display data (EDID ids, WMI arrays, output technology, sizes).</summary>
public static class DisplayDecoding
{
    /// <summary>
    /// Maps <c>DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY</c> (same values as <c>WmiMonitorConnectionParams.VideoOutputTechnology</c>).
    /// </summary>
    public static DisplayConnection Connection(long? outputTechnology) => outputTechnology switch
    {
        null => DisplayConnection.Unknown,
        -1 => DisplayConnection.Other,
        0 => DisplayConnection.Vga,
        1 => DisplayConnection.SVideo,
        2 or 8 => DisplayConnection.Composite, // 8 = D-Jpn
        3 => DisplayConnection.Component,
        4 => DisplayConnection.Dvi,
        5 => DisplayConnection.Hdmi,
        6 or 11 or 13 => DisplayConnection.Internal, // LVDS, embedded DisplayPort, embedded UDI
        10 or 12 => DisplayConnection.DisplayPort, // external DisplayPort, external UDI
        14 => DisplayConnection.Composite, // SDTV dongle
        9 => DisplayConnection.Other, // SDI
        15 => DisplayConnection.Miracast,
        16 => DisplayConnection.IndirectWired,
        17 => DisplayConnection.Virtual,
        18 => DisplayConnection.UsbCDisplayPort,
        0x80000000L or int.MinValue => DisplayConnection.Internal,
        _ => DisplayConnection.Other,
    };

    /// <summary>EDID manufacturer id (big-endian, three 5-bit letters, 1 = 'A') to its PNP id: Dell reports 0xAC10 (bytes 10 AC) → "DEL".</summary>
    public static string? EdidManufacturerId(ushort raw)
    {
        // DISPLAYCONFIG_TARGET_DEVICE_NAME stores the two EDID bytes in their original (big-endian) order.
        var value = (ushort)((raw >> 8) | (raw << 8));
        var chars = new char[3];
        for (var i = 0; i < 3; i++)
        {
            var code = (value >> (10 - (5 * i))) & 0x1F;
            if (code is < 1 or > 26)
            {
                return null;
            }

            chars[i] = (char)('A' + code - 1);
        }

        return new string(chars);
    }

    /// <summary>WMI <c>WmiMonitorID</c> fields are UInt16 arrays of characters, zero-padded.</summary>
    public static string? DecodeWmiString(IEnumerable<long>? chars)
    {
        if (chars is null)
        {
            return null;
        }

        var s = new string(chars.TakeWhile(c => c != 0).Select(c => (char)c).ToArray()).Trim();
        return s.Length == 0 ? null : s;
    }

    /// <summary>Diagonal in inches from the EDID image size in cm, rounded to 0.1; null when the monitor reports no size.</summary>
    public static double? DiagonalInches(int? widthCm, int? heightCm) =>
        widthCm is { } w and > 0 && heightCm is { } h and > 0 ? Math.Round(Math.Sqrt((w * w) + (h * h)) / 2.54, 1) : null;

    public static double? RefreshHz(uint numerator, uint denominator) =>
        numerator == 0 || denominator == 0 ? null : Math.Round((double)numerator / denominator, 2);

    public static int? ScalingPercent(uint dpi) => dpi == 0 ? null : (int)Math.Round(dpi * 100.0 / 96);

    /// <summary>
    /// Converts a monitor device interface path (<c>\\?\DISPLAY#DEL40F4#5&amp;123&amp;0&amp;UID4353#{e6f07b5f-…}</c>) to the PNP instance id
    /// that WMI uses as the prefix of <c>InstanceName</c> (<c>DISPLAY\DEL40F4\5&amp;123&amp;0&amp;UID4353</c>).
    /// </summary>
    public static string? InstanceIdFromDevicePath(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
        {
            return null;
        }

        var s = devicePath.Trim();
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            s = s[4..];
        }

        var guid = s.IndexOf("#{", StringComparison.Ordinal);
        if (guid >= 0)
        {
            s = s[..guid];
        }

        return s.Replace('#', '\\');
    }

    /// <summary>WMI <c>InstanceName</c> is the PNP instance id plus "_0" (or "_1" …).</summary>
    public static bool InstanceNameMatches(string? wmiInstanceName, string? instanceId)
    {
        if (wmiInstanceName is null || instanceId is null)
        {
            return false;
        }

        if (string.Equals(wmiInstanceName, instanceId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var underscore = wmiInstanceName.LastIndexOf('_');
        var bare = underscore > 0 ? wmiInstanceName[..underscore] : wmiInstanceName;
        return string.Equals(bare, instanceId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Common PNP manufacturer ids found in monitor EDIDs.</summary>
    public static string? ManufacturerName(string? pnpId) => pnpId?.ToUpperInvariant() switch
    {
        "ACI" or "AUS" => "ASUS",
        "ACR" => "Acer",
        "AOC" => "AOC",
        "APP" => "Apple",
        "AUO" => "AU Optronics",
        "BNQ" => "BenQ",
        "BOE" => "BOE",
        "CMN" => "Innolux",
        "DEL" => "Dell",
        "ENC" => "EIZO",
        "GBT" => "Gigabyte",
        "GSM" => "LG",
        "HPN" or "HWP" => "HP",
        "HKC" => "HKC",
        "IVM" => "iiyama",
        "LEN" => "Lenovo",
        "LGD" => "LG Display",
        "MEI" => "Panasonic",
        "MSI" => "MSI",
        "NEC" => "NEC",
        "PHL" => "Philips",
        "SAM" => "Samsung",
        "SDC" => "Samsung Display",
        "SHP" => "Sharp",
        "SNY" => "Sony",
        "VSC" => "ViewSonic",
        "XMI" => "Xiaomi",
        _ => null,
    };
}
