namespace Rigvet.Core.Updates;

public enum UpdateDownloadError
{
    Offline,
    Timeout,
    HttpStatus,

    /// <summary>A redirect left the allow-listed hosts or wasn't HTTPS.</summary>
    DisallowedUrl,

    /// <summary>The download was larger or smaller than GitHub announced, or over the cap.</summary>
    SizeMismatch,

    /// <summary><c>SHA256SUMS</c> has no (unique) line for the installer.</summary>
    ChecksumMissing,

    /// <summary>The downloaded file's SHA-256 differs from <c>SHA256SUMS</c>.</summary>
    ChecksumMismatch,

    /// <summary>The temp folder or file could not be written.</summary>
    WriteFailed,
}

/// <summary>A failed update download. The temp folder has already been deleted when this is thrown.</summary>
public sealed class UpdateException : Exception
{
    public UpdateException()
    {
    }

    public UpdateException(string message) : base(message)
    {
    }

    public UpdateException(string message, Exception inner) : base(message, inner)
    {
    }

    public UpdateException(UpdateDownloadError error, string message, Exception? inner = null) : base(message, inner) => Error = error;

    public UpdateDownloadError Error { get; }
}
