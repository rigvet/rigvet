using Rigvet.Core.Abstractions;
using Rigvet.Core.DeviceCheck;
using Rigvet.Core.Models;
using Rigvet.Core.Tests.Benchmark;
using Rigvet.Core.Tests.Fakes;

namespace Rigvet.Core.Tests.DeviceCheck;

public sealed class DeviceCheckRulesTests
{
    [Theory]
    [InlineData(95.0, CheckVerdict.Good)]
    [InlineData(80.0, CheckVerdict.Good)]
    [InlineData(79.9, CheckVerdict.Attention)]
    [InlineData(60.0, CheckVerdict.Attention)]
    [InlineData(59.9, CheckVerdict.Problem)]
    public void Battery_wear_bands(double health, CheckVerdict expected) =>
        Assert.Equal(expected, DeviceCheckRules.Rate(DeviceCheckRules.BatteryWearBands, health).Verdict);

    [Theory]
    [InlineData(0, CheckVerdict.Good)]
    [InlineData(499, CheckVerdict.Good)]
    [InlineData(500, CheckVerdict.Attention)]
    [InlineData(1000, CheckVerdict.Problem)]
    public void Cycle_bands(int cycles, CheckVerdict expected) =>
        Assert.Equal(expected, DeviceCheckRules.Rate(DeviceCheckRules.CycleBands, cycles).Verdict);

    [Theory]
    [InlineData(3, CheckVerdict.Good)]
    [InlineData(70, CheckVerdict.Attention)]
    [InlineData(90, CheckVerdict.Problem)]
    [InlineData(120, CheckVerdict.Problem)]
    public void Disk_wear_bands(int used, CheckVerdict expected) =>
        Assert.Equal(expected, DeviceCheckRules.Rate(DeviceCheckRules.DiskWearBands, used).Verdict);

    [Theory]
    [InlineData(105.0, CheckVerdict.Good)]
    [InlineData(89.0, CheckVerdict.Attention)]
    [InlineData(69.0, CheckVerdict.Problem)]
    public void Clock_under_load_bands(double perf, CheckVerdict expected) =>
        Assert.Equal(expected, DeviceCheckRules.Rate(DeviceCheckRules.ClockUnderLoadBands, perf).Verdict);

    [Theory]
    [InlineData(70.0, CheckVerdict.Good)]
    [InlineData(85.0, CheckVerdict.Attention)]
    [InlineData(95.0, CheckVerdict.Problem)]
    public void Load_temperature_bands(double celsius, CheckVerdict expected) =>
        Assert.Equal(expected, DeviceCheckRules.Rate(DeviceCheckRules.LoadTemperatureBands, celsius).Verdict);

    [Theory]
    [InlineData(DiskBusType.Nvme, DiskMediaType.Ssd, 3500, CheckVerdict.Good)]
    [InlineData(DiskBusType.Nvme, DiskMediaType.Unknown, 900, CheckVerdict.Attention)]
    [InlineData(DiskBusType.Nvme, DiskMediaType.Ssd, 200, CheckVerdict.Problem)]
    [InlineData(DiskBusType.Sata, DiskMediaType.Ssd, 520, CheckVerdict.Good)]
    [InlineData(DiskBusType.Sata, DiskMediaType.Ssd, 300, CheckVerdict.Attention)]
    [InlineData(DiskBusType.Sata, DiskMediaType.Hdd, 120, CheckVerdict.Good)]
    [InlineData(DiskBusType.Sata, DiskMediaType.Unknown, 120, CheckVerdict.Info)]
    [InlineData(DiskBusType.Usb, DiskMediaType.Ssd, 400, CheckVerdict.Info)]
    public void Sequential_read_vs_interface(DiskBusType bus, DiskMediaType media, double mbps, CheckVerdict expected) =>
        Assert.Equal(expected, DeviceCheckRules.RateSequentialRead(DeviceCheckRules.DriveKind(bus, media), mbps).Verdict);

