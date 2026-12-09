using System.Buffers.Binary;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Cim;

/// <summary>Fields of the NVMe SMART / Health Information log page (log id 02h).</summary>
internal sealed record NvmeHealthLog(
    byte CriticalWarning,
    int TemperatureCelsius,
    int AvailableSpare,
    int AvailableSpareThreshold,
    int PercentageUsed,
    long PowerCycles,
    long PowerOnHours,
    long UnsafeShutdowns,
    long MediaErrors,
    long ErrorLogEntries)
{
    /// <summary>Data units written (1000 x 512 bytes each), bytes 48-63 of the log.</summary>
    public long DataUnitsWritten { get; init; }
}

/// <summary>Maps the native Windows health sources (reliability counters, NVMe health log) to <see cref="SmartDiskHealth"/>.</summary>
internal static class SmartMapper
{
    public const string UsbNote = "Health data is not available through this USB adapter or enclosure.";

    /// <summary>Verdict from <c>MSFT_PhysicalDisk.HealthStatus</c> (0 Healthy, 1 Warning, 2 Unhealthy) and wear.</summary>
    internal static HealthVerdict VerdictFromHealthStatus(int? healthStatus, int? wearPercent)
    {
        var verdict = healthStatus switch
        {
            0 => HealthVerdict.Healthy,
            1 => HealthVerdict.Warning,
            2 => HealthVerdict.Failing,
            _ => HealthVerdict.Unknown,
        };
        if (wearPercent >= 90 && verdict is HealthVerdict.Healthy or HealthVerdict.Unknown)
        {
            verdict = HealthVerdict.Warning;
        }

        return verdict;
    }

    /// <summary>One disk from <c>MSFT_PhysicalDisk</c> + its <c>MSFT_StorageReliabilityCounter</c> (counter may be null).</summary>
    public static SmartDiskHealth FromReliabilityCounter(IReadOnlyDictionary<string, object?> physicalDisk, IReadOnlyDictionary<string, object?>? counter)
    {
        var wear = counter.Int("Wear");
        var temp = counter.Int("Temperature");
        return new SmartDiskHealth(
            DiskNumber: physicalDisk.Int("DeviceId"),
            Model: physicalDisk.Str("FriendlyName") ?? physicalDisk.Str("Model") ?? "Disk",
            SerialNumber: physicalDisk.Str("SerialNumber"),
            Source: SmartSource.NativeReliabilityCounter,
            Verdict: VerdictFromHealthStatus(physicalDisk.Int("HealthStatus"), wear),
            TemperatureCelsius: temp is > 0 ? temp : null,
            PowerOnHours: counter.Long("PowerOnHours"),
            PowerCycles: counter.Long("StartStopCycleCount"),
            PercentageUsed: wear,
            MediaErrors: null,
            ReallocatedSectors: null,
            PendingSectors: null,
            ReadErrorsTotal: counter.Long("ReadErrorsTotal"),
            WriteErrorsTotal: counter.Long("WriteErrorsTotal"),
            Attributes: [],
            Note: counter is null ? "Windows returned no reliability counters for this disk." : null);
    }

    /// <summary>Parses the 512-byte NVMe health log page.</summary>
    internal static NvmeHealthLog? ParseNvmeHealthLog(ReadOnlySpan<byte> log)
    {
        if (log.Length < 192)
        {
            return null;
        }

        var kelvin = BinaryPrimitives.ReadUInt16LittleEndian(log[1..]);
        return new NvmeHealthLog(
            CriticalWarning: log[0],
            TemperatureCelsius: kelvin > 0 ? kelvin - 273 : 0,
            AvailableSpare: log[3],
            AvailableSpareThreshold: log[4],
            PercentageUsed: log[5],
            PowerCycles: Low64(log[112..]),
            PowerOnHours: Low64(log[128..]),
            UnsafeShutdowns: Low64(log[144..]),
            MediaErrors: Low64(log[160..]),
            ErrorLogEntries: Low64(log[176..]))
        {
            DataUnitsWritten = Low64(log[48..]),
        };
    }

    /// <summary>The 128-bit counters are little-endian; anything above 2^63 saturates.</summary>
    private static long Low64(ReadOnlySpan<byte> field)
    {
        var low = BinaryPrimitives.ReadUInt64LittleEndian(field);
        var high = BinaryPrimitives.ReadUInt64LittleEndian(field[8..]);
        return high != 0 || low > long.MaxValue ? long.MaxValue : (long)low;
    }

