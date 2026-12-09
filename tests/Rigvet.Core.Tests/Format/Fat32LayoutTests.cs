using System.Buffers.Binary;
using Rigvet.Core.Format;

namespace Rigvet.Core.Tests.Format;

/// <summary>The FAT32 writer against Microsoft's FAT specification (fatgen103).</summary>
public sealed class Fat32LayoutTests
{
    private const long Gb = 1_000_000_000;
    private const long Mib = 1024 * 1024;

    // Typical retail sizes (a "64 GB" stick is a little under 64 × 10⁹ bytes), plus a 2 TB disk.
    public static TheoryData<long, int, PartitionScheme> Disks => new()
    {
        { 61_530_439_680, 512, PartitionScheme.Mbr },
        { 64 * Gb, 512, PartitionScheme.Gpt },
        { 128_043_712_512, 512, PartitionScheme.Mbr },
        { 256 * Gb, 512, PartitionScheme.Mbr },
        { 256 * Gb, 4096, PartitionScheme.Gpt },
        { 2_000_398_934_016, 512, PartitionScheme.Gpt },
        { 2_000_398_934_016, 4096, PartitionScheme.Mbr },
        { 40L * 1024 * Mib, 512, PartitionScheme.Mbr },
    };

    private static readonly FormatIds Ids = new(0x12345678, Guid.Parse("11111111-2222-3333-4444-555555555555"),
        Guid.Parse("66666666-7777-8888-9999-AAAAAAAAAAAA"), 0xCAFEBABE, new DateTime(2026, 12, 6, 14, 30, 42));

    [Theory]
    [MemberData(nameof(Disks))]
    public void Layout_follows_the_fat_specification(long diskBytes, int sectorSize, PartitionScheme scheme)
    {
        var part = PartitionLayout.Create(scheme, diskBytes, sectorSize);
        var f = Fat32Layout.Create(part.StartLba, part.SectorCount, sectorSize);

        Assert.Equal(sectorSize, f.BytesPerSector);
        Assert.Equal(32768, f.ClusterBytes); // all of these are above 32 GiB
        Assert.Equal(2, f.NumberOfFats);
        Assert.Equal(part.SectorCount, f.TotalSectors);

        // Cluster count makes it FAT32, and is addressable.
        Assert.InRange(f.ClusterCount, Fat32Layout.MinClusters, Fat32Layout.MaxClusters);

        // The FAT holds an entry for every cluster plus the two reserved ones, and is no bigger than fatgen103's formula gives.
        var entriesPerSector = sectorSize / 4;
        Assert.True((long)f.FatSectors * entriesPerSector >= f.ClusterCount + 2);
        Assert.True(f.FatSectors <= Fat32Layout.FatGen103FatSize(f.TotalSectors, Fat32Layout.MinReservedSectors, f.SectorsPerCluster, sectorSize));
        var needed = (f.ClusterCount + 2 + entriesPerSector - 1) / entriesPerSector;
        Assert.InRange(f.FatSectors - needed, 0, 2);

        // Regions fit, and the leftover at the end is less than one cluster.
        var used = f.DataStartSector + ((long)f.ClusterCount * f.SectorsPerCluster);
        Assert.True(used <= f.TotalSectors);
        Assert.True(f.TotalSectors - used < f.SectorsPerCluster);

        // Reserved area: at least 32 sectors, padded so clusters start on a 1 MiB boundary of the disk.
        Assert.InRange(f.ReservedSectors, 32, 32 + (Mib / sectorSize));
        Assert.Equal(0, (part.StartLba + f.DataStartSector) * sectorSize % Mib);
        Assert.Equal(0, part.OffsetBytes % Mib);
    }

    [Theory]
    [InlineData(32L * 1024 * 1024 * 1024, 16384)]
    [InlineData((32L * 1024 * 1024 * 1024) + 1, 32768)]
    [InlineData(8L * 1024 * 1024 * 1024, 4096)]
    [InlineData(16L * 1024 * 1024 * 1024, 8192)]
    [InlineData(200L * 1024 * 1024, 512)]
    public void Cluster_size_follows_the_microsoft_table(long volumeBytes, int expected)
    {
        Assert.Equal(expected, Fat32Layout.ClusterBytesFor(volumeBytes, 512));
        Assert.Equal(Math.Max(expected, 4096), Fat32Layout.ClusterBytesFor(volumeBytes, 4096));
    }

