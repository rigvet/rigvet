using Rigvet.Core.Abstractions;
using Rigvet.Core.Models;

namespace Rigvet.Core.DeviceCheck;

/// <summary>
/// Short all-core CPU load: one managed busy loop per logical processor (below-normal priority, so the UI stays usable)
/// while the CPU and sensor probes are sampled. Reports the clock relative to base and the hottest reading, to spot
/// throttling or overheating. Stops at the end, on cancellation and on any failure.
/// </summary>
public sealed class CpuLoadTest
{
    /// <summary>Samples in the first seconds of load are left out of the averages: boost clocks settle there.</summary>
    public static readonly TimeSpan WarmUp = TimeSpan.FromSeconds(4);

    private readonly IProbe<CpuReport> _cpu;
    private readonly IProbe<SensorReport> _sensors;
    private readonly TimeProvider _time;

    public CpuLoadTest(IProbe<CpuReport> cpu, IProbe<SensorReport> sensors, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(sensors);
        _cpu = cpu;
        _sensors = sensors;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Busy threads to start; defaults to every logical processor. Tests use fewer.</summary>
    public int Threads { get; init; } = Environment.ProcessorCount;

    /// <summary>Sensor gaps from the last sample (to tell "needs admin" from "not exposed").</summary>
    public IReadOnlyList<SensorGap> TemperatureGaps { get; private set; } = [];

    public async Task<CpuLoadResult> RunAsync(TimeSpan duration, TimeSpan sampleInterval, IProgress<CpuLoadSample>? progress,
        CancellationToken cancellationToken)
    {
        if (duration <= TimeSpan.Zero || sampleInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "Duration and sample interval must be positive.");
        }

        var samples = new List<CpuLoadSample>();
        var idle = await SampleAsync(0, cancellationToken).ConfigureAwait(false);
        samples.Add(idle.Sample);
        progress?.Report(idle.Sample);
        var baseClock = idle.BaseClockMHz;

        var stop = new StopFlag();
        var threads = Enumerable.Range(0, Math.Max(1, Threads)).Select(_ => new Thread(() => Burn(stop))
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "Rigvet cpu load",
        }).ToList();
        var started = _time.GetTimestamp();
        try
        {
            foreach (var t in threads)
            {
                t.Start();
            }

            // Time the load from here: starting below-normal threads can take a while on a busy machine, and that
            // wait must not eat the run (it once left a short run with no load sample at all).
            started = _time.GetTimestamp();

            while (true)
            {
                var elapsed = _time.GetElapsedTime(started);
                var remaining = duration - elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }

                await Task.Delay(remaining < sampleInterval ? remaining : sampleInterval, _time, cancellationToken).ConfigureAwait(false);
                var s = await SampleAsync(_time.GetElapsedTime(started).TotalSeconds, cancellationToken).ConfigureAwait(false);
                baseClock ??= s.BaseClockMHz;
                samples.Add(s.Sample);
                progress?.Report(s.Sample);
            }
        }
        finally
        {
            stop.Stop = true;
            foreach (var t in threads.Where(t => t.IsAlive))
            {
                t.Join(TimeSpan.FromSeconds(2));
            }
        }

        return Summarize(_time.GetElapsedTime(started).TotalSeconds, threads.Count, baseClock, samples);
    }

    /// <summary>Averages over the samples taken after <see cref="WarmUp"/> (all load samples if the run was shorter).</summary>
    public static CpuLoadResult Summarize(double seconds, int threads, int? baseClock, IReadOnlyList<CpuLoadSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var idle = samples.FirstOrDefault(s => s.Seconds == 0);
        var load = samples.Where(s => s.Seconds > 0).ToList();
        var settled = load.Where(s => s.Seconds >= WarmUp.TotalSeconds).ToList();
        if (settled.Count == 0)
        {
            settled = load;
        }

        static double? Avg(IEnumerable<double?> values)
        {
            var list = values.Where(v => v is not null).Select(v => v!.Value).ToList();
            return list.Count == 0 ? null : Math.Round(list.Average(), 1);
        }

        var perf = settled.Select(s => s.PerformancePercent).Where(p => p is not null).Select(p => p!.Value).ToList();
        var temps = load.Select(s => s.TemperatureCelsius).Where(t => t is not null).Select(t => t!.Value).ToList();
        return new CpuLoadResult(
            Math.Round(seconds, 1),
            threads,
            baseClock,
            Avg(settled.Select(s => s.LoadPercent)),
            Avg(settled.Select(s => s.PerformancePercent)),
            perf.Count == 0 ? null : Math.Round(perf.Min(), 1),
            idle?.TemperatureCelsius,
            temps.Count == 0 ? null : Math.Round(temps.Max(), 1),
            samples);
    }

    private async Task<(CpuLoadSample Sample, int? BaseClockMHz)> SampleAsync(double seconds, CancellationToken ct)
    {
        double? load = null, perf = null, temp = null;
        int? baseClock = null;
        try
        {
            var cpu = await _cpu.GetAsync(ct).ConfigureAwait(false);
            if (cpu.Data?.Processors.FirstOrDefault() is { } p)
            {
                load = p.LoadPercent;
                baseClock = p.BaseClockMHz;
                perf = p.PerformancePercent
                    ?? (p.CurrentClockMHz is { } cur && p.BaseClockMHz is > 0 ? cur * 100.0 / p.BaseClockMHz.Value : null);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A failed sample stays empty; the test carries on.
        }

        try
        {
            var sensors = await _sensors.GetAsync(ct).ConfigureAwait(false);
            if (sensors.Data is { } report)
            {
                TemperatureGaps = report.Gaps;
                var readings = report.Temperatures
                    .Where(t => t.Kind is SensorKind.ThermalZone or SensorKind.Cpu && TemperatureThresholds.IsPlausible(t.Celsius))
                    .Select(t => t.Celsius)
                    .ToList();
                temp = readings.Count == 0 ? null : readings.Max();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
        }

        return (new CpuLoadSample(Math.Round(seconds, 1), load, perf is { } x ? Math.Round(x, 1) : null, temp), baseClock);
    }

    private static void Burn(StopFlag stop)
    {
        var x = 1.0;
        while (!stop.Stop)
        {
            for (var i = 0; i < 200_000; i++)
            {
                x = (x * 1.000_000_1) + 0.000_001;
            }

            if (x > 1e300)
            {
                x = 1.0;
            }
        }

        GC.KeepAlive(x);
    }

    private sealed class StopFlag
    {
        private volatile bool _stop;

        public bool Stop
        {
            get => _stop;
            set => _stop = value;
        }
    }
}
