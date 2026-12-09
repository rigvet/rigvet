using System.ComponentModel;
using System.Globalization;

namespace Rigvet.Core.DiskIo;

/// <summary>
/// Windows error codes seen on raw disk handles: which ones are worth retrying, and what to tell the user. Pure, so it is
/// tested in Core; the codes come from <see cref="Exception.HResult"/> (<c>0x8007xxxx</c>), which .NET sets on the
/// <see cref="IOException"/> it throws for a failed ReadFile/WriteFile.
/// </summary>
public static class DiskIoErrors
{
    public const int InvalidFunction = 1;
    public const int AccessDenied = 5;
    public const int WriteProtect = 19;
    public const int NotReady = 21;
    public const int Crc = 23;
    public const int SectorNotFound = 27;
    public const int GenFailure = 31;
    public const int NotSupported = 50;
    public const int DevNotExist = 55;
    public const int InvalidParameter = 87;
    public const int SemTimeout = 121;
    public const int Busy = 170;
    public const int NoMediaInDrive = 1112;
    public const int IoDevice = 1117;
    public const int DeviceNotConnected = 1167;
    public const int Timeout = 1460;

    /// <summary>The Win32 error code behind an exception (also an inner one), or null.</summary>
    public static int? Win32Code(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case DiskIoException d when d.Win32Code is { } c:
                    return c;
                case Win32Exception w:
                    return w.NativeErrorCode;
                case UnauthorizedAccessException:
                    return AccessDenied;
                case IOException when (e.HResult & 0xFFFF0000) == 0x80070000:
                    return e.HResult & 0xFFFF;
            }
        }

        return null;
    }

    /// <summary>
    /// Errors a USB bridge or card reader reports for a moment (a reset, a busy controller, a timeout, a command it rejects
    /// while Windows re-scans the drive) that often succeed on a second try. Never: access denied, write protection, a sector
    /// past the end, a bad parameter or a disconnected device; those are permanent and retrying only hides them.
    /// </summary>
    public static bool IsTransient(int code) => code is InvalidFunction or NotReady or GenFailure or SemTimeout or Busy or IoDevice or Timeout;

    /// <summary>Short English name of the code, for log lines.</summary>
    public static string Name(int? code) => code switch
    {
        InvalidFunction => "Incorrect function",
        AccessDenied => "Access denied",
        WriteProtect => "Write-protected",
        NotReady => "Device not ready",
        Crc => "Data error (CRC)",
        SectorNotFound => "Sector not found",
        GenFailure => "Device not functioning",
        NotSupported => "Not supported",
        DevNotExist => "Device no longer available",
        InvalidParameter => "Invalid parameter",
        SemTimeout => "Timeout",
        Busy => "Device busy",
        NoMediaInDrive => "No media",
        IoDevice => "I/O device error",
        DeviceNotConnected => "Device not connected",
        Timeout => "Timeout",
        null => "unknown error",
        { } c => string.Create(CultureInfo.InvariantCulture, $"error {c}"),
    };

    /// <summary>
    /// A plain-language explanation for the user, without exception type names. The technical text belongs in the log.
    /// </summary>
    /// <param name="writing">True for a write (erase, flash, format), false for a read (verify).</param>
    /// <param name="offset">Where it happened, if known.</param>
    /// <param name="attempts">How often it was tried.</param>
    public static string UserMessage(Exception ex, bool writing, long? offset = null, int attempts = 1)
    {
        ArgumentNullException.ThrowIfNull(ex);
        var code = Win32Code(ex);
        var verb = writing ? "writing to" : "reading from";
        var at = offset is { } o ? string.Create(CultureInfo.InvariantCulture, $" at {o / (1024 * 1024)} MiB") : "";
        var tries = attempts > 1 ? string.Create(CultureInfo.InvariantCulture, $", even after {attempts} attempts") : "";
        return code switch
        {
            WriteProtect => "The drive is write-protected. Check the lock switch on the drive or the card adapter.",
            AccessDenied => "Windows denied access to the drive. Close programs that may use it (Explorer windows, backup or antivirus tools) and try again.",
            DevNotExist or DeviceNotConnected or NoMediaInDrive => $"The drive was disconnected (or its card removed) while {verb} it.",
            SectorNotFound or InvalidParameter =>
                $"The drive rejected {verb} it{at} ({Name(code)}). It may report a larger size than it really has (counterfeit or failing drive).",
            { } c when IsTransient(c) =>
                $"The drive stopped responding while {verb} it{at} ({Name(code)}){tries}. The drive may be unreliable, or the USB port, hub or cable may be at fault: plug it directly into another port and try again.",
            _ => $"The drive reported an error while {verb} it{at} ({Name(code)}){tries}.",
        };
    }
}

/// <summary>
/// A disk read or write that failed for good (after any retries). <see cref="Exception.Message"/> is technical (for the log);
/// <see cref="UserMessage"/> is for the user.
/// </summary>
public sealed class DiskIoException : IOException
{
    public DiskIoException(bool writing, long offset, int attempts, Exception inner)
        : base(string.Create(CultureInfo.InvariantCulture,
            $"{(writing ? "Write" : "Read")} at offset {offset} failed after {attempts} attempt(s): {DiskIoErrors.Name(DiskIoErrors.Win32Code(inner))} ({inner?.GetType().Name}: {inner?.Message})"), inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        Writing = writing;
        Offset = offset;
        Attempts = attempts;
        Win32Code = DiskIoErrors.Win32Code(inner);
        HResult = inner.HResult;
    }

    public DiskIoException()
    {
    }

    public DiskIoException(string message) : base(message)
    {
    }

    public DiskIoException(string message, Exception inner) : base(message, inner)
    {
    }

    public bool Writing { get; }
    public long Offset { get; }
    public int Attempts { get; } = 1;
    public int? Win32Code { get; }

    public string UserMessage => InnerException is { } inner
        ? DiskIoErrors.UserMessage(inner, Writing, Offset, Attempts)
        : Message;
}
