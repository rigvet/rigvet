using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;
using Rigvet.Core.Startup;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.Startup;

/// <summary>
/// Startup programs from the registry Run/RunOnce keys and the Startup folders, with Task Manager's enabled state
/// (StartupApproved), plus a two-sample CPU/memory snapshot of running processes. Read-only: nothing is written.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class StartupProbe : IProbe<StartupReport>
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOncePath = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1);

    public Task<ProbeResult<StartupReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Startup programs", ct =>
        {
            var first = SampleProcesses();
            var watch = Stopwatch.StartNew();
            var entries = ReadEntries(ct);
            var remaining = SampleInterval - watch.Elapsed;
            if (remaining > TimeSpan.Zero)
            {
                ct.WaitHandle.WaitOne(remaining);
            }

            ct.ThrowIfCancellationRequested();
            var second = SampleProcesses();
            var snapshot = StartupAnalysis.Rank(first, second, watch.Elapsed, Environment.ProcessorCount);
            return ProbeResult<StartupReport>.Ok(new StartupReport(entries, snapshot));
        }, cancellationToken);

    internal static List<StartupEntry> ReadEntries(CancellationToken ct)
    {
        var entries = new List<StartupEntry>();
        var view = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default;
        using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view);
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);

        ReadRun(entries, hkcu, RunPath, StartupLocation.RunUser, Approved(hkcu, hklm, "Run"));
        ReadRun(entries, hkcu, RunOncePath, StartupLocation.RunOnceUser, null);
        ReadRun(entries, hklm, RunPath, StartupLocation.RunMachine, Approved(hklm, hkcu, "Run"));
        ReadRun(entries, hklm, RunOncePath, StartupLocation.RunOnceMachine, null);
        if (Environment.Is64BitOperatingSystem)
        {
            using var hklm32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
            ReadRun(entries, hklm32, RunPath, StartupLocation.RunMachine32, Approved(hklm, hkcu, "Run32"));
        }

        ct.ThrowIfCancellationRequested();
        ReadFolder(entries, Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupLocation.StartupFolderUser,
            Approved(hkcu, hklm, "StartupFolder"));
        ReadFolder(entries, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupLocation.StartupFolderCommon,
            Approved(hklm, hkcu, "StartupFolder"));
        return entries;
    }

    /// <summary>Looks a name up in the StartupApproved subkey of the owning hive first, then the other hive.</summary>
    private static Func<string, bool?> Approved(RegistryKey primary, RegistryKey secondary, string subkey) => name =>
        ReadApproved(primary, subkey, name) ?? ReadApproved(secondary, subkey, name);

    private static bool? ReadApproved(RegistryKey hive, string subkey, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(ApprovedPath + subkey, writable: false);
            return key?.GetValue(name) is byte[] bytes ? StartupAnalysis.ParseApproved(bytes) : null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    private static void ReadRun(List<StartupEntry> entries, RegistryKey hive, string path, StartupLocation location, Func<string, bool?>? approved)
    {
        try
        {
            using var key = hive.OpenSubKey(path, writable: false);
            if (key is null)
            {
                return;
            }

            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrEmpty(name) || key.GetValue(name) is not string command || string.IsNullOrWhiteSpace(command))
                {
                    continue;
                }

                entries.Add(new StartupEntry(name, command, location, Publisher(StartupAnalysis.ExecutablePath(command)), approved?.Invoke(name)));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Unreadable key: skip it, the others still count.
        }
    }

    private static void ReadFolder(List<StartupEntry> entries, string folder, StartupLocation location, Func<string, bool?> approved)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var fileName = Path.GetFileName(file);
                if (string.Equals(fileName, "desktop.ini", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var isShortcut = string.Equals(Path.GetExtension(file), ".lnk", StringComparison.OrdinalIgnoreCase);
                entries.Add(new StartupEntry(
                    Path.GetFileNameWithoutExtension(file),
                    file,
                    location,
                    isShortcut ? null : Publisher(file),
                    approved(fileName)));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
        }
    }

    /// <summary>CompanyName from the file's version info, or null if the file can't be found or read.</summary>
    private static string? Publisher(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var full = Environment.ExpandEnvironmentVariables(path);
            if (!Path.IsPathRooted(full))
            {
                full = Path.Combine(Environment.SystemDirectory, full);
            }

            if (!File.Exists(full))
            {
                return null;
            }

            var company = FileVersionInfo.GetVersionInfo(full).CompanyName?.Trim();
            return string.IsNullOrEmpty(company) ? null : company;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Name, CPU time and memory of every process, the way Task Manager reads them: one NtQuerySystemInformation call,
    /// which needs no process handles and therefore also covers services and other users' processes without admin rights.
    /// Falls back to <see cref="Process"/> (CPU time only for processes that can be opened) if that call fails.
    /// </summary>
    internal static List<ProcessSample> SampleProcesses() => SystemProcessSampler.TrySample() ?? SampleWithProcessClass();

    private static List<ProcessSample> SampleWithProcessClass()
    {
        var processes = Process.GetProcesses();
        var samples = new List<ProcessSample>(processes.Length);
        foreach (var p in processes)
        {
            using (p)
            {
                try
                {
                    TimeSpan? cpu;
                    try
                    {
                        cpu = p.Id == 0 ? null : p.TotalProcessorTime;
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        cpu = null;
                    }

                    samples.Add(new ProcessSample(p.Id, p.ProcessName, cpu, p.WorkingSet64, p.PrivateMemorySize64));
                }
                catch (InvalidOperationException)
                {
                    // Exited between enumeration and reading.
                }
            }
        }

        return samples;
    }
}
