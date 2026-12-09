using System.Buffers.Binary;
using System.Text;
using Rigvet.Core.Format;

namespace Rigvet.Core.Tests.Format;

public sealed class PartitionTableTests
{
    private const long Gb = 1_000_000_000;
    private const long Mib = 1024 * 1024;

    private static readonly FormatIds Ids = new(0xA1B2C3D4, Guid.Parse("0f0e0d0c-0b0a-0908-0706-050403020100"),
        Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"), 7, new DateTime(2026, 1, 2, 3, 4, 6));

    [Fact]
    public void Crc32_matches_the_standard_check_value() =>
        Assert.Equal(0xCBF43926u, Crc32.Compute("123456789"u8));

    [Theory]
    [InlineData(512, 2048, 34)]
    [InlineData(4096, 256, 6)]
    public void Gpt_layout_numbers(int sectorSize, long start, long firstUsable)
    {
        var l = PartitionLayout.Create(PartitionScheme.Gpt, 16 * Gb, sectorSize);
        var n = 16 * Gb / sectorSize;
        Assert.Equal(start, l.StartLba);
        Assert.Equal(Mib, l.OffsetBytes);
        Assert.Equal(firstUsable, l.GptFirstUsableLba);
        Assert.Equal(n - 1, l.GptBackupHeaderLba);
        Assert.Equal(n - 1 - (16384 / sectorSize), l.GptBackupEntriesLba);
        Assert.Equal(l.GptBackupEntriesLba - 1, l.GptLastUsableLba);
        Assert.Equal(l.GptLastUsableLba, l.EndLba);
    }

    [Fact]
    public void Mbr_partition_fills_the_disk_from_1_MiB()
    {
        var l = PartitionLayout.Create(PartitionScheme.Mbr, 32 * Gb, 512);
        Assert.Equal(2048, l.StartLba);
        Assert.Equal((32 * Gb / 512) - 2048, l.SectorCount);
    }

    [Fact]
    public void Mbr_is_refused_beyond_2_pow_32_sectors_but_not_with_4K_sectors()
    {
        var threeTb = 3_000_592_982_016;
        var ex = Assert.Throws<FormatPlanException>(() => PartitionLayout.Create(PartitionScheme.Mbr, threeTb, 512));
        Assert.Equal(FormatPlanProblem.MbrTooLarge, ex.Problem);
        Assert.NotNull(PartitionLayout.Create(PartitionScheme.Mbr, threeTb, 4096));
        Assert.NotNull(PartitionLayout.Create(PartitionScheme.Gpt, threeTb, 512));
        Assert.Equal(FormatPlanProblem.MbrTooLarge, FormatPlanner.Check(FormatFileSystem.ExFat, PartitionScheme.Mbr, threeTb));
        Assert.Null(FormatPlanner.Check(FormatFileSystem.ExFat, PartitionScheme.Gpt, threeTb));
    }

    [Fact]
    public void Tiny_disks_and_odd_sector_sizes_are_refused()
    {
        Assert.Equal(FormatPlanProblem.DiskTooSmall,
            Assert.Throws<FormatPlanException>(() => PartitionLayout.Create(PartitionScheme.Mbr, 4 * Mib, 512)).Problem);
        Assert.Equal(FormatPlanProblem.UnsupportedSectorSize,
            Assert.Throws<FormatPlanException>(() => PartitionLayout.Create(PartitionScheme.Mbr, Gb, 520)).Problem);
        Assert.Equal(FormatPlanProblem.Fat32TooSmall, FormatPlanner.Check(FormatFileSystem.Fat32, PartitionScheme.Mbr, 16 * Mib));
        Assert.Null(FormatPlanner.Check(FormatFileSystem.ExFat, PartitionScheme.Mbr, 16 * Mib));
    }

    [Theory]
    [InlineData(0, new byte[] { 0x00, 0x01, 0x00 })]
    [InlineData(2048, new byte[] { 0x20, 0x21, 0x00 })]
    [InlineData(16_450_560, new byte[] { 0xFE, 0xFF, 0xFF })] // cylinder 1024
    [InlineData(16_450_559, new byte[] { 0xFE, 0xFF, 0xFF })] // last sector of cylinder 1023: also FE FF FF
    [InlineData(16_434_494, new byte[] { 0xFE, 0xFF, 0xFE })] // last sector of cylinder 1022
    public void Chs_encoding(long lba, byte[] expected)
    {
        var b = new byte[3];
        PartitionTables.WriteChs(b, lba);
        Assert.Equal(expected, b);
    }

    [Theory]
    [InlineData(FormatFileSystem.ExFat, PartitionScheme.Mbr, 512)]
    [InlineData(FormatFileSystem.Ntfs, PartitionScheme.Gpt, 512)]
    [InlineData(FormatFileSystem.Ntfs, PartitionScheme.Gpt, 4096)]
    [InlineData(FormatFileSystem.Fat32, PartitionScheme.Mbr, 512)]
    public void Windows_formatted_plans_write_only_wipes_and_the_table(FormatFileSystem fs, PartitionScheme scheme, int sectorSize)
    {
        const long size = 16 * Gb;
        var plan = FormatPlanner.Create(fs, scheme, "DATA", size, sectorSize, Ids);
        Assert.False(plan.CustomFat32);
        var disk = new SparseDisk(size, sectorSize);
        disk.Scribble(0, 40);
        disk.Scribble(Mib, 16); // old boot sector of the first partition
        disk.Scribble(size - (64 * 1024), 16);
        disk.Apply(plan);

        // The old boot sector at the start of the new partition is gone (Windows must not mount the old volume).
        Assert.All(disk.Read(Mib, 16 * 512), b => Assert.Equal(0, b));
        Assert.True(disk.BytesWritten < 3 * Mib + (64 * 1024));
        AssertTableDescribes(disk, plan, fs == FormatFileSystem.Fat32 ? PartitionTables.MbrTypeFat32Lba : PartitionTables.MbrTypeNtfsExFat);
    }

    /// <summary>The partition table on <paramref name="disk"/> describes exactly the plan's partition, and nothing else survives.</summary>
    internal static void AssertTableDescribes(SparseDisk disk, FormatPlan plan, byte mbrType)
    {
        var p = plan.Partition;
        var ss = disk.SectorSize;
        var mbr = MbrEntry.Parse(disk.ReadSector(0));
        Assert.NotNull(mbr);
        Assert.All(mbr.Skip(1), e => Assert.Equal(0, e.Type));

        if (plan.Scheme == PartitionScheme.Mbr)
        {
            Assert.Equal(mbrType, mbr[0].Type);
            Assert.Equal(0, mbr[0].Status);
            Assert.Equal((uint)p.StartLba, mbr[0].StartLba);
            Assert.Equal((uint)p.SectorCount, mbr[0].SectorCount);
            Assert.Equal(plan.Ids.DiskSignature, BinaryPrimitives.ReadUInt32LittleEndian(disk.ReadSector(0).AsSpan(440)));
            Assert.True(p.StartLba + p.SectorCount <= p.DiskSectors);
            Assert.Null(GptHeader.Parse(disk.ReadSector(1)));
            Assert.Null(GptHeader.Parse(disk.ReadSector(p.DiskSectors - 1)));
            return;
        }

        Assert.Equal(PartitionTables.MbrTypeProtective, mbr[0].Type);
        Assert.Equal(1u, mbr[0].StartLba);
        Assert.Equal((uint)Math.Min(p.DiskSectors - 1, uint.MaxValue), mbr[0].SectorCount);

        var primary = GptHeader.Parse(disk.ReadSector(1));
        var backup = GptHeader.Parse(disk.ReadSector(p.DiskSectors - 1));
        Assert.NotNull(primary);
        Assert.NotNull(backup);
        Assert.Equal(1, primary.MyLba);
        Assert.Equal(p.DiskSectors - 1, primary.AlternateLba);
        Assert.Equal(p.DiskSectors - 1, backup.MyLba);
        Assert.Equal(1, backup.AlternateLba);
        Assert.Equal(2, primary.EntriesLba);
        Assert.Equal(p.GptBackupEntriesLba, backup.EntriesLba);
        Assert.Equal(primary.FirstUsableLba, backup.FirstUsableLba);
        Assert.Equal(primary.LastUsableLba, backup.LastUsableLba);
        Assert.Equal(plan.Ids.DiskGuid, primary.DiskGuid);
        Assert.Equal(128u, primary.EntryCount);
        Assert.Equal(128u, primary.EntrySize);
        Assert.True(primary.LastUsableLba < backup.EntriesLba);
        Assert.True(primary.FirstUsableLba <= p.StartLba);

        var entries = disk.Read(2L * ss, 128 * 128);
        var backupEntries = disk.Read(p.GptBackupEntriesLba * ss, 128 * 128);
        Assert.Equal(entries, backupEntries);
        Assert.Equal(primary.EntriesCrc, Crc32.Compute(entries));
        Assert.Equal(backup.EntriesCrc, Crc32.Compute(backupEntries));

        var e = entries.AsSpan(0, 128);
        Assert.Equal(PartitionTables.BasicDataType, new Guid(e[..16]));
        Assert.Equal(Guid.Parse("EBD0A0A2-B9E5-4433-87C0-68B6B72699C7"), new Guid(e[..16]));
        Assert.Equal(new byte[] { 0xA2, 0xA0, 0xD0, 0xEB }, e[..4].ToArray()); // on-disk mixed-endian GUID
        Assert.Equal(plan.Ids.PartitionGuid, new Guid(e.Slice(16, 16)));
        Assert.Equal(p.StartLba, BinaryPrimitives.ReadInt64LittleEndian(e[32..]));
        Assert.Equal(p.EndLba, BinaryPrimitives.ReadInt64LittleEndian(e[40..]));
        Assert.True(p.EndLba <= primary.LastUsableLba);
        Assert.Equal("Basic data partition", Encoding.Unicode.GetString(e[56..128]).TrimEnd('\0'));
        Assert.All(entries[128..], b => Assert.Equal(0, b));
    }
}
