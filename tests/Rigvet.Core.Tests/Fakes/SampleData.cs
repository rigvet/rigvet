using Rigvet.Core.Models;
using Rigvet.Core.Smart;

namespace Rigvet.Core.Tests.Fakes;

/// <summary>Realistic sample reports for exporter/schema tests.</summary>
internal static class SampleData
{
    public static string Fixture(params string[] parts) =>
        File.ReadAllText(Path.Combine([AppContext.BaseDirectory, "fixtures", .. parts]));

    public static BatteryReport Battery() => new(
    [
        new BatteryInfo("DELL 7FJ9246", "SMP", "2187", "LiP", 54_000, 41_310, 412, 87, false, true),
    ]);

    public static CpuReport Cpu() => new(
    [
        new CpuInfo("Intel(R) Core(TM) i7-1185G7 @ 3.00GHz", "GenuineIntel", "x64", 4, 8, 3000, 2995,
            5 * 1024 * 1024, 12 * 1024 * 1024, "U3E1", true, 12.5, 128.4),
    ]);

    public static GpuReport Gpu() => new(
    [
        new GpuInfo("Intel(R) Iris(R) Xe Graphics", "Intel Corporation", "31.0.101.5186",
            new DateTimeOffset(2024, 1, 15, 0, 0, 0, TimeSpan.Zero), 2L * 1024 * 1024 * 1024, 2560, 1440, 60, 4.2, 0, "OK"),
        new GpuInfo("NVIDIA GeForce RTX 3060 Laptop GPU", "NVIDIA", "32.0.15.6094", null, 6L * 1024 * 1024 * 1024,
            null, null, null, null, 2, "OK"),
    ]);

    public static MemoryReport Memory() => new(
        34_359_738_368, 19_012_345_678, 2,
        [
            new MemoryModule("DIMM 0", "BANK 0", "Samsung", "M471A2K43EB1-CWE", "12345678", 17_179_869_184, 3200, 2933, "DDR4", "SODIMM"),
            new MemoryModule("DIMM 1", "BANK 2", "Samsung", "M471A2K43EB1-CWE", "87654321", 17_179_869_184, 3200, 3200, "DDR4", "SODIMM"),
        ]);

    public static DiskReport Disks() => new(
    [
        new DiskInfo(0, "Samsung SSD 980 PRO 1TB", "S5GXNX0T123456Z", "5B2QGXA7", 1_000_204_886_016, DiskBusType.Nvme, DiskMediaType.Ssd,
            "GPT", true, true, false, false, false, "Healthy",
            [
                new VolumeInfo(null, "SYSTEM", "FAT32", 104_857_600, 70_000_000, "Healthy"),
                new VolumeInfo("C", "Windows", "NTFS", 998_000_000_000, 412_000_000_000, "Healthy"),
            ]),
        new DiskInfo(1, "Generic <USB> & Flash", null, null, 31_406_948_352, DiskBusType.Usb, DiskMediaType.Unknown,
            "MBR", false, false, true, false, false, "Warning",
            [new VolumeInfo("E", "STICK", "exFAT", 31_400_000_000, 30_000_000_000, "Healthy")]),
    ]);

    public static SmartReport Smart() => new(
    [
        SmartctlJsonParser.Parse(Fixture("smartctl", "nvme-healthy.json"), 0),
        SmartctlJsonParser.Parse(Fixture("smartctl", "hdd-failing.json"), 2),
        SmartctlJsonParser.Parse(Fixture("smartctl", "nvme-worn.json"), 3),
        SmartctlJsonParser.Parse(Fixture("smartctl", "usb-bridge-unsupported.json"), 4),
    ]);

    public static UsbReport Usb() => new(
        [new UsbController("Intel(R) USB 3.20 eXtensible Host Controller - 1.20 (Microsoft)", "Intel(R) Corporation", @"PCI\VEN_8086&DEV_A0ED&SUBSYS_0A1F1028&REV_20\3&11583659&0&A0")],
        [
            new UsbDevice("USB Mass Storage Device", "Compatible USB storage device", "VID_0781&PID_5583", "USB", "Port_#0002.Hub_#0001", 2,
                UsbSpeed.High, UsbSpeed.SuperPlus, @"USB\VID_0781&PID_5583\4C530001231122108491", "OK"),
            new UsbDevice("USB Input Device", "(Standard system devices)", "VID_046D&PID_C52B", "HIDClass", "Port_#0001.Hub_#0001", 1,
                UsbSpeed.Full, null, @"USB\VID_046D&PID_C52B\5&2B1F3E2A&0&1", "OK"),
        ]);

    public static NetPortReport NetPorts() => new(
    [
        new NetEndpoint(NetProtocol.Tcp, "0.0.0.0", 135, null, null, "Listen", 1234, "svchost"),
        new NetEndpoint(NetProtocol.Tcp, "192.168.1.20", 52344, "140.82.112.4", 443, "Established", 9876, "git-remote-https"),
        new NetEndpoint(NetProtocol.Tcp, "::", 445, null, null, "Listen", 4, "System"),
        new NetEndpoint(NetProtocol.Udp, "0.0.0.0", 5353, null, null, null, 2345, null),
    ], IncludesAllUsersProcesses: false);
}
