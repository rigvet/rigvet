using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Cim;
using static Rigvet.Platform.Windows.Tests.Fixture;

namespace Rigvet.Platform.Windows.Tests;

public class DiskMapperTests
{
    [Theory]
    [InlineData(1, DiskBusType.Scsi)]
    [InlineData(3, DiskBusType.Sata)]
    [InlineData(6, DiskBusType.Other)]
    [InlineData(7, DiskBusType.Usb)]
    [InlineData(8, DiskBusType.Raid)]
    [InlineData(9, DiskBusType.Other)]
    [InlineData(10, DiskBusType.Sas)]
    [InlineData(11, DiskBusType.Sata)]
    [InlineData(12, DiskBusType.Sd)]
    [InlineData(13, DiskBusType.Mmc)]
    [InlineData(15, DiskBusType.Virtual)]
    [InlineData(16, DiskBusType.Virtual)]
    [InlineData(17, DiskBusType.Nvme)]
    [InlineData(0, DiskBusType.Unknown)]
    [InlineData(null, DiskBusType.Unknown)]
    public void BusTypeCodes(int? code, DiskBusType expected) => Assert.Equal(expected, DiskMapper.MapBusType(code));

    [Theory]
    [InlineData(3, DiskMediaType.Hdd)]
    [InlineData(4, DiskMediaType.Ssd)]
    [InlineData(5, DiskMediaType.Scm)]
    [InlineData(0, DiskMediaType.Unknown)]
    [InlineData(null, DiskMediaType.Unknown)]
    public void MediaTypeCodes(int? code, DiskMediaType expected) => Assert.Equal(expected, DiskMapper.MapMediaType(code));

    [Theory]
    [InlineData(DiskBusType.Usb, true)]
    [InlineData(DiskBusType.Sd, true)]
    [InlineData(DiskBusType.Mmc, true)]
    [InlineData(DiskBusType.Nvme, false)]
    [InlineData(DiskBusType.Sata, false)]
    public void RemovableBuses(DiskBusType bus, bool removable) => Assert.Equal(removable, DiskMapper.IsRemovableBus(bus));

    [Fact]
    public void RecordedMachine_JoinsDiskPhysicalDiskPartitionsAndVolumes()
    {
        var root = Load("storage.json");
        var disks = DiskMapper.Map(Rows(root, "disks"), Rows(root, "physicalDisks"), Rows(root, "partitions"), Rows(root, "volumes"));

        var disk = Assert.Single(disks);
        Assert.Equal(0, disk.Number);
        Assert.Equal("CT1000P310SSD8", disk.Model);
        Assert.Equal("ANON-SERIAL-0", disk.SerialNumber); // trailing spaces trimmed
        Assert.Equal("V8CR000", disk.FirmwareVersion);
        Assert.Equal(DiskBusType.Nvme, disk.BusType);
        Assert.Equal(DiskMediaType.Ssd, disk.MediaType);
        Assert.Equal("GPT", disk.PartitionStyle);
        Assert.True(disk.IsSystem);
        Assert.True(disk.IsBoot);
        Assert.False(disk.IsRemovable);
        Assert.Equal("Healthy", disk.HealthStatus);

        // Partitions: EFI, MSR, C:, recovery. MSR has no volume, and the EFI system volume is not listed by MSFT_Volume
        // for a non-admin user, so both are skipped.
        Assert.Equal(2, disk.Volumes.Count);
        Assert.Equal("C", disk.Volumes[0].DriveLetter);
        Assert.Null(disk.Volumes[1].DriveLetter);
        var c = Assert.Single(disk.Volumes, v => v.DriveLetter == "C");
        Assert.Equal("NTFS", c.FileSystem);
        Assert.True(c.SizeBytes > 0 && c.FreeBytes > 0 && c.FreeBytes <= c.SizeBytes);
    }

    [Fact]
    public void VolumeMatchedByAccessPath_ThenByDriveLetter()
    {
        var partitions = new[]
        {
            Row(("DiskNumber", 2), ("PartitionNumber", 1), ("DriveLetter", '\0'), ("AccessPaths", new[] { @"\\?\Volume{aaa}\" })),
            Row(("DiskNumber", 2), ("PartitionNumber", 2), ("DriveLetter", 'E'), ("AccessPaths", null)),
            Row(("DiskNumber", 3), ("PartitionNumber", 1), ("DriveLetter", 'F'), ("AccessPaths", new[] { "F:\\" })),
        };
        var volumes = new[]
        {
            Row(("Path", @"\\?\Volume{aaa}\"), ("DriveLetter", '\0'), ("FileSystem", "FAT32"), ("FileSystemLabel", "EFI"), ("HealthStatus", (ushort)0)),
            Row(("Path", @"\\?\Volume{bbb}\"), ("DriveLetter", 'E'), ("FileSystem", "exFAT"), ("FileSystemLabel", "  "), ("HealthStatus", (ushort)1)),
            Row(("Path", @"\\?\Volume{ccc}\"), ("DriveLetter", 'F'), ("FileSystem", "NTFS")),
        };

        var vols = DiskMapper.VolumesForDisk(2, partitions, volumes);

        Assert.Equal(2, vols.Count);
        Assert.Null(vols[0].DriveLetter);
        Assert.Equal("EFI", vols[0].Label);
        Assert.Equal("Healthy", vols[0].HealthStatus);
        Assert.Equal("E", vols[1].DriveLetter);
        Assert.Null(vols[1].Label);
        Assert.Equal("Warning", vols[1].HealthStatus);
    }

    [Fact]
    public void UsbDisk_IsRemovable_AndPhysicalDiskJoinedByDeviceId()
    {
        var disks = new[]
        {
            Row(("Number", 1u), ("Model", "Flash Drive"), ("SerialNumber", "1234   "), ("Size", 32_000_000_000UL), ("BusType", (ushort)7), ("PartitionStyle", (ushort)1)),
            Row(("Number", 0u), ("Model", "Internal"), ("BusType", (ushort)11)),
        };
        var physical = new[]
        {
            Row(("DeviceId", "0"), ("MediaType", (ushort)3)),
            Row(("DeviceId", "1"), ("MediaType", (ushort)4)),
        };

        var result = DiskMapper.Map(disks, physical, [], []);

        Assert.Equal([0, 1], result.Select(d => d.Number));
        Assert.Equal(DiskMediaType.Hdd, result[0].MediaType);
        Assert.False(result[0].IsRemovable);
        Assert.Equal(DiskBusType.Usb, result[1].BusType);
        Assert.Equal(DiskMediaType.Ssd, result[1].MediaType);
        Assert.True(result[1].IsRemovable);
        Assert.Equal("1234", result[1].SerialNumber);
        Assert.Equal("MBR", result[1].PartitionStyle);
    }
}
