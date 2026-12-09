using System.Collections;
using System.Globalization;
using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.Displays;

/// <summary>One active display path as read from <c>QueryDisplayConfig</c> / <c>DisplayConfigGetDeviceInfo</c>.</summary>
internal sealed record NativeDisplay(
    string? FriendlyName,
    string? DevicePath,
    string? GdiDeviceName,
    ushort EdidManufacturerId,
    ushort EdidProductCode,
    long? OutputTechnology,
    int? Width,
    int? Height,
    double? RefreshHz,
    bool? HdrSupported,
    bool? HdrEnabled,
    bool IsPrimary,
    uint Dpi);

/// <summary>Joins display paths with the WMI monitor classes (EDID name, size, connection). Pure; unit-tested.</summary>
internal static class DisplayMapper
{
    public static List<DisplayInfo> Map(
        IReadOnlyList<NativeDisplay> paths,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> monitorIds,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> basicParams,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> connectionParams)
    {
        if (paths.Count == 0)
        {
            // No desktop paths (e.g. a service session): fall back to the monitors WMI marks active.
            return monitorIds
                .Where(r => r.Bool("Active") != false)
                .Select(r => FromWmi(null, r.Str("InstanceName"), monitorIds, basicParams, connectionParams))
                .ToList();
        }

        return paths
            .OrderByDescending(p => p.IsPrimary)
            .ThenBy(p => p.GdiDeviceName, StringComparer.OrdinalIgnoreCase)
            .Select(p => FromWmi(p, DisplayDecoding.InstanceIdFromDevicePath(p.DevicePath), monitorIds, basicParams, connectionParams))
            .ToList();
    }

    private static DisplayInfo FromWmi(
        NativeDisplay? p,
        string? instance,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> monitorIds,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> basicParams,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> connectionParams)
    {
        var id = Find(monitorIds, instance);
        var basic = Find(basicParams, instance);
        var conn = Find(connectionParams, instance);

        var manufacturerId = DisplayDecoding.DecodeWmiString(Chars(id, "ManufacturerName"))
            ?? (p is { EdidManufacturerId: not 0 } ? DisplayDecoding.EdidManufacturerId(p.EdidManufacturerId) : null);
        var productCode = DisplayDecoding.DecodeWmiString(Chars(id, "ProductCodeID"))
            ?? (p is { EdidProductCode: not 0 } ? p.EdidProductCode.ToString("X4", CultureInfo.InvariantCulture) : null);
        var name = DisplayDecoding.DecodeWmiString(Chars(id, "UserFriendlyName")) ?? Blank(p?.FriendlyName);
        var year = id.Int("YearOfManufacture") is { } y and >= 1990 and <= 2100 ? y : (int?)null;
        var widthCm = basic.Int("MaxHorizontalImageSize") is { } w and > 0 ? w : (int?)null;
        var heightCm = basic.Int("MaxVerticalImageSize") is { } h and > 0 ? h : (int?)null;
        var connection = DisplayDecoding.Connection(p?.OutputTechnology ?? conn.Long("VideoOutputTechnology"));

        return new DisplayInfo(
            name,
            manufacturerId,
            DisplayDecoding.ManufacturerName(manufacturerId),
            productCode,
            year,
            p?.GdiDeviceName,
            p?.Width,
            p?.Height,
            p?.RefreshHz,
            widthCm,
            heightCm,
            DisplayDecoding.DiagonalInches(widthCm, heightCm),
            connection,
            p?.HdrSupported,
            p?.HdrEnabled,
            p?.IsPrimary ?? false,
            p is null ? null : DisplayDecoding.ScalingPercent(p.Dpi));
    }

    private static IReadOnlyDictionary<string, object?>? Find(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, string? instance) =>
        instance is null ? null : rows.FirstOrDefault(r => DisplayDecoding.InstanceNameMatches(r.Str("InstanceName"), instance));

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>WMI UInt16[] (ushort[] from MMI, numbers from JSON fixtures) as character codes.</summary>
    internal static IEnumerable<long>? Chars(IReadOnlyDictionary<string, object?>? row, string name) =>
        row.Raw(name) is IEnumerable e and not string
            ? e.Cast<object?>().Where(o => o is not null).Select(o => Convert.ToInt64(o, CultureInfo.InvariantCulture)).ToList()
            : null;
}
