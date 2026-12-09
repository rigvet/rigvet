using Rigvet.Core.Models;

namespace Rigvet.Core.Abstractions;

/// <summary>
/// A read-only hardware probe. Implementations live in the Rigvet.Platform.* projects.
/// Probes must not throw for expected conditions (missing hardware, no rights); they return a <see cref="ProbeResult{T}"/> status.
/// They must never make network calls.
/// </summary>
public interface IProbe<T> where T : class
{
    Task<ProbeResult<T>> GetAsync(CancellationToken cancellationToken = default);
}

public interface IBatteryProbe : IProbe<BatteryReport>;
public interface ICpuProbe : IProbe<CpuReport>;
public interface IGpuProbe : IProbe<GpuReport>;
public interface IMemoryProbe : IProbe<MemoryReport>;
public interface IDiskProbe : IProbe<DiskReport>;
public interface ISmartProbe : IProbe<SmartReport>;
public interface IUsbProbe : IProbe<UsbReport>;
public interface INetPortProbe : IProbe<NetPortReport>;

/// <summary>A probe with no implementation on this OS (yet): always returns Unsupported.</summary>
public sealed class UnsupportedProbe<T> : IProbe<T> where T : class
{
    public static UnsupportedProbe<T> Instance { get; } = new();

    public Task<ProbeResult<T>> GetAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(ProbeResult<T>.Unsupported("Not available on this system in this version of Rigvet."));
}

/// <summary>Cheap metrics for the dashboard. Called on a timer only while the dashboard is visible.</summary>
public interface ILiveMetricsProbe
{
    Task<LiveMetrics> SampleAsync(CancellationToken cancellationToken = default);
}
