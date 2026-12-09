namespace Rigvet.Core.Models;

/// <summary>Outcome of a hardware probe. Probes never throw for expected conditions; they return a status.</summary>
public enum ProbeStatus
{
    /// <summary>Data was read successfully.</summary>
    Ok,
    /// <summary>The hardware or data source is not present (e.g. no battery on a desktop).</summary>
    Unavailable,
    /// <summary>Reading this data requires admin/root rights.</summary>
    NeedsElevation,
    /// <summary>This OS or build does not implement the probe.</summary>
    Unsupported,
    /// <summary>The probe failed unexpectedly; <see cref="ProbeResult{T}.Message"/> has details.</summary>
    Error,
}

/// <summary>Result wrapper for every probe call.</summary>
public sealed record ProbeResult<T>(ProbeStatus Status, T? Data, string? Message = null)
    where T : class
{
    public bool IsOk => Status == ProbeStatus.Ok && Data is not null;

    public static ProbeResult<T> Ok(T data) => new(ProbeStatus.Ok, data);
    public static ProbeResult<T> Unavailable(string message) => new(ProbeStatus.Unavailable, null, message);
    public static ProbeResult<T> NeedsElevation(string message) => new(ProbeStatus.NeedsElevation, null, message);
    public static ProbeResult<T> Unsupported(string message) => new(ProbeStatus.Unsupported, null, message);
    public static ProbeResult<T> Error(string message) => new(ProbeStatus.Error, null, message);
}
