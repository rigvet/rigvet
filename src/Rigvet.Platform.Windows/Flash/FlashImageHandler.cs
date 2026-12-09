using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Rigvet.Core.DiskIo;
using Rigvet.Core.Flash;
using Rigvet.Core.Helper;
using Rigvet.Core.Models;
using Rigvet.Core.Safety;
using Rigvet.Platform.Windows.DiskAccess;

namespace Rigvet.Platform.Windows.Flash;

/// <summary>
/// Elevated handler for <see cref="HelperCommands.FlashImage"/>: writes an image byte for byte to a whole disk, then reads it
/// back and compares SHA-256. Validates its payload and repeats every safety check itself; the app is not trusted.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed class FlashImageHandler(AuditLog audit) : IHelperCommandHandler
{
    private const string Action = "flash";

    public string Command => HelperCommands.FlashImage;

    public Task<JsonElement?> HandleAsync(HelperRequest request, IHelperReporter reporter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reporter);
        return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(Run(request, reporter, cancellationToken),
            FlashJsonContext.Default.FlashResult));
    }

    internal FlashResult Run(HelperRequest request, IHelperReporter reporter, CancellationToken ct)
    {
        var dryRun = request.DryRun;
        FlashPayload? payload;
        try
        {
            payload = request.Payload?.Deserialize(FlashJsonContext.Default.FlashPayload);
        }
        catch (JsonException)
        {
            payload = null;
        }

        if (FlashChecks.Validate(payload) is { } invalid)
        {
            audit.Append(new AuditEntry(DateTimeOffset.Now, Action, payload?.Target, payload?.ImagePath ?? "", "refused", dryRun, invalid));
            throw new HelperCommandException(invalid);
        }

        var p = payload!;
        var target = p.Target;
        var writing = false;
        void Audit(string result, string? detail = null) =>
            audit.Append(new AuditEntry(DateTimeOffset.Now, Action, target, p.ImagePath, result, dryRun, detail));

        Audit("started");
        try
        {
            CheckImageFile(p.ImagePath);
            var disk = TargetGuard.Verify(target, p.Advanced, ct);
            reporter.Log($"Target checked: {target}.");
            CheckNotOnTarget(p.ImagePath, disk, ct);

            using var image = ImageReader.Open(p.ImagePath, p.Format, p.ZipEntry);
            if (image.Length != p.ExpectedSize)
            {
                throw new HelperCommandException("The image file changed since it was inspected. Choose it again. Nothing was written.");
            }

            if (!FlashChecks.Fits(image.Length, disk.SizeBytes))
            {
                throw new HelperCommandException(Inv($"The image ({image.Length} bytes) is larger than the disk ({disk.SizeBytes} bytes). Nothing was written."));
            }

            reporter.Log(image.Length is { } len
                ? Inv($"Image {Path.GetFileName(p.ImagePath)}{(p.ZipEntry is null ? "" : " / " + p.ZipEntry)}: {len} bytes ({p.Format}).")
                : Inv($"Image {Path.GetFileName(p.ImagePath)}: gzip, size checked while writing."));

            using var raw = RawDisk.Open(target.Number, dryRun, reporter, ct);
            if (!FlashChecks.Fits(image.Length, raw.Length))
            {
                throw new HelperCommandException("The image is larger than the disk. Nothing was written.");
            }

            var buffer = new byte[FlashEngine.BufferSize];
            var sw = Stopwatch.StartNew();
            void Report(FlashProgress fp) => reporter.Progress(fp.Overall, fp.ToWire());

            if (dryRun)
            {
                reporter.Log("Dry run: reading the whole image without writing.");
                var hashed = FlashEngine.Hash(image, buffer, Report, ct);
                if (hashed.Bytes > raw.Length)
                {
                    throw new HelperCommandException(Inv($"The image ({hashed.Bytes} bytes) is larger than the disk ({raw.Length} bytes)."));
                }

                if (FlashEngine.TailWipeStart(raw.Length, raw.SectorSize, hashed.Bytes) is { } tail)
                {
                    reporter.Log(Inv($"Would zero the last {raw.Length - tail} bytes of the disk."));
                }

                reporter.Log(Inv($"Would write {hashed.Bytes} bytes, then read them back. Image SHA-256 {hashed.Sha256}."));
                Audit("ok", Inv($"dry run, {hashed.Bytes} bytes, sha256 {hashed.Sha256}"));
                return new FlashResult(hashed.Bytes, 0, hashed.Sha256, null, false, sw.Elapsed.TotalSeconds, DryRun: true);
            }

            // Last identity check right before the first write.
            TargetGuard.Verify(target, p.Advanced, ct);
            writing = true;

            // Positional writes with retry; the first MiB (partition table) is written last, see FlashEngine.Write.
            var io = raw.WithRetry(reporter, ct);
            var wiped = FlashEngine.WipeTail(io, raw.Length, raw.SectorSize, image.Length, buffer, ct);
            if (wiped > 0)
            {
                reporter.Log(Inv($"Zeroed the last {wiped} bytes of the disk (old GPT backup)."));
            }

            var written = FlashEngine.Write(image, io, raw.Length, raw.SectorSize, buffer, Report, ct);
            raw.Flush(reporter);
            reporter.Log(Inv($"Wrote {written.Bytes} bytes in {sw.Elapsed.TotalSeconds:0.0} s. Image SHA-256 {written.Sha256}."));
            if (io.Retries > 0)
            {
                reporter.Log(Inv($"{io.Retries} chunk(s) needed a retry while writing. The read-back below decides whether the data is right."));
            }

            // Verify with a separate unbuffered handle: reads come from the drive, not from anything Windows still caches.
            string readBack;
            using (var verify = UnbufferedDiskReader.Open(raw.Number, raw.Length, raw.SectorSize))
            {
                var verifyIo = new RetryingDiskIo(verify, IoRetryPolicy.Default, reporter.Log, null, ct);
                readBack = FlashEngine.ReadBack(verifyIo, written.Bytes, raw.SectorSize, buffer, Report, ct);
            }

            if (!string.Equals(readBack, written.Sha256, StringComparison.Ordinal))
            {
                throw new HelperCommandException(
                    $"Verification failed: the drive reads back different data (image SHA-256 {written.Sha256}, read back {readBack}). The drive may be faulty or counterfeit.");
            }

            reporter.Log("Read back and verified: SHA-256 matches.");
            reporter.Progress(1, new FlashProgress(FlashPhase.Verify, written.Bytes, written.Bytes, 0, 1).ToWire());
            Audit("ok", Inv($"{written.Bytes} bytes, sha256 {written.Sha256} verified"));
            return new FlashResult(written.Bytes, written.Bytes, written.Sha256, readBack, true, sw.Elapsed.TotalSeconds, DryRun: false);
        }
        catch (OperationCanceledException)
        {
            Audit("cancelled", writing ? "the disk holds a partial image" : "nothing written");
            throw;
        }
        catch (HelperCommandException ex)
        {
            Audit(writing ? "failed" : "refused", ex.Message);
            throw;
        }
        catch (DiskIoException ex)
        {
            // The drive failed for good (after any retries). Friendly text for the user, the technical one for the log.
            reporter.Log("Technical detail: " + ex.Message);
            Audit(writing ? "failed" : "refused", ex.Message);
            throw new HelperCommandException(ex.UserMessage + (writing
                ? " The drive holds a partial image; nothing was verified."
                : " Nothing was written."));
        }
        catch (Exception ex) when (ex is ImageException or FlashException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Audit(writing ? "failed" : "refused", ex.Message);
            throw new HelperCommandException(writing ? ex.Message : ex.Message + " Nothing was written.");
        }
        catch (Exception ex)
        {
            // Unexpected (e.g. a CIM failure while re-checking the disk): record it, then let the host report it.
            Audit(writing ? "failed" : "refused", $"{ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    /// <summary>Exists, is a regular file, and is not a symlink/junction (reparse point) or a device.</summary>
    internal static void CheckImageFile(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new HelperCommandException(
                "The image file was not found. (Files on mapped network drives aren't visible to the administrator helper; copy the image to a local drive.)");
        }

        if (attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.Device))
        {
            throw new HelperCommandException("The image path is not a file.");
        }

        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new HelperCommandException("The image is a link (reparse point); choose the file itself.");
        }
    }

    /// <summary>Refuses if the image lives on the target disk: by drive letter, then by volume GUID.</summary>
    private static void CheckNotOnTarget(string path, DiskInfo disk, CancellationToken ct)
    {
        const string OnTarget = "The image file is on the disk you want to write to. Copy it to another drive first. Nothing was written.";
        if (FlashChecks.IsOnDisk(path, disk))
        {
            throw new HelperCommandException(OnTarget);
        }

        if (ImageLocation.VolumeOf(path) is { } volume
            && RawDisk.VolumePaths(disk.Number, ct).Any(v => ImageLocation.VolumeId(v) == volume))
        {
            throw new HelperCommandException(OnTarget);
        }
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
