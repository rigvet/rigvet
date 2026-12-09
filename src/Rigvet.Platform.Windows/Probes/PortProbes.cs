using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Cim;
using Rigvet.Platform.Windows.Native;

namespace Rigvet.Platform.Windows.Probes;

[SupportedOSPlatform("windows6.0.6000")]
internal sealed class UsbProbe : IUsbProbe
{
    public Task<ProbeResult<UsbReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("USB report", ct =>
        {
            using var cim = new CimQuery(ct);
            var controllers = cim.TryQuery(CimQuery.Cimv2, "SELECT Name, Manufacturer, DeviceID FROM Win32_USBController");
            var devices = cim.Query(CimQuery.Cimv2,
                @"SELECT Name, Description, Manufacturer, PNPClass, PNPDeviceID, Status, Service FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB\\%'");

            var ports = BuildPortMap(devices, ct);
            var parents = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            string? ParentOf(string id)
            {
                if (!parents.TryGetValue(id, out var p))
                {
                    p = NativeIo.GetParentInstanceId(id);
                    parents[id] = p;
                }

                return p;
            }

            return ProbeResult<UsbReport>.Ok(new UsbReport(
                UsbMapper.MapControllers(controllers),
                UsbMapper.MapDevices(devices, ports, ParentOf)));
        }, cancellationToken);

    /// <summary>Hub port data keyed by the attached device's instance id (joined through the driver key).</summary>
    private static Dictionary<string, UsbPortInfo> BuildPortMap(IReadOnlyList<Row> devices, CancellationToken ct)
    {
        var result = new Dictionary<string, UsbPortInfo>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<UsbHubPort> hubPorts;
        try
        {
            hubPorts = UsbHubReader.ReadAllPorts(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return result; // link speeds stay Unknown
        }

        var byDriverKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in devices)
        {
            if (d.Str("PNPDeviceID") is { } id && ReadDriverKey(id) is { } key)
            {
                byDriverKey[key] = id;
            }
        }

        foreach (var port in hubPorts)
        {
            if (port.DriverKey is { } key && byDriverKey.TryGetValue(key, out var id))
            {
                result[id.ToUpperInvariant()] = new UsbPortInfo(port.HubInstanceId, port.PortNumber, port.LinkSpeed, port.MaxSupportedSpeed);
            }
        }

        return result;
    }

    internal static string? ReadDriverKey(string instanceId)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instanceId);
            return key?.GetValue("Driver") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

[SupportedOSPlatform("windows")]
internal sealed class NetPortProbe(IElevation elevation) : INetPortProbe
{
    public Task<ProbeResult<NetPortReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Network ports", ct =>
        {
            using var cim = new CimQuery(ct);
            var tcp = cim.Query(CimQuery.StandardCimv2,
                "SELECT LocalAddress, LocalPort, RemoteAddress, RemotePort, State, OwningProcess FROM MSFT_NetTCPConnection");
            var udp = cim.TryQuery(CimQuery.StandardCimv2, "SELECT LocalAddress, LocalPort, OwningProcess FROM MSFT_NetUDPEndpoint");

            var names = new Dictionary<int, string?>();
            string? Name(int pid)
            {
                if (!names.TryGetValue(pid, out var n))
                {
                    n = ProcessName(pid);
                    names[pid] = n;
                }

                return n;
            }

            return ProbeResult<NetPortReport>.Ok(new NetPortReport(NetPortMapper.Map(tcp, udp, Name), elevation.IsElevated));
        }, cancellationToken);

    private static string? ProcessName(int pid)
    {
        switch (pid)
        {
            case 0:
                return "System Idle Process";
            case 4:
                return "System";
        }

        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null; // exited, or not visible to this user
        }
    }
}
