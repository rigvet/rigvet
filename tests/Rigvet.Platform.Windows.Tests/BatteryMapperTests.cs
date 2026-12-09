using Rigvet.Platform.Windows.Cim;
using static Rigvet.Platform.Windows.Tests.Fixture;

namespace Rigvet.Platform.Windows.Tests;

public class BatteryMapperTests
{
    [Fact]
    public void RecordedMachine_StaticDataDenied_IoctlFillsDesignCapacity()
    {
        var root = Load("battery.json");
        var ioctl = new BatteryIoctlInfo(@"ACPI\PNP0C0A\1", "Primary", "Hewlett-Packard", "06477", "LION", 41_040, 39_082, 348, 0x1 | 0x4, 38_109);

        var list = BatteryMapper.Map(
            Rows(root, "win32Battery"), Rows(root, "batteryStaticData"), Rows(root, "batteryFullChargedCapacity"),
            Rows(root, "batteryCycleCount"), Rows(root, "batteryStatus"), [ioctl]);

        var b = Assert.Single(list);
        Assert.Equal("Primary", b.Name);
        Assert.Equal("Hewlett-Packard", b.Manufacturer);
        Assert.Equal("Li-ion", b.Chemistry);
        Assert.Equal(41_040, b.DesignCapacityMWh);
        Assert.Equal(39_082, b.FullChargeCapacityMWh); // from root\wmi
        Assert.Equal(348, b.CycleCount);
        Assert.Equal(97, b.ChargePercent);              // Win32_Battery
        Assert.True(b.IsCharging);
        Assert.True(b.IsOnAcPower);
        Assert.Equal(95.2, b.HealthPercent);
    }

    [Fact]
    public void WmiOnly_JoinsByInstanceName_AndDecodesChemistry()
    {
        var sd = new[] { Row(("InstanceName", @"ACPI\PNP0C0A\1_0"), ("DesignedCapacity", 50_000u), ("ManufactureName", "ACME"), ("SerialNumber", " 42 "), ("Chemistry", 0x4E4F494Cu)) };
        var fc = new[] { Row(("InstanceName", @"ACPI\PNP0C0A\1_0"), ("FullChargedCapacity", 40_000u)) };
        var st = new[] { Row(("InstanceName", @"ACPI\PNP0C0A\1_0"), ("RemainingCapacity", 10_000u), ("Charging", false), ("PowerOnline", false)) };

        var b = Assert.Single(BatteryMapper.Map([], sd, fc, [], st, []));

        Assert.Equal("Li-ion", b.Chemistry);
        Assert.Equal("42", b.SerialNumber);
        Assert.Equal(25, b.ChargePercent); // derived from remaining/full
        Assert.Equal(80.0, b.HealthPercent);
        Assert.False(b.IsCharging);
        Assert.False(b.IsOnAcPower);
        Assert.Null(b.CycleCount);
    }

    [Fact]
    public void NoBatteryAnywhere_ReturnsEmpty() =>
        Assert.Empty(BatteryMapper.Map([], [], [], [], [], []));

    [Fact]
    public void UnknownCapacity_IsNull()
    {
        var io = new BatteryIoctlInfo(@"ACPI\PNP0C0A\2", null, null, null, null, 0xFFFFFFFF, 0, null, null, null);
        var b = Assert.Single(BatteryMapper.Map([], [], [], [], [], [io]));
        Assert.Null(b.DesignCapacityMWh);
        Assert.Null(b.FullChargeCapacityMWh);
        Assert.Null(b.HealthPercent);
        Assert.Equal("Battery 1", b.Name);
    }

    [Theory]
    [InlineData(@"ACPI\PNP0C0A\1_0", @"ACPI\PNP0C0A\1")]
    [InlineData(@"acpi\pnp0c0a\1", @"ACPI\PNP0C0A\1")]
    [InlineData(@"ACPI\PNP0C0A\BAT_1", @"ACPI\PNP0C0A\BAT")]
    [InlineData(null, null)]
    public void NormalizeInstance(string? input, string? expected) => Assert.Equal(expected, BatteryMapper.NormalizeInstance(input));

    [Theory]
    [InlineData("LION", "Li-ion")]
    [InlineData("LiP", "Li-polymer")]
    [InlineData("NiMH", "NiMH")]
    [InlineData("PbAc", "Lead acid")]
    [InlineData("XYZ", "XYZ")]
    [InlineData("", null)]
    public void ChemistryNames(string raw, string? expected) => Assert.Equal(expected, BatteryMapper.ChemistryName(raw));
}
