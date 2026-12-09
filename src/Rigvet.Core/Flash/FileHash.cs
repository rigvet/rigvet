using System.Security.Cryptography;

namespace Rigvet.Core.Flash;

/// <summary>Checks a downloaded image against the SHA-256 its publisher lists, before anything is written.</summary>
public static class FileHash
{
    /// <summary>
    /// Accepts a bare hash or a line of a SHA256SUMS file ("&lt;hash&gt;  name.iso", or "SHA256 (name.iso) = &lt;hash&gt;") and
    /// returns the 64 hex digits in lowercase, or null if there is no SHA-256 in it.
    /// </summary>
    public static string? NormalizeSha256(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        foreach (var token in text.Split([' ', '\t', '\r', '\n', '=', '*', '(', ')'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length == 64 && token.All(char.IsAsciiHexDigit))
            {
                return token.ToLowerInvariant();
            }
        }

        return null;
    }

    /// <summary>Streams a file through SHA-256. <paramref name="progress"/> gets 0..1.</summary>
    public static async Task<string> Sha256Async(string path, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (file.ConfigureAwait(false))
        {
            return await Sha256Async(file, progress, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static async Task<string> Sha256Async(Stream stream, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        var length = stream.CanSeek ? stream.Length : 0;
        long done = 0;
        var lastReport = 0L;
        int n;
        while ((n = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, n);
            done += n;
            if (progress is not null && length > 0 && (done - lastReport >= 16 * 1024 * 1024 || done == length))
            {
                lastReport = done;
                progress.Report((double)done / length);
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
