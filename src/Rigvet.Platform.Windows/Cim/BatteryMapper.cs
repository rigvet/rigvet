using System.Text;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Cim;

/// <summary>Battery data read through <c>IOCTL_BATTERY_QUERY_INFORMATION</c> (works without admin).</summary>
internal sealed record BatteryIoctlInfo(
    string? InstanceId,
    string? DeviceName,
    string? Manufacturer,
    string? SerialNumber,
    string? Chemistry,
    long? DesignCapacityMWh,
    long? FullChargeCapacityMWh,
    int? CycleCount,
    uint? PowerState,
    long? RemainingCapacityMWh);

/// <summary>Joins <c>Win32_Battery</c>, the <c>root\wmi</c> battery classes and the battery IOCTL into <see cref="BatteryInfo"/>s.</summary>
internal static class BatteryMapper
{
    private const long UnknownCapacity = 0xFFFFFFFF;

    /// <summary>Battery IOCTL power-state flags.</summary>
    private const uint PowerOnLine = 0x1;
    private const uint Charging = 0x4;

    public static IReadOnlyList<BatteryInfo> Map(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> win32Battery,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> staticData,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> fullCharged,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> cycleCount,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> status,
        IReadOnlyList<BatteryIoctlInfo> ioctl)
    {
        // Every root\wmi battery class and the IOCTL are keyed by the ACPI instance (InstanceName = "<instance id>_0").
        var keys = new List<string>();
        void AddKey(string? key)
        {
            if (key is not null && !keys.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                keys.Add(key);
            }
        }

        foreach (var set in new[] { staticData, fullCharged, cycleCount, status })
        {
            foreach (var row in set)
            {
                AddKey(NormalizeInstance(row.Str("InstanceName")));
            }
        }

        foreach (var info in ioctl)
        {
            AddKey(NormalizeInstance(info.InstanceId));
        }

        var count = Math.Max(keys.Count, win32Battery.Count);
        var result = new List<BatteryInfo>(count);
        for (var i = 0; i < count; i++)
        {
            var key = i < keys.Count ? keys[i] : null;
            var w32 = i < win32Battery.Count ? win32Battery[i] : null;
            var sd = Find(staticData, key);
            var fc = Find(fullCharged, key);
            var cc = Find(cycleCount, key);
            var st = Find(status, key);
            var io = key is null ? (i < ioctl.Count && keys.Count == 0 ? ioctl[i] : null)
                : ioctl.FirstOrDefault(x => string.Equals(NormalizeInstance(x.InstanceId), key, StringComparison.OrdinalIgnoreCase));

            var design = Capacity(sd.Long("DesignedCapacity")) ?? Capacity(io?.DesignCapacityMWh);
            var full = Capacity(fc.Long("FullChargedCapacity")) ?? Capacity(io?.FullChargeCapacityMWh);
            var remaining = Capacity(st.Long("RemainingCapacity")) ?? Capacity(io?.RemainingCapacityMWh);

            int? charge = w32.Int("EstimatedChargeRemaining") is { } pct and >= 0 and <= 100 ? pct
                : full is > 0 && remaining is >= 0 ? (int)Math.Clamp(Math.Round(remaining.Value * 100.0 / full.Value), 0, 100)
                : null;

            var w32Status = w32.Int("BatteryStatus");
            bool? isCharging = st.Bool("Charging")
                ?? (io?.PowerState is { } ps ? (ps & Charging) != 0 : (bool?)null)
                ?? (w32Status is { } s1 ? s1 is >= 6 and <= 9 : (bool?)null);
            bool? onAc = st.Bool("PowerOnline")
                ?? (io?.PowerState is { } ps2 ? (ps2 & PowerOnLine) != 0 : (bool?)null)
                ?? (w32Status switch { 1 => false, 2 or (>= 6 and <= 9) => true, _ => (bool?)null });

            var name = io?.DeviceName ?? sd.Str("DeviceName") ?? w32.Str("Name") ?? $"Battery {i + 1}";

            result.Add(new BatteryInfo(
                Name: name,
                Manufacturer: sd.Str("ManufactureName") ?? io?.Manufacturer,
                SerialNumber: sd.Str("SerialNumber") ?? io?.SerialNumber,
                Chemistry: ChemistryFromCode(sd.Long("Chemistry")) ?? ChemistryName(io?.Chemistry) ?? Win32Chemistry(w32.Int("Chemistry")),
                DesignCapacityMWh: design,
                FullChargeCapacityMWh: full,
                CycleCount: cc.Int("CycleCount") ?? io?.CycleCount,
                ChargePercent: charge,
                IsCharging: isCharging,
                IsOnAcPower: onAc));
        }

        return result;
    }

    /// <summary>"ACPI\PNP0C0A\1_0" and "acpi\pnp0c0a\1" both become "ACPI\PNP0C0A\1".</summary>
    internal static string? NormalizeInstance(string? instance)
    {
        if (string.IsNullOrWhiteSpace(instance))
        {
            return null;
        }

        var s = instance.Trim().ToUpperInvariant();
        var us = s.LastIndexOf('_');
        if (us > 0 && us < s.Length - 1 && s[(us + 1)..].All(char.IsAsciiDigit) && s.LastIndexOf('\\') < us)
        {
            s = s[..us];
        }

        return s;
    }

    private static IReadOnlyDictionary<string, object?>? Find(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, string? key)
    {
        if (key is null)
        {
            return null;
        }

        return rows.FirstOrDefault(r => string.Equals(NormalizeInstance(r.Str("InstanceName")), key, StringComparison.OrdinalIgnoreCase));
    }

    private static long? Capacity(long? value) => value is > 0 and < UnknownCapacity ? value : null;

    /// <summary><c>BatteryStaticData.Chemistry</c> packs four ASCII characters little-endian (e.g. "LION").</summary>
    internal static string? ChemistryFromCode(long? code)
    {
        if (code is null or 0)
        {
            return null;
        }

        var bytes = BitConverter.GetBytes((uint)code.Value);
        return ChemistryName(Encoding.ASCII.GetString(bytes));
    }

    internal static string? ChemistryName(string? raw)
    {
        var s = raw?.Replace("\0", string.Empty, StringComparison.Ordinal).Trim();
        if (string.IsNullOrEmpty(s) || s.Any(c => c < 0x20 || c > 0x7E))
        {
            return null;
        }

        return s.ToUpperInvariant() switch
        {
            "LION" or "LI-I" or "LI-ION" or "LIION" => "Li-ion",
            "LIP" or "LIPO" or "LIPOLY" or "LI-P" => "Li-polymer",
            "PBAC" => "Lead acid",
            "NICD" => "NiCd",
            "NIMH" => "NiMH",
            "NIZN" => "NiZn",
            "RAM" => "Rechargeable alkaline-manganese",
            _ => s,
        };
    }

    /// <summary><c>Win32_Battery.Chemistry</c> codes.</summary>
    internal static string? Win32Chemistry(int? code) => code switch
    {
        3 => "Lead acid",
        4 => "NiCd",
        5 => "NiMH",
        6 => "Li-ion",
        7 => "Zinc air",
        8 => "Li-polymer",
        _ => null,
    };
}
