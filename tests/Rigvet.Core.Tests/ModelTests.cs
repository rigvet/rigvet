using Rigvet.Core.Models;

namespace Rigvet.Core.Tests;

public sealed class ModelTests
{
    private static BatteryInfo Battery(long? design, long? full) =>
        new("BAT0", null, null, null, design, full, null, null, null, null);

    [Theory]
    [InlineData(50_000L, 40_000L, 80.0)]
    [InlineData(54_000L, 41_310L, 76.5)]
    [InlineData(50_000L, 52_000L, 104.0)]
    [InlineData(50_000L, 0L, 0.0)]
    public void HealthPercent_IsFullOverDesign(long design, long full, double expected) =>
        Assert.Equal(expected, Battery(design, full).HealthPercent);

    [Theory]
    [InlineData(null, 40_000L)]
    [InlineData(0L, 40_000L)]
    [InlineData(50_000L, null)]
    [InlineData(50_000L, -1L)]
    public void HealthPercent_IsNullWhenUnknown(long? design, long? full) =>
        Assert.Null(Battery(design, full).HealthPercent);

    private static UsbDevice Usb(UsbSpeed link, UsbSpeed? max) =>
        new("Device", null, null, null, null, null, link, max, null, null);

    [Theory]
    [InlineData(UsbSpeed.High, UsbSpeed.SuperPlus, true)]
    [InlineData(UsbSpeed.Super, UsbSpeed.SuperPlus2x2, true)]
    [InlineData(UsbSpeed.SuperPlus, UsbSpeed.SuperPlus, false)]
    [InlineData(UsbSpeed.SuperPlus, UsbSpeed.High, false)]
    [InlineData(UsbSpeed.Unknown, UsbSpeed.Super, false)]
    [InlineData(UsbSpeed.High, UsbSpeed.Unknown, false)]
    [InlineData(UsbSpeed.High, null, false)]
    public void IsLinkSlowerThanDevice(UsbSpeed link, UsbSpeed? max, bool expected) =>
        Assert.Equal(expected, Usb(link, max).IsLinkSlowerThanDevice);

    [Fact]
    public void SpeedBitsPerSecond()
    {
        Assert.Equal(480_000_000L, UsbDevice.SpeedBitsPerSecond(UsbSpeed.High));
        Assert.Equal(20_000_000_000L, UsbDevice.SpeedBitsPerSecond(UsbSpeed.SuperPlus2x2));
        Assert.Null(UsbDevice.SpeedBitsPerSecond(UsbSpeed.Unknown));
    }

    [Fact]
    public void ProbeResult_IsOk_RequiresData()
    {
        Assert.True(ProbeResult<BatteryReport>.Ok(new BatteryReport([])).IsOk);
        Assert.False(ProbeResult<BatteryReport>.Error("x").IsOk);
        Assert.False(new ProbeResult<BatteryReport>(ProbeStatus.Ok, null).IsOk);
    }
}
