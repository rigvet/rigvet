using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.Media.Audio;
using global::Windows.Win32.System.SystemInformation;
using global::Windows.Win32.System.TpmBaseServices;
using Microsoft.Win32;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.DeviceCheck;

/// <summary>System identity, firmware, Windows edition and activation: CIM (no admin) plus the CurrentVersion registry key.</summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed class SystemIdentityProbe : IProbe<SystemIdentityReport>
{
    public Task<ProbeResult<SystemIdentityReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("System identity", ct =>
        {
            using var cim = new CimQuery(ct);
            var cs = cim.TryQuery(CimQuery.Cimv2, "SELECT Manufacturer, Model, SystemFamily, PCSystemType FROM Win32_ComputerSystem").FirstOrDefault();
            var product = cim.TryQuery(CimQuery.Cimv2, "SELECT IdentifyingNumber, Name, Vendor, Version FROM Win32_ComputerSystemProduct").FirstOrDefault();
            var bios = cim.TryQuery(CimQuery.Cimv2, "SELECT Manufacturer, SMBIOSBIOSVersion, Version, ReleaseDate, SerialNumber FROM Win32_BIOS").FirstOrDefault();
            var enclosure = cim.TryQuery(CimQuery.Cimv2, "SELECT ChassisTypes FROM Win32_SystemEnclosure").FirstOrDefault();
            var os = cim.TryQuery(CimQuery.Cimv2, "SELECT Caption, Version, OSArchitecture, InstallDate FROM Win32_OperatingSystem").FirstOrDefault();
            if (cs is null && os is null)
            {
                return ProbeResult<SystemIdentityReport>.Unavailable("Windows reported no system information.");
            }

            // Reading SoftwareLicensingProduct is allowed for standard users; it can take a second or two.
            var licensing = cim.TryQuery(CimQuery.Cimv2,
                "SELECT LicenseStatus FROM SoftwareLicensingProduct WHERE ApplicationID = '" + DeviceCheckMappers.WindowsApplicationId +
                "' AND PartialProductKey IS NOT NULL");

            string? displayVersion = null;
            int? ubr = null;
            using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                displayVersion = key?.GetValue("DisplayVersion") as string ?? key?.GetValue("ReleaseId") as string;
                ubr = key?.GetValue("UBR") is int u ? u : null;
            }

            return ProbeResult<SystemIdentityReport>.Ok(DeviceCheckMappers.MapIdentity(cs, product, bios, enclosure, os, licensing, displayVersion, ubr));
        }, cancellationToken);
}

/// <summary>Firmware type, Secure Boot (registry, readable without admin) and TPM presence/version (TBS, no admin).</summary>
[SupportedOSPlatform("windows8.0")]
internal sealed class SecurityProbe : IProbe<SecurityReport>
{
    public Task<ProbeResult<SecurityReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Security features", _ =>
        {
            FIRMWARE_TYPE type = default;
            uint? firmware = PInvoke.GetFirmwareType(ref type) ? (uint)type : null;

            long? secureBoot = null;
            using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
            {
                secureBoot = key?.GetValue("UEFISecureBootEnabled") is int v ? v : null;
            }

            uint? tbs = null, version = null;
            try
            {
                (tbs, version) = ReadTpm();
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                // TBS missing (very old or stripped Windows): leave the TPM state unknown.
            }

            return ProbeResult<SecurityReport>.Ok(DeviceCheckMappers.MapSecurity(firmware, secureBoot, tbs, version));
        }, cancellationToken);

    private static unsafe (uint Result, uint? Version) ReadTpm()
    {
        TPM_DEVICE_INFO info = default;
        var result = PInvoke.Tbsi_GetDeviceInfo((uint)sizeof(TPM_DEVICE_INFO), &info);
        return ((uint)result, result == 0 ? info.tpmVersion : null);
    }
}

/// <summary>Plays the speaker-test clip from memory with <c>PlaySound(SND_MEMORY | SND_ASYNC)</c>; the buffer stays pinned while it plays.</summary>
[SupportedOSPlatform("windows5.0")]
internal sealed class WindowsSoundOutput : ISoundOutput, IDisposable
{
    private readonly object _gate = new();
    private GCHandle _pinned;

    public bool IsSupported => true;

    public unsafe bool Play(byte[] wav)
    {
        ArgumentNullException.ThrowIfNull(wav);
        lock (_gate)
        {
            StopLocked();
            _pinned = GCHandle.Alloc(wav, GCHandleType.Pinned);
            var ptr = (char*)_pinned.AddrOfPinnedObject();
            return PInvoke.PlaySound(new PCWSTR(ptr), HMODULE.Null, SND_FLAGS.SND_MEMORY | SND_FLAGS.SND_ASYNC | SND_FLAGS.SND_NODEFAULT);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            StopLocked();
        }
    }

    public void Dispose() => Stop();

    private unsafe void StopLocked()
    {
        // A null sound stops whatever this process is playing; only then may the old buffer be unpinned.
        PInvoke.PlaySound(default(PCWSTR), HMODULE.Null, 0);
        if (_pinned.IsAllocated)
        {
            _pinned.Free();
        }
    }
}
