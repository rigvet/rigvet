using System.Buffers.Binary;
using System.Runtime.Versioning;
using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.Native;

/// <summary>One occupied hub port.</summary>
internal sealed record UsbHubPort(string HubInstanceId, int PortNumber, string? DriverKey, UsbSpeed LinkSpeed, UsbSpeed? MaxSupportedSpeed, bool IsHub);

/// <summary>
/// Walks every USB hub (root hubs included) through the hub IOCTLs and reports the negotiated link speed of each occupied port.
/// Works unelevated. Any hub or port that fails is skipped; it never throws.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal static class UsbHubReader
{
    private static readonly Guid GuidDevInterfaceUsbHub = new("f18a0e88-c30c-11d0-8815-00a0c906bed8");

    // CTL_CODE(FILE_DEVICE_USB = 0x22, function, METHOD_BUFFERED, FILE_ANY_ACCESS)
    private const uint IoctlUsbGetNodeInformation = 0x220408;                  // 258
    private const uint IoctlUsbGetNodeConnectionDriverKeyName = 0x220420;      // 264
    private const uint IoctlUsbGetNodeConnectionInformationEx = 0x220448;      // 274
    private const uint IoctlUsbGetNodeConnectionInformationExV2 = 0x22045C;    // 279

    // USB_NODE_INFORMATION (pack 1): ULONG NodeType; USB_HUB_DESCRIPTOR { bDescriptorLength, bDescriptorType, bNumberOfPorts, ... } ...
    private const int NodeInformationSize = 76;
    private const int NumberOfPortsOffset = 6;

    // USB_NODE_CONNECTION_INFORMATION_EX (pack 1) offsets.
    private const int ExSpeedOffset = 23;
    private const int ExDeviceIsHubOffset = 24;
    private const int ExConnectionStatusOffset = 31;
    private const int ExBufferSize = 35 + (30 * 11); // header + 30 USB_PIPE_INFO
    private const int DeviceConnected = 1;

    // USB_PROTOCOLS: Usb110 | Usb200 | Usb300
    private const uint AllProtocols = 0x7;

    public static IReadOnlyList<UsbHubPort> ReadAllPorts(CancellationToken ct)
    {
        var result = new List<UsbHubPort>();
        foreach (var path in NativeIo.GetInterfacePaths(GuidDevInterfaceUsbHub))
        {
            ct.ThrowIfCancellationRequested();
            var hubId = NativeIo.InterfacePathToInstanceId(path);
            if (hubId is null)
            {
                continue;
            }

            try
            {
                using var hub = NativeIo.OpenDevice(path, NativeIo.GenericWrite) ?? NativeIo.OpenDevice(path, 0);
                if (hub is null)
                {
                    continue;
                }

                var ports = GetPortCount(hub);
                for (var port = 1; port <= ports; port++)
                {
                    var info = ReadPort(hub, hubId, port);
                    if (info is not null)
                    {
                        result.Add(info);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                // One broken hub must not fail the report.
            }
        }

        return result;
    }

    private static int GetPortCount(Microsoft.Win32.SafeHandles.SafeFileHandle hub)
    {
        Span<byte> buf = stackalloc byte[NodeInformationSize];
        buf.Clear();
        return NativeIo.Ioctl(hub, IoctlUsbGetNodeInformation, buf, buf) >= NumberOfPortsOffset + 1 ? buf[NumberOfPortsOffset] : 0;
    }

    private static UsbHubPort? ReadPort(Microsoft.Win32.SafeHandles.SafeFileHandle hub, string hubId, int port)
    {
        Span<byte> ex = stackalloc byte[ExBufferSize];
        ex.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(ex, (uint)port);
        if (NativeIo.Ioctl(hub, IoctlUsbGetNodeConnectionInformationEx, ex, ex) < ExConnectionStatusOffset + 4)
        {
            return null;
        }

        if (BinaryPrimitives.ReadInt32LittleEndian(ex[ExConnectionStatusOffset..]) != DeviceConnected)
        {
            return null;
        }

        var speed = ex[ExSpeedOffset];
        var isHub = ex[ExDeviceIsHubOffset] != 0;

        uint? flags = null;
        Span<byte> v2 = stackalloc byte[16];
        v2.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(v2, (uint)port);
        BinaryPrimitives.WriteUInt32LittleEndian(v2[4..], 16);
        BinaryPrimitives.WriteUInt32LittleEndian(v2[8..], AllProtocols);
        if (NativeIo.Ioctl(hub, IoctlUsbGetNodeConnectionInformationExV2, v2, v2) >= 16)
        {
            flags = BinaryPrimitives.ReadUInt32LittleEndian(v2[12..]);
        }

        var (link, max) = UsbMapper.ResolveSpeeds(speed, flags, isHub);
        return new UsbHubPort(hubId, port, ReadDriverKey(hub, port), link, max, isHub);
    }

    private static string? ReadDriverKey(Microsoft.Win32.SafeHandles.SafeFileHandle hub, int port)
    {
        Span<byte> buf = stackalloc byte[8 + (2 * 512)];
        buf.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(buf, (uint)port);
        var n = NativeIo.Ioctl(hub, IoctlUsbGetNodeConnectionDriverKeyName, buf, buf);
        return n > 8 ? NativeIo.Utf16(buf[8..n]) : null;
    }
}