    [Fact]
    public void Smart_items_flag_failing_errors_wear_and_heat()
    {
        var failing = Drive(HealthVerdict.Failing);
        Assert.Equal(CheckVerdict.Problem, DeviceCheckRules.Drive(failing).Single(i => i.Id == "DiskHealth").Verdict);

        var items = DeviceCheckRules.Drive(Drive(HealthVerdict.Healthy) with { ReallocatedSectors = 8, PercentageUsed = 91, TemperatureCelsius = 72 });
        Assert.Equal(CheckVerdict.Attention, items.Single(i => i.Id == "DiskHealth").Verdict);
        Assert.Equal(CheckVerdict.Problem, items.Single(i => i.Id == "DiskWear").Verdict);
        Assert.Equal(CheckVerdict.Problem, items.Single(i => i.Id == "DiskTemperature").Verdict);

        var adapter = DeviceCheckRules.Drive(Drive(HealthVerdict.NotAvailableThroughAdapter));
        Assert.Equal(CheckVerdict.NotAvailable, adapter.Single(i => i.Id == "DiskHealth").Verdict);

        var usage = DeviceCheckRules.Drive(Drive(HealthVerdict.Healthy) with { DataWrittenBytes = 12_300_000_000_000 }).Single(i => i.Id == "DiskUsage");
        Assert.Contains("12 TB written", usage.Value, StringComparison.Ordinal);

        static SmartDiskHealth Drive(HealthVerdict v) =>
            new(0, "Disk", null, SmartSource.NativeNvmeLog, v, 40, 1200, 300, 3, 0, null, null, null, null, [], null);
    }

    [Fact]
    public void Blue_screens_and_crash_counts()
    {
        CrashGroup G(CrashKind k, int n) => new(k, null, null, null, null, n, DateTimeOffset.Now, []);
        var none = DeviceCheckRules.Crashes(new CrashReport(30, 0, false, []));
        Assert.Equal(CheckVerdict.Good, none.Single(i => i.Id == "BlueScreens").Verdict);
        var some = DeviceCheckRules.Crashes(new CrashReport(30, 3, false, [G(CrashKind.BlueScreen, 2), G(CrashKind.UnexpectedShutdown, 1)]));
        Assert.Equal(CheckVerdict.Attention, some.Single(i => i.Id == "BlueScreens").Verdict);
        Assert.Equal(CheckVerdict.Attention, some.Single(i => i.Id == "Shutdowns").Verdict);
        Assert.Equal(CheckVerdict.Problem, DeviceCheckRules.Crashes(new CrashReport(30, 4, false, [G(CrashKind.BlueScreen, 4)])).First().Verdict);
        Assert.Equal("Blue screens in the last 30 days: 2. Ask the seller about them.", some[0].Explanation);
    }

    [Fact]
    public void Security_activation_and_serial()
    {
        var sec = DeviceCheckRules.Security(new SecurityReport(FirmwareKind.Uefi, false, TpmPresence.Present, "2.0"));
        Assert.Equal(CheckVerdict.Good, sec[0].Verdict);
        Assert.Equal(CheckVerdict.Attention, sec[1].Verdict);
        Assert.Equal(CheckVerdict.Attention, DeviceCheckRules.Security(new SecurityReport(FirmwareKind.LegacyBios, false, TpmPresence.Present, "1.2"))[0].Verdict);
        Assert.Equal(CheckVerdict.NotAvailable, DeviceCheckRules.Security(new SecurityReport(FirmwareKind.Unknown, null, TpmPresence.Unknown, null))[1].Verdict);

        var id = DeviceCheckRules.Identity(new SystemIdentityReport("LENOVO", "21HD", "ThinkPad T14 Gen 4", "To be filled by O.E.M.", "Notebook",
            "LENOVO", "R2FET55W", null, "Windows 11 Pro", "10.0.26100.2605", "24H2", "64-bit", null, WindowsActivation.Licensed));
        Assert.Equal("LENOVO 21HD, ThinkPad T14 Gen 4, Notebook", id.Single(i => i.Id == "Model").Value);
        var serial = id.Single(i => i.Id == "SerialNumber");
        Assert.Equal(CheckVerdict.Attention, serial.Verdict);
        Assert.True(serial.Sensitive);
        Assert.Equal(CheckVerdict.Good, id.Single(i => i.Id == "Activation").Verdict);
    }

    [Fact]
    public void Memory_channels_guess_and_speed()
    {
        var one = new MemoryModule("DIMM 0", null, null, null, null, 8L << 30, 3200, 2666, "DDR4", "SODIMM");
        var items = DeviceCheckRules.Memory(new MemoryReport(8L << 30, null, 2, [one]));
        Assert.Equal(CheckVerdict.Attention, items.Single(i => i.Id == "MemoryChannels").Verdict);
        Assert.Equal(CheckVerdict.Attention, items.Single(i => i.Id == "MemorySpeed").Verdict);
        Assert.Equal(CheckVerdict.Good, items.Single(i => i.Id == "MemorySize").Verdict);
        var two = DeviceCheckRules.Memory(new MemoryReport(16L << 30, null, 2, [one, one with { ConfiguredSpeedMTs = 3200 }]));
        Assert.Equal(CheckVerdict.Good, two.Single(i => i.Id == "MemoryChannels").Verdict);
    }

