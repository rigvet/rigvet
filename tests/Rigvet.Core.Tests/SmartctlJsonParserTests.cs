using Rigvet.Core.Models;
using Rigvet.Core.Smart;
using Rigvet.Core.Tests.Fakes;

namespace Rigvet.Core.Tests;

public sealed class SmartctlJsonParserTests
{
    private static SmartDiskHealth ParseFixture(string name, int? disk = null) =>
        SmartctlJsonParser.Parse(SampleData.Fixture("smartctl", name), disk);

    [Fact]
    public void HealthySataSsd_IsHealthy_WithAttributes()
    {
        var h = ParseFixture("sata-ssd-healthy.json", 1);

        Assert.Equal(1, h.DiskNumber);
        Assert.Equal("Samsung SSD 870 EVO 1TB", h.Model);
        Assert.Equal("S6PTNM0T612345K", h.SerialNumber);
        Assert.Equal(SmartSource.Smartctl, h.Source);
        Assert.Equal(HealthVerdict.Healthy, h.Verdict);
        Assert.Equal(33, h.TemperatureCelsius);
        Assert.Equal(6123, h.PowerOnHours);
        Assert.Equal(812, h.PowerCycles);
        Assert.Equal(0, h.ReallocatedSectors);
        Assert.Null(h.PendingSectors); // attribute 197 not reported by this SSD
        Assert.Null(h.PercentageUsed);
        Assert.Null(h.MediaErrors);
        Assert.Equal(14, h.Attributes.Count);
        Assert.DoesNotContain(h.Attributes, a => a.FailingNow);
        Assert.Null(h.Note);

        var lbas = Assert.Single(h.Attributes, a => a.Id == 241);
        Assert.Equal("Total_LBAs_Written", lbas.Name);
        Assert.Equal(99, lbas.Value);
        Assert.Equal(99, lbas.Worst);
        Assert.Equal(0, lbas.Threshold);
        Assert.Equal("51234567890", lbas.Raw);
    }

    [Fact]
    public void FailingHdd_IsFailing_WithReallocatedAndPending()
    {
        var h = ParseFixture("hdd-failing.json");

        Assert.Equal(HealthVerdict.Failing, h.Verdict);
        Assert.Equal("WDC WD10EZEX-08WN4A0", h.Model);
        Assert.Equal(1848, h.ReallocatedSectors);
        Assert.Equal(48, h.PendingSectors);
        Assert.Equal(41, h.TemperatureCelsius);
        Assert.Equal(39876, h.PowerOnHours);
        Assert.Equal(3412, h.PowerCycles);

        var failing = Assert.Single(h.Attributes, a => a.FailingNow);
        Assert.Equal(5, failing.Id);
        Assert.Equal(140, failing.Threshold);
        Assert.NotNull(h.Note);
        Assert.Contains("FAILED", h.Note);
        Assert.Contains("Reallocated_Sector_Ct", h.Note);
    }

    [Fact]
    public void HealthyNvme_IsHealthy_WithNvmeFields()
    {
        var h = ParseFixture("nvme-healthy.json", 0);

        Assert.Equal(HealthVerdict.Healthy, h.Verdict);
        Assert.Equal("Samsung SSD 980 PRO 1TB", h.Model);
        Assert.Equal(2, h.PercentageUsed);
        Assert.Equal(0, h.MediaErrors);
        Assert.Equal(38, h.TemperatureCelsius);
        Assert.Equal(4321, h.PowerOnHours);
        Assert.Equal(1043, h.PowerCycles);
        Assert.Empty(h.Attributes);
        Assert.Null(h.ReallocatedSectors);
        Assert.Null(h.PendingSectors);
    }

    [Fact]
    public void WornNvme_IsWarning()
    {
        var h = ParseFixture("nvme-worn.json");

        Assert.Equal(HealthVerdict.Warning, h.Verdict);
        Assert.Equal(95, h.PercentageUsed);
        Assert.NotNull(h.Note);
        Assert.Contains("95%", h.Note);
    }

