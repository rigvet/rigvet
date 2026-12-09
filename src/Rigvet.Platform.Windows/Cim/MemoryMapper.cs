using System.Text.RegularExpressions;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Cim;

/// <summary>Maps <c>Win32_PhysicalMemory</c>, <c>Win32_PhysicalMemoryArray</c> and <c>Win32_OperatingSystem</c> to <see cref="MemoryReport"/>.</summary>
internal static partial class MemoryMapper
{
    public static MemoryReport Map(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> modules,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> arrays,
        IReadOnlyDictionary<string, object?>? os,
        long? totalPhysicalFallbackBytes = null)
    {
        var mapped = modules.Select(m => new MemoryModule(
            Slot: m.Str("DeviceLocator"),
            BankLabel: m.Str("BankLabel"),
            Manufacturer: ManufacturerName(m.Str("Manufacturer")),
            PartNumber: m.Str("PartNumber"),
            SerialNumber: CleanSerial(m.Str("SerialNumber")),
            CapacityBytes: m.Long("Capacity") ?? 0,
            SpeedMTs: m.Int("Speed") is > 0 and var s ? (int?)s : null,
            ConfiguredSpeedMTs: m.Int("ConfiguredClockSpeed") is > 0 and var c ? (int?)c : null,
            MemoryType: SmbiosMemoryType(m.Int("SMBIOSMemoryType")) ?? LegacyMemoryType(m.Int("MemoryType")),
            FormFactor: FormFactorName(m.Int("FormFactor")))).ToList();

        var installed = mapped.Sum(m => m.CapacityBytes);
        var visible = os.Long("TotalVisibleMemorySize") is > 0 and var kb ? kb * 1024 : (long?)null;
        var total = installed > 0 ? installed : visible ?? totalPhysicalFallbackBytes ?? 0;

        // Use 3 = system memory (excludes e.g. video or flash arrays).
        var slots = arrays.Where(a => a.Int("Use") is null or 3).Sum(a => a.Int("MemoryDevices") ?? 0);

        return new MemoryReport(
            TotalBytes: total,
            AvailableBytes: os.Long("FreePhysicalMemory") is >= 0 and var free ? free * 1024 : null,
            SlotsTotal: slots > 0 ? slots : null,
            Modules: mapped);
    }

    /// <summary>SMBIOS type 17 "Memory Type" (<c>Win32_PhysicalMemory.SMBIOSMemoryType</c>).</summary>
    internal static string? SmbiosMemoryType(int? code) => code switch
    {
        3 => "DRAM",
        4 => "EDRAM",
        5 => "VRAM",
        6 => "SRAM",
        7 => "RAM",
        8 => "ROM",
        9 => "Flash",
        10 => "EEPROM",
        11 => "FEPROM",
        12 => "EPROM",
        13 => "CDRAM",
        14 => "3DRAM",
        15 => "SDRAM",
        16 => "SGRAM",
        17 => "RDRAM",
        18 => "DDR",
        19 => "DDR2",
        20 => "DDR2 FB-DIMM",
        24 => "DDR3",
        25 => "FBD2",
        26 => "DDR4",
        27 => "LPDDR",
        28 => "LPDDR2",
        29 => "LPDDR3",
        30 => "LPDDR4",
        31 => "Logical non-volatile",
        32 => "HBM",
        33 => "HBM2",
        34 => "DDR5",
        35 => "LPDDR5",
        36 => "HBM3",
        _ => null, // 0/1/2 = unknown/other
    };

    /// <summary>Legacy CIM <c>Win32_PhysicalMemory.MemoryType</c> (only set on older firmware).</summary>
    internal static string? LegacyMemoryType(int? code) => code switch
    {
        2 => "DRAM",
        3 => "Synchronous DRAM",
        4 => "Cache DRAM",
        5 => "EDO",
        6 => "EDRAM",
        7 => "VRAM",
        8 => "SRAM",
        9 => "RAM",
        10 => "ROM",
        11 => "Flash",
        12 => "EEPROM",
        13 => "FEPROM",
        14 => "EPROM",
        15 => "CDRAM",
        16 => "3DRAM",
        17 => "SDRAM",
        18 => "SGRAM",
        19 => "RDRAM",
        20 => "DDR",
        21 => "DDR2",
        22 => "DDR2 FB-DIMM",
        24 => "DDR3",
        25 => "FBD2",
        26 => "DDR4",
        _ => null,
    };

    internal static string? FormFactorName(int? code) => code switch
    {
        1 => "Other",
        2 => "SIP",
        3 => "DIP",
        4 => "ZIP",
        5 => "SOJ",
        6 => "Proprietary",
        7 => "SIMM",
        8 => "DIMM",
        9 => "TSOP",
        10 => "PGA",
        11 => "RIMM",
        12 => "SODIMM",
        13 => "SRIMM",
        14 => "SMD",
        15 => "SSMP",
        16 => "QFP",
        17 => "TQFP",
        18 => "SOIC",
        19 => "LCC",
        20 => "PLCC",
        21 => "BGA",
        22 => "FPBGA",
        23 => "LGA",
        _ => null,
    };

    /// <summary>
    /// Firmware sometimes reports a raw JEDEC id ("Unknown - [0x9B85]", "80CE", "859B") instead of a name.
    /// Maps the common DRAM vendors (both byte orders); anything else is returned as-is.
    /// </summary>
    internal static string? ManufacturerName(string? raw)
    {
        if (raw is null)
        {
            return null;
        }

        var m = JedecRegex().Match(raw);
        if (!m.Success)
        {
            return raw;
        }

        var hex = m.Groups[1].Value.ToUpperInvariant();
        string? name = hex switch
        {
            "80CE" or "CE80" or "CE00" => "Samsung",
            "80AD" or "AD80" or "AD00" => "SK hynix",
            "802C" or "2C80" or "2C00" => "Micron",
            "859B" or "9B85" => "Crucial",
            "0198" or "9801" or "8198" or "9881" => "Kingston",
            "04CB" or "CB04" => "A-DATA",
            "04CD" or "CD04" => "G.Skill",
            "029E" or "9E02" => "Corsair",
            "8551" or "5185" => "Qimonda",
            "830B" or "0B83" => "Nanya",
            "04EF" or "EF04" => "Team Group",
            "0443" or "4304" => "Ramaxel",
            "8A45" or "458A" => "CXMT",
            _ => null,
        };
        return name ?? raw;
    }

    private static string? CleanSerial(string? serial) =>
        serial is null || serial.All(c => c == '0') || serial.Equals("SerNum0", StringComparison.OrdinalIgnoreCase) ? null : serial;

    [GeneratedRegex(@"^(?:Unknown\s*-\s*\[)?(?:0x)?([0-9A-Fa-f]{4})\]?$")]
    private static partial Regex JedecRegex();
}