    /// <summary>
    /// NVMe critical warning bits: 0 spare below threshold, 1 temperature, 2 reliability degraded, 3 read-only, 4 volatile backup failed.
    /// </summary>
    internal static HealthVerdict VerdictFromNvme(NvmeHealthLog log)
    {
        if ((log.CriticalWarning & 0b0000_1101) != 0)
        {
            return HealthVerdict.Failing; // spare exhausted, reliability degraded or media read-only
        }

        if (log.CriticalWarning != 0 || log.PercentageUsed >= 90 || log.MediaErrors > 0)
        {
            return HealthVerdict.Warning;
        }

        return HealthVerdict.Healthy;
    }

    public static SmartDiskHealth FromNvmeLog(int diskNumber, string model, string? serial, NvmeHealthLog log, HealthVerdict? osVerdict = null)
    {
        var verdict = VerdictFromNvme(log);
        if (osVerdict is { } os && os > verdict && os != HealthVerdict.NotAvailableThroughAdapter)
        {
            verdict = os; // never report better than Windows itself does
        }

        return new SmartDiskHealth(
            DiskNumber: diskNumber,
            Model: model,
            SerialNumber: serial,
            Source: SmartSource.NativeNvmeLog,
            Verdict: verdict,
            TemperatureCelsius: log.TemperatureCelsius > 0 ? log.TemperatureCelsius : null,
            PowerOnHours: log.PowerOnHours,
            PowerCycles: log.PowerCycles,
            PercentageUsed: log.PercentageUsed,
            MediaErrors: log.MediaErrors,
            ReallocatedSectors: null,
            PendingSectors: null,
            ReadErrorsTotal: null,
            WriteErrorsTotal: null,
            Attributes: [],
            Note: log.CriticalWarning != 0 ? $"NVMe critical warning flags: 0x{log.CriticalWarning:X2}" : null)
        {
            DataWrittenBytes = Rigvet.Core.Smart.SmartctlJsonParser.NvmeDataUnitsToBytes(log.DataUnitsWritten),
        };
    }

    /// <summary>Fills null fields of <paramref name="primary"/> from <paramref name="secondary"/> (same disk, other source).</summary>
    public static SmartDiskHealth Merge(SmartDiskHealth primary, SmartDiskHealth secondary) => primary with
    {
        Verdict = WorstVerdict(primary.Verdict, secondary.Verdict),
        TemperatureCelsius = primary.TemperatureCelsius ?? secondary.TemperatureCelsius,
        PowerOnHours = primary.PowerOnHours ?? secondary.PowerOnHours,
        PowerCycles = primary.PowerCycles ?? secondary.PowerCycles,
        PercentageUsed = primary.PercentageUsed ?? secondary.PercentageUsed,
        DataWrittenBytes = primary.DataWrittenBytes ?? secondary.DataWrittenBytes,
        MediaErrors = primary.MediaErrors ?? secondary.MediaErrors,
        ReadErrorsTotal = primary.ReadErrorsTotal ?? secondary.ReadErrorsTotal,
        WriteErrorsTotal = primary.WriteErrorsTotal ?? secondary.WriteErrorsTotal,
        SerialNumber = primary.SerialNumber ?? secondary.SerialNumber,
        Note = primary.Note ?? secondary.Note,
    };

    /// <summary>The worse of two real verdicts; Unknown/NotAvailableThroughAdapter only win when there is nothing else.</summary>
    internal static HealthVerdict WorstVerdict(HealthVerdict a, HealthVerdict b)
    {
        static int Rank(HealthVerdict v) => v switch
        {
            HealthVerdict.Failing => 3,
            HealthVerdict.Warning => 2,
            HealthVerdict.Healthy => 1,
            _ => 0,
        };

        if (Rank(a) == 0 && Rank(b) == 0)
        {
            return a != HealthVerdict.Unknown ? a : b;
        }

        return Rank(a) >= Rank(b) ? a : b;
    }

    /// <summary>A USB-attached disk that returned nothing: say so instead of claiming it is healthy.</summary>
    public static SmartDiskHealth NotAvailableThroughAdapter(int diskNumber, string model, string? serial) => new(
        DiskNumber: diskNumber,
        Model: model,
        SerialNumber: serial,
        Source: SmartSource.NativeReliabilityCounter,
        Verdict: HealthVerdict.NotAvailableThroughAdapter,
        TemperatureCelsius: null,
        PowerOnHours: null,
        PowerCycles: null,
        PercentageUsed: null,
        MediaErrors: null,
        ReallocatedSectors: null,
        PendingSectors: null,
        ReadErrorsTotal: null,
        WriteErrorsTotal: null,
        Attributes: [],
        Note: UsbNote);
}
