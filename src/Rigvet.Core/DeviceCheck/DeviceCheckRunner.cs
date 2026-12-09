using Rigvet.Core.Abstractions;
using Rigvet.Core.Benchmark;
using Rigvet.Core.Models;

namespace Rigvet.Core.DeviceCheck;

/// <summary>
/// Runs the device check: every read-only probe on the backend, an optional short disk benchmark on the Windows volume and an
/// optional CPU load test, turning each result into verdict items (<see cref="DeviceCheckRules"/>). UI-free and unelevated:
/// a probe that needs administrator rights yields a NeedsElevation item, a probe that fails yields a NotAvailable item, and the
/// run carries on. Sends nothing over the network. Cancellation throws <see cref="OperationCanceledException"/>.
/// </summary>
public sealed class DeviceCheckRunner
{
    /// <summary>Weight of one read-only step in the progress bar (about 1.5 s each on a typical laptop).</summary>
    private const double ReadStepWeight = 1.5;

    private readonly IPlatformBackend _backend;
    private readonly TimeProvider _time;

    public DeviceCheckRunner(IPlatformBackend backend, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        _backend = backend;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Busy threads for the CPU load test; null = one per logical processor. Tests use fewer.</summary>
    public int? CpuLoadThreads { get; init; }

    public async Task<DeviceCheckReport> RunAsync(DeviceCheckOptions options, IProgress<DeviceCheckProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var run = new Run(this, options, progress, cancellationToken);
        return await run.ExecuteAsync().ConfigureAwait(false);
    }

    /// <summary>The steps an options set runs, in order (for the start screen and progress).</summary>
    public static IReadOnlyList<DeviceCheckStep> StepsFor(DeviceCheckOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var steps = new List<DeviceCheckStep>();
        if (options.ReadOnlyChecks)
        {
            steps.AddRange([DeviceCheckStep.Identity, DeviceCheckStep.Security, DeviceCheckStep.Processor, DeviceCheckStep.Memory,
                DeviceCheckStep.Graphics, DeviceCheckStep.Displays, DeviceCheckStep.Battery, DeviceCheckStep.Storage]);
        }

        if (options.DiskSpeedTest)
        {
            steps.Add(DeviceCheckStep.DiskSpeed);
        }

        if (options.ReadOnlyChecks)
        {
            steps.AddRange([DeviceCheckStep.Connectivity, DeviceCheckStep.Stability]);
        }

        if (options.CpuLoadTest)
        {
            steps.Add(DeviceCheckStep.CpuLoad);
        }

        return steps;
    }

    /// <summary>"C" for the volume Windows runs from, or the letter of <see cref="DeviceCheckOptions.DiskRoot"/>.</summary>
    internal static string? DriveLetter(string? root)
    {
        root ??= SafeSystemRoot();
        return root is { Length: >= 2 } r && r[1] == ':' && char.IsAsciiLetter(r[0]) ? char.ToUpperInvariant(r[0]).ToString() : null;
    }

    private static string? SafeSystemRoot()
    {
        try
        {
            var dir = Environment.SystemDirectory;
            return string.IsNullOrEmpty(dir) ? null : Path.GetPathRoot(dir);
        }
        catch (Exception ex) when (ex is ArgumentException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Synchronous IProgress so inner progress isn't posted to a synchronization context twice.</summary>
    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class Run
    {
        private readonly DeviceCheckRunner _owner;
        private readonly DeviceCheckOptions _options;
        private readonly IProgress<DeviceCheckProgress>? _progress;
        private readonly CancellationToken _ct;
        private readonly List<DeviceCheckItem> _items = [];
        private readonly double _totalWeight;
        private double _doneWeight;
        private ProbeResult<BatteryReport>? _battery;
        private ProbeResult<DiskReport>? _disks;
        private DiskSpeedResult? _diskSpeed;
        private CpuLoadResult? _cpuLoad;

        public Run(DeviceCheckRunner owner, DeviceCheckOptions options, IProgress<DeviceCheckProgress>? progress, CancellationToken ct)
        {
            _owner = owner;
            _options = options;
            _progress = progress;
            _ct = ct;
            _totalWeight = Math.Max(1, StepsFor(options).Sum(Weight));
        }

        private IPlatformBackend Backend => _owner._backend;

        private double Weight(DeviceCheckStep step) => step switch
        {
            DeviceCheckStep.DiskSpeed => (4 * _options.DiskPassDuration.TotalSeconds) + 4,
            DeviceCheckStep.CpuLoad => _options.CpuLoadDuration.TotalSeconds + 3,
            _ => ReadStepWeight,
        };

        public async Task<DeviceCheckReport> ExecuteAsync()
        {
            var startedAt = _owner._time.GetLocalNow();
            var started = _owner._time.GetTimestamp();
            foreach (var step in StepsFor(_options))
            {
                _ct.ThrowIfCancellationRequested();
                Report(step, 0, []);
                IReadOnlyList<DeviceCheckItem> items;
                try
                {
                    items = await RunStepAsync(step).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // One failing check never stops the run.
                    items = [DeviceCheckRules.FromStatus(PrimaryId(step), CategoryOf(step), ProbeStatus.Error, ex.Message)];
                }

                _items.AddRange(items);
                _doneWeight += Weight(step);
                Report(step, 0, items);
            }

            if (_options.ReadOnlyChecks)
            {
                var hints = DeviceCheckRules.ManualHints();
                _items.AddRange(hints);
                Report(DeviceCheckStep.Done, 0, hints);
            }

            var ordered = _items.OrderBy(i => i.Category).ToList(); // stable: keeps check order inside a category
            _progress?.Report(new DeviceCheckProgress(1, DeviceCheckStep.Done, []));
            return DeviceCheckReport.Create(startedAt, _owner._time.GetElapsedTime(started), ordered, _diskSpeed, _cpuLoad);
        }

        private void Report(DeviceCheckStep step, double stepFraction, IReadOnlyList<DeviceCheckItem> items, CpuLoadSample? sample = null)
        {
            var fraction = Math.Clamp((_doneWeight + (step == DeviceCheckStep.Done ? 0 : Weight(step) * stepFraction)) / _totalWeight, 0, 1);
            _progress?.Report(new DeviceCheckProgress(fraction, step, items, sample));
        }

        private async Task<ProbeResult<T>> Probe<T>(IProbe<T> probe) where T : class
        {
            try
            {
                return await probe.GetAsync(_ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return ProbeResult<T>.Error(ex.Message);
            }
        }

        private async Task<IReadOnlyList<DeviceCheckItem>> RunStepAsync(DeviceCheckStep step)
        {
            switch (step)
            {
                case DeviceCheckStep.Identity:
                    {
                        var r = await Probe(Backend.SystemIdentity).ConfigureAwait(false);
                        return r.IsOk ? DeviceCheckRules.Identity(r.Data!) : DeviceCheckRules.FromStatus(r, CheckCategory.Overview, "Model", "Activation");
                    }

                case DeviceCheckStep.Security:
                    {
                        var r = await Probe(Backend.Security).ConfigureAwait(false);
                        return r.IsOk ? DeviceCheckRules.Security(r.Data!) : DeviceCheckRules.FromStatus(r, CheckCategory.Security, "Tpm", "SecureBoot");
                    }

                case DeviceCheckStep.Processor:
                    {
                        var r = await Probe(Backend.Cpu).ConfigureAwait(false);
                        return r.IsOk ? DeviceCheckRules.Cpu(r.Data!) : DeviceCheckRules.FromStatus(r, CheckCategory.Overview, "SpecsCpu");
                    }

                case DeviceCheckStep.Memory:
                    {
                        var r = await Probe(Backend.Memory).ConfigureAwait(false);
                        return r.IsOk ? DeviceCheckRules.Memory(r.Data!) : DeviceCheckRules.FromStatus(r, CheckCategory.Memory, "MemorySize");
                    }

                case DeviceCheckStep.Graphics:
                    {
                        var r = await Probe(Backend.Gpu).ConfigureAwait(false);
                        return r.IsOk ? DeviceCheckRules.Gpu(r.Data!) : DeviceCheckRules.FromStatus(r, CheckCategory.Graphics, "Gpu");
                    }

                case DeviceCheckStep.Displays:
                    {
                        var r = await Probe(Backend.Displays).ConfigureAwait(false);
                        return r.IsOk ? DeviceCheckRules.Displays(r.Data!) : DeviceCheckRules.FromStatus(r, CheckCategory.Displays, "Display");
                    }

                case DeviceCheckStep.Battery:
                    {
                        _battery = await Probe(Backend.Battery).ConfigureAwait(false);
                        var items = DeviceCheckRules.Battery(_battery).ToList();
                        if (_battery.IsOk && _battery.Data!.Batteries.Count > 0)
                        {
                            var history = await Probe(Backend.BatteryHistory).ConfigureAwait(false);
                            items.Insert(Math.Min(2, items.Count), history.IsOk
                                ? DeviceCheckRules.BatteryTrend(history.Data!)
                                : DeviceCheckRules.FromStatus("BatteryTrend", CheckCategory.Battery, history.Status, history.Message));
                        }

                        return items;
                    }

                case DeviceCheckStep.Storage:
                    {
                        _disks = await Probe(Backend.Disks).ConfigureAwait(false);
                        var smart = await Probe(Backend.Smart).ConfigureAwait(false);
                        return DeviceCheckRules.Storage(_disks, smart, DriveLetter(_options.DiskRoot));
                    }

                case DeviceCheckStep.DiskSpeed:
                    return await DiskSpeedAsync().ConfigureAwait(false);

                case DeviceCheckStep.Connectivity:
                    {
                        var wifi = await Probe(Backend.Wifi).ConfigureAwait(false);
                        var usb = await Probe(Backend.Usb).ConfigureAwait(false);
                        return
                        [
                            DeviceCheckRules.Wifi(wifi),
                        usb.IsOk ? DeviceCheckRules.Usb(usb.Data!) : DeviceCheckRules.FromStatus("Usb", CheckCategory.Connectivity, usb.Status, usb.Message),
                    ];
                    }

                case DeviceCheckStep.Stability:
                    {
                        var crashes = await Probe(Backend.Crashes).ConfigureAwait(false);
                        var startup = await Probe(Backend.Startup).ConfigureAwait(false);
                        var items = crashes.IsOk
                            ? DeviceCheckRules.Crashes(crashes.Data!).ToList()
                            : [.. DeviceCheckRules.FromStatus(crashes, CheckCategory.Stability, "BlueScreens")];
                        items.Add(startup.IsOk
                            ? DeviceCheckRules.Startup(startup.Data!)
                            : DeviceCheckRules.FromStatus("Startup", CheckCategory.Stability, startup.Status, startup.Message));
                        return items;
                    }

                case DeviceCheckStep.CpuLoad:
                    return await CpuLoadAsync().ConfigureAwait(false);

                default:
                    return [];
            }
        }

        private async Task<IReadOnlyList<DeviceCheckItem>> DiskSpeedAsync()
        {
            var letter = DriveLetter(_options.DiskRoot);
            var io = Backend.BenchmarkIo;
            if (letter is null || !io.IsSupported)
            {
                return [SpeedFailed("The disk benchmark isn't available on this system.")];
            }

            _disks ??= await Probe(Backend.Disks).ConfigureAwait(false);
            var disk = _disks.Data?.Disks.FirstOrDefault(d => d.Volumes.Any(v =>
                string.Equals(v.DriveLetter?.Trim().TrimEnd(':', '\\'), letter, StringComparison.OrdinalIgnoreCase)));
            var root = _options.DiskRoot ?? letter + @":\";
            BenchmarkTest[] tests = [BenchmarkTest.Seq1MQ8T1, BenchmarkTest.Rnd4KQ1T1];
            var benchmark = new BenchmarkRunner(io, _owner._time);
            var options = new BenchmarkOptions(_options.DiskTestSizeBytes, 1, _options.DiskPassDuration) { Tests = tests };
            BenchmarkResult result;
            try
            {
                result = await benchmark.RunAsync(root, options,
                    new InlineProgress<BenchmarkProgress>(p => Report(DeviceCheckStep.DiskSpeed, p.Fraction, [])), _ct).ConfigureAwait(false);
            }
            catch (BenchmarkException ex)
            {
                return [SpeedFailed(ex.Message)];
            }

            double? Speed(BenchmarkTest test, BenchmarkDirection direction) =>
                result.Measurements.FirstOrDefault(m => m.Test == test && m.Direction == direction)?.MegabytesPerSecond is { } v ? Math.Round(v, 1) : null;

            _diskSpeed = new DiskSpeedResult(
                letter + ":",
                disk?.Model.Trim(),
                disk is null ? "Unknown" : disk.BusType.ToString(),
                result.TestSizeBytes,
                Speed(BenchmarkTest.Seq1MQ8T1, BenchmarkDirection.Read),
                Speed(BenchmarkTest.Seq1MQ8T1, BenchmarkDirection.Write),
                Speed(BenchmarkTest.Rnd4KQ1T1, BenchmarkDirection.Read),
                Speed(BenchmarkTest.Rnd4KQ1T1, BenchmarkDirection.Write));
            var kind = disk is null ? null : DeviceCheckRules.DriveKind(disk.BusType, disk.MediaType);
            return DeviceCheckRules.DiskSpeed(_diskSpeed, kind);

            DeviceCheckItem SpeedFailed(string message) =>
                DeviceCheckRules.Item("DiskSpeed", CheckCategory.Storage, null, "-", CheckVerdict.NotAvailable, "SpeedFailed", message);
        }

        private async Task<IReadOnlyList<DeviceCheckItem>> CpuLoadAsync()
        {
            _battery ??= await Probe(Backend.Battery).ConfigureAwait(false);
            if (DeviceCheckRules.ShouldSkipLoadTest(_battery.Data))
            {
                return [DeviceCheckRules.CpuLoadSkippedOnBattery()];
            }

            var test = new CpuLoadTest(Backend.Cpu, Backend.Sensors, _owner._time) { Threads = _owner.CpuLoadThreads ?? Environment.ProcessorCount };
            var duration = _options.CpuLoadDuration;
            var progress = new InlineProgress<CpuLoadSample>(s =>
                Report(DeviceCheckStep.CpuLoad, Math.Clamp(s.Seconds / Math.Max(0.001, duration.TotalSeconds), 0, 1), [], s));
            _cpuLoad = await test.RunAsync(duration, _options.CpuSampleInterval, progress, _ct).ConfigureAwait(false);
            return DeviceCheckRules.CpuLoad(_cpuLoad, test.TemperatureGaps);
        }

        private static string PrimaryId(DeviceCheckStep step) => step switch
        {
            DeviceCheckStep.Identity => "Model",
            DeviceCheckStep.Security => "Tpm",
            DeviceCheckStep.Processor => "SpecsCpu",
            DeviceCheckStep.Memory => "MemorySize",
            DeviceCheckStep.Graphics => "Gpu",
            DeviceCheckStep.Displays => "Display",
            DeviceCheckStep.Battery => "BatteryWear",
            DeviceCheckStep.Storage => "DiskHealth",
            DeviceCheckStep.DiskSpeed => "DiskSpeed",
            DeviceCheckStep.Connectivity => "Wifi",
            DeviceCheckStep.Stability => "BlueScreens",
            _ => "CpuClock",
        };

        private static CheckCategory CategoryOf(DeviceCheckStep step) => step switch
        {
            DeviceCheckStep.Identity or DeviceCheckStep.Processor => CheckCategory.Overview,
            DeviceCheckStep.Security => CheckCategory.Security,
            DeviceCheckStep.Memory => CheckCategory.Memory,
            DeviceCheckStep.Graphics => CheckCategory.Graphics,
            DeviceCheckStep.Displays => CheckCategory.Displays,
            DeviceCheckStep.Battery => CheckCategory.Battery,
            DeviceCheckStep.Storage or DeviceCheckStep.DiskSpeed => CheckCategory.Storage,
            DeviceCheckStep.Connectivity => CheckCategory.Connectivity,
            DeviceCheckStep.Stability => CheckCategory.Stability,
            _ => CheckCategory.Processor,
        };
    }
}
