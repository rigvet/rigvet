using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using global::Windows.Win32;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Helper;

namespace Rigvet.Platform.Windows.Helper;

/// <summary>
/// Starts <c>rigvet.exe --helper</c> through the UAC prompt and connects to its pipe. The pipe name and handshake nonce are
/// random per session; the server's process id must be the process we started.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
public sealed class WindowsHelperLauncher : IHelperLauncher
{
    internal const string PipePrefix = "rigvet-helper-";
    private const int ErrorCancelled = 1223;

    private readonly bool _elevate;

    /// <param name="elevate">False only for the self-test, which pings an unelevated helper to prove the pipe works.</param>
    public WindowsHelperLauncher(bool elevate = true) => _elevate = elevate;

    public bool IsSupported => !string.IsNullOrEmpty(Environment.ProcessPath);

    public async Task<HelperClient> StartAsync(CancellationToken cancellationToken = default)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            throw new HelperLaunchException(HelperLaunchFailure.NotSupported, "Can't find rigvet.exe to start the administrator helper.");
        }

        var pipeName = PipePrefix + Guid.NewGuid().ToString("N");
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = _elevate,
            Verb = _elevate ? "runas" : "",
            WindowStyle = ProcessWindowStyle.Hidden,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        foreach (var a in new[] { WindowsHelper.Flag, "--pipe", pipeName, "--parent", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), "--nonce", nonce })
        {
            psi.ArgumentList.Add(a);
        }

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            throw new HelperLaunchException(HelperLaunchFailure.Declined, "Administrator rights were not granted.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            throw new HelperLaunchException(HelperLaunchFailure.Failed, "The administrator helper didn't start: " + ex.Message);
        }

        if (process is null)
        {
            throw new HelperLaunchException(HelperLaunchFailure.Failed, "The administrator helper didn't start.");
        }

        using (process)
        {
            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                while (true)
                {
                    try
                    {
                        await pipe.ConnectAsync(250, timeout.Token).ConfigureAwait(false);
                        break;
                    }
                    catch (TimeoutException)
                    {
                        if (process.HasExited)
                        {
                            throw new HelperLaunchException(HelperLaunchFailure.Failed,
                                $"The administrator helper exited early (code {process.ExitCode}).");
                        }
                    }
                }

                if (!PInvoke.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverPid) || serverPid != (uint)process.Id)
                {
                    throw new HelperLaunchException(HelperLaunchFailure.Failed, "Connected to an unexpected process; stopped for safety.");
                }

                var client = new HelperClient(pipe);
                try
                {
                    await client.HandshakeAsync(nonce, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    await client.DisposeAsync().ConfigureAwait(false);
                    throw;
                }

                return client;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw new HelperLaunchException(HelperLaunchFailure.Failed, "The administrator helper didn't answer in time.");
            }
            catch (Exception ex) when (ex is not HelperLaunchException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw new HelperLaunchException(HelperLaunchFailure.Failed, "Couldn't talk to the administrator helper: " + ex.Message);
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
    }
}
