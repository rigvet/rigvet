using System.Globalization;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Cim;

/// <summary>Joins <c>MSFT_Disk</c>, <c>MSFT_PhysicalDisk</c>, <c>MSFT_Partition</c> and <c>MSFT_Volume</c> into <see cref="DiskInfo"/>s.</summary>
internal static class DiskMapper
{
    public static IReadOnlyList<DiskInfo> Map(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> disks,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> physicalDisks,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> partitions,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> volumes)
    {
        var result = new List<DiskInfo>();
        foreach (var disk in disks)
        {
            if (disk.Int("Number") is not { } number)
            {
                continue; // offline/virtual disks without a number can't be addressed
            }

            var pd = FindPhysicalDisk(physicalDisks, number);
            var bus = MapBusType(disk.Int("BusType") ?? pd.Int("BusType"));
            var model = disk.Str("Model") ?? disk.Str("FriendlyName") ?? pd.Str("Model") ?? pd.Str("FriendlyName") ?? $"Disk {number}";

            result.Add(new DiskInfo(
                Number: number,
                Model: model,
                SerialNumber: disk.Str("SerialNumber") ?? pd.Str("SerialNumber"),
                FirmwareVersion: disk.Str("FirmwareVersion") ?? pd.Str("FirmwareVersion"),
                SizeBytes: disk.Long("Size") ?? pd.Long("Size") ?? 0,
                BusType: bus,
                MediaType: MapMediaType(pd.Int("MediaType")),
                PartitionStyle: PartitionStyleName(disk.Int("PartitionStyle")),
                IsSystem: disk.Bool("IsSystem") ?? false,
                IsBoot: disk.Bool("IsBoot") ?? false,
                IsRemovable: IsRemovableBus(bus),
                IsOffline: disk.Bool("IsOffline") ?? false,
                IsReadOnly: disk.Bool("IsReadOnly") ?? false,
                HealthStatus: HealthStatusName(disk.Int("HealthStatus") ?? pd.Int("HealthStatus")),
                Volumes: VolumesForDisk(number, partitions, volumes)));
        }

        return result.OrderBy(d => d.Number).ToList();
    }

    internal static IReadOnlyDictionary<string, object?>? FindPhysicalDisk(IReadOnlyList<IReadOnlyDictionary<string, object?>> physicalDisks, int number)
    {
        var id = number.ToString(CultureInfo.InvariantCulture);
        return physicalDisks.FirstOrDefault(p => string.Equals(p.Str("DeviceId"), id, StringComparison.Ordinal));
    }

    internal static IReadOnlyList<VolumeInfo> VolumesForDisk(
        int diskNumber,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> partitions,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> volumes)
    {
        var used = new HashSet<IReadOnlyDictionary<string, object?>>(ReferenceEqualityComparer.Instance);
        var list = new List<VolumeInfo>();
        foreach (var part in partitions.Where(p => p.Int("DiskNumber") == diskNumber).OrderBy(p => p.Int("PartitionNumber") ?? int.MaxValue))
        {
            var vol = MatchVolume(part, volumes);
            if (vol is null || !used.Add(vol))
            {
                continue; // e.g. the MSR partition has no volume
            }

            list.Add(new VolumeInfo(
                DriveLetter: DriveLetter(vol) ?? DriveLetter(part),
                Label: vol.Str("FileSystemLabel"),
                FileSystem: vol.Str("FileSystem"),
                SizeBytes: vol.Long("Size"),
                FreeBytes: vol.Long("SizeRemaining"),
                HealthStatus: HealthStatusName(vol.Int("HealthStatus"))));
        }

        return list;
    }

    /// <summary>Partition → volume: a partition access path equals the volume's <c>Path</c> (<c>\\?\Volume{guid}\</c>), else same drive letter.</summary>
    internal static IReadOnlyDictionary<string, object?>? MatchVolume(
        IReadOnlyDictionary<string, object?> partition,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> volumes)
    {
        var accessPaths = partition.Strings("AccessPaths");
        foreach (var vol in volumes)
        {
            var path = vol.Str("Path");
            if (path is not null && accessPaths.Any(a => PathsEqual(a, path)))
            {
                return vol;
            }
        }

        var letter = DriveLetter(partition);
        return letter is null ? null : volumes.FirstOrDefault(v => string.Equals(DriveLetter(v), letter, StringComparison.OrdinalIgnoreCase));
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary><c>DriveLetter</c> is a char16; '\0' or ' ' means none.</summary>
    internal static string? DriveLetter(IReadOnlyDictionary<string, object?>? row)
    {
        var raw = row.Raw("DriveLetter");
        var c = raw switch
        {
            char ch => ch,
            string s when s.Trim().Length > 0 => s.Trim()[0],
            _ when Props.ToLong(raw) is > 0 and < 0x10000 and var code => (char)code,
            _ => '\0',
        };
        return char.IsAsciiLetter(c) ? char.ToUpperInvariant(c).ToString() : null;
    }

    /// <summary>Storage Management API <c>BusType</c> codes (MSFT_Disk / MSFT_PhysicalDisk).</summary>
    internal static DiskBusType MapBusType(int? code) => code switch
    {
        null or 0 => DiskBusType.Unknown,
        1 => DiskBusType.Scsi,
        3 => DiskBusType.Sata, // ATA
        7 => DiskBusType.Usb,
        8 => DiskBusType.Raid,
        10 => DiskBusType.Sas,
        11 => DiskBusType.Sata,
        12 => DiskBusType.Sd,
        13 => DiskBusType.Mmc,
        14 or 15 or 16 => DiskBusType.Virtual, // Virtual, File Backed Virtual (VHD), Storage Spaces
        17 => DiskBusType.Nvme,
        _ => DiskBusType.Other, // 2 ATAPI, 4 1394, 5 SSA, 6 Fibre Channel, 9 iSCSI, 18 SCM, 19 UFS
    };

    /// <summary><c>MSFT_PhysicalDisk.MediaType</c>: 3 HDD, 4 SSD, 5 SCM, 0 unspecified.</summary>
    internal static DiskMediaType MapMediaType(int? code) => code switch
    {
        3 => DiskMediaType.Hdd,
        4 => DiskMediaType.Ssd,
        5 => DiskMediaType.Scm,
        _ => DiskMediaType.Unknown,
    };

    internal static bool IsRemovableBus(DiskBusType bus) => bus is DiskBusType.Usb or DiskBusType.Sd or DiskBusType.Mmc;

    internal static string? PartitionStyleName(int? code) => code switch
    {
        1 => "MBR",
        2 => "GPT",
        3 => "RAW",
        _ => null,
    };

    /// <summary>HealthStatus of MSFT_Disk/MSFT_PhysicalDisk/MSFT_Volume: 0 Healthy, 1 Warning, 2 Unhealthy, 5 Unknown.</summary>
    internal static string? HealthStatusName(int? code) => code switch
    {
        0 => "Healthy",
        1 => "Warning",
        2 => "Unhealthy",
        5 => "Unknown",
        null => null,
        _ => "Unknown",
    };
}
