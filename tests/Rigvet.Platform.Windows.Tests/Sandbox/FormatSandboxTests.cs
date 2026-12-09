using System.Text.Json;
using Rigvet.Core.Format;
using Rigvet.Core.Helper;
using Rigvet.Core.Models;
using Rigvet.Core.Safety;
using Rigvet.Platform.Windows.Format;
using Rigvet.Platform.Windows.Probes;

namespace Rigvet.Platform.Windows.Tests.Sandbox;

/// <summary>
/// Formats throwaway VHDX disks through the real handler, in-process (the test runner is the elevated helper here).
/// Skipped unless the disk sandbox is on (elevated + RIGVET_DISK_SANDBOX=1, as in CI). VHDX disks count as internal,
/// so every request passes Advanced = true.
/// </summary>
public sealed class FormatSandboxTests : IDisposable
{
    private const long Mib = 1024 * 1024;

    private readonly string _auditPath = Path.Combine(Path.GetTempPath(), "rigvet-tests", $"audit-format-sandbox-{Guid.NewGuid():N}.log");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DiskInfo DiskOf(VirtualDisk vhd) => Assert.Single(DiskProbe.Read(Ct), d => d.Number == vhd.Number);

    private async Task<(FormatResult Result, FakeReporter Reporter)> FormatAsync(VirtualDisk vhd, FormatFileSystem fs, PartitionScheme scheme,
        string label, bool dryRun = false, bool advanced = true, bool full = false)
    {
        var request = new FormatRequest(DiskIdentity.From(DiskOf(vhd)), advanced, fs, scheme, label, full);
        var handler = new FormatDiskHandler(new AuditLog(_auditPath));
        var reporter = new FakeReporter();
        var payload = JsonSerializer.SerializeToElement(request, FormatJsonContext.Default.FormatRequest);
        var json = await handler.HandleAsync(new HelperRequest("t", HelperCommands.FormatDisk, payload, dryRun), reporter, Ct);
        var result = json!.Value.Deserialize(FormatJsonContext.Default.FormatResult)!;
        return (result, reporter);
    }

    /// <summary>The disk probe's view of the new volume (polled briefly: Windows mounts asynchronously).</summary>
    private static VolumeInfo WaitForVolume(VirtualDisk vhd, string fileSystem)
    {
        VolumeInfo? volume = null;
        for (var i = 0; i < 20; i++)
        {
            volume = DiskOf(vhd).Volumes.FirstOrDefault(v => string.Equals(v.FileSystem, fileSystem, StringComparison.OrdinalIgnoreCase));
            if (volume is not null)
            {
                return volume;
            }

            Thread.Sleep(500);
        }

        Assert.Fail($"No {fileSystem} volume on disk {vhd.Number}; volumes: {string.Join(", ", DiskOf(vhd).Volumes.Select(v => v.FileSystem + " " + v.Label))}");
        return volume!;
    }

