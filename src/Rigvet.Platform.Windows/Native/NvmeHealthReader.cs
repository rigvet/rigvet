using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.Versioning;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.Native;

/// <summary>
/// Reads the NVMe SMART / Health Information log (log id 02h) through <c>IOCTL_STORAGE_QUERY_PROPERTY</c>
/// with <c>StorageDeviceProtocolSpecificProperty</c> (the inbox stornvme driver supports this since Windows 10).
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal static class NvmeHealthReader
{
    private const uint IoctlStorageQueryProperty = 0x2D1400; // CTL_CODE(IOCTL_STORAGE_BASE, 0x500, METHOD_BUFFERED, FILE_ANY_ACCESS)
    private const int StorageDeviceProtocolSpecificProperty = 50;
    private const int PropertyStandardQuery = 0;
    private const int ProtocolTypeNvme = 3;
    private const int NvmeDataTypeLogPage = 2;
    private const int NvmeLogPageHealthInfo = 2;

    private const int ProtocolSpecificDataSize = 40; // STORAGE_PROTOCOL_SPECIFIC_DATA
    private const int QueryHeaderSize = 8;            // FIELD_OFFSET(STORAGE_PROPERTY_QUERY, AdditionalParameters)
    private const int LogSize = 512;

    /// <summary>Returns the parsed log, or null if the disk can't be opened or isn't NVMe. Never throws.</summary>
    public static NvmeHealthLog? TryRead(int diskNumber, out string? error)
    {
        error = null;
        var path = @"\\.\PhysicalDrive" + diskNumber.ToString(CultureInfo.InvariantCulture);
        try
        {
            // FILE_ANY_ACCESS ioctl: try without read/write access first, so it can work unelevated.
            using var h = NativeIo.OpenDevice(path, 0) ?? NativeIo.OpenDevice(path, NativeIo.GenericRead | NativeIo.GenericWrite);
            if (h is null)
            {
                error = "Could not open the disk.";
                return null;
            }

            var buffer = new byte[QueryHeaderSize + ProtocolSpecificDataSize + LogSize];
            var q = buffer.AsSpan();
            BinaryPrimitives.WriteInt32LittleEndian(q, StorageDeviceProtocolSpecificProperty);
            BinaryPrimitives.WriteInt32LittleEndian(q[4..], PropertyStandardQuery);
            var spec = q[QueryHeaderSize..];
            BinaryPrimitives.WriteInt32LittleEndian(spec, ProtocolTypeNvme);
            BinaryPrimitives.WriteInt32LittleEndian(spec[4..], NvmeDataTypeLogPage);
            BinaryPrimitives.WriteInt32LittleEndian(spec[8..], NvmeLogPageHealthInfo); // ProtocolDataRequestValue
            BinaryPrimitives.WriteInt32LittleEndian(spec[12..], 0);                     // ProtocolDataRequestSubValue
            BinaryPrimitives.WriteInt32LittleEndian(spec[16..], ProtocolSpecificDataSize); // ProtocolDataOffset
            BinaryPrimitives.WriteInt32LittleEndian(spec[20..], LogSize);               // ProtocolDataLength

            var returned = NativeIo.Ioctl(h, IoctlStorageQueryProperty, buffer, buffer);
            if (returned < 8 + ProtocolSpecificDataSize)
            {
                error = $"IOCTL_STORAGE_QUERY_PROPERTY failed (Win32 error {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}).";
                return null;
            }

            // Output: STORAGE_PROTOCOL_DATA_DESCRIPTOR { Version, Size, STORAGE_PROTOCOL_SPECIFIC_DATA } — data at 8 + ProtocolDataOffset.
            var outSpec = buffer.AsSpan(8);
            var dataOffset = BinaryPrimitives.ReadInt32LittleEndian(outSpec[16..]);
            var dataLength = BinaryPrimitives.ReadInt32LittleEndian(outSpec[20..]);
            var start = 8 + dataOffset;
            if (dataOffset <= 0 || dataLength < 192 || start + Math.Min(dataLength, LogSize) > buffer.Length)
            {
                error = "The drive returned no NVMe health log.";
                return null;
            }

            return SmartMapper.ParseNvmeHealthLog(buffer.AsSpan(start, Math.Min(dataLength, LogSize)));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex.Message;
            return null;
        }
    }
}
