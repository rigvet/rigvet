using Rigvet.Core.Helper;

namespace Rigvet.Core.Abstractions;

/// <summary>
/// Starts the elevated helper (Windows: the same exe with <c>--helper</c>, via a UAC prompt) and connects to it.
/// The helper runs a fixed command list (<see cref="HelperCommands"/>) and ends when the returned client is disposed.
/// </summary>
public interface IHelperLauncher
{
    bool IsSupported { get; }

    /// <exception cref="HelperLaunchException">The user declined the UAC prompt, or the helper didn't start or connect.</exception>
    Task<HelperClient> StartAsync(CancellationToken cancellationToken = default);
}

public enum HelperLaunchFailure { Declined, NotSupported, Failed }

public sealed class HelperLaunchException(HelperLaunchFailure reason, string message) : Exception(message)
{
    public HelperLaunchFailure Reason { get; } = reason;
}

/// <summary>For OSes without a helper yet.</summary>
public sealed class UnsupportedHelperLauncher : IHelperLauncher
{
    public static UnsupportedHelperLauncher Instance { get; } = new();

    public bool IsSupported => false;

    public Task<HelperClient> StartAsync(CancellationToken cancellationToken = default) =>
        throw new HelperLaunchException(HelperLaunchFailure.NotSupported, "Administrator tasks are not supported on this operating system yet.");
}
