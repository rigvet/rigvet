namespace Rigvet.Core.Models;

/// <summary>Blue screens, unexpected shutdowns and app crashes/hangs from the Windows event logs, grouped.</summary>
/// <param name="Days">Look-back window in days.</param>
/// <param name="EventCount">Number of events read (capped).</param>
/// <param name="Truncated">True when the cap was reached and older events were not read.</param>
public sealed record CrashReport(int Days, int EventCount, bool Truncated, IReadOnlyList<CrashGroup> Groups);

public enum CrashKind
{
    /// <summary>Blue screen (bug check) recorded after the restart.</summary>
    BlueScreen,
    /// <summary>The system restarted without shutting down cleanly (power loss, hard reset, hang or blue screen without a dump).</summary>
    UnexpectedShutdown,
    /// <summary>An application stopped working (crashed).</summary>
    AppCrash,
    /// <summary>An application stopped responding and was closed.</summary>
    AppHang,
}

/// <summary>One crash event as read from the event log.</summary>
/// <param name="Name">Application executable (app crashes/hangs) or bug check name/code (blue screens).</param>
/// <param name="BugCheckCode">Bug check code for blue screens.</param>
/// <param name="Module">Faulting module for app crashes.</param>
public sealed record CrashEvent(CrashKind Kind, DateTimeOffset Time, string? Name, uint? BugCheckCode = null, string? Module = null);

/// <summary>Events of one kind with the same app or bug check code.</summary>
/// <param name="Explanation">Short plain-language explanation (English) for known bug check codes, else null.</param>
public sealed record CrashGroup(
    CrashKind Kind,
    string? Name,
    uint? BugCheckCode,
    string? BugCheckName,
    string? Explanation,
    int Count,
    DateTimeOffset LastSeen,
    IReadOnlyList<string> Modules);
