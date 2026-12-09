using Rigvet.Core.Models;
using Rigvet.Platform.Windows.DeviceCheck;
using static Rigvet.Platform.Windows.Tests.Fixture;

namespace Rigvet.Platform.Windows.Tests;

public class DeviceCheckMapperTests
{
    [Fact]
    public void Identity_maps_lenovo_family_serial_chassis_os_and_activation()
    {
        var r = DeviceCheckMappers.MapIdentity(
            Row(("Manufacturer", "LENOVO"), ("Model", "21HD003GGE"), ("SystemFamily", "ThinkPad T14 Gen 4"), ("PCSystemType", 2)),
            Row(("IdentifyingNumber", "PF4XYZ12"), ("Name", "21HD003GGE"), ("Vendor", "LENOVO"), ("Version", "ThinkPad T14 Gen 4")),
            Row(("Manufacturer", "LENOVO"), ("SMBIOSBIOSVersion", "R2FET55W (1.35 )"), ("ReleaseDate", "20240514000000.000000+000"), ("SerialNumber", "PF4XYZ12")),
            Row(("ChassisTypes", new object[] { 10L })),
            Row(("Caption", "Microsoft Windows 11 Pro"), ("Version", "10.0.26100"), ("OSArchitecture", "64-bit")),
            [Row(("LicenseStatus", 0L)), Row(("LicenseStatus", 1L))],
            "24H2",
            2605);

        Assert.Equal("LENOVO", r.Manufacturer);
        Assert.Equal("ThinkPad T14 Gen 4", r.Family);
        Assert.Equal("PF4XYZ12", r.SerialNumber);
        Assert.Equal("Notebook", r.ChassisType);
        Assert.Equal("R2FET55W (1.35 )", r.BiosVersion);
        Assert.Equal(new DateTimeOffset(2024, 5, 14, 0, 0, 0, TimeSpan.Zero), r.BiosDate);
        Assert.Equal("Windows 11 Pro", r.OsName);
        Assert.Equal("10.0.26100.2605", r.OsVersion);
        Assert.Equal("24H2", r.OsDisplayVersion);
        Assert.Equal(WindowsActivation.Licensed, r.Activation);
    }

    [Fact]
    public void Identity_drops_placeholders_and_falls_back()
    {
        var r = DeviceCheckMappers.MapIdentity(
            Row(("Manufacturer", "System manufacturer"), ("Model", "System Product Name"), ("PCSystemType", 1)),
            Row(("IdentifyingNumber", "To be filled by O.E.M."), ("Vendor", "ASUS")),
            Row(("SerialNumber", "Default string")),
            null, null, [], null, null);
        Assert.Equal("ASUS", r.Manufacturer);
        Assert.Null(r.Model);
        Assert.Null(r.SerialNumber);
        Assert.Equal("Desktop", r.ChassisType);
        Assert.Equal(WindowsActivation.Unknown, r.Activation);
    }

    [Theory]
    [InlineData(new long[] { 1 }, WindowsActivation.Licensed)]
    [InlineData(new long[] { 0 }, WindowsActivation.Unlicensed)]
    [InlineData(new long[] { 2 }, WindowsActivation.GracePeriod)]
    [InlineData(new long[] { 5, 0 }, WindowsActivation.Notification)]
    [InlineData(new long[0], WindowsActivation.Unknown)]
    public void Activation_states(long[] statuses, WindowsActivation expected) =>
        Assert.Equal(expected, DeviceCheckMappers.Activation(statuses.Select(s => (long?)s)));

    [Fact]
    public void Security_maps_firmware_secure_boot_and_tpm()
    {
        var uefi = DeviceCheckMappers.MapSecurity(DeviceCheckMappers.FirmwareUefi, 1, 0, 2);
        Assert.Equal(new SecurityReport(FirmwareKind.Uefi, true, TpmPresence.Present, "2.0"), uefi);
        var legacy = DeviceCheckMappers.MapSecurity(DeviceCheckMappers.FirmwareBios, null, DeviceCheckMappers.TbsTpmNotFound, null);
        Assert.Equal(new SecurityReport(FirmwareKind.LegacyBios, false, TpmPresence.NotFound, null), legacy);
        var unknown = DeviceCheckMappers.MapSecurity(null, null, 0x80284001, null);
        Assert.Equal(new SecurityReport(FirmwareKind.Unknown, null, TpmPresence.Unknown, null), unknown);
        Assert.Equal("1.2", DeviceCheckMappers.MapSecurity(2, 0, 0, 1).TpmVersion);
    }

    [Fact]
    public async Task Smoke_identity_and_security_on_this_machine()
    {
        var backend = new WindowsPlatformBackend();
        var id = await backend.SystemIdentity.GetAsync(TestContext.Current.CancellationToken);
        Assert.True(id.IsOk, id.Message);
        Assert.False(string.IsNullOrWhiteSpace(id.Data!.OsName));
        var sec = await backend.Security.GetAsync(TestContext.Current.CancellationToken);
        Assert.True(sec.IsOk, sec.Message);
        Assert.NotEqual(FirmwareKind.Unknown, sec.Data!.Firmware);
        Assert.True(backend.Sound.IsSupported);
    }
}
