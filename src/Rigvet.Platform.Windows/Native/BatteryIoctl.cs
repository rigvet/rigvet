using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.Native;

/// <summary>
/// Reads batteries through the battery class driver (<c>IOCTL_BATTERY_QUERY_INFORMATION</c>). Unlike <c>root\wmi BatteryStaticData</c>
/// this works without admin on most laptops, so it is the fallback for design capacity, chemistry and serial.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal static class BatteryIoctl
{
    private static readonly Guid GuidDeviceBattery = new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");

    // CTL_CODE(FILE_DEVICE_BATTERY = 0x29, function, METHOD_BUFFERED, FILE_READ_ACCESS)
    private const uint IoctlBatteryQueryTag = 0x294040;
    private const uint IoctlBatteryQueryInformation = 0x294044;
    private const uint IoctlBatteryQueryStatus = 0x29404C;

    // BATTERY_QUERY_INFORMATION_LEVEL
    private const int BatteryInformation = 0;
    private const int BatteryDeviceName = 4;
    private const int BatteryManufactureName = 6;
    private const int BatterySerialNumber = 8;

    public static IReadOnlyList<BatteryIoctlInfo> ReadAll(CancellationToken ct)
    {
        var list = new List<BatteryIoctlInfo>();
        foreach (var path in NativeIo.GetInterfacePaths(GuidDeviceBattery))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var h = NativeIo.OpenDevice(path, NativeIo.GenericRead | NativeIo.GenericWrite) ?? NativeIo.OpenDevice(path, NativeIo.GenericRead);
                if (h is null)
                {
                    continue;
                }

                var info = Read(h, NativeIo.InterfacePathToInstanceId(path));
                if (info is not null)
                {
                    list.Add(info);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                // skip this battery
            }
        }

        return list;
    }

    private static BatteryIoctlInfo? Read(SafeFileHandle h, string? instanceId)
    {
        Span<byte> tagIn = stackalloc byte[4];
        tagIn.Clear(); // wait timeout 0 = return immediately
        Span<byte> tagOut = stackalloc byte[4];
        if (NativeIo.Ioctl(h, IoctlBatteryQueryTag, tagIn, tagOut) < 4)
        {
            return null;
        }

        var tag = BinaryPrimitives.ReadUInt32LittleEndian(tagOut);
        if (tag == 0)
        {
            return null; // no battery in this slot
        }

        // BATTERY_INFORMATION: Capabilities(4) Technology(1) Reserved(3) Chemistry(4) DesignedCapacity(4) FullChargedCapacity(4)
        //                      DefaultAlert1(4) DefaultAlert2(4) CriticalBias(4) CycleCount(4)
        // Some drivers return more than sizeof(BATTERY_INFORMATION) and fail with an exact-size buffer, so leave headroom.
        Span<byte> bi = stackalloc byte[64];
        bi.Clear();
        long? design = null, full = null;
        int? cycles = null;
        string? chemistry = null;
        if (Query(h, tag, BatteryInformation, bi) >= 32)
        {
            chemistry = Encoding.ASCII.GetString(bi.Slice(8, 4)).TrimEnd('\0', ' ');
            design = BinaryPrimitives.ReadUInt32LittleEndian(bi[12..]);
            full = BinaryPrimitives.ReadUInt32LittleEndian(bi[16..]);
            var cc = BinaryPrimitives.ReadUInt32LittleEndian(bi[28..]);
            cycles = cc is > 0 and < int.MaxValue ? (int)cc : null; // 0 = "not reported" on most firmware
        }

        // BATTERY_WAIT_STATUS { BatteryTag, Timeout, PowerState, LowCapacity, HighCapacity } → BATTERY_STATUS { PowerState, Capacity, Voltage, Rate }
        Span<byte> wait = stackalloc byte[20];
        wait.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(wait, tag);
        Span<byte> status = stackalloc byte[16];
        status.Clear();
        uint? powerState = null;
        long? remaining = null;
        if (NativeIo.Ioctl(h, IoctlBatteryQueryStatus, wait, status) >= 16)
        {
            powerState = BinaryPrimitives.ReadUInt32LittleEndian(status);
            remaining = BinaryPrimitives.ReadUInt32LittleEndian(status[4..]);
        }

        return new BatteryIoctlInfo(
            InstanceId: instanceId,
            DeviceName: QueryString(h, tag, BatteryDeviceName),
            Manufacturer: QueryString(h, tag, BatteryManufactureName),
            SerialNumber: QueryString(h, tag, BatterySerialNumber),
            Chemistry: chemistry,
            DesignCapacityMWh: design,
            FullChargeCapacityMWh: full,
            CycleCount: cycles,
            PowerState: powerState,
            RemainingCapacityMWh: remaining);
    }

    private static int Query(SafeFileHandle h, uint tag, int level, Span<byte> output)
    {
        // BATTERY_QUERY_INFORMATION { BatteryTag, InformationLevel, AtRate }
        Span<byte> q = stackalloc byte[12];
        q.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(q, tag);
        BinaryPrimitives.WriteInt32LittleEndian(q[4..], level);
        return NativeIo.Ioctl(h, IoctlBatteryQueryInformation, q, output);
    }

    private static string? QueryString(SafeFileHandle h, uint tag, int level)
    {
        Span<byte> buf = stackalloc byte[512];
        buf.Clear();
        var n = Query(h, tag, level, buf);
        return n > 0 ? NativeIo.Utf16(buf[..n]) : null;
    }
}
