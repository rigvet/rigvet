using System.Globalization;
using Rigvet.Core.Models;

namespace Rigvet.Core.DeviceCheck;

/// <summary>A threshold row: values at or above <see cref="From"/> get this verdict (rows are checked top-down).</summary>
public sealed record VerdictBand(double From, CheckVerdict Verdict, string Reason);

/// <summary>
/// Pure, table-driven verdict rules that turn probe reports into <see cref="DeviceCheckItem"/>s. No OS calls, no clock; every
/// threshold is a table below so it can be read and tested in one place.
/// </summary>
public static class DeviceCheckRules
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ---- Threshold tables -----------------------------------------------------------------------

    /// <summary>Battery full-charge capacity as % of design.</summary>
    public static IReadOnlyList<VerdictBand> BatteryWearBands { get; } =
    [
        new(80, CheckVerdict.Good, "BatteryWearGood"),
        new(60, CheckVerdict.Attention, "BatteryWearFair"),
        new(double.NegativeInfinity, CheckVerdict.Problem, "BatteryWearPoor"),
    ];

    /// <summary>Charge cycles (higher is worse).</summary>
    public static IReadOnlyList<VerdictBand> CycleBands { get; } =
    [
        new(1000, CheckVerdict.Problem, "CyclesVeryHigh"),
        new(500, CheckVerdict.Attention, "CyclesHigh"),
        new(double.NegativeInfinity, CheckVerdict.Good, "CyclesLow"),
    ];

    /// <summary>NVMe "percentage used" / SSD wear (higher is worse).</summary>
    public static IReadOnlyList<VerdictBand> DiskWearBands { get; } =
    [
        new(90, CheckVerdict.Problem, "WearHigh"),
        new(70, CheckVerdict.Attention, "WearMid"),
        new(double.NegativeInfinity, CheckVerdict.Good, "WearLow"),
    ];

    /// <summary>Drive temperature in °C (same bands as the Temperatures page).</summary>
    public static IReadOnlyList<VerdictBand> DriveTemperatureBands { get; } =
    [
        new(TemperatureThresholds.For(SensorKind.Drive).Hot, CheckVerdict.Problem, "TempHot"),
        new(TemperatureThresholds.For(SensorKind.Drive).Warm, CheckVerdict.Attention, "TempWarm"),
        new(double.NegativeInfinity, CheckVerdict.Good, "TempNormal"),
    ];

    /// <summary>Free space on the Windows volume in %.</summary>
    public static IReadOnlyList<VerdictBand> FreeSpaceBands { get; } =
    [
        new(10, CheckVerdict.Good, "SpaceOk"),
        new(double.NegativeInfinity, CheckVerdict.Attention, "SpaceLow"),
    ];

    /// <summary>Average clock under full load as % of base.</summary>
    public static IReadOnlyList<VerdictBand> ClockUnderLoadBands { get; } =
    [
        new(90, CheckVerdict.Good, "ClockGood"),
        new(70, CheckVerdict.Attention, "ClockThrottled"),
        new(double.NegativeInfinity, CheckVerdict.Problem, "ClockHeavy"),
    ];

    /// <summary>Hottest thermal reading under load in °C.</summary>
    public static IReadOnlyList<VerdictBand> LoadTemperatureBands { get; } =
    [
        new(95, CheckVerdict.Problem, "LoadTempHot"),
        new(85, CheckVerdict.Attention, "LoadTempWarm"),
        new(double.NegativeInfinity, CheckVerdict.Good, "LoadTempOk"),
    ];

    /// <summary>Installed memory in GB.</summary>
    public static IReadOnlyList<VerdictBand> MemorySizeBands { get; } =
    [
        new(8, CheckVerdict.Good, "RamOk"),
        new(double.NegativeInfinity, CheckVerdict.Attention, "RamSmall"),
    ];

    /// <summary>Blue screens in the look-back window.</summary>
    public static IReadOnlyList<VerdictBand> BlueScreenBands { get; } =
    [
        new(3, CheckVerdict.Problem, "ManyBlueScreens"),
        new(1, CheckVerdict.Attention, "SomeBlueScreens"),
        new(double.NegativeInfinity, CheckVerdict.Good, "NoBlueScreens"),
    ];

    public static IReadOnlyList<VerdictBand> ShutdownBands { get; } =
    [
        new(1, CheckVerdict.Attention, "SomeShutdowns"),
        new(double.NegativeInfinity, CheckVerdict.Good, "NoShutdowns"),
    ];

    /// <summary>Enabled startup programs.</summary>
    public static IReadOnlyList<VerdictBand> StartupBands { get; } =
    [
        new(16, CheckVerdict.Attention, "StartupHeavy"),
        new(double.NegativeInfinity, CheckVerdict.Good, "StartupOk"),
    ];

    /// <summary>
    /// Typical sequential read (SEQ1M Q8T1) per drive kind, in MB/s. A rough guide only: Good from the first value,
    /// Attention from the second, Problem below.
    /// </summary>
    public static IReadOnlyDictionary<string, (double Good, double Attention)> SpeedExpectations { get; } =
        new Dictionary<string, (double, double)>(StringComparer.Ordinal)
        {
            ["NVMe"] = (1500, 300),
            ["SATA SSD"] = (400, 150),
            ["HDD"] = (80, 30),
        };

    public static VerdictBand Rate(IReadOnlyList<VerdictBand> bands, double value)
    {
        ArgumentNullException.ThrowIfNull(bands);
        return bands.First(b => value >= b.From);
    }

    /// <summary>"NVMe", "SATA SSD", "HDD" or null when no typical speed is known (USB, SD, unknown media).</summary>
    public static string? DriveKind(DiskBusType bus, DiskMediaType media) => (bus, media) switch
    {
        (DiskBusType.Nvme, _) => "NVMe",
        (DiskBusType.Usb or DiskBusType.Sd or DiskBusType.Mmc or DiskBusType.Virtual, _) => null,
        (_, DiskMediaType.Hdd) => "HDD",
        (DiskBusType.Sata or DiskBusType.Sas or DiskBusType.Raid or DiskBusType.Scsi, DiskMediaType.Ssd) => "SATA SSD",
        _ => null,
    };

    public static (CheckVerdict Verdict, string Reason) RateSequentialRead(string? driveKind, double mbps)
    {
        if (driveKind is null || !SpeedExpectations.TryGetValue(driveKind, out var e))
        {
            return (CheckVerdict.Info, "SpeedInfo");
        }

        return mbps >= e.Good ? (CheckVerdict.Good, "SpeedGood")
            : mbps >= e.Attention ? (CheckVerdict.Attention, "SpeedSlow")
            : (CheckVerdict.Problem, "SpeedVerySlow");
    }

    // ---- Item factory ---------------------------------------------------------------------------

    public static DeviceCheckItem Item(string id, CheckCategory category, string? subject, string value, CheckVerdict verdict,
        string reason, params object[] args) =>
        new(id, category, subject, DeviceCheckText.Name(id), value, verdict, DeviceCheckText.Explain(reason, args))
        {
            ReasonKey = reason,
            ReasonArgs = args,
        };

    private static DeviceCheckItem Banded(string id, CheckCategory category, string? subject, string value,
        IReadOnlyList<VerdictBand> bands, double measured, params object[] args)
    {
        var band = Rate(bands, measured);
        return Item(id, category, subject, value, band.Verdict, band.Reason, args);
    }

    /// <summary>The item for a probe that returned no data: needs elevation, or not available (with the probe's message).</summary>
    public static DeviceCheckItem FromStatus(string id, CheckCategory category, ProbeStatus status, string? message, string? subject = null) =>
        status switch
        {
            ProbeStatus.NeedsElevation => Item(id, category, subject, "-", CheckVerdict.NeedsElevation, "NeedsAdmin"),
            ProbeStatus.Error => Item(id, category, subject, "-", CheckVerdict.NotAvailable, "ProbeFailed", Short(message) ?? "error"),
            _ => Item(id, category, subject, "-", CheckVerdict.NotAvailable, "NotReported"),
        };

    public static IReadOnlyList<DeviceCheckItem> FromStatus<T>(ProbeResult<T> result, CheckCategory category, params string[] ids)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(result);
        return [.. ids.Select(id => FromStatus(id, category, result.Status, result.Message))];
    }

    private static string? Short(string? message) =>
        string.IsNullOrWhiteSpace(message) ? null : message.Length > 160 ? message[..157].TrimEnd() + "..." : message.Trim();

    // ---- Overview and security ------------------------------------------------------------------

    private static readonly string[] PlaceholderSerials =
    [
        "to be filled by o.e.m.", "default string", "system serial number", "not specified", "none", "n/a", "0", "00000000", "123456789", "chassis serial number",
    ];

    public static bool IsPlaceholderSerial(string? serial) =>
        string.IsNullOrWhiteSpace(serial) || PlaceholderSerials.Contains(serial.Trim().ToLowerInvariant());

    public static IReadOnlyList<DeviceCheckItem> Identity(SystemIdentityReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var items = new List<DeviceCheckItem>();
        var model = Join(" ", r.Manufacturer, r.Model);
        if (r.Family is { } family && (model is null || !model.Contains(family, StringComparison.OrdinalIgnoreCase)))
        {
            model = Join(", ", model, family);
        }

        model = Join(", ", model, r.ChassisType);
        items.Add(model is null
            ? Item("Model", CheckCategory.Overview, null, "-", CheckVerdict.NotAvailable, "NotReported")
            : Item("Model", CheckCategory.Overview, null, model, CheckVerdict.Info, "ModelInfo"));

        items.Add(IsPlaceholderSerial(r.SerialNumber)
            ? Item("SerialNumber", CheckCategory.Overview, null, r.SerialNumber?.Trim() is { Length: > 0 } s ? s : "-", CheckVerdict.Attention, "SerialMissing") with { Sensitive = true }
            : Item("SerialNumber", CheckCategory.Overview, null, r.SerialNumber!.Trim(), CheckVerdict.Info, "SerialInfo") with { Sensitive = true });

        var firmware = Join(" ", r.BiosVendor, r.BiosVersion);
        items.Add(firmware is null
            ? Item("Firmware", CheckCategory.Overview, null, "-", CheckVerdict.NotAvailable, "NotReported")
            : Item("Firmware", CheckCategory.Overview, null, firmware, CheckVerdict.Info, "FirmwareInfo",
                r.BiosDate is { } d ? d.ToString("yyyy-MM-dd", Inv) : "-"));

        var os = Join(" ", r.OsName, r.OsDisplayVersion);
        if (os is not null)
        {
            os = Join(", ", os, r.OsVersion is null ? null : "build " + r.OsVersion, r.OsArchitecture);
        }

        items.Add(os is null
            ? Item("Os", CheckCategory.Overview, null, "-", CheckVerdict.NotAvailable, "NotReported")
            : Item("Os", CheckCategory.Overview, null, os, CheckVerdict.Info, "OsInfo"));

        items.Add(r.Activation switch
        {
            WindowsActivation.Licensed => Item("Activation", CheckCategory.Overview, null, "Licensed", CheckVerdict.Good, "ActivationOk"),
            WindowsActivation.GracePeriod => Item("Activation", CheckCategory.Overview, null, "Grace period", CheckVerdict.Attention, "ActivationGrace"),
            WindowsActivation.Unlicensed or WindowsActivation.Notification =>
                Item("Activation", CheckCategory.Overview, null, r.Activation == WindowsActivation.Notification ? "Notification" : "Unlicensed",
                    CheckVerdict.Attention, "ActivationNone"),
            _ => Item("Activation", CheckCategory.Overview, null, "-", CheckVerdict.NotAvailable, "NotReported"),
        });
        return items;
    }

    public static IReadOnlyList<DeviceCheckItem> Security(SecurityReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var tpm = (r.Tpm, r.TpmVersion) switch
        {
            (TpmPresence.Present, { } v) when v.StartsWith('2') => Item("Tpm", CheckCategory.Security, null, v, CheckVerdict.Good, "TpmOk", v),
            (TpmPresence.Present, { } v) => Item("Tpm", CheckCategory.Security, null, v, CheckVerdict.Attention, "TpmOld", v),
            (TpmPresence.Present, null) => Item("Tpm", CheckCategory.Security, null, "Present", CheckVerdict.Info, "NotReported"),
            (TpmPresence.NotFound, _) => Item("Tpm", CheckCategory.Security, null, "-", CheckVerdict.Attention, "TpmNone"),
            _ => Item("Tpm", CheckCategory.Security, null, "-", CheckVerdict.NotAvailable, "NotReported"),
        };
        var secureBoot = (r.Firmware, r.SecureBootEnabled) switch
        {
            (_, true) => Item("SecureBoot", CheckCategory.Security, null, "On", CheckVerdict.Good, "SecureBootOn"),
            (FirmwareKind.LegacyBios, _) => Item("SecureBoot", CheckCategory.Security, null, "Legacy BIOS", CheckVerdict.Attention, "LegacyBios"),
            (_, false) => Item("SecureBoot", CheckCategory.Security, null, "Off", CheckVerdict.Attention, "SecureBootOff"),
            _ => Item("SecureBoot", CheckCategory.Security, null, "-", CheckVerdict.NotAvailable, "NotReported"),
        };
        return [tpm, secureBoot];
    }

    // ---- Specs and components -------------------------------------------------------------------

    public static IReadOnlyList<DeviceCheckItem> Cpu(CpuReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return [.. r.Processors.Select(p =>
        {
            var cores = p.PhysicalCores is { } c ? (p.LogicalProcessors is { } t && t != c ? $"{c} cores / {t} threads" : $"{c} cores") : null;
            var clock = p.BaseClockMHz is { } mhz ? (mhz / 1000.0).ToString("0.0#", Inv) + " GHz base" : null;
            return Item("SpecsCpu", CheckCategory.Overview, null, Join(", ", p.Name.Trim(), cores, clock)!, CheckVerdict.Info, "SpecsInfo");
        })];
    }

    public static IReadOnlyList<DeviceCheckItem> Memory(MemoryReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var items = new List<DeviceCheckItem>();
        var installed = r.Modules.Count > 0 ? r.Modules.Sum(m => m.CapacityBytes) : r.TotalBytes;
        var gb = (int)Math.Round(installed / (1024.0 * 1024 * 1024));
        var type = r.Modules.Select(m => m.MemoryType).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        var speed = r.Modules.Select(m => m.ConfiguredSpeedMTs ?? m.SpeedMTs).Where(s => s is > 0).Min();
        var rated = r.Modules.Select(m => m.SpeedMTs).Where(s => s is > 0).Min();
        var slots = r.SlotsTotal is { } total and > 0 && r.Modules.Count > 0 ? $"{r.Modules.Count} of {total} slots used" : null;
        items.Add(Item("SpecsMemory", CheckCategory.Overview, null,
            Join(", ", Join(" ", gb + " GB", type), speed is { } s ? s + " MT/s" : null, slots)!, CheckVerdict.Info, "SpecsInfo"));

        items.Add(Banded("MemorySize", CheckCategory.Memory, null, gb + " GB", MemorySizeBands, gb, gb));

        if (r.Modules.Count == 0)
        {
            items.Add(Item("MemoryChannels", CheckCategory.Memory, null, "-", CheckVerdict.NotAvailable, "NotReported"));
        }
        else
        {
            var value = string.Join(" + ", r.Modules.Select(m => Bytes(m.CapacityBytes)))
                + (r.SlotsTotal is { } t and > 0 ? $" ({r.Modules.Count}/{t} slots)" : string.Empty);
            items.Add(r.Modules.Count >= 2
                ? Item("MemoryChannels", CheckCategory.Memory, null, value, CheckVerdict.Good, "DualChannel", r.Modules.Count)
                : r.SlotsTotal is > 1
                    ? Item("MemoryChannels", CheckCategory.Memory, null, value, CheckVerdict.Attention, "SingleChannelFreeSlot")
                    : Item("MemoryChannels", CheckCategory.Memory, null, value, CheckVerdict.Info, "SingleModule"));
        }

        if (speed is { } running)
        {
            items.Add(rated is { } r2 && running < r2
                ? Item("MemorySpeed", CheckCategory.Memory, null, running + " MT/s", CheckVerdict.Attention, "RamBelowRated", running, r2)
                : Item("MemorySpeed", CheckCategory.Memory, null, running + " MT/s", CheckVerdict.Info, "RamSpeed", running));
        }

        return items;
    }

    public static IReadOnlyList<DeviceCheckItem> Gpu(GpuReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var items = new List<DeviceCheckItem>
        {
            Item("SpecsGpu", CheckCategory.Overview, null,
                string.Join("; ", r.Adapters.Select(a => Join(" ", a.Name.Trim(), a.VramBytes is > 0 ? "(" + Bytes(a.VramBytes.Value) + ")" : null)!)),
                CheckVerdict.Info, "SpecsInfo"),
        };
        foreach (var a in r.Adapters)
        {
            var value = Join(", ", a.DriverVersion is null ? null : "driver " + a.DriverVersion,
                a.DriverDate is { } d ? d.ToString("yyyy-MM-dd", Inv) : null) ?? "-";
            items.Add(a.DriverResetsLast30Days is > 0
                ? Item("Gpu", CheckCategory.Graphics, a.Name.Trim(), value, CheckVerdict.Attention, "GpuResets", a.DriverResetsLast30Days.Value)
                : Item("Gpu", CheckCategory.Graphics, a.Name.Trim(), value, CheckVerdict.Info,
                    a.DriverResetsLast30Days is null ? "NotReported" : "GpuInfo"));
        }

        return items;
    }

    public static IReadOnlyList<DeviceCheckItem> Displays(DisplayReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var items = new List<DeviceCheckItem>();
        var specs = new List<string>();
        foreach (var d in r.Displays)
        {
            var res = d.Width is { } w && d.Height is { } h ? $"{w} x {h}" : null;
            var size = d.DiagonalInches is { } inches ? inches.ToString("0.0", Inv) + " in" : null;
            var hz = d.RefreshRateHz is { } rate ? Math.Round(rate).ToString(Inv) + " Hz" : null;
            var value = Join(", ", res, size, hz, d.Connection == DisplayConnection.Internal ? "built-in" : null) ?? "-";
            specs.Add(value);
            var subject = d.Name ?? d.Manufacturer ?? d.DeviceName;
            items.Add(Item("Display", CheckCategory.Displays, subject, value, CheckVerdict.Info, "DisplayInfo"));
        }

        if (specs.Count > 0)
        {
            items.Insert(0, Item("SpecsDisplay", CheckCategory.Overview, null, string.Join("; ", specs), CheckVerdict.Info, "SpecsInfo"));
        }

        return items;
    }

    // ---- Battery --------------------------------------------------------------------------------

    public static IReadOnlyList<DeviceCheckItem> Battery(ProbeResult<BatteryReport> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Status == ProbeStatus.Unavailable || result.Data is { Batteries.Count: 0 })
        {
            return [Item("BatteryWear", CheckCategory.Battery, null, "-", CheckVerdict.Info, "NoBattery")];
        }

        if (!result.IsOk)
        {
            return FromStatus(result, CheckCategory.Battery, "BatteryWear");
        }

        var items = new List<DeviceCheckItem>();
        var many = result.Data!.Batteries.Count > 1;
        foreach (var b in result.Data.Batteries)
        {
            var subject = many ? b.Name : null;
            if (b.HealthPercent is { } health)
            {
                var value = $"{health.ToString("0.#", Inv)} % ({b.FullChargeCapacityMWh!.Value.ToString("N0", Inv)} of {b.DesignCapacityMWh!.Value.ToString("N0", Inv)} mWh)";
                items.Add(Banded("BatteryWear", CheckCategory.Battery, subject, value, BatteryWearBands, health, Math.Round(health, 1)));
            }
            else
            {
                items.Add(Item("BatteryWear", CheckCategory.Battery, subject, "-", CheckVerdict.NotAvailable, "NotReported"));
            }

            items.Add(b.CycleCount is { } cycles
                ? Banded("BatteryCycles", CheckCategory.Battery, subject, cycles.ToString("N0", Inv), CycleBands, cycles, cycles)
                : Item("BatteryCycles", CheckCategory.Battery, subject, "-", CheckVerdict.NotAvailable, "NotReported"));

            var power = Join(", ",
                b.ChargePercent is { } pct ? pct + " %" : null,
                b.IsOnAcPower switch { true => "AC", false => "battery", null => null },
                b.IsCharging == true ? "charging" : null) ?? "-";
            items.Add(Item("BatteryPower", CheckCategory.Battery, subject, power, CheckVerdict.Info, "PowerInfo"));
        }

        return items;
    }

    /// <summary>Capacity trend over the recorded history; Attention when it loses 15 or more points per year.</summary>
    public static DeviceCheckItem BatteryTrend(BatteryHistoryReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var points = r.CapacityHistory.Where(p => p.HealthPercent is > 0).OrderBy(p => p.Start).ToList();
        if (points.Count < 2 || (points[^1].End - points[0].Start).TotalDays < 30)
        {
            return Item("BatteryTrend", CheckCategory.Battery, null, "-", CheckVerdict.NotAvailable, "TrendNoData");
        }

        var first = Math.Round(points[0].HealthPercent!.Value, 0);
        var last = Math.Round(points[^1].HealthPercent!.Value, 0);
        var days = (int)Math.Round((points[^1].End - points[0].Start).TotalDays);
        var perYear = (first - last) / days * 365;
        var value = $"{first.ToString(Inv)} % -> {last.ToString(Inv)} %";
        return perYear >= 15
            ? Item("BatteryTrend", CheckCategory.Battery, null, value, CheckVerdict.Attention, "TrendFast", first, last, days)
            : Item("BatteryTrend", CheckCategory.Battery, null, value, CheckVerdict.Info, "TrendInfo", first, last, days);
    }

    // ---- Storage --------------------------------------------------------------------------------

    /// <summary>Specs line, health, wear, usage and temperature per drive, plus free space on the Windows volume.</summary>
    public static IReadOnlyList<DeviceCheckItem> Storage(ProbeResult<DiskReport> disks, ProbeResult<SmartReport> smart, string? systemDriveLetter)
    {
        ArgumentNullException.ThrowIfNull(disks);
        ArgumentNullException.ThrowIfNull(smart);
        var items = new List<DeviceCheckItem>();
        var diskList = disks.Data?.Disks ?? [];
        var fixedDisks = diskList.Where(d => !d.IsRemovable && d.BusType is not DiskBusType.Usb and not DiskBusType.Sd and not DiskBusType.Virtual).ToList();
        if (fixedDisks.Count > 0)
        {
            items.Add(Item("SpecsStorage", CheckCategory.Overview, null,
                string.Join("; ", fixedDisks.Select(d => $"{d.Model.Trim()} ({Join(" ", BusLabel(d.BusType), MediaLabel(d.MediaType))}, {DecimalBytes(d.SizeBytes)})")),
                CheckVerdict.Info, "SpecsInfo"));
        }
        else if (!disks.IsOk)
        {
            items.Add(FromStatus("SpecsStorage", CheckCategory.Overview, disks.Status, disks.Message));
        }

        if (smart.IsOk)
        {
            foreach (var h in smart.Data!.Disks)
            {
                var disk = diskList.FirstOrDefault(d => d.Number == h.DiskNumber);
                if (disk is { IsRemovable: true })
                {
                    continue;
                }

                items.AddRange(Drive(h));
            }
        }
        else
        {
            items.Add(FromStatus("DiskHealth", CheckCategory.Storage, smart.Status, smart.Message));
        }

        var system = diskList.SelectMany(d => d.Volumes)
            .FirstOrDefault(v => systemDriveLetter is not null && string.Equals(v.DriveLetter?.Trim().TrimEnd(':', '\\'), systemDriveLetter, StringComparison.OrdinalIgnoreCase));
        if (system is { SizeBytes: > 0, FreeBytes: { } free })
        {
            var pct = Math.Round(free * 100.0 / system.SizeBytes.Value, 0);
            items.Add(Banded("FreeSpace", CheckCategory.Storage, systemDriveLetter + ":", $"{DecimalBytes(free)} of {DecimalBytes(system.SizeBytes.Value)}",
                FreeSpaceBands, pct, pct));
        }

        return items;
    }

    public static IReadOnlyList<DeviceCheckItem> Drive(SmartDiskHealth h)
    {
        ArgumentNullException.ThrowIfNull(h);
        var subject = h.Model.Trim();
        var items = new List<DeviceCheckItem>();
        var errors = (h.ReallocatedSectors ?? 0) + (h.PendingSectors ?? 0) + (h.MediaErrors ?? 0);
        items.Add(h.Verdict switch
        {
            HealthVerdict.Failing => Item("DiskHealth", CheckCategory.Storage, subject, "Failing", CheckVerdict.Problem, "DiskFailing"),
            HealthVerdict.Warning => Item("DiskHealth", CheckCategory.Storage, subject, "Warning", CheckVerdict.Attention, "DiskWarning"),
            HealthVerdict.Healthy when errors > 0 =>
                Item("DiskHealth", CheckCategory.Storage, subject, errors.ToString("N0", Inv), CheckVerdict.Attention, "DiskErrors", errors),
            HealthVerdict.Healthy => Item("DiskHealth", CheckCategory.Storage, subject, "Healthy", CheckVerdict.Good, "DiskHealthy"),
            HealthVerdict.NotAvailableThroughAdapter => Item("DiskHealth", CheckCategory.Storage, subject, "-", CheckVerdict.NotAvailable, "DiskAdapter"),
            _ => Item("DiskHealth", CheckCategory.Storage, subject, "-", CheckVerdict.NotAvailable, "DiskHealthUnknown"),
        });

        if (h.PercentageUsed is { } used)
        {
            items.Add(Banded("DiskWear", CheckCategory.Storage, subject, used + " %", DiskWearBands, used, used));
        }

        var usage = Join(", ",
            h.PowerOnHours is { } hours ? hours.ToString("N0", Inv) + " h" : null,
            h.PowerCycles is { } cycles ? cycles.ToString("N0", Inv) + " power cycles" : null,
            h.DataWrittenBytes is { } written ? DecimalBytes(written) + " written" : null);
        if (usage is not null)
        {
            items.Add(Item("DiskUsage", CheckCategory.Storage, subject, usage, CheckVerdict.Info, "UsageInfo"));
        }

        if (h.TemperatureCelsius is { } t && TemperatureThresholds.IsPlausible(t))
        {
            items.Add(Banded("DiskTemperature", CheckCategory.Storage, subject, t + " °C", DriveTemperatureBands, t, t));
        }

        return items;
    }

    public static IReadOnlyList<DeviceCheckItem> DiskSpeed(DiskSpeedResult r, string? driveKind)
    {
        ArgumentNullException.ThrowIfNull(r);
        var subject = r.Volume + (r.DiskModel is null ? string.Empty : " " + r.DiskModel);
        var items = new List<DeviceCheckItem>();
        if (r.SequentialReadMBps is { } seq)
        {
            var (verdict, reason) = RateSequentialRead(driveKind, seq);
            var rounded = Math.Round(seq, 0);
            items.Add(Item("DiskSpeed", CheckCategory.Storage, subject,
                $"read {Mbps(r.SequentialReadMBps)}, write {Mbps(r.SequentialWriteMBps)} (SEQ1M Q8T1)", verdict, reason,
                reason == "SpeedInfo" ? [rounded] : [rounded, driveKind!]));
        }

        if (r.RandomReadMBps is not null || r.RandomWriteMBps is not null)
        {
            items.Add(Item("DiskSpeedRandom", CheckCategory.Storage, subject,
                $"read {Mbps(r.RandomReadMBps)}, write {Mbps(r.RandomWriteMBps)} (RND4K Q1T1)", CheckVerdict.Info, "RandomInfo"));
        }

        return items;

        static string Mbps(double? v) => v is { } x ? x.ToString(x >= 100 ? "N0" : "0.0", Inv) + " MB/s" : "-";
    }

    // ---- Processor load test --------------------------------------------------------------------

    public static IReadOnlyList<DeviceCheckItem> CpuLoad(CpuLoadResult r, IReadOnlyList<SensorGap>? temperatureGaps = null)
    {
        ArgumentNullException.ThrowIfNull(r);
        var items = new List<DeviceCheckItem>();
        var seconds = Math.Round(r.DurationSeconds).ToString(Inv) + " s";
        if (r.AveragePerformancePercent is { } perf)
        {
            var avg = Math.Round(perf, 0);
            var value = $"{avg.ToString(Inv)} % of base" + (r.MinimumPerformancePercent is { } min ? $" (min {Math.Round(min).ToString(Inv)} %)" : string.Empty)
                + (r.BaseClockMHz is { } b ? $", base {(b / 1000.0).ToString("0.0#", Inv)} GHz" : string.Empty) + ", " + seconds;
            items.Add(Banded("CpuClock", CheckCategory.Processor, null, value, ClockUnderLoadBands, avg, avg));
        }
        else
        {
            items.Add(Item("CpuClock", CheckCategory.Processor, null, "-", CheckVerdict.NotAvailable, "ClockUnknown"));
        }

        if (r.MaxTemperatureCelsius is { } max)
        {
            var rounded = Math.Round(max, 0);
            var value = $"{rounded.ToString(Inv)} °C max" + (r.IdleTemperatureCelsius is { } idle ? $", {Math.Round(idle).ToString(Inv)} °C idle" : string.Empty);
            items.Add(Banded("CpuTemperature", CheckCategory.Processor, null, value, LoadTemperatureBands, rounded, rounded));
        }
        else
        {
            var elevation = temperatureGaps?.Any(g => g.Kind is SensorKind.ThermalZone or SensorKind.Cpu && g.Reason == SensorGapReason.NeedsElevation) == true;
            items.Add(elevation
                ? Item("CpuTemperature", CheckCategory.Processor, null, "-", CheckVerdict.NeedsElevation, "NeedsAdmin")
                : Item("CpuTemperature", CheckCategory.Processor, null, "-", CheckVerdict.NotAvailable, "TempUnavailable"));
        }

        return items;
    }

    public static DeviceCheckItem CpuLoadSkippedOnBattery() =>
        Item("CpuClock", CheckCategory.Processor, null, "-", CheckVerdict.Info, "LoadSkippedBattery");

    /// <summary>True when a battery is discharging below 20 %: the load test would drain it.</summary>
    public static bool ShouldSkipLoadTest(BatteryReport? battery) =>
        battery?.Batteries.Any(b => b.IsOnAcPower == false && b.ChargePercent is < 20) == true;

    // ---- Connectivity and stability -------------------------------------------------------------

    public static DeviceCheckItem Wifi(ProbeResult<WifiReport> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Status == ProbeStatus.Unavailable)
        {
            return Item("Wifi", CheckCategory.Connectivity, null, "-", CheckVerdict.NotAvailable, "NoWifi");
        }

        if (!result.IsOk)
        {
            return FromStatus("Wifi", CheckCategory.Connectivity, result.Status, result.Message);
        }

        var r = result.Data!;
        var value = Join(", ", r.AdapterName, r.Connection?.PhyType) ?? "-";
        return Item("Wifi", CheckCategory.Connectivity, null, value, CheckVerdict.Info, "WifiInfo");
    }

    public static DeviceCheckItem Usb(UsbReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var slow = r.Devices.Count(d => d.IsLinkSlowerThanDevice);
        var value = $"{r.Controllers.Count} controllers, {r.Devices.Count} devices";
        return slow > 0
            ? Item("Usb", CheckCategory.Connectivity, null, value, CheckVerdict.Attention, "UsbSlowLink", slow)
            : Item("Usb", CheckCategory.Connectivity, null, value, CheckVerdict.Info, "UsbInfo");
    }

    public static IReadOnlyList<DeviceCheckItem> Crashes(CrashReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        int Count(params CrashKind[] kinds) => r.Groups.Where(g => kinds.Contains(g.Kind)).Sum(g => g.Count);
        var blue = Count(CrashKind.BlueScreen);
        var shutdowns = Count(CrashKind.UnexpectedShutdown);
        var apps = Count(CrashKind.AppCrash, CrashKind.AppHang);
        return
        [
            Banded("BlueScreens", CheckCategory.Stability, null, blue.ToString(Inv), BlueScreenBands, blue, r.Days, blue),
            Banded("Shutdowns", CheckCategory.Stability, null, shutdowns.ToString(Inv), ShutdownBands, shutdowns, r.Days, shutdowns),
            Item("AppCrashes", CheckCategory.Stability, null, apps.ToString(Inv), CheckVerdict.Info, "AppCrashesInfo", r.Days, apps),
        ];
    }

    public static DeviceCheckItem Startup(StartupReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var enabled = r.Entries.Count(e => e.Enabled != false);
        return Banded("Startup", CheckCategory.Stability, null, enabled.ToString(Inv), StartupBands, enabled, enabled);
    }

    // ---- Interactive checks ---------------------------------------------------------------------

    /// <summary>Checks the user does by hand with Pass / Fail / Skip.</summary>
    public static IReadOnlyList<string> ManualIds { get; } = ["DeadPixels", "Keyboard", "Speakers", "Touchpad"];

    public static DeviceCheckItem Manual(string id, ManualResult result) => result switch
    {
        ManualResult.Pass => Item(id, CheckCategory.Manual, null, "Pass", CheckVerdict.Good, "ManualPass"),
        ManualResult.Fail => Item(id, CheckCategory.Manual, null, "Fail", CheckVerdict.Problem, "ManualFail"),
        _ => Item(id, CheckCategory.Manual, null, result == ManualResult.Skip ? "Skipped" : "-", CheckVerdict.Info, "ManualSkipped"),
    };

    /// <summary>Webcam and microphone: not tested by Rigvet, listed so the buyer doesn't forget them.</summary>
    public static IReadOnlyList<DeviceCheckItem> ManualHints() =>
    [
        Item("Webcam", CheckCategory.Manual, null, "-", CheckVerdict.Info, "CheckWebcam"),
        Item("Microphone", CheckCategory.Manual, null, "-", CheckVerdict.Info, "CheckMicrophone"),
    ];

    // ---- Formatting -----------------------------------------------------------------------------

    private static string? Join(string separator, params string?[] parts)
    {
        var list = parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).ToList();
        return list.Count == 0 ? null : string.Join(separator, list);
    }

    /// <summary>Binary size with the app's labels: 16 GB means 16 GiB, as Windows shows memory.</summary>
    internal static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString(value < 10 && unit > 0 ? "0.#" : "0", Inv) + " " + units[unit];
    }

    /// <summary>Decimal size as drive makers label it (1 TB = 10^12 bytes), so it matches the listing.</summary>
    internal static string DecimalBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }

        return value.ToString(value < 10 && unit > 0 ? "0.#" : "0", Inv) + " " + units[unit];
    }

    internal static string BusLabel(DiskBusType bus) => bus switch
    {
        DiskBusType.Nvme => "NVMe",
        DiskBusType.Sata => "SATA",
        DiskBusType.Sas => "SAS",
        DiskBusType.Usb => "USB",
        DiskBusType.Sd => "SD",
        DiskBusType.Mmc => "eMMC",
        DiskBusType.Raid => "RAID",
        DiskBusType.Scsi => "SCSI",
        _ => string.Empty,
    };

    private static string? MediaLabel(DiskMediaType media) => media switch
    {
        DiskMediaType.Ssd => "SSD",
        DiskMediaType.Hdd => "HDD",
        _ => null,
    };
}
