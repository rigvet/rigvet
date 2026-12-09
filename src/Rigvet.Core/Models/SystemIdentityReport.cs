namespace Rigvet.Core.Models;

/// <summary>Windows activation state from <c>SoftwareLicensingProduct.LicenseStatus</c> (read-only).</summary>
public enum WindowsActivation
{
    /// <summary>Windows did not say (no product with a key, or the query failed).</summary>
    Unknown,
    Licensed,
    Unlicensed,
    /// <summary>Out-of-box, out-of-tolerance, non-genuine or extended grace period.</summary>
    GracePeriod,
    /// <summary>Notification mode: Windows nags for activation.</summary>
    Notification,
}

/// <summary>
/// Who made the device and what runs on it: system identity, firmware and Windows edition, as a buyer would check them.
/// Any field may be null when the firmware or Windows doesn't report it.
/// </summary>
/// <param name="Family">Product family (e.g. "ThinkPad T14 Gen 4"); some makers put the marketing name here.</param>
/// <param name="SerialNumber">System serial number from the firmware (SMBIOS).</param>
/// <param name="ChassisType">"Laptop", "Notebook", "Desktop", ... from the SMBIOS enclosure, English.</param>
/// <param name="OsName">"Microsoft Windows 11 Pro".</param>
/// <param name="OsVersion">"10.0.26100.2605" (build plus update revision when known).</param>
/// <param name="OsDisplayVersion">"24H2".</param>
/// <param name="OsArchitecture">"64-bit".</param>
public sealed record SystemIdentityReport(
    string? Manufacturer,
    string? Model,
    string? Family,
    string? SerialNumber,
    string? ChassisType,
    string? BiosVendor,
    string? BiosVersion,
    DateTimeOffset? BiosDate,
    string? OsName,
    string? OsVersion,
    string? OsDisplayVersion,
    string? OsArchitecture,
    DateTimeOffset? OsInstallDate,
    WindowsActivation Activation);

public enum FirmwareKind { Unknown, LegacyBios, Uefi }

public enum TpmPresence { Unknown, NotFound, Present }

/// <summary>Platform security features a buyer (and Windows 11) cares about. Read without administrator rights where possible.</summary>
/// <param name="SecureBootEnabled">null when Windows doesn't say (legacy BIOS or the value is missing).</param>
/// <param name="TpmVersion">"2.0" or "1.2" when a TPM was found.</param>
public sealed record SecurityReport(FirmwareKind Firmware, bool? SecureBootEnabled, TpmPresence Tpm, string? TpmVersion);
