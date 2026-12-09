using Rigvet.Core.Models;

namespace Rigvet.Core.Tests;

public class SensorDisplayTests
{
    [Theory]
    [InlineData(SensorKind.Drive, 54.9, TemperatureLevel.Normal)]
    [InlineData(SensorKind.Drive, 55, TemperatureLevel.Warm)]
    [InlineData(SensorKind.Drive, 70, TemperatureLevel.Hot)]
    [InlineData(SensorKind.Gpu, 79, TemperatureLevel.Normal)]
    [InlineData(SensorKind.Gpu, 85, TemperatureLevel.Warm)]
    [InlineData(SensorKind.Gpu, 90, TemperatureLevel.Hot)]
    [InlineData(SensorKind.ThermalZone, 69.9, TemperatureLevel.Normal)]
    [InlineData(SensorKind.ThermalZone, 70, TemperatureLevel.Warm)]
    [InlineData(SensorKind.ThermalZone, 85, TemperatureLevel.Hot)]
    [InlineData(SensorKind.Cpu, 95, TemperatureLevel.Hot)]
    public void Thresholds(SensorKind kind, double celsius, TemperatureLevel expected) =>
        Assert.Equal(expected, TemperatureThresholds.Classify(kind, celsius));

    [Fact]
    public void Conversions()
    {
        Assert.Equal(27.8, SensorMath.DeciKelvinToCelsius(3010));
        Assert.Null(SensorMath.DeciKelvinToCelsius(0));
        Assert.Equal(46.8, SensorMath.KelvinToCelsius(320));
        Assert.Equal(54.5, SensorMath.DeciCelsiusToCelsius(545));
        Assert.Null(SensorMath.DeciCelsiusToCelsius(0));
        Assert.False(TemperatureThresholds.IsPlausible(-273.1));
        Assert.False(TemperatureThresholds.IsPlausible(255));
    }

    [Fact]
    public void Drives_FromSmart_ReplaceGap()
    {
        static SmartDiskHealth Disk(string model, int? t) =>
            new(0, model, null, SmartSource.NativeNvmeLog, HealthVerdict.Healthy, t, null, null, null, null, null, null, null, null, [], null);
        var drives = SensorMath.FromSmart(new SmartReport([Disk("NVMe A", 41), Disk("HDD B", null), Disk("Bad", 255)]));
        var t = Assert.Single(drives);
        Assert.Equal(("NVMe A", 41.0, SensorSource.Smart), (t.Name, t.Celsius, t.Source));

        var report = new SensorReport([], [], [new SensorGap(SensorKind.Drive, SensorGapReason.NeedsElevation)]);
        var merged = SensorMath.WithDrives(report, drives, new SensorGap(SensorKind.Drive, SensorGapReason.NeedsElevation));
        Assert.Single(merged.Temperatures);
        Assert.Empty(merged.Gaps);

        var none = SensorMath.WithDrives(merged, [], new SensorGap(SensorKind.Drive, SensorGapReason.NotExposed));
        Assert.Empty(none.Temperatures);
        Assert.Equal(SensorGapReason.NotExposed, Assert.Single(none.Gaps).Reason);
    }

    [Theory]
    [InlineData(5L, DisplayConnection.Hdmi)]
    [InlineData(10L, DisplayConnection.DisplayPort)]
    [InlineData(11L, DisplayConnection.Internal)]
    [InlineData(6L, DisplayConnection.Internal)]
    [InlineData(0x80000000L, DisplayConnection.Internal)]
    [InlineData(-2147483648L, DisplayConnection.Internal)]
    [InlineData(18L, DisplayConnection.UsbCDisplayPort)]
    [InlineData(4L, DisplayConnection.Dvi)]
    [InlineData(0L, DisplayConnection.Vga)]
    [InlineData(16L, DisplayConnection.IndirectWired)]
    [InlineData(17L, DisplayConnection.Virtual)]
    [InlineData(-1L, DisplayConnection.Other)]
    [InlineData(null, DisplayConnection.Unknown)]
    public void ConnectionMapping(long? raw, DisplayConnection expected) => Assert.Equal(expected, DisplayDecoding.Connection(raw));

    [Fact]
    public void EdidAndWmiDecoding()
    {
        Assert.Equal("DEL", DisplayDecoding.EdidManufacturerId(0xAC10));
        Assert.Equal("GSM", DisplayDecoding.EdidManufacturerId(0x6D1E));
        Assert.Null(DisplayDecoding.EdidManufacturerId(0));
        Assert.Equal("LG ULTRAGEAR", DisplayDecoding.DecodeWmiString([.. "LG ULTRAGEAR".Select(c => (long)c), 0, 0, 0]));
        Assert.Null(DisplayDecoding.DecodeWmiString([0, 0]));
        Assert.Equal("LG", DisplayDecoding.ManufacturerName("gsm"));
        Assert.Null(DisplayDecoding.ManufacturerName("ZZZ"));
    }

    [Fact]
    public void SizesRatesAndIds()
    {
        Assert.Equal(27.2, DisplayDecoding.DiagonalInches(60, 34));
        Assert.Equal(15.3, DisplayDecoding.DiagonalInches(34, 19));
        Assert.Null(DisplayDecoding.DiagonalInches(0, 0));
        Assert.Equal(59.94, DisplayDecoding.RefreshHz(60000, 1001));
        Assert.Null(DisplayDecoding.RefreshHz(0, 0));
        Assert.Equal(125, DisplayDecoding.ScalingPercent(120));
        Assert.Null(DisplayDecoding.ScalingPercent(0));

        var id = DisplayDecoding.InstanceIdFromDevicePath(@"\\?\DISPLAY#GSM5B08#5&2a1b&0&UID4353#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}");
        Assert.Equal(@"DISPLAY\GSM5B08\5&2a1b&0&UID4353", id);
        Assert.True(DisplayDecoding.InstanceNameMatches(@"DISPLAY\GSM5B08\5&2a1b&0&UID4353_0", id));
        Assert.False(DisplayDecoding.InstanceNameMatches(@"DISPLAY\GSM5B08\5&2a1b&0&UID4354_0", id));
    }
}
