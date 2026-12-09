using Rigvet.Platform.Windows.Cim;
using static Rigvet.Platform.Windows.Tests.Fixture;

namespace Rigvet.Platform.Windows.Tests;

public class CpuMapperTests
{
    [Fact]
    public void RecordedMachine()
    {
        var root = Load("cpu.json");
        var cpu = Assert.Single(CpuMapper.Map(Rows(root, "processors"), Rows(root, "perfTotal").FirstOrDefault(), false));

        Assert.Equal("12th Gen Intel(R) Core(TM) i5-1235U", cpu.Name);
        Assert.Equal("Intel", cpu.Manufacturer);
        Assert.Equal("x64", cpu.Architecture);
        Assert.Equal(10, cpu.PhysicalCores);
        Assert.Equal(12, cpu.LogicalProcessors);
        Assert.Equal(1300, cpu.BaseClockMHz);
        Assert.Equal(6656L * 1024, cpu.L2CacheBytes);
        Assert.Equal(12288L * 1024, cpu.L3CacheBytes);
        Assert.NotNull(cpu.LoadPercent);
        Assert.NotNull(cpu.PerformancePercent);
        Assert.Equal((int)Math.Round(1300 * cpu.PerformancePercent!.Value / 100), cpu.CurrentClockMHz);
    }

    [Fact]
    public void HypervisorPresent_MeansVirtualizationEnabled()
    {
        var row = Row(("Name", "CPU"), ("VirtualizationFirmwareEnabled", false));
        Assert.True(Assert.Single(CpuMapper.Map([row], null, true)).VirtualizationEnabled);
        Assert.False(Assert.Single(CpuMapper.Map([row], null, false)).VirtualizationEnabled);
    }

    [Fact]
    public void NoPerfCounters_FallsBackToCurrentClockSpeed()
    {
        var cpu = Assert.Single(CpuMapper.Map([Row(("Name", "  AMD   Ryzen  "), ("MaxClockSpeed", 3600u), ("CurrentClockSpeed", 2200u), ("Architecture", (ushort)12))], null, null));
        Assert.Equal("AMD Ryzen", cpu.Name);
        Assert.Equal(2200, cpu.CurrentClockMHz);
        Assert.Equal("ARM64", cpu.Architecture);
        Assert.Null(cpu.LoadPercent);
        Assert.Null(cpu.PerformancePercent);
    }
}

public class GpuMapperTests
{
    [Fact]
    public void Vram_PrefersQwMemorySize_OverCappedAdapterRam()
    {
        Assert.Equal(12L << 30, GpuMapper.SelectVramBytes(12L << 30, unchecked((int)0xFFF00000), 0xFFF00000));
    }

    [Fact]
    public void Vram_BinaryMemorySize_WhenNoQword()
    {
        // Intel iGPU on the recording machine: MemorySize is REG_BINARY {00 F0 FF 7F}.
        Assert.Equal(0x7FFFF000, GpuMapper.SelectVramBytes(null, new byte[] { 0x00, 0xF0, 0xFF, 0x7F }, 2147479552));
    }

    [Fact]
    public void Vram_NegativeDword_IsUnsigned()
    {
        Assert.Equal(0xC0000000, GpuMapper.SelectVramBytes(null, unchecked((int)0xC0000000), null));
    }

    [Fact]
    public void Vram_FallsBackToAdapterRam_ThenNull()
    {
        Assert.Equal(1L << 30, GpuMapper.SelectVramBytes(null, null, 1L << 30));
        Assert.Null(GpuMapper.SelectVramBytes(null, null, 0));
    }

    [Fact]
    public void EngineLoad_Sums3DPerAdapter_AndCapsAt100()
    {
        var engines = new (string?, double?)[]
        {
            ("pid_1_luid_0x00000000_0x0000AAAA_phys_0_eng_0_engtype_3D", 60),
            ("pid_2_luid_0x00000000_0x0000AAAA_phys_0_eng_0_engtype_3D", 70),
            ("pid_2_luid_0x00000000_0x0000AAAA_phys_0_eng_1_engtype_VideoDecode", 50),
            ("pid_3_luid_0x00000000_0x0000BBBB_phys_0_eng_0_engtype_3D", 12.5),
            ("garbage", 99),
        };

        var byAdapter = GpuMapper.LoadByAdapter(engines);

        Assert.Equal(2, byAdapter.Count);
        Assert.Equal(100, byAdapter["0x00000000_0x0000AAAA"]);
        Assert.Equal(12.5, byAdapter["0x00000000_0x0000BBBB"]);
        Assert.Equal(100, GpuMapper.OverallLoad(byAdapter));
        Assert.Null(GpuMapper.OverallLoad(new Dictionary<string, double>()));
    }