    [Theory]
    [InlineData(FormatFileSystem.ExFat, PartitionScheme.Mbr, "RIGVETEXFAT", "exFAT")] // exFAT and FAT32 labels: at most 11 characters
    [InlineData(FormatFileSystem.Ntfs, PartitionScheme.Gpt, "rigvet ntfs", "NTFS")]
    [InlineData(FormatFileSystem.Fat32, PartitionScheme.Mbr, "SMALLFAT", "FAT32")]
    public async Task Windows_formats_a_mounted_vhdx(FormatFileSystem fs, PartitionScheme scheme, string label, string expectedFs)
    {
        VirtualDisk.RequireSandbox();
        using var vhd = VirtualDisk.Create(512, "ntfs", "OLDDATA");

        var (result, reporter) = await FormatAsync(vhd, fs, scheme, label);

        Assert.False(result.DryRun);
        Assert.False(result.CustomFat32);
        Assert.Equal(Mib, result.PartitionOffset);
        Assert.Contains(reporter.Logs, l => l.StartsWith("Locked and dismounted", StringComparison.Ordinal));
        var volume = WaitForVolume(vhd, expectedFs);
        Assert.Equal(label, volume.Label);
        Assert.DoesNotContain(DiskOf(vhd).Volumes, v => v.Label == "OLDDATA");
        if (result.DriveLetter is { } letter)
        {
            Assert.Equal(letter, volume.DriveLetter?.TrimEnd(':'));
        }

        var start = vhd.ReadStart(4096);
        var mbr = MbrEntry.Parse(start);
        Assert.NotNull(mbr);
        if (scheme == PartitionScheme.Gpt)
        {
            Assert.Equal(PartitionTables.MbrTypeProtective, mbr[0].Type);
            Assert.NotNull(GptHeader.Parse(start.AsSpan(512, 512)));
        }
        else
        {
            Assert.Equal(fs == FormatFileSystem.Fat32 ? PartitionTables.MbrTypeFat32Lba : PartitionTables.MbrTypeNtfsExFat, mbr[0].Type);
            Assert.Equal(2048u, mbr[0].StartLba);
        }

        var audit = File.ReadAllLines(_auditPath);
        Assert.Contains(audit, l => l.Contains("\"result\":\"started\"", StringComparison.Ordinal));
        Assert.Contains(audit, l => l.Contains("\"result\":\"ok\"", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(PartitionScheme.Gpt)]
    [InlineData(PartitionScheme.Mbr)]
    public async Task Fat32_above_32_GiB_is_written_by_rigvet_and_mounts(PartitionScheme scheme)
    {
        VirtualDisk.RequireSandbox();
        using var vhd = VirtualDisk.Create(40 * 1024); // expandable: costs a few MiB of real space

        var (result, reporter) = await FormatAsync(vhd, FormatFileSystem.Fat32, scheme, "BIG FAT");

        Assert.True(result.CustomFat32);
        Assert.Contains(reporter.Logs, l => l.Contains("FAT32 written by Rigvet", StringComparison.Ordinal));
        Assert.Contains(reporter.Fractions, f => f >= 1);

        var head = vhd.ReadStart((int)Mib + 4096);
        var boot = Fat32BootSector.Parse(head.AsSpan((int)Mib, 512));
        Assert.NotNull(boot);
        Assert.Equal("FAT32   ", boot.FileSystemType);
        Assert.Equal(64, boot.SectorsPerCluster); // 32 KiB with 512-byte sectors
        Assert.Equal(2048u, boot.HiddenSectors);
        Assert.InRange(boot.ClusterCount, 65525, 0x0FFFFFF5);

        var volume = WaitForVolume(vhd, "FAT32");
        Assert.Equal("BIG FAT", volume.Label);
        Assert.InRange(volume.SizeBytes ?? 0, 39L * 1024 * Mib, 40L * 1024 * Mib);
    }

    [Fact]
    public async Task Full_format_zero_fills_the_disk_and_a_full_dry_run_writes_nothing()
    {
        VirtualDisk.RequireSandbox();
        using var vhd = VirtualDisk.Create(256); // raw: the pattern below is written without a mounted volume in the way
        const long sample = 200 * Mib; // far past the exFAT structures at the start of the partition
        var pattern = new byte[Mib];
        Array.Fill(pattern, (byte)0xA5);
        vhd.WriteAt(sample, pattern);

        var (dry, dryReporter) = await FormatAsync(vhd, FormatFileSystem.ExFat, PartitionScheme.Mbr, "FULL", dryRun: true, full: true);
        Assert.True(dry.DryRun);
        Assert.Contains(dryReporter.Logs, l => l.Contains("Full format: would overwrite all", StringComparison.Ordinal));
        Assert.Equal(pattern, vhd.ReadAt(sample, (int)Mib));

        var (result, reporter) = await FormatAsync(vhd, FormatFileSystem.ExFat, PartitionScheme.Mbr, "FULL", full: true);

        Assert.False(result.DryRun);
        Assert.Contains(reporter.Logs, l => l.StartsWith("Zero-filled ", StringComparison.Ordinal));
        Assert.All(vhd.ReadAt(sample, (int)Mib), b => Assert.Equal(0, b));
        Assert.Equal("FULL", WaitForVolume(vhd, "exFAT").Label);
        Assert.Contains(File.ReadAllLines(_auditPath), l => l.Contains("full format, exFAT", StringComparison.Ordinal) && l.Contains("\"result\":\"ok\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dry_run_writes_nothing()
    {
        VirtualDisk.RequireSandbox();
        using var vhd = VirtualDisk.Create(256, "ntfs", "KEEPME");
        var before = vhd.ReadStart((int)(2 * Mib));

        var (result, reporter) = await FormatAsync(vhd, FormatFileSystem.ExFat, PartitionScheme.Gpt, "NEW", dryRun: true);

        Assert.True(result.DryRun);
        Assert.Null(result.DriveLetter);
        Assert.All(reporter.Logs, l => Assert.StartsWith("[dry run]", l, StringComparison.Ordinal));
        Assert.Contains(reporter.Logs, l => l.Contains("Would lock and dismount", StringComparison.Ordinal));
        Assert.Contains(reporter.Logs, l => l.Contains("GPT header", StringComparison.Ordinal));
        Assert.Equal(before, vhd.ReadStart((int)(2 * Mib)));
        Assert.Contains(DiskOf(vhd).Volumes, v => v.Label == "KEEPME");
        Assert.Contains(File.ReadAllLines(_auditPath), l => l.Contains("\"dryRun\":true", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Internal_disk_without_advanced_and_a_changed_identity_are_refused()
    {
        VirtualDisk.RequireSandbox();
        using var vhd = VirtualDisk.Create(256, "ntfs", "KEEPME");
        var before = vhd.ReadStart((int)Mib);

        await Assert.ThrowsAsync<HelperCommandException>(() => FormatAsync(vhd, FormatFileSystem.ExFat, PartitionScheme.Mbr, "X", advanced: false));

        var handler = new FormatDiskHandler(new AuditLog(_auditPath));
        var wrong = DiskIdentity.From(DiskOf(vhd)) with { SerialNumber = "NOT-THE-SAME" };
        var payload = JsonSerializer.SerializeToElement(new FormatRequest(wrong, true, FormatFileSystem.ExFat, PartitionScheme.Mbr, "X"),
            FormatJsonContext.Default.FormatRequest);
        await Assert.ThrowsAsync<HelperCommandException>(() =>
            handler.HandleAsync(new HelperRequest("t", HelperCommands.FormatDisk, payload), new FakeReporter(), Ct));

        Assert.Equal(before, vhd.ReadStart((int)Mib));
        Assert.Contains(DiskOf(vhd).Volumes, v => v.Label == "KEEPME");
        Assert.Contains(File.ReadAllLines(_auditPath), l => l.Contains("\"result\":\"refused\"", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        try
        {
            File.Delete(_auditPath);
        }
        catch (IOException)
        {
        }
    }
}