    [Fact]
    public void Every_rule_key_has_an_english_template_and_name()
    {
        foreach (var band in new[]
                 {
                     DeviceCheckRules.BatteryWearBands, DeviceCheckRules.CycleBands, DeviceCheckRules.DiskWearBands, DeviceCheckRules.DriveTemperatureBands,
                     DeviceCheckRules.FreeSpaceBands, DeviceCheckRules.ClockUnderLoadBands, DeviceCheckRules.LoadTemperatureBands,
                     DeviceCheckRules.MemorySizeBands, DeviceCheckRules.BlueScreenBands, DeviceCheckRules.ShutdownBands, DeviceCheckRules.StartupBands,
                 }.SelectMany(b => b))
        {
            Assert.True(DeviceCheckText.Reasons.ContainsKey(band.Reason), band.Reason);
        }

        Assert.All(DeviceCheckText.Reasons.Values, v => Assert.DoesNotContain('\u2014', v));
    }

    [Fact]
    public void Report_hides_serials_and_merges_manual_items()
    {
        var report = DeviceCheckReport.Create(DateTimeOffset.Now, TimeSpan.FromSeconds(12),
            [DeviceCheckRules.Item("SerialNumber", CheckCategory.Overview, null, "PF3ABC12", CheckVerdict.Info, "SerialInfo") with { Sensitive = true }]);
        var shared = report.WithoutSerialNumbers();
        Assert.True(shared.SerialNumbersHidden);
        Assert.Equal(DeviceCheckReport.HiddenValue, shared.Items[0].Value);

        var merged = report.WithItems([DeviceCheckRules.Manual("Keyboard", ManualResult.Fail)]).WithItems([DeviceCheckRules.Manual("Keyboard", ManualResult.Pass)]);
        Assert.Equal(2, merged.Items.Count);
        Assert.Equal(1, merged.Summary.Good);
        Assert.Equal(0, merged.Summary.Problem);
    }

    [Fact]
    public void Tone_is_a_stereo_wav_with_the_other_side_silent()
    {
        var wav = ToneGenerator.Wav(SpeakerChannel.Left, duration: TimeSpan.FromMilliseconds(100));
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(44 + (4410 * 4), wav.Length);
        var right = Enumerable.Range(0, 4410).Select(i => BitConverter.ToInt16(wav, 44 + (i * 4) + 2));
        Assert.All(right, s => Assert.Equal(0, s));
        Assert.Contains(Enumerable.Range(0, 4410), i => BitConverter.ToInt16(wav, 44 + (i * 4)) != 0);
    }
}

public sealed class DeviceCheckRunnerTests
{
    private static DeviceCheckOptions QuickOptions => new()
    {
        DiskRoot = @"C:\",
        DiskTestSizeBytes = 8 * 1024 * 1024,
        DiskPassDuration = TimeSpan.FromMilliseconds(50),
    };

    private static (FakeBackend Backend, ManualTimeProvider Time) Backend()
    {
        var time = new ManualTimeProvider();
        var backend = new FakeBackend { BenchmarkIo = new FakeBenchmarkIo(time) };
        backend.SystemIdentity = new FuncProbe<SystemIdentityReport>(() => ProbeResult<SystemIdentityReport>.NeedsElevation("admin only"));
        return (backend, time);
    }

    private sealed class FuncProbe<T>(Func<ProbeResult<T>> get) : IProbe<T> where T : class
    {
        public Task<ProbeResult<T>> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(get());
    }

    private sealed class ListProgress<T> : IProgress<T>
    {
        public List<T> Values { get; } = [];
        public void Report(T value) => Values.Add(value);
    }

