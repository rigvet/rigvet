namespace Rigvet.Core.Abstractions;

/// <summary>
/// Admin/root handling. The app always runs as a normal user; privileged work goes to the elevated helper
/// (a fixed command list). v0.1 only reports elevation state and can restart the app elevated.
/// </summary>
public interface IElevation
{
    bool IsElevated { get; }

    /// <summary>Whether <see cref="TryRestartElevated"/> is supported on this OS.</summary>
    bool CanRestartElevated { get; }

    /// <summary>Starts a new elevated instance (UAC prompt on Windows). Returns false if the user declined or it failed.</summary>
    bool TryRestartElevated();
}