    [Fact]
    public void RecordedMachine_SingleAdapterGetsLoadAndRegistryVram()
    {
        var root = Load("gpu.json");
        var gpu = Assert.Single(GpuMapper.Map(
            Rows(root, "videoControllers"),
            _ => new GpuRegistryInfo(null, new byte[] { 0x00, 0xF0, 0xFF, 0x7F }),
            overallLoadPercent: 7,
            driverResetsLast30Days: 0));

        Assert.Equal("Intel(R) Iris(R) Xe Graphics", gpu.Name);
        Assert.Equal("Intel Corporation", gpu.Vendor);
        Assert.Equal(0x7FFFF000, gpu.VramBytes);
        Assert.Equal(1920, gpu.HorizontalResolution);
        Assert.Equal(1200, gpu.VerticalResolution);
        Assert.Equal(59, gpu.RefreshRateHz);
        Assert.Equal(7, gpu.LoadPercent);
        Assert.Equal(0, gpu.DriverResetsLast30Days);
        Assert.Equal(2026, gpu.DriverDate?.Year);
    }

    [Fact]
    public void MultipleAdapters_LoadLeftUnknown()
    {
        var rows = new[] { Row(("Name", "A"), ("PNPDeviceID", @"PCI\VEN_10DE&DEV_1234\1")), Row(("Name", "B")) };
        var gpus = GpuMapper.Map(rows, _ => null, 50, null);
        Assert.All(gpus, g => Assert.Null(g.LoadPercent));
        Assert.Equal("NVIDIA", gpus[0].Vendor);
    }
}

public class MemoryMapperTests
{
    [Theory]
    [InlineData(18, "DDR")]
    [InlineData(19, "DDR2")]
    [InlineData(24, "DDR3")]
    [InlineData(26, "DDR4")]
    [InlineData(29, "LPDDR3")]
    [InlineData(30, "LPDDR4")]
    [InlineData(34, "DDR5")]
    [InlineData(35, "LPDDR5")]
    [InlineData(2, null)]
    [InlineData(0, null)]
    public void SmbiosMemoryTypes(int code, string? expected) => Assert.Equal(expected, MemoryMapper.SmbiosMemoryType(code));

    [Theory]
    [InlineData(20, "DDR")]
    [InlineData(21, "DDR2")]
    [InlineData(24, "DDR3")]
    [InlineData(26, "DDR4")]
    [InlineData(0, null)]
    public void LegacyMemoryTypes(int code, string? expected) => Assert.Equal(expected, MemoryMapper.LegacyMemoryType(code));

    [Theory]
    [InlineData(8, "DIMM")]
    [InlineData(12, "SODIMM")]
    [InlineData(21, "BGA")]
    [InlineData(0, null)]
    public void FormFactors(int code, string? expected) => Assert.Equal(expected, MemoryMapper.FormFactorName(code));

    [Theory]
    [InlineData("Unknown - [0x9B85]", "Crucial")]
    [InlineData("80CE", "Samsung")]
    [InlineData("Samsung", "Samsung")]
    [InlineData("Unknown - [0x1234]", "Unknown - [0x1234]")]
    public void JedecManufacturers(string raw, string expected) => Assert.Equal(expected, MemoryMapper.ManufacturerName(raw));

    [Fact]
    public void RecordedMachine()
    {
        var root = Load("memory.json");
        var report = MemoryMapper.Map(Rows(root, "physicalMemory"), Rows(root, "physicalMemoryArray"), Rows(root, "operatingSystem").FirstOrDefault());

        Assert.Equal(32L << 30, report.TotalBytes);
        Assert.Equal(2, report.SlotsTotal);
        Assert.NotNull(report.AvailableBytes);
        Assert.Equal(2, report.Modules.Count);
        Assert.All(report.Modules, m =>
        {
            Assert.Equal(16L << 30, m.CapacityBytes);
            Assert.Equal("DDR5", m.MemoryType);
            Assert.Equal("SODIMM", m.FormFactor);
            Assert.Equal(4800, m.SpeedMTs);
            Assert.Equal(4800, m.ConfiguredSpeedMTs);
        });
        Assert.Equal("Crucial", report.Modules[1].Manufacturer);
        Assert.Equal("CT16G48C40S5.M8A1", report.Modules[1].PartNumber); // trailing spaces trimmed
    }

    [Fact]
    public void NoModules_UsesVisibleMemory()
    {
        var report = MemoryMapper.Map([], [], Row(("TotalVisibleMemorySize", 8_000_000UL), ("FreePhysicalMemory", 1_000UL)));
        Assert.Equal(8_000_000L * 1024, report.TotalBytes);
        Assert.Equal(1_000L * 1024, report.AvailableBytes);
        Assert.Null(report.SlotsTotal);
    }
}