    [Fact]
    public async Task Quick_run_covers_every_step_in_order_with_rising_progress()
    {
        var (backend, time) = Backend();
        backend.GpuProbe.Throws = new InvalidOperationException("driver exploded");
        var progress = new ListProgress<DeviceCheckProgress>();

        var report = await new DeviceCheckRunner(backend, time).RunAsync(QuickOptions, progress, TestContext.Current.CancellationToken);

        var steps = progress.Values.Select(p => p.Step).Distinct().ToList();
        Assert.Equal([.. DeviceCheckRunner.StepsFor(QuickOptions), DeviceCheckStep.Done], steps);
        Assert.Equal(1, progress.Values[^1].Fraction);
        Assert.True(progress.Values.Zip(progress.Values.Skip(1)).All(p => p.Second.Fraction >= p.First.Fraction - 1e-9));
        Assert.Equal(report.Items.Count, progress.Values.Sum(p => p.NewItems.Count));

        // A probe that needs elevation and one that throws don't stop the run.
        Assert.Equal(CheckVerdict.NeedsElevation, report.Items.First(i => i.Id == "Model").Verdict);
        Assert.Contains(report.Items, i => i.Id == "Gpu" && i.Verdict == CheckVerdict.NotAvailable && i.Explanation.Contains("driver exploded", StringComparison.Ordinal));
        Assert.Contains(report.Items, i => i.Id == "BatteryWear");
        Assert.Contains(report.Items, i => i.Id == "DiskHealth");

        var speed = Assert.IsType<DiskSpeedResult>(report.DiskSpeed);
        Assert.Equal("C:", speed.Volume);
        Assert.Equal("Nvme", speed.BusType);
        Assert.NotNull(speed.SequentialReadMBps);
        Assert.Contains(report.Items, i => i.Id == "DiskSpeed");
        Assert.True(((FakeBenchmarkIo)backend.BenchmarkIo).Files.All(f => f.Disposed));
        Assert.Null(report.CpuLoad);
        Assert.Equal(report.Items.OrderBy(i => i.Category).Select(i => i.Category), report.Items.Select(i => i.Category));
    }

    [Fact]
    public async Task Cancellation_stops_the_run()
    {
        var (backend, time) = Backend();
        using var cts = new CancellationTokenSource();
        var progress = new Progress<DeviceCheckProgress>();
        backend.MemoryProbe.Throws = null;
        backend.BatteryProbe.Throws = new OperationCanceledException(cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DeviceCheckRunner(backend, time).RunAsync(QuickOptions, progress, cts.Token));
    }

    [Fact]
    public async Task Cpu_load_test_samples_and_skips_on_low_battery()
    {
        var backend = new FakeBackend();
        var options = new DeviceCheckOptions
        {
            ReadOnlyChecks = false,
            DiskSpeedTest = false,
            CpuLoadTest = true,
            CpuLoadDuration = TimeSpan.FromSeconds(1),
            CpuSampleInterval = TimeSpan.FromMilliseconds(100),
        };
        var report = await new DeviceCheckRunner(backend) { CpuLoadThreads = 1 }.RunAsync(options, null, TestContext.Current.CancellationToken);
        var load = Assert.IsType<CpuLoadResult>(report.CpuLoad);
        Assert.Equal(1, load.Threads);
        Assert.Contains(load.Samples, s => s.Seconds > 0); // how many fit in 1 s depends on the machine (CI runners are busy)
        Assert.Contains(report.Items, i => i.Id == "CpuClock" && i.Verdict != CheckVerdict.NotAvailable);
        Assert.Contains(report.Items, i => i.Id == "CpuTemperature" && i.Verdict == CheckVerdict.NotAvailable);

        backend.BatteryProbe.Result = ProbeResult<BatteryReport>.Ok(new BatteryReport(
            [new BatteryInfo("B", null, null, null, 50_000, 40_000, 10, 12, false, false)]));
        var skipped = await new DeviceCheckRunner(backend) { CpuLoadThreads = 1 }.RunAsync(options, null, TestContext.Current.CancellationToken);
        Assert.Null(skipped.CpuLoad);
        Assert.Equal("LoadSkippedBattery", skipped.Items.Single().ReasonKey);
    }

    [Fact]
    public void Load_summary_ignores_warm_up_and_keeps_max_temperature()
    {
        var r = CpuLoadTest.Summarize(30, 8, 3000,
        [
            new(0, 3, 110, 45), new(2, 100, 130, 80), new(6, 100, 80, 96), new(10, 100, 60, 94),
        ]);
        Assert.Equal(70, r.AveragePerformancePercent);
        Assert.Equal(60, r.MinimumPerformancePercent);
        Assert.Equal(45, r.IdleTemperatureCelsius);
        Assert.Equal(96, r.MaxTemperatureCelsius);
        var items = DeviceCheckRules.CpuLoad(r);
        Assert.Equal(CheckVerdict.Attention, items[0].Verdict);
        Assert.Equal(CheckVerdict.Problem, items[1].Verdict);
    }
}