    [Fact]
    public void UsbBridge_IsNotAvailableThroughAdapter_NeverHealthy()
    {
        var h = ParseFixture("usb-bridge-unsupported.json", 4);

        Assert.Equal(HealthVerdict.NotAvailableThroughAdapter, h.Verdict);
        Assert.Equal("/dev/sdc", h.Model); // no identity data: fall back to the device name
        Assert.Equal(4, h.DiskNumber);
        Assert.Empty(h.Attributes);
        Assert.Null(h.TemperatureCelsius);
        Assert.Equal(SmartctlJsonParser.AdapterNote, h.Note);
    }

    [Fact]
    public void UnknownUsbBridgeMessage_WithoutDevice_IsNotAvailableThroughAdapter()
    {
        const string json = """
            {
              "json_format_version": [1, 0],
              "smartctl": {
                "version": [7, 4],
                "messages": [ { "string": "/dev/sdd: Unknown USB bridge [0x152d:0x0578 (0x214)]", "severity": "error" },
                              { "string": "Please specify device type with the -d option.", "severity": "information" } ],
                "exit_status": 1
              }
            }
            """;
        Assert.Equal(HealthVerdict.NotAvailableThroughAdapter, SmartctlJsonParser.Parse(json).Verdict);
    }

    [Fact]
    public void OpenFailure_OnInternalNvme_IsUnknown_NotAdapter()
    {
        const string json = """
            {
              "smartctl": { "messages": [ { "string": "/dev/nvme0: Unable to detect device type", "severity": "error" } ], "exit_status": 2 },
              "device": { "name": "/dev/nvme0", "info_name": "/dev/nvme0", "type": "nvme", "protocol": "NVMe" }
            }
            """;
        var h = SmartctlJsonParser.Parse(json);
        Assert.Equal(HealthVerdict.Unknown, h.Verdict);
        Assert.Equal("/dev/nvme0: Unable to detect device type", h.Note);
    }

    [Theory]
    [InlineData("""{ "smart_status": { "passed": true } }""", HealthVerdict.Healthy)]
    [InlineData("""{ "smart_status": { "passed": false } }""", HealthVerdict.Failing)]
    [InlineData("""{ }""", HealthVerdict.Unknown)]
    [InlineData("""{ "smart_status": { "passed": true }, "nvme_smart_health_information_log": { "critical_warning": 4 } }""", HealthVerdict.Failing)]
    [InlineData("""{ "smart_status": { "passed": true }, "nvme_smart_health_information_log": { "critical_warning": 0, "percentage_used": 89 } }""", HealthVerdict.Healthy)]
    [InlineData("""{ "smart_status": { "passed": true }, "nvme_smart_health_information_log": { "critical_warning": 0, "percentage_used": 90 } }""", HealthVerdict.Warning)]
    [InlineData("""{ "smart_status": { "passed": true }, "nvme_smart_health_information_log": { "available_spare": 5, "available_spare_threshold": 10 } }""", HealthVerdict.Warning)]
    [InlineData("""{ "smart_status": { "passed": true }, "nvme_smart_health_information_log": { "available_spare": 10, "available_spare_threshold": 10 } }""", HealthVerdict.Healthy)]
    [InlineData("""{ "smart_status": { "passed": true }, "ata_smart_attributes": { "table": [ { "id": 197, "name": "Current_Pending_Sector", "value": 200, "worst": 200, "thresh": 0, "when_failed": "", "raw": { "value": 3, "string": "3" } } ] } }""", HealthVerdict.Warning)]
    [InlineData("""{ "smart_status": { "passed": true }, "ata_smart_attributes": { "table": [ { "id": 5, "name": "Reallocated_Sector_Ct", "value": 100, "worst": 100, "thresh": 10, "when_failed": "", "raw": { "value": 8, "string": "8" } } ] } }""", HealthVerdict.Warning)]
    [InlineData("""{ "smart_status": { "passed": true }, "ata_smart_attributes": { "table": [ { "id": 3, "name": "Spin_Up_Time", "value": 20, "worst": 20, "thresh": 21, "when_failed": "now", "raw": { "value": 0, "string": "0" } } ] } }""", HealthVerdict.Failing)]
    [InlineData("""{ "smart_status": { "passed": true }, "ata_smart_attributes": { "table": [ { "id": 3, "name": "Spin_Up_Time", "value": 90, "worst": 20, "thresh": 21, "when_failed": "past", "raw": { "value": 0, "string": "0" } } ] } }""", HealthVerdict.Healthy)]
    [InlineData("""{ "ata_smart_attributes": { "table": [ { "id": 9, "name": "Power_On_Hours", "value": 99, "worst": 99, "thresh": 0, "when_failed": "", "raw": { "value": 10, "string": "10" } } ] } }""", HealthVerdict.Unknown)]
    public void VerdictRules(string json, HealthVerdict expected) =>
        Assert.Equal(expected, SmartctlJsonParser.Parse(json).Verdict);

