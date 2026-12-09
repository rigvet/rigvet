using Rigvet.Core.Helper;
using Rigvet.Core.Models;
using Rigvet.Core.Safety;
using Rigvet.Platform.Windows.DiskAccess;

namespace Rigvet.Platform.Windows.Tests;

public sealed class TargetGuardTests
{
    private static DiskInfo Disk(int n, string serial = "SN1", long size = 64_000_000_000, bool system = false, bool removable = true) =>
        new(n, "Stick", serial, null, size, removable ? DiskBusType.Usb : DiskBusType.Sata, DiskMediaType.Unknown, "MBR",
            system, false, removable, false, false, "Healthy", []);

    [Fact]
    public void Passes_for_the_same_removable_disk()
    {
        var d = Disk(2);
        Assert.Same(d, TargetGuard.Verify(DiskIdentity.From(d), false, [d], "C:"));
    }

    [Fact]
    public void Refuses_swapped_missing_system_and_internal_disks()
    {
        var id = DiskIdentity.From(Disk(2));
        Assert.Throws<HelperCommandException>(() => TargetGuard.Verify(id, false, [Disk(2, serial: "OTHER")], "C:"));
        Assert.Throws<HelperCommandException>(() => TargetGuard.Verify(id, false, [Disk(3)], "C:"));
        Assert.Throws<HelperCommandException>(() => TargetGuard.Verify(id, true, [Disk(2, system: true)], "C:"));
        var internalId = DiskIdentity.From(Disk(4, removable: false));
        Assert.Throws<HelperCommandException>(() => TargetGuard.Verify(internalId, false, [Disk(4, removable: false)], "C:"));
        Assert.NotNull(TargetGuard.Verify(internalId, true, [Disk(4, removable: false)], "C:"));
    }
}
