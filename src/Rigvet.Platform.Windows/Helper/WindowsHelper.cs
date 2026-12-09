using System.Globalization;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using global::Windows.Win32;
using Rigvet.Core.Helper;
using Rigvet.Core.Safety;
using Rigvet.Platform.Windows.Elevation;

namespace Rigvet.Platform.Windows.Helper;

/// <summary>
/// The elevated side: <c>rigvet.exe --helper --pipe NAME --parent PID --nonce HEX</c>. Creates the named pipe (the helper is
/// always the server, so nobody can squat the name and feed commands to an elevated process), lets only the current user
/// connect, checks that the client is the app process that launched it, checks the handshake nonce, then serves the fixed
/// command list until the app closes the pipe.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
public static class WindowsHelper
{
    public const string Flag = "--helper";

    /// <summary>Exit codes: 0 normal end, 2 bad handshake, 3 wrong client, 4 nobody connected in time, 64 bad arguments.</summary>
    public static int Run(string[] args, string version)
    {
        if (!TryParse(args, out var pipeName, out var parentPid, out var nonce))
        {
            return 64;
        }

        var audit = new AuditLog(AuditLog.DefaultPath());
        try
        {
            using var server = CreateServer(pipeName);
            using (var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
            {
                try
                {
                    server.WaitForConnectionAsync(connectTimeout.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    return 4;
                }
            }

            if (!PInvoke.GetNamedPipeClientProcessId(server.SafePipeHandle, out var clientPid) || clientPid != (uint)parentPid)
            {
                audit.Append(new AuditEntry(DateTimeOffset.Now, "helper", null, "connect", "refused", false,
                    string.Create(CultureInfo.InvariantCulture, $"client pid {clientPid}, expected {parentPid}")));
                return 3;
            }

            var ping = new PingResult(WindowsElevation.CheckElevated(), Environment.ProcessId, version);
            var host = new HelperHost(HelperHandlers.Create(audit), nonce, ping, audit);
            return host.RunAsync(server).GetAwaiter().GetResult();
        }
        catch (IOException)
        {
            return 0; // the app went away
        }
    }

    internal static NamedPipeServerStream CreateServer(string pipeName)
    {
        var security = new PipeSecurity();
        using (var identity = WindowsIdentity.GetCurrent())
        {
            security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        }

        // No remote clients, ever.
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, maxNumberOfServerInstances: 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, inBufferSize: 0, outBufferSize: 0, security);
    }

    internal static bool TryParse(string[] args, out string pipeName, out int parentPid, out string nonce)
    {
        pipeName = nonce = "";
        parentPid = 0;
        string? Value(string name)
        {
            var i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        var pipe = Value("--pipe");
        var parent = Value("--parent");
        var n = Value("--nonce");
        if (pipe is null || !pipe.StartsWith(WindowsHelperLauncher.PipePrefix, StringComparison.Ordinal) || pipe.Length > 100
            || pipe.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-'))
            || !int.TryParse(parent, NumberStyles.None, CultureInfo.InvariantCulture, out parentPid) || parentPid <= 0
            || n is null || n.Length != 64 || !n.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        pipeName = pipe;
        nonce = n;
        return true;
    }
}
