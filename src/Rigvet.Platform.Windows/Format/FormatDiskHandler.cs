using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Rigvet.Core.DiskIo;
using Rigvet.Core.Format;
using Rigvet.Core.Helper;
using Rigvet.Core.Safety;
using Rigvet.Platform.Windows.DiskAccess;

namespace Rigvet.Platform.Windows.Format;

/// <summary>
/// Elevated handler for <see cref="HelperCommands.FormatDisk"/>: erases a whole disk and creates one partition with a new
/// file system. Validates its payload and repeats the safety checks itself; the app is not trusted.
/// </summary>
/// <remarks>
/// Sequence (each step only if the previous one succeeded):
/// <list type="number">
/// <item>Validate the payload; <see cref="TargetGuard.Verify(DiskIdentity, bool, CancellationToken)"/> on a fresh disk list.</item>
/// <item><see cref="RawDisk.Open"/>: lock and dismount every volume (abort if any lock fails), open the disk, read its geometry.</item>
/// <item>Build the <see cref="FormatPlan"/> from the real sector size and length; log it.</item>
/// <item><see cref="TargetGuard.Verify(DiskIdentity, bool, CancellationToken)"/> again, immediately before the first write.</item>
/// <item>Full format only: zero-fill the whole disk (<see cref="FullFormat"/>), with progress, cancellation and retries.</item>
/// <item>Raw writes: wipe the first 2 MiB and the last 1 MiB, then (FAT32 above 32 GiB) the FAT32 structures, then the
///   MBR or protective MBR + GPT. Flush.</item>
/// <item>Dispose <see cref="RawDisk"/>: Windows re-reads the partition table and the volume locks are released. This must
///   happen before any CIM call: MSFT_Volume.Format and AddAccessPath open the volume themselves and fail while we hold it.</item>
/// <item><see cref="FormatCim"/>: wait for the new partition and its volume, quick-format it through Windows
///   (exFAT, NTFS, FAT32 up to 32 GiB), make sure it has a drive letter, and read back what Windows sees.</item>
/// </list>
/// A dry run does every check and opens the disk read-only (no locks) to plan with the real geometry, logs each step, and
/// writes nothing. Every raw write goes through <see cref="RawDisk.WithRetry"/>: transient USB errors are retried a few
/// times, and a final failure is reported in plain words (technical detail in the log).
/// </remarks>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed class FormatDiskHandler(AuditLog audit) : IHelperCommandHandler
{
    public string Command => HelperCommands.FormatDisk;

    /// <summary>For tests: fixed identifiers instead of random ones.</summary>
    internal FormatIds? FixedIds { get; init; }

    public Task<JsonElement?> HandleAsync(HelperRequest request, IHelperReporter reporter, CancellationToken cancellationToken) =>
        Task.Run(() => Handle(request, reporter, cancellationToken), cancellationToken);

    /// <summary>Deserializes and validates the payload.</summary>
    /// <exception cref="HelperCommandException">Missing, malformed or invalid payload.</exception>
    internal static FormatRequest ParsePayload(HelperRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Payload is not { } element)
        {
            throw new HelperCommandException("The format request is empty.");
        }

        FormatRequest? payload;
        try
        {
            payload = element.Deserialize(FormatJsonContext.Default.FormatRequest);
        }
        catch (JsonException ex)
        {
            throw new HelperCommandException("The format request is malformed: " + ex.Message);
        }

        return FormatRules.Validate(payload) is { } problem ? throw new HelperCommandException(problem) : payload!;
    }

    private JsonElement? Handle(HelperRequest request, IHelperReporter reporter, CancellationToken ct)
    {
        var dryRun = request.DryRun;
        FormatRequest payload;
        try
        {
            payload = ParsePayload(request);
        }
        catch (HelperCommandException ex)
        {
            audit.Append(new AuditEntry(DateTimeOffset.Now, "format", null, "payload", "refused", dryRun, ex.Message));
            throw;
        }

        var target = $"{(payload.Full ? "full format, " : "")}{FormatRules.Name(payload.FileSystem)} on {FormatRules.Name(payload.Scheme)}, label \"{payload.Label}\"";
        audit.Append(new AuditEntry(DateTimeOffset.Now, "format", payload.Target, target, "started", dryRun));
        var wrote = false;
        try
        {
            var result = dryRun ? DryRun(payload, reporter, ct) : Run(payload, reporter, ct, () => wrote = true);
            audit.Append(new AuditEntry(DateTimeOffset.Now, "format", payload.Target, target, "ok", dryRun,
                result.DriveLetter is { } l ? $"drive {l}:" : null));
            return JsonSerializer.SerializeToElement(result, FormatJsonContext.Default.FormatResult);
        }
        catch (OperationCanceledException)
        {
            audit.Append(new AuditEntry(DateTimeOffset.Now, "format", payload.Target, target, "cancelled", dryRun,
                wrote ? "cancelled after writing started" : "nothing written"));
            if (wrote)
            {
                reporter.Log("Cancelled after writing started: the drive has no usable partition now. Format it again.");
            }

            throw;
        }
        catch (DiskIoException ex)
        {
            audit.Append(new AuditEntry(DateTimeOffset.Now, "format", payload.Target, target, wrote ? "failed" : "refused", dryRun, ex.Message));
            reporter.Log("Technical detail: " + ex.Message);
            throw Friendly(ex, wrote);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            audit.Append(new AuditEntry(DateTimeOffset.Now, "format", payload.Target, target, wrote ? "failed" : "refused", dryRun, ex.Message));
            throw;
        }
    }

    /// <summary>The user-facing error for a disk write that failed for good.</summary>
    internal static HelperCommandException Friendly(DiskIoException ex, bool wrote) =>
        new(ex.UserMessage + (wrote ? " The drive has no usable partition now. Format it again (or try another port)." : " Nothing was written."));

    private static FormatPlan CreatePlan(FormatRequest payload, long length, int sectorSize, FormatIds ids)
    {
        try
        {
            return FormatPlanner.Create(payload.FileSystem, payload.Scheme, payload.Label, length, sectorSize, ids);
        }
        catch (FormatPlanException ex)
        {
            throw new HelperCommandException(ex.Message + " Nothing was written.");
        }
    }

    private FormatResult DryRun(FormatRequest payload, IHelperReporter reporter, CancellationToken ct)
    {
        const string prefix = "[dry run] ";
        reporter.Log(prefix + "Checking " + payload.Target + ".");
        TargetGuard.Verify(payload.Target, payload.Advanced, ct);
        reporter.Progress(0.2, "Checked the disk.");

        FormatPlan plan;
        using (var raw = RawDisk.Open(payload.Target.Number, dryRun: true, reporter, ct))
        {
            plan = CreatePlan(payload, raw.Length, raw.SectorSize, FixedIds ?? FormatIds.NewRandom());
        }

        foreach (var volume in RawDisk.VolumePaths(payload.Target.Number, ct))
        {
            reporter.Log(prefix + $"Would lock and dismount {volume}.");
        }

        reporter.Log(prefix + "Would check the disk identity again right before the first write.");
        if (payload.Full)
        {
            var fill = FullFormat.FillBytes(plan.Partition.DiskBytes, plan.Partition.SectorSize);
            reporter.Log(prefix + string.Create(CultureInfo.InvariantCulture,
                $"Full format: would overwrite all {fill} bytes with zeros in {FullFormat.ChunkBytes / (1024 * 1024)} MiB chunks (estimate: about {FullFormat.Estimate(fill).TotalMinutes:0} min at 30 MB/s)."));
        }

        foreach (var line in plan.Describe())
        {
            reporter.Log(prefix + line);
        }

        reporter.Log(prefix + (plan.CustomFat32
            ? "Would then let Windows re-read the partition table and assign a drive letter."
            : $"Would then let Windows re-read the partition table, quick-format the partition as {FormatRules.Name(plan.FileSystem)} (MSFT_Volume.Format) and assign a drive letter."));
        reporter.Log(prefix + "Nothing was written.");
        reporter.Progress(1, null);
        return new FormatResult(plan.FileSystem, plan.Scheme, plan.Label, plan.Partition.OffsetBytes, plan.Partition.SizeBytes,
            plan.CustomFat32, null, DryRun: true);
    }

    private FormatResult Run(FormatRequest payload, IHelperReporter reporter, CancellationToken ct, Action markWritten)
    {
        var number = payload.Target.Number;
        reporter.Log("Checking " + payload.Target + ".");
        TargetGuard.Verify(payload.Target, payload.Advanced, ct);
        reporter.Progress(0.01, "Checked the disk.");

        FormatPlan plan;
        double writeShare;
        using (var raw = RawDisk.Open(number, dryRun: false, reporter, ct))
        {
            if (raw.Length != payload.Target.SizeBytes)
            {
                reporter.Log(string.Create(CultureInfo.InvariantCulture,
                    $"Note: the driver reports {raw.Length} bytes; the disk list said {payload.Target.SizeBytes}. Using the driver's size."));
            }

            plan = CreatePlan(payload, raw.Length, raw.SectorSize, FixedIds ?? FormatIds.NewRandom());
            foreach (var line in plan.Describe())
            {
                reporter.Log(line);
            }

            // Safety rule: re-check the identity immediately before the first write (the volumes are locked by now).
            TargetGuard.Verify(payload.Target, payload.Advanced, ct);
            ct.ThrowIfCancellationRequested();
            markWritten();
            var io = raw.WithRetry(reporter, ct);
            var from = 0.02;
            if (payload.Full)
            {
                from = 0.9;
                ZeroFill(io, raw.Length, raw.SectorSize, reporter, 0.02, from, ct);
                writeShare = plan.CustomFat32 ? 0.97 : 0.93;
            }
            else
            {
                writeShare = plan.CustomFat32 ? 0.85 : 0.3;
            }

            Execute(io, plan, reporter, from, writeShare, skipZeroRuns: payload.Full, ct);
            raw.Flush(reporter);
            if (io.Retries > 0)
            {
                reporter.Log(string.Create(CultureInfo.InvariantCulture, $"{io.Retries} write(s) needed a retry. The drive or its USB connection may be unreliable."));
            }

            reporter.Log("Wrote the new partition table" + (plan.CustomFat32 ? " and FAT32 file system." : "."));
        }

        // RawDisk is disposed here: Windows has re-read the layout and our volume locks are gone, so CIM can open the volume.
        var letter = FormatCim.Finish(plan, number, reporter, writeShare, ct);
        reporter.Progress(1, null);
        return new FormatResult(plan.FileSystem, plan.Scheme, plan.Label, plan.Partition.OffsetBytes, plan.Partition.SizeBytes,
            plan.CustomFat32, letter, DryRun: false);
    }

    /// <summary>Full format: zeroes the whole disk, reporting progress (with MB/s for the page) between <paramref name="from"/> and <paramref name="to"/>.</summary>
    internal static long ZeroFill(IRawDiskIo io, long length, int sectorSize, IHelperReporter reporter, double from, double to, CancellationToken ct)
    {
        var total = FullFormat.FillBytes(length, sectorSize);
        reporter.Log(string.Create(CultureInfo.InvariantCulture, $"Full format: overwriting all {total} bytes with zeros."));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var done = FullFormat.Run(io, length, sectorSize, p => reporter.Progress(from + ((to - from) * p.Fraction), p.ToWire()), ct);
        var seconds = Math.Max(sw.Elapsed.TotalSeconds, 0.001);
        reporter.Log(string.Create(CultureInfo.InvariantCulture,
            $"Zero-filled {done} bytes in {seconds:0} s ({done / seconds / 1e6:0.0} MB/s). Every sector accepted the write."));
        return done;
    }

    /// <summary>Runs the plan's writes in order, zero runs in 4 MiB chunks, reporting progress between <paramref name="from"/> and <paramref name="to"/>.</summary>
    /// <param name="skipZeroRuns">After a full format the disk is all zeros already.</param>
    internal static void Execute(IRawDiskIo io, FormatPlan plan, IHelperReporter reporter, double from, double to, bool skipZeroRuns, CancellationToken ct)
    {
        const int ChunkBytes = 4 * 1024 * 1024;
        var ops = plan.Operations.Where(o => !(skipZeroRuns && o.Kind == DiskOpKind.Zero)).ToList();
        var total = Math.Max(1, ops.Sum(o => o.Length));
        long done = 0;
        var zeros = new byte[ChunkBytes];
        foreach (var op in ops)
        {
            ct.ThrowIfCancellationRequested();
            if (op.Kind == DiskOpKind.Write)
            {
                io.WriteAt(op.Offset, op.Data);
                done += op.Length;
            }
            else
            {
                for (long written = 0; written < op.Length;)
                {
                    ct.ThrowIfCancellationRequested();
                    var n = (int)Math.Min(op.Length - written, ChunkBytes);
                    io.WriteAt(op.Offset + written, zeros.AsSpan(0, n));
                    written += n;
                    done += n;
                    reporter.Progress(from + ((to - from) * done / total), op.Description);
                }
            }

            reporter.Progress(from + ((to - from) * done / total), op.Description);
        }
    }
}
