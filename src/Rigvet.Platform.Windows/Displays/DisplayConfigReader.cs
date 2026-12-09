using System.Runtime.Versioning;
using global::Windows.Win32;
using global::Windows.Win32.Devices.Display;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.Graphics.Gdi;
using global::Windows.Win32.UI.HiDpi;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Displays;

/// <summary>Active display paths via <c>QueryDisplayConfig</c> (read-only; no admin).</summary>
[SupportedOSPlatform("windows8.1")]
internal static unsafe class DisplayConfigReader
{
    private const uint InvalidModeIndex = 0xFFFFFFFF;

    public static List<NativeDisplay> Read()
    {
        DISPLAYCONFIG_PATH_INFO[] paths;
        DISPLAYCONFIG_MODE_INFO[] modes;
        uint pathCount, modeCount;
        var attempts = 0;
        while (true)
        {
            if (PInvoke.GetDisplayConfigBufferSizes(QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, out pathCount, out modeCount) != WIN32_ERROR.ERROR_SUCCESS)
            {
                return [];
            }

            paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            var rc = PInvoke.QueryDisplayConfig(QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes);
            if (rc == WIN32_ERROR.ERROR_SUCCESS)
            {
                break;
            }

            // The topology changed between the two calls: try again a couple of times.
            if (rc != WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER || ++attempts > 3)
            {
                return [];
            }
        }

        var result = new List<NativeDisplay>();
        for (var i = 0; i < pathCount; i++)
        {
            var path = paths[i];
            var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
            target.header = Header(DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME, (uint)sizeof(DISPLAYCONFIG_TARGET_DEVICE_NAME), path.targetInfo.adapterId, path.targetInfo.id);
            var hasTarget = PInvoke.DisplayConfigGetDeviceInfo(ref target.header) == 0;

            var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
            source.header = Header(DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME), path.sourceInfo.adapterId, path.sourceInfo.id);
            var gdiName = PInvoke.DisplayConfigGetDeviceInfo(ref source.header) == 0 ? Text(source.viewGdiDeviceName.AsReadOnlySpan()) : null;

            int? width = null, height = null;
            var position = default(POINTL);
            var modeIndex = path.sourceInfo.modeInfoIdx;
            if (modeIndex != InvalidModeIndex && modeIndex < modeCount && modes[modeIndex].infoType == DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
            {
                var sm = modes[modeIndex].sourceMode;
                width = (int)sm.width;
                height = (int)sm.height;
                position = sm.position;
            }

            var (hdrSupported, hdrEnabled) = ReadHdr(path.targetInfo.adapterId, path.targetInfo.id);
            var (isPrimary, dpi) = ReadMonitor(position, width is not null);

            result.Add(new NativeDisplay(
                hasTarget ? Text(target.monitorFriendlyDeviceName.AsReadOnlySpan()) : null,
                hasTarget ? Text(target.monitorDevicePath.AsReadOnlySpan()) : null,
                gdiName,
                hasTarget ? target.edidManufactureId : (ushort)0,
                hasTarget ? target.edidProductCodeId : (ushort)0,
                hasTarget ? (long)(int)target.outputTechnology : (long)(int)path.targetInfo.outputTechnology,
                width,
                height,
                DisplayDecoding.RefreshHz(path.targetInfo.refreshRate.Numerator, path.targetInfo.refreshRate.Denominator),
                hdrSupported,
                hdrEnabled,
                isPrimary,
                dpi));
        }

        return result;
    }

    /// <summary>HDR state: the Windows 11 24H2 query first (separates HDR from auto colour management), then the older one.</summary>
    private static (bool? Supported, bool? Enabled) ReadHdr(LUID adapter, uint id)
    {
        var info2 = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2();
        info2.header = Header(DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2, (uint)sizeof(DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2), adapter, id);
        if (PInvoke.DisplayConfigGetDeviceInfo(ref info2.header) == 0)
        {
            return (info2.Anonymous.Anonymous.highDynamicRangeSupported, info2.activeColorMode == DISPLAYCONFIG_ADVANCED_COLOR_MODE.DISPLAYCONFIG_ADVANCED_COLOR_MODE_HDR);
        }

        var info = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO();
        info.header = Header(DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO, (uint)sizeof(DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO), adapter, id);
        if (PInvoke.DisplayConfigGetDeviceInfo(ref info.header) == 0)
        {
            return (info.Anonymous.Anonymous.advancedColorSupported, info.Anonymous.Anonymous.advancedColorEnabled);
        }

        return (null, null);
    }

    /// <summary>Primary flag and effective DPI of the monitor at the desktop position of this path.</summary>
    private static (bool Primary, uint Dpi) ReadMonitor(POINTL position, bool hasPosition)
    {
        if (!hasPosition)
        {
            return (false, 0);
        }

        var monitor = PInvoke.MonitorFromPoint(new System.Drawing.Point(position.x, position.y), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONULL);
        if (monitor.IsNull)
        {
            return (position.x == 0 && position.y == 0, 0);
        }

        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        var primary = PInvoke.GetMonitorInfo(monitor, ref info) ? (info.dwFlags & 1) != 0 : position.x == 0 && position.y == 0;
        var dpi = PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpiX, out _).Succeeded ? dpiX : 0;
        return (primary, dpi);
    }

    private static DISPLAYCONFIG_DEVICE_INFO_HEADER Header(DISPLAYCONFIG_DEVICE_INFO_TYPE type, uint size, LUID adapter, uint id) =>
        new() { type = type, size = size, adapterId = adapter, id = id };

    private static string? Text(ReadOnlySpan<char> span)
    {
        var end = span.IndexOf('\0');
        var s = (end >= 0 ? span[..end] : span).ToString().Trim();
        return s.Length == 0 ? null : s;
    }
}