    [Fact]
    public void PartialJson_WithOddTypes_DoesNotThrow()
    {
        const string json = """
            {
              "model_name": 42,
              "serial_number": null,
              "temperature": "hot",
              "power_on_time": { "hours": "1200" },
              "power_cycle_count": 1.5e3,
              "smart_status": "weird",
              "ata_smart_attributes": { "table": [ { "name": "no id" }, { "id": 5 }, 7 ] }
            }
            """;
        var h = SmartctlJsonParser.Parse(json);
        Assert.Equal("Unknown disk", h.Model);
        Assert.Null(h.SerialNumber);
        Assert.Null(h.TemperatureCelsius);
        Assert.Equal(1200, h.PowerOnHours);
        Assert.Equal(1500, h.PowerCycles);
        var attr = Assert.Single(h.Attributes);
        Assert.Equal(5, attr.Id);
        Assert.Null(attr.Value);
        Assert.Null(h.ReallocatedSectors);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"text\"")]
    public void NonObjectJson_ReturnsUnknown(string json) =>
        Assert.Equal(HealthVerdict.Unknown, SmartctlJsonParser.Parse(json).Verdict);

    [Theory]
    [InlineData("")]
    [InlineData("smartctl 7.4 2023-08-01 r5530 [x86_64-w64-mingw32-w10-22H2] (sf-7.4-1)")]
    [InlineData("{ \"unterminated\": ")]
    public void NonJson_ThrowsFormatException(string text)
    {
        Assert.Throws<FormatException>(() => SmartctlJsonParser.Parse(text));
        Assert.Throws<FormatException>(() => SmartctlJsonParser.ParseScan(text));
    }

    [Fact]
    public void ScsiDevice_UsesVendorProductAndErrorCounters()
    {
        const string json = """
            {
              "device": { "name": "/dev/sdx", "type": "scsi", "protocol": "SCSI" },
              "scsi_vendor": "SEAGATE", "scsi_product": "ST4000NM0023",
              "smart_status": { "passed": true },
              "scsi_error_counter_log": { "read": { "total_uncorrected_errors": 0 }, "write": { "total_uncorrected_errors": 2 } }
            }
            """;
        var h = SmartctlJsonParser.Parse(json);
        Assert.Equal("SEAGATE ST4000NM0023", h.Model);
        Assert.Equal(0, h.ReadErrorsTotal);
        Assert.Equal(2, h.WriteErrorsTotal);
        Assert.Equal(HealthVerdict.Healthy, h.Verdict);
    }

    [Fact]
    public void ParseScan_ReadsAllDevices()
    {
        var devices = SmartctlJsonParser.ParseScan(SampleData.Fixture("smartctl", "scan-open.json"));

        Assert.Equal(4, devices.Count);
        Assert.Equal(new SmartctlDevice("/dev/sda", "ata", "/dev/sda", "ATA"), devices[0]);
        Assert.Equal(new SmartctlDevice("/dev/sdb", "sat", "/dev/sdb [SAT]", "ATA"), devices[1]);
        Assert.Equal("scsi", devices[2].Type);
        Assert.Equal(new SmartctlDevice("/dev/nvme0", "nvme", "/dev/nvme0", "NVMe"), devices[3]);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "devices": {} }""")]
    [InlineData("""{ "devices": [ { "type": "ata" }, { "name": "" } ] }""")]
    public void ParseScan_EmptyOrInvalidEntries_ReturnsEmpty(string json) =>
        Assert.Empty(SmartctlJsonParser.ParseScan(json));

    [Fact]
    public void ParseScan_MissingType_DefaultsToAuto() =>
        Assert.Equal("auto", Assert.Single(SmartctlJsonParser.ParseScan("""{ "devices": [ { "name": "/dev/sda" } ] }""")).Type);
}
