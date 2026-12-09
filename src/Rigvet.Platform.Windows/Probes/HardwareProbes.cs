using System.Runtime.Versioning;
using Microsoft.Win32;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Cim;
using Rigvet.Platform.Windows.Native;

namespace Rigvet.Platform.Windows.Probes;

[SupportedOSPlatform("windows6.0.6000")]
internal sealed class BatteryProbe : IBatteryProbe
{
    public Task<ProbeResult<BatteryReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Battery report", ct =>
        {
            using var cim = new CimQuery(ct);
            var w32 = cim.TryQuery(CimQuery.Cimv2, "SELECT Name, EstimatedChargeRemaining, BatteryStatus, Chemistry, DeviceID FROM Win32_Battery");

            // root\wmi classes: some need admin (BatteryStaticData often fails with "Generic failure"), some are missing on
            // some laptops. Each one degrades on its own; the battery IOCTL fills the gaps.
            var staticData = cim.TryQuery(CimQuery.Wmi, "SELECT * FROM BatteryStaticData");
            var fullCharged = cim.TryQuery(CimQuery.Wmi, "SELECT InstanceName, FullChargedCapacity FROM BatteryFullChargedCapacity");
            var cycles = cim.TryQuery(CimQuery.Wmi, "SELECT InstanceName, CycleCount FROM BatteryCycleCount");
            var status = cim.TryQuery(CimQuery.Wmi, "SELECT InstanceName, Charging, Discharging, PowerOnline, RemainingCapacity FROM BatteryStatus");
            var ioctl = BatteryIoctl.ReadAll(ct);

            var batteries = BatteryMapper.Map(w32, staticData, fullCharged, cycles, status, ioctl);
            return batteries.Count == 0
                ? ProbeResult<BatteryReport>.Unavailable("No battery found.")
                : ProbeResult<BatteryReport>.Ok(new BatteryReport(batteries));
        }, cancellationToken);
}

[SupportedOSPlatform("windows")]
internal sealed class CpuProbe : ICpuProbe
{
    public Task<ProbeResult<CpuReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("CPU report", ct =>
        {
            using var cim = new CimQuery(ct);
            var cpus = cim.Query(CimQuery.Cimv2,
                "SELECT Name, Manufacturer, Architecture, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, CurrentClockSpeed, " +
                "L2CacheSize, L3CacheSize, SocketDesignation, VirtualizationFirmwareEnabled FROM Win32_Processor");
            if (cpus.Count == 0)
            {
                return ProbeResult<CpuReport>.Unavailable("Windows reported no processors.");
            }

            var perf = cim.TryQuery(CimQuery.Cimv2,
                "SELECT Name, PercentProcessorTime, PercentProcessorPerformance FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name = '_Total'")
                .FirstOrDefault();
            var cs = cim.TryQuery(CimQuery.Cimv2, "SELECT HypervisorPresent FROM Win32_ComputerSystem").FirstOrDefault();
            return ProbeResult<CpuReport>.Ok(new CpuReport(CpuMapper.Map(cpus, perf, cs.Bool("HypervisorPresent"))));
        }, cancellationToken);
}

