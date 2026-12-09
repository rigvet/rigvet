using System.Diagnostics;
using System.Text;
using Rigvet.Core.Models;

namespace Rigvet.Core.Smart;

/// <summary>Runs a local smartctl binary (never downloads anything). Shared by all platform backends.</summary>
/// <remarks>
/// smartctl's exit code is a bit mask, so a non-zero exit code is normal (for example "SMART errors logged");
/// stdout is parsed whenever it is JSON. Arguments are passed through <see cref="ProcessStartInfo.ArgumentList"/>, never via a shell.
/// </remarks>
public sealed class SmartctlRunner
{
    /// <summary>Maximum time one smartctl invocation may run before it is killed.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <param name="executablePath">Path to smartctl; null means <see cref="Locate"/>.</param>
    public SmartctlRunner(string? executablePath = null) => ExecutablePath = executablePath ?? Locate();

    public string? ExecutablePath { get; }

    public bool IsAvailable => ExecutablePath is not null;

    /// <summary>Timeout per invocation (default 30 s).</summary>
    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    /// <summary>Finds smartctl: next to the app (<c>smartmontools/</c> or app dir), then the standard install dir, then PATH.</summary>
    public static string? Locate() => Locate(
        AppContext.BaseDirectory,
        OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("ProgramFiles") : null,
        Environment.GetEnvironmentVariable("PATH"),
        OperatingSystem.IsWindows(),
        File.Exists);

    /// <summary>Testable core of <see cref="Locate()"/>.</summary>
    internal static string? Locate(string? baseDirectory, string? programFiles, string? pathVariable, bool isWindows, Func<string, bool> fileExists)
    {
        foreach (var candidate in Candidates(baseDirectory, programFiles, pathVariable, isWindows))
        {
            if (fileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Candidate paths in search order.</summary>
    internal static IEnumerable<string> Candidates(string? baseDirectory, string? programFiles, string? pathVariable, bool isWindows)
    {
        var exe = isWindows ? "smartctl.exe" : "smartctl";

        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            yield return Path.Combine(baseDirectory, "smartmontools", exe);
            yield return Path.Combine(baseDirectory, exe);
        }

        if (isWindows && !string.IsNullOrWhiteSpace(programFiles))
        {
            yield return Path.Combine(programFiles, "smartmontools", "bin", exe);
        }

        if (!string.IsNullOrWhiteSpace(pathVariable))
        {
            var separator = isWindows ? ';' : ':';
            foreach (var raw in pathVariable.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var dir = raw.Trim('"');
                // Relative PATH entries resolve against the current directory, which an attacker may control. Skip them.
                if (dir.Length == 0 || !Path.IsPathFullyQualified(dir))
                {
                    continue;
                }

                yield return Path.Combine(dir, exe);
            }
        }
    }

    /// <summary>Arguments for <c>smartctl --json --scan-open</c>.</summary>
    internal static IReadOnlyList<string> BuildScanArguments() => ["--json", "--scan-open"];

    /// <summary>Arguments for <c>smartctl --json -a -d &lt;type&gt; &lt;name&gt;</c>. Rejects values that could be read as options.</summary>
    internal static IReadOnlyList<string> BuildReadArguments(SmartctlDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        ValidateArgument(device.Name, nameof(device.Name));
        ValidateArgument(device.Type, nameof(device.Type));
        return ["--json", "-a", "-d", device.Type, device.Name];
    }

    private static void ValidateArgument(string? value, string what)
    {
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-') || value.Any(char.IsControl))
        {
            throw new ArgumentException($"Invalid smartctl device {what}: '{value}'.", what);
        }
    }

    /// <summary>Lists devices via <c>smartctl --json --scan-open</c>. Returns an empty list if smartctl is not available or printed no JSON.</summary>
    /// <exception cref="TimeoutException">smartctl did not finish within <see cref="Timeout"/> (it was killed).</exception>
    public async Task<IReadOnlyList<SmartctlDevice>> ScanAsync(CancellationToken cancellationToken = default)
    {
        if (ExecutablePath is null)
        {
            return [];
        }

        var stdout = await RunAsync(BuildScanArguments(), cancellationToken).ConfigureAwait(false);
        try
        {
            return SmartctlJsonParser.ParseScan(stdout);
        }
        catch (FormatException)
        {
            return [];
        }
    }

    /// <summary>Runs <c>smartctl --json -a</c> for one device. Returns null if smartctl produced no usable JSON.</summary>
    /// <exception cref="TimeoutException">smartctl did not finish within <see cref="Timeout"/> (it was killed).</exception>
    public async Task<SmartDiskHealth?> ReadAsync(SmartctlDevice device, int? diskNumber = null, CancellationToken cancellationToken = default)
    {
        var args = BuildReadArguments(device);
        if (ExecutablePath is null)
        {
            return null;
        }

        var stdout = await RunAsync(args, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return null;
        }

        try
        {
            return SmartctlJsonParser.Parse(stdout, diskNumber);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private async Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(ExecutablePath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(ExecutablePath) ?? AppContext.BaseDirectory,
        };
        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        process.Start();

        using var timeoutCts = new CancellationTokenSource(Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        var stdoutTask = process.StandardOutput.ReadToEndAsync(linked.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(linked.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);
            return stdout;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await ObserveAsync(stdoutTask, stderrTask).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"smartctl did not finish within {Timeout.TotalSeconds:0} s and was stopped.");
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Access denied or already gone; nothing more we can do.
        }
    }

    private static async Task ObserveAsync(params Task[] tasks)
    {
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Reads are abandoned after a kill.
        }
    }
}
