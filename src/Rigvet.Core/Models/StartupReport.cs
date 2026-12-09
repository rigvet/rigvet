namespace Rigvet.Core.Models;

/// <summary>Programs that start with Windows (read-only) plus a snapshot of the heaviest running processes.</summary>
public sealed record StartupReport(
    IReadOnlyList<StartupEntry> Entries,
    ProcessSnapshot Processes);

/// <summary>Where a startup entry is registered.</summary>
public enum StartupLocation
{
    RunUser,
    RunOnceUser,
    RunMachine,
    RunOnceMachine,
    RunMachine32,
    StartupFolderUser,
    StartupFolderCommon,
}

/// <param name="Name">Registry value name or shortcut file name.</param>
/// <param name="Command">Command line (registry) or file path (Startup folder).</param>
/// <param name="Publisher">CompanyName from the executable's version info, if it could be read.</param>
/// <param name="Enabled">State from Task Manager's StartupApproved list; null if it has no record (Windows treats that as enabled).</param>
public sealed record StartupEntry(
    string Name,
    string Command,
    StartupLocation Location,
    string? Publisher,
    bool? Enabled);

/// <param name="ProcessCount">All processes seen.</param>
/// <param name="CpuUnreadableCount">Processes whose CPU time could not be read (protected or other users' processes).</param>
/// <param name="SampleMilliseconds">Interval between the two CPU samples.</param>
public sealed record ProcessSnapshot(
    IReadOnlyList<ProcessUsage> TopByCpu,
    IReadOnlyList<ProcessUsage> TopByMemory,
    int ProcessCount,
    int CpuUnreadableCount,
    int SampleMilliseconds);

/// <param name="CpuPercent">Share of total CPU capacity (all logical processors = 100 %), null if unreadable.</param>
/// <param name="MemoryBytes">Private working set (Task Manager's Memory column); the full working set where that isn't available.</param>
/// <param name="PrivateBytes">Private committed memory.</param>
public sealed record ProcessUsage(
    int Pid,
    string Name,
    double? CpuPercent,
    long MemoryBytes,
    long PrivateBytes);