[SupportedOSPlatform("windows6.0.6000")]
internal sealed class GpuProbe : IGpuProbe
{
    public Task<ProbeResult<GpuReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("GPU report", ct =>
        {
            using var cim = new CimQuery(ct);
            var controllers = cim.Query(CimQuery.Cimv2,
                "SELECT Name, AdapterCompatibility, DriverVersion, DriverDate, AdapterRAM, CurrentHorizontalResolution, " +
                "CurrentVerticalResolution, CurrentRefreshRate, Status, PNPDeviceID FROM Win32_VideoController");
            if (controllers.Count == 0)
            {
                return ProbeResult<GpuReport>.Unavailable("Windows reported no display adapters.");
            }

            var engines = cim.TryQuery(CimQuery.Cimv2,
                "SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine")
                .Select(r => (r.Str("Name"), r.Double("UtilizationPercentage")));
            var load = GpuMapper.OverallLoad(GpuMapper.LoadByAdapter(engines));

            int? resets;
            try
            {
                resets = EventLogCounter.Count("System", EventLogCounter.DriverResetQuery(TimeSpan.FromDays(30)), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                resets = null;
            }

            return ProbeResult<GpuReport>.Ok(new GpuReport(GpuMapper.Map(controllers, ReadRegistry, load, resets)));
        }, cancellationToken);

    /// <summary>Follows Enum\&lt;PNPDeviceID&gt;\Driver to the adapter's Control\Class key and reads the memory size values.</summary>
    internal static GpuRegistryInfo? ReadRegistry(string? pnpDeviceId)
    {
        if (string.IsNullOrEmpty(pnpDeviceId))
        {
            return null;
        }

        try
        {
            using var enumKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + pnpDeviceId);
            if (enumKey?.GetValue("Driver") is not string driver || driver.Length == 0)
            {
                return null;
            }

            using var classKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driver);
            return classKey is null
                ? null
                : new GpuRegistryInfo(classKey.GetValue("HardwareInformation.qwMemorySize"), classKey.GetValue("HardwareInformation.MemorySize"));
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

[SupportedOSPlatform("windows")]
internal sealed class MemoryProbe : IMemoryProbe
{
    public Task<ProbeResult<MemoryReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Memory report", ct =>
        {
            using var cim = new CimQuery(ct);
            var modules = cim.TryQuery(CimQuery.Cimv2,
                "SELECT DeviceLocator, BankLabel, Manufacturer, PartNumber, SerialNumber, Capacity, Speed, ConfiguredClockSpeed, " +
                "SMBIOSMemoryType, MemoryType, FormFactor FROM Win32_PhysicalMemory");
            var arrays = cim.TryQuery(CimQuery.Cimv2, "SELECT MemoryDevices, Use FROM Win32_PhysicalMemoryArray");
            var os = cim.Query(CimQuery.Cimv2, "SELECT FreePhysicalMemory, TotalVisibleMemorySize FROM Win32_OperatingSystem").FirstOrDefault();
            var report = MemoryMapper.Map(modules, arrays, os);
            return report.TotalBytes > 0
                ? ProbeResult<MemoryReport>.Ok(report)
                : ProbeResult<MemoryReport>.Unavailable("Windows reported no memory information.");
        }, cancellationToken);
}

[SupportedOSPlatform("windows")]
internal sealed class DiskProbe : IDiskProbe
{
    public Task<ProbeResult<DiskReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Disk inventory", ct => ProbeResult<DiskReport>.Ok(new DiskReport(Read(ct))), cancellationToken);

    internal static IReadOnlyList<DiskInfo> Read(CancellationToken ct)
    {
        using var cim = new CimQuery(ct);
        var disks = cim.Query(CimQuery.Storage,
            "SELECT Number, Model, FriendlyName, SerialNumber, FirmwareVersion, Size, BusType, PartitionStyle, IsSystem, IsBoot, " +
            "IsOffline, IsReadOnly, HealthStatus FROM MSFT_Disk");
        var physical = cim.TryQuery(CimQuery.Storage,
            "SELECT DeviceId, FriendlyName, Model, SerialNumber, FirmwareVersion, Size, BusType, MediaType, HealthStatus FROM MSFT_PhysicalDisk");
        var partitions = cim.TryQuery(CimQuery.Storage, "SELECT DiskNumber, PartitionNumber, DriveLetter, AccessPaths, Size FROM MSFT_Partition");
        var volumes = cim.TryQuery(CimQuery.Storage,
            "SELECT DriveLetter, Path, FileSystemLabel, FileSystem, Size, SizeRemaining, HealthStatus FROM MSFT_Volume");
        return DiskMapper.Map(disks, physical, partitions, volumes);
    }
}
