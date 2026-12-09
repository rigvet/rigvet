using System.Collections;
using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.DeviceCheck;

/// <summary>Pure CIM/registry → model mapping for the device check's identity and security probes (tested with fixture rows).</summary>
internal static class DeviceCheckMappers
{
    /// <summary>Application id of Windows itself in <c>SoftwareLicensingProduct</c>.</summary>
    public const string WindowsApplicationId = "55c92734-d682-4d71-983e-d6ec3f16059f";

    /// <summary>Tbsi_GetDeviceInfo result when no TPM is present or it is disabled.</summary>
    public const uint TbsTpmNotFound = 0x8028400F;

    /// <summary>FIRMWARE_TYPE values from GetFirmwareType.</summary>
    public const uint FirmwareBios = 1, FirmwareUefi = 2;

    private static readonly string[] Placeholders =
    [
        "to be filled by o.e.m.", "default string", "system serial number", "system product name", "system manufacturer",
        "not specified", "not applicable", "none", "n/a", "o.e.m.", "oem", "invalid", "0", "123456789",
    ];

    public static SystemIdentityReport MapIdentity(
        IReadOnlyDictionary<string, object?>? computerSystem,
        IReadOnlyDictionary<string, object?>? product,
        IReadOnlyDictionary<string, object?>? bios,
        IReadOnlyDictionary<string, object?>? enclosure,
        IReadOnlyDictionary<string, object?>? os,
        IEnumerable<IReadOnlyDictionary<string, object?>> licensing,
        string? displayVersion,
        int? updateBuildRevision)
    {
        var manufacturer = Real(computerSystem.Str("Manufacturer")) ?? Real(product.Str("Vendor"));
        var model = Real(computerSystem.Str("Model")) ?? Real(product.Str("Name"));

        // Lenovo keeps the marketing name ("ThinkPad T14 Gen 4") in Win32_ComputerSystemProduct.Version, others in SystemFamily.
        var family = Real(computerSystem.Str("SystemFamily"));
        var productVersion = Real(product.Str("Version"));
        if (productVersion is not null && productVersion.Any(char.IsLetter) && manufacturer?.Contains("lenovo", StringComparison.OrdinalIgnoreCase) == true)
        {
            family = productVersion;
        }

        var serial = Real(product.Str("IdentifyingNumber")) ?? Real(bios.Str("SerialNumber"));
        var osVersion = os.Str("Version");
        if (osVersion is not null && updateBuildRevision is { } ubr)
        {
            osVersion += "." + ubr;
        }

        var caption = os.Str("Caption");
        if (caption?.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase) == true)
        {
            caption = caption["Microsoft ".Length..];
        }

        return new SystemIdentityReport(
            manufacturer,
            model,
            family,
            serial,
            ChassisName(FirstNumber(enclosure.Raw("ChassisTypes")), computerSystem.Int("PCSystemType")),
            Real(bios.Str("Manufacturer")),
            Real(bios.Str("SMBIOSBIOSVersion")) ?? Real(bios.Str("Version")),
            bios.Date("ReleaseDate"),
            caption,
            osVersion,
            string.IsNullOrWhiteSpace(displayVersion) ? null : displayVersion.Trim(),
            os.Str("OSArchitecture"),
            os.Date("InstallDate"),
            Activation(licensing.Select(r => r.Long("LicenseStatus"))));
    }

    /// <summary>
    /// <c>LicenseStatus</c>: 0 unlicensed, 1 licensed, 2 OOB grace, 3 OOT grace, 4 non-genuine grace, 5 notification, 6 extended grace.
    /// Several rows can match (one per installed key); the best state wins.
    /// </summary>
    public static WindowsActivation Activation(IEnumerable<long?> licenseStatuses)
    {
        var states = licenseStatuses.Where(s => s is not null).Select(s => s!.Value switch
        {
            1 => WindowsActivation.Licensed,
            2 or 3 or 4 or 6 => WindowsActivation.GracePeriod,
            5 => WindowsActivation.Notification,
            0 => WindowsActivation.Unlicensed,
            _ => WindowsActivation.Unknown,
        }).ToList();
        WindowsActivation[] preference = [WindowsActivation.Licensed, WindowsActivation.GracePeriod, WindowsActivation.Notification, WindowsActivation.Unlicensed];
        return preference.FirstOrDefault(states.Contains, WindowsActivation.Unknown);
    }

    /// <summary>SMBIOS chassis type (Win32_SystemEnclosure.ChassisTypes) to a name; falls back to PCSystemType (2 = mobile).</summary>
    public static string? ChassisName(long? chassisType, int? pcSystemType) => chassisType switch
    {
        3 => "Desktop",
        4 => "Low-profile desktop",
        5 => "Pizza box",
        6 => "Mini tower",
        7 => "Tower",
        8 => "Portable",
        9 => "Laptop",
        10 => "Notebook",
        11 => "Handheld",
        13 => "All-in-one",
        14 => "Sub-notebook",
        30 => "Tablet",
        31 => "Convertible",
        32 => "Detachable",
        35 => "Mini PC",
        36 => "Stick PC",
        _ => pcSystemType switch
        {
            2 => "Laptop",
            1 or 3 => "Desktop",
            _ => null,
        },
    };

    public static SecurityReport MapSecurity(uint? firmwareType, long? secureBootRegistryValue, uint? tbsResult, uint? tpmVersion)
    {
        var firmware = firmwareType switch
        {
            FirmwareUefi => FirmwareKind.Uefi,
            FirmwareBios => FirmwareKind.LegacyBios,
            _ => FirmwareKind.Unknown,
        };

        // The registry value is only meaningful on UEFI; on legacy BIOS Secure Boot can't be on.
        bool? secureBoot = firmware == FirmwareKind.LegacyBios ? false : secureBootRegistryValue is { } v ? v != 0 : null;

        var (tpm, version) = tbsResult switch
        {
            0 => (TpmPresence.Present, tpmVersion switch { 1 => "1.2", 2 => "2.0", _ => null }),
            TbsTpmNotFound => (TpmPresence.NotFound, (string?)null),
            _ => (TpmPresence.Unknown, null),
        };
        return new SecurityReport(firmware, secureBoot, tpm, version);
    }

    private static string? Real(string? value) =>
        value is null || Placeholders.Contains(value.Trim().ToLowerInvariant()) || value.Trim().All(c => c is '0' or ' ' or '-' or '.')
            ? null
            : value.Trim();

    private static long? FirstNumber(object? value) => value switch
    {
        null => null,
        string => null,
        IEnumerable list => list.Cast<object?>().Select(ToLong).FirstOrDefault(v => v is not null),
        _ => ToLong(value),
    };

    private static long? ToLong(object? value) => value switch
    {
        null => null,
        long l => l,
        int i => i,
        ushort us => us,
        uint ui => ui,
        short s => s,
        byte b => b,
        double d => (long)d,
        _ => null,
    };
}
