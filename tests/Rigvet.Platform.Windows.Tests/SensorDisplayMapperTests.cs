using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Displays;
using Rigvet.Platform.Windows.Sensors;
using static Rigvet.Platform.Windows.Tests.Fixture;

namespace Rigvet.Platform.Windows.Tests;

public class SensorDisplayMapperTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void ThermalZones_PreferHighPrecision_DropImplausible()
    {
        var zones = SensorMapper.ThermalZones(
        [
            Row(("Name", @"\_TZ.THM0"), ("Temperature", 320L), ("HighPrecisionTemperature", 3232L)),
            Row(("Name", @"\_TZ.CPUZ"), ("Temperature", 300L), ("HighPrecisionTemperature", 0L)),
            Row(("Name", @"\_TZ.BAD"), ("Temperature", 0L), ("HighPrecisionTemperature", 0L)),
            Row(("Name", @"\_TZ.PCHZ"), ("Temperature", 273L), ("HighPrecisionTemperature", 2732L)),
        ]);

        Assert.Equal(2, zones.Count);
        Assert.Equal(("THM0", 50.0), (zones[0].Name, zones[0].Celsius));
        Assert.Equal(("CPUZ", 26.8), (zones[1].Name, zones[1].Celsius));
        Assert.All(zones, z => Assert.Equal(SensorSource.ThermalZoneCounter, z.Source));
    }

    [Fact]
    public void AcpiZones_DeciKelvin_InstanceNameTrimmed()
    {
        var z = Assert.Single(SensorMapper.AcpiZones([Row(("InstanceName", @"ACPI\ThermalZone\TZ00_0"), ("CurrentTemperature", 3332L))]));
        Assert.Equal("TZ00", z.Name);
        Assert.Equal(60.0, z.Celsius);
        Assert.Equal(SensorSource.AcpiThermalZone, z.Source);
    }

    [Fact]
    public void Fans_TargetSpeedOnlyWhenPositive()
    {
        var fans = SensorMapper.Fans([Row(("Name", "CPU Fan"), ("DesiredSpeed", 1200L), ("Status", "OK")), Row(("DesiredSpeed", 0L))]);
        Assert.Equal(new FanReading("CPU Fan", 1200, "OK"), fans[0]);
        Assert.Equal(new FanReading("Fan 2", null, null), fans[1]);
    }

    [Fact]
    public void Displays_JoinPathWithWmiByDevicePath()
    {
        var path = new NativeDisplay(
            "DELL U2720Q", @"\\?\DISPLAY#DELA0F4#5&2a1b3c&0&UID4353#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", @"\\.\DISPLAY1",
            0xAC10, 0xA0F4, 10, 3840, 2160, 59.95, true, false, true, 144);
        ushort[] friendly = [.. "DELL U2720Q".Select(c => (ushort)c), 0, 0];
        var instance = @"DISPLAY\DELA0F4\5&2a1b3c&0&UID4353_0";

        var d = Assert.Single(DisplayMapper.Map(
            [path],
            [Row(("InstanceName", instance), ("UserFriendlyName", friendly), ("ManufacturerName", new ushort[] { 68, 69, 76, 0 }), ("YearOfManufacture", 2021L))],
            [Row(("InstanceName", instance), ("MaxHorizontalImageSize", 60L), ("MaxVerticalImageSize", 34L))],
            [Row(("InstanceName", instance), ("VideoOutputTechnology", 5L))]));

        Assert.Equal("DELL U2720Q", d.Name);
        Assert.Equal("DEL", d.ManufacturerId);
        Assert.Equal("Dell", d.Manufacturer);
        Assert.Equal(2021, d.YearOfManufacture);
        Assert.Equal((3840, 2160), (d.Width!.Value, d.Height!.Value));
        Assert.Equal(27.2, d.DiagonalInches);
        Assert.Equal(DisplayConnection.DisplayPort, d.Connection); // the display path wins over WMI
        Assert.Equal(150, d.ScalingPercent);
        Assert.True(d.IsPrimary);
        Assert.Equal((true, false), (d.HdrSupported!.Value, d.HdrEnabled!.Value));
    }

    [Fact]
    public void Displays_NoWmiData_UsesEdidFromPath()
    {
        var path = new NativeDisplay(null, null, @"\\.\DISPLAY2", 0xAC10, 0x1234, 0x80000000L, 1920, 1080, 60, null, null, false, 96);
        var d = Assert.Single(DisplayMapper.Map([path], [], [], []));
        Assert.Null(d.Name);
        Assert.Equal("DEL", d.ManufacturerId);
        Assert.Equal("1234", d.ProductCode);
        Assert.Equal(DisplayConnection.Internal, d.Connection);
        Assert.Null(d.DiagonalInches);
        Assert.Null(d.HdrSupported);
    }

    [Fact]
    public void Displays_NoPaths_FallsBackToActiveWmiMonitors()
    {
        var list = DisplayMapper.Map([],
            [Row(("InstanceName", @"DISPLAY\A\1_0"), ("Active", true)), Row(("InstanceName", @"DISPLAY\B\1_0"), ("Active", false))],
            [], [Row(("InstanceName", @"DISPLAY\A\1_0"), ("VideoOutputTechnology", 5L))]);
        var d = Assert.Single(list);
        Assert.Equal(DisplayConnection.Hdmi, d.Connection);
    }

    [Fact]
    public async Task Smoke_SensorsProbe()
    {
        var r = await SensorsProbeFactory.Create().GetAsync(Ct);
        Assert.Equal(ProbeStatus.Ok, r.Status);
        Assert.Contains(r.Data!.Gaps, g => g.Kind == SensorKind.Cpu);
        foreach (var t in r.Data.Temperatures)
        {
            output.WriteLine(t.ToString());
        }

        foreach (var g in r.Data.Gaps)
        {
            output.WriteLine(g.ToString());
        }
    }

    [Fact]
    public async Task Smoke_DisplaysProbe()
    {
        var r = await DisplaysProbeFactory.Create().GetAsync(Ct);
        Assert.NotEqual(ProbeStatus.Error, r.Status);
        foreach (var d in r.Data?.Displays ?? [])
        {
            output.WriteLine(d.ToString());
        }
    }
}