    [Fact]
    public void Too_small_and_too_large_volumes_are_refused()
    {
        var small = Assert.Throws<FormatPlanException>(() => Fat32Layout.Create(2048, 20_000, 512));
        Assert.Equal(FormatPlanProblem.Fat32TooSmall, small.Problem);

        // More than 2^32 sectors can't be described by BPB_TotSec32.
        var big = Assert.Throws<FormatPlanException>(() => Fat32Layout.Create(2048, (long)uint.MaxValue + 1, 512));
        Assert.Equal(FormatPlanProblem.Fat32TooLarge, big.Problem);

        // 4096-byte sectors: 12 TiB fits in TotSec32 but has more than 0x0FFFFFF5 clusters of 32 KiB.
        var clusters = Assert.Throws<FormatPlanException>(() => Fat32Layout.Create(256, 12L * 1024 * 1024 * 1024 * 1024 / 4096, 4096));
        Assert.Equal(FormatPlanProblem.Fat32TooLarge, clusters.Problem);
    }

    [Theory]
    [MemberData(nameof(Disks))]
    public void Plan_writes_a_volume_that_parses_back(long diskBytes, int sectorSize, PartitionScheme scheme)
    {
        var plan = FormatPlanner.Create(FormatFileSystem.Fat32, scheme, "RIGVET TEST", diskBytes, sectorSize, Ids);
        Assert.True(plan.CustomFat32);
        var fat = plan.Fat32!;
        var part = plan.Partition;

        var disk = new SparseDisk(diskBytes, sectorSize);
        disk.Scribble(0, 8);
        disk.Scribble(part.OffsetBytes, 64);
        disk.Scribble(part.OffsetBytes + (fat.DataStartSector * sectorSize), 8);
        disk.Scribble(part.DiskBytes - Mib, 4);
        disk.Apply(plan);

        // Only FAT regions, the root cluster and the wipes are written: far less than the disk.
        Assert.True(disk.BytesWritten < (4 * Mib) + (fat.ReservedSectors * (long)sectorSize) + (2L * fat.FatSectors * sectorSize) + fat.ClusterBytes + (64 * 1024));

        var boot = Fat32BootSector.Parse(disk.Read(part.OffsetBytes, sectorSize));
        Assert.NotNull(boot);
        Assert.Equal(sectorSize, boot.BytesPerSector);
        Assert.Equal(fat.SectorsPerCluster, boot.SectorsPerCluster);
        Assert.Equal(fat.ReservedSectors, boot.ReservedSectors);
        Assert.Equal(2, boot.NumberOfFats);
        Assert.Equal(0xF8, boot.Media);
        Assert.Equal((uint)part.StartLba, boot.HiddenSectors);
        Assert.Equal(fat.TotalSectors, boot.TotalSectors);
        Assert.Equal(fat.FatSectors, boot.FatSectors);
        Assert.Equal(2u, boot.RootCluster);
        Assert.Equal(1, boot.FsInfoSector);
        Assert.Equal(6, boot.BackupBootSector);
        Assert.Equal(0xCAFEBABEu, boot.VolumeSerial);
        Assert.Equal("RIGVET TEST", boot.Label);
        Assert.Equal("FAT32   ", boot.FileSystemType);
        Assert.Equal(fat.ClusterCount, boot.ClusterCount);
        Assert.InRange(boot.ClusterCount, 65525, 0x0FFFFFF5);

        var bootBytes = disk.Read(part.OffsetBytes, 512);
        Assert.Equal(0xEB, bootBytes[0]);
        Assert.Equal(0x90, bootBytes[2]);
        Assert.Equal(bootBytes, disk.Read(part.OffsetBytes + (6L * sectorSize), 512));

        // FSInfo and its backup.
        foreach (var sector in new[] { 1, 7 })
        {
            var info = disk.Read(part.OffsetBytes + ((long)sector * sectorSize), 512);
            Assert.Equal(0x41615252u, BinaryPrimitives.ReadUInt32LittleEndian(info));
            Assert.Equal(0x61417272u, BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(484)));
            Assert.Equal(fat.ClusterCount - 1, BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(488)));
            Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(492)));
            Assert.Equal(0xAA550000u, BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(508)));
        }

        // Both FATs: entry 0 = media, 1 = EOC, 2 (root) = EOC, then free; the old junk is gone.
        for (var i = 0; i < 2; i++)
        {
            var first = disk.Read(part.OffsetBytes + (fat.FatStartSector(i) * sectorSize), sectorSize);
            Assert.Equal(0x0FFFFFF8u, BinaryPrimitives.ReadUInt32LittleEndian(first));
            Assert.Equal(0x0FFFFFFFu, BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(4)));
            Assert.Equal(0x0FFFFFFFu, BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(8)));
            Assert.All(first[12..], b => Assert.Equal(0, b));
            Assert.All(disk.Read(part.OffsetBytes + ((fat.FatStartSector(i) + 1) * sectorSize), sectorSize), b => Assert.Equal(0, b));
        }

        // Root directory: a volume-label entry, the rest of the cluster zero.
        var root = disk.Read(part.OffsetBytes + (fat.DataStartSector * sectorSize), fat.ClusterBytes);
        Assert.Equal("RIGVET TEST"u8.ToArray(), root[..11]);
        Assert.Equal(0x08, root[11]);
        var date = BinaryPrimitives.ReadUInt16LittleEndian(root.AsSpan(24));
        Assert.Equal(2026 - 1980, date >> 9);
        Assert.Equal(12, (date >> 5) & 0xF);
        Assert.Equal(6, date & 0x1F);
        Assert.All(root[32..], b => Assert.Equal(0, b));

        // Reserved sectors other than boot/FSInfo/backups are zero (old junk cleared).
        for (var s = 2; s < fat.ReservedSectors; s++)
        {
            if (s is 6 or 7)
            {
                continue;
            }

            Assert.All(disk.ReadSector(part.StartLba + s), b => Assert.Equal(0, b));
        }

        PartitionTableTests.AssertTableDescribes(disk, plan, PartitionTables.MbrTypeFat32Lba);
    }

    [Fact]
    public void Empty_label_is_no_name_without_a_label_entry()
    {
        var plan = FormatPlanner.Create(FormatFileSystem.Fat32, PartitionScheme.Mbr, "", 64 * Gb, 512, Ids);
        var disk = new SparseDisk(64 * Gb, 512);
        disk.Apply(plan);
        var boot = Fat32BootSector.Parse(disk.Read(plan.Partition.OffsetBytes, 512));
        Assert.Equal("NO NAME", boot!.Label);
        Assert.All(disk.Read(plan.Partition.OffsetBytes + (plan.Fat32!.DataStartSector * 512), 512), b => Assert.Equal(0, b));
    }

    [Fact]
    public void Boot_sector_and_partition_table_are_written_last()
    {
        var plan = FormatPlanner.Create(FormatFileSystem.Fat32, PartitionScheme.Gpt, "X", 64 * Gb, 512, Ids);
        var ops = plan.Operations;
        Assert.Equal(DiskOpKind.Zero, ops[0].Kind);
        Assert.Equal(0, ops[0].Offset);
        Assert.Equal(DiskOpKind.Zero, ops[1].Kind);
        Assert.Equal(plan.Partition.DiskBytes - Mib, ops[1].Offset);
        Assert.Equal(0, ops[^1].Offset); // protective MBR
        var bootIndex = ops.ToList().FindIndex(o => o.Offset == plan.Partition.OffsetBytes && o.Kind == DiskOpKind.Write);
        var lastFatWrite = ops.ToList().FindLastIndex(o => o.Description.StartsWith("FAT ", StringComparison.Ordinal));
        Assert.True(bootIndex > lastFatWrite);
        Assert.Contains(plan.Describe(), l => l.Contains("FAT32 written by Rigvet", StringComparison.Ordinal));
    }
}
