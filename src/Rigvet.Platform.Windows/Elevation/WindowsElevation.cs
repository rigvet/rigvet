using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;
using Rigvet.Core.Abstractions;

namespace Rigvet.Platform.Windows.Elevation;

/// <summary>Elevation state and "restart as administrator" via the UAC <c>runas</c> verb. Never exits the current process.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsElevation : IElevation
{
    private readonly Lazy<bool> _isElevated = new(CheckElevated);

    public bool IsElevated => _isElevated.Value;

    public bool CanRestartElevated => true;

    public bool TryRestartElevated()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Environment.CurrentDirectory,
            };
            foreach (var arg in Environment.GetCommandLineArgs().Skip(1))
            {
                psi.ArgumentList.Add(arg);
            }

            using var p = Process.Start(psi);
            return p is not null;
        }
        catch (Win32Exception)
        {
            return false; // ERROR_CANCELLED: the user declined the UAC prompt
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    internal static bool CheckElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
