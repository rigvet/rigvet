namespace Rigvet.Core.Models;

/// <summary>Negotiated USB link speed. Cable capability itself cannot be read by any OS.</summary>
public enum UsbSpeed
{
    Unknown = 0,
    /// <summary>1.5 Mb/s</summary>
    Low = 1,
    /// <summary>12 Mb/s</summary>
    Full = 2,
    /// <summary>480 Mb/s</summary>
    High = 3,
    /// <summary>5 Gb/s</summary>
    Super = 4,
    /// <summary>10 Gb/s</summary>
    SuperPlus = 5,
    /// <summary>20 Gb/s (Gen 2x2)</summary>
    SuperPlus2x2 = 6,
}

public sealed record UsbReport(IReadOnlyList<UsbController> Controllers, IReadOnlyList<UsbDevice> Devices);

public sealed record UsbController(string Name, string? Manufacturer, string? DeviceId);

public sealed record UsbDevice(
    string Name,
    string? Manufacturer,
    /// <summary>"VID_xxxx&amp;PID_xxxx" style id, if known.</summary>
    string? VendorProductId,
    string? DeviceClass,
    string? HubName,
    int? PortNumber,
    UsbSpeed LinkSpeed,
    /// <summary>Highest speed the device says it supports, if known (lets the UI flag "10 Gb/s device linked at 480 Mb/s").</summary>
    UsbSpeed? MaxSupportedSpeed,
    string? DeviceId,
    string? Status)
{
    public static long? SpeedBitsPerSecond(UsbSpeed speed) => speed switch
    {
        UsbSpeed.Low => 1_500_000,
        UsbSpeed.Full => 12_000_000,
        UsbSpeed.High => 480_000_000,
        UsbSpeed.Super => 5_000_000_000,
        UsbSpeed.SuperPlus => 10_000_000_000,
        UsbSpeed.SuperPlus2x2 => 20_000_000_000,
        _ => null,
    };

    /// <summary>True when the device supports a faster speed than it negotiated (cable or port bottleneck).</summary>
    public bool IsLinkSlowerThanDevice => MaxSupportedSpeed is { } max && max != UsbSpeed.Unknown && LinkSpeed != UsbSpeed.Unknown && LinkSpeed < max;
}
