using Rigvet.Core.Models;
using Rigvet.Core.Safety;

namespace Rigvet.Core.Tests.Safety;

public sealed class TargetPolicyTests
{
    private const long Gb = 1_000_000_000;

    internal static DiskInfo Disk(int number, long size = 64 * Gb, DiskBusType bus = DiskBusType.Usb, bool removable = true,
        bool system = false, bool boot = false, bool offline = false, bool readOnly = false, string? serial = "SN123",
        string model = "Stick", params VolumeInfo[] volumes) =>
        new(number, model, serial, null, size, bus, DiskMediaType.Unknown, "MBR", system, boot, removable, offline, readOnly, "Healthy", volumes);

    private static VolumeInfo Vol(string? letter, string? label = null) => new(letter, label, "NTFS", 1, 1, "Healthy");

    [Fact]
    public void System_and_boot_disks_are_hidden_even_in_advanced_mode()
    {
        var adv = new TargetPolicyOptions(Advanced: true);
        Assert.True(TargetPolicy.Evaluate(Disk(0, system: true), adv, "C:").IsHidden);
        Assert.True(TargetPolicy.Evaluate(Disk(1, boot: true), adv, "C:").IsHidden);
        Assert.True(TargetPolicy.Evaluate(Disk(2, bus: DiskBusType.Nvme, removable: false, volumes: Vol("C:")), adv, "C:").IsHidden);
        Assert.True(TargetPolicy.Evaluate(Disk(3, volumes: Vol("c")), adv, @"C:\").IsHidden);
        Assert.False(TargetPolicy.Evaluate(Disk(4, volumes: Vol("E:")), adv, "C:").IsHidden);
    }

    [Fact]
    public void Removable_media_is_allowed_by_default()
    {
        var v = TargetPolicy.Evaluate(Disk(2), new TargetPolicyOptions(), "C:");
        Assert.True(v.IsAllowed);
        Assert.Empty(v.Blocks);
        Assert.True(TargetPolicy.Evaluate(Disk(3, bus: DiskBusType.Sd, removable: false), new(), "C:").IsAllowed);
    }

    [Fact]
    public void Internal_and_large_disks_need_advanced()
    {
        var internalDisk = Disk(1, bus: DiskBusType.Sata, removable: false);
        var large = Disk(2, size: 3_000 * Gb);
        Assert.False(TargetPolicy.Evaluate(internalDisk, new(), "C:").IsAllowed);
        Assert.False(TargetPolicy.Evaluate(large, new(), "C:").IsAllowed);
        var a = TargetPolicy.Evaluate(internalDisk, new(Advanced: true), "C:");
        Assert.True(a.IsAllowed);
        Assert.True(a.NeedsAdvanced);
        Assert.Contains(TargetBlock.Large, TargetPolicy.Evaluate(large, new(Advanced: true), "C:").Blocks);
        Assert.True(TargetPolicy.Evaluate(Disk(3, size: 2_000 * Gb), new(), "C:").IsAllowed); // a "2 TB" stick is under 2 TiB
    }

    [Fact]
    public void Offline_readonly_and_unknown_size_are_blocked_even_in_advanced_mode()
    {
        var adv = new TargetPolicyOptions(Advanced: true);
        Assert.False(TargetPolicy.Evaluate(Disk(1, offline: true), adv, "C:").IsAllowed);
        Assert.False(TargetPolicy.Evaluate(Disk(1, readOnly: true), adv, "C:").IsAllowed);
        Assert.False(TargetPolicy.Evaluate(Disk(1, size: 0), adv, "C:").IsAllowed);
    }

    [Fact]
    public void EvaluateAll_drops_hidden_and_lists_removable_first()
    {
        var list = TargetPolicy.EvaluateAll(
            [Disk(0, system: true), Disk(1, bus: DiskBusType.Sata, removable: false), Disk(3), Disk(2)], new(), "C:");
        Assert.Equal([2, 3, 1], list.Select(v => v.Disk.Number));
    }

    [Fact]
    public void Identity_check_catches_a_swapped_disk()
    {
        var id = DiskIdentity.From(Disk(2, serial: "  SN123 "));
        Assert.Empty(IdentityCheck.Compare(id, Disk(2)));
        Assert.Equal([IdentityCheck.Mismatch.NotFound], IdentityCheck.Compare(id, (DiskInfo?)null));
        Assert.Equal([IdentityCheck.Mismatch.NotFound], IdentityCheck.Compare(id, [Disk(3)]));
        Assert.Equal([IdentityCheck.Mismatch.Serial], IdentityCheck.Compare(id, Disk(2, serial: "OTHER")));
        Assert.Equal([IdentityCheck.Mismatch.Size], IdentityCheck.Compare(id, Disk(2, size: 32 * Gb)));
        Assert.Equal([IdentityCheck.Mismatch.Model], IdentityCheck.Compare(id, Disk(2, model: "Other")));
    }

    [Theory]
    [InlineData(64_023_000_000L, "64 GB")]
    [InlineData(15_500_000_000L, "16 GB")]
    [InlineData(1_500_000_000_000L, "1.5 TB")]
    [InlineData(512_000_000L, "512 MB")]
    [InlineData(1L, "1 MB")]
    public void Size_text_is_invariant_decimal_units(long bytes, string expected) => Assert.Equal(expected, Confirmation.SizeText(bytes));

    [Fact]
    public void Confirmation_accepts_size_or_label_ignoring_case_and_spaces()
    {
        var disk = Disk(2, size: 64 * Gb, volumes: Vol("E:", "My Stick"));
        Assert.True(Confirmation.Matches("64 GB", disk));
        Assert.True(Confirmation.Matches("64gb", disk));
        Assert.True(Confirmation.Matches(" mystick ", disk));
        Assert.False(Confirmation.Matches("", disk));
        Assert.False(Confirmation.Matches("32 GB", disk));
        Assert.False(Confirmation.Matches(null, Disk(2, volumes: Vol("E:", null))));
    }

    [Fact]
    public void Audit_log_appends_json_lines_and_never_throws()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rigvet-audit-" + Guid.NewGuid().ToString("N"));
        try
        {
            var log = new AuditLog(Path.Combine(dir, "audit.log"));
            var disk = DiskIdentity.From(Disk(2));
            Assert.True(log.Append(new AuditEntry(DateTimeOffset.Now, "format", disk, "E:", "ok", DryRun: true)));
            Assert.True(log.Append(new AuditEntry(DateTimeOffset.Now, "flash", null, "x.img", "failed", false, "boom")));
            var lines = File.ReadAllLines(log.Path);
            Assert.Equal(2, lines.Length);
            Assert.Contains("\"action\":\"format\"", lines[0], StringComparison.Ordinal);
            Assert.Contains("\"dryRun\":true", lines[0], StringComparison.Ordinal);

            // A path that can't be a file: Append reports false instead of throwing.
            Assert.False(new AuditLog(dir).Append(new AuditEntry(DateTimeOffset.Now, "x", null, "y", "ok", false)));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
