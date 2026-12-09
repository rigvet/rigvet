using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Rigvet.Core.Helper;

/// <summary>
/// The elevated helper's fixed command list. The helper rejects anything else, and every handler validates its own payload
/// (and repeats the safety checks) instead of trusting the app.
/// </summary>
public static class HelperCommands
{
    public const string Hello = "hello";
    public const string Ping = "ping";
    public const string Cancel = "cancel";
    public const string FormatDisk = "format-disk";
    public const string FlashImage = "flash-image";
    public const string CleanPaths = "clean-paths";

    /// <summary>Commands a handler may register for (hello, ping and cancel are built into the host).</summary>
    public static IReadOnlySet<string> Operations { get; } = new HashSet<string>(StringComparer.Ordinal) { FormatDisk, FlashImage, CleanPaths };

    public const int ProtocolVersion = 1;
}

/// <summary>App → helper. <paramref name="Payload"/> is the command's own record, serialized by the feature's JSON context.</summary>
public sealed record HelperRequest(string Id, string Command, JsonElement? Payload = null, bool DryRun = false);

public enum HelperMessageKind
{
    /// <summary>Handshake accepted.</summary>
    Ready,

    /// <summary>Progress of the running operation (<see cref="HelperMessage.Fraction"/> 0..1, optional text).</summary>
    Progress,

    /// <summary>A step finished; shown in the operation log.</summary>
    Log,

    /// <summary>The operation finished; <see cref="HelperMessage.Payload"/> is its result record, if any.</summary>
    Result,

    /// <summary>The operation failed or was refused; <see cref="HelperMessage.Text"/> says why.</summary>
    Error,

    /// <summary>The operation stopped because the app cancelled it.</summary>
    Cancelled,
}

/// <summary>Helper → app.</summary>
public sealed record HelperMessage(string Id, HelperMessageKind Kind, double? Fraction = null, string? Text = null, JsonElement? Payload = null);

public sealed record HelloPayload(string Nonce, int ProtocolVersion);

public sealed record PingResult(bool IsElevated, int ProcessId, string Version);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HelperRequest))]
[JsonSerializable(typeof(HelperMessage))]
[JsonSerializable(typeof(HelloPayload))]
[JsonSerializable(typeof(PingResult))]
internal sealed partial class HelperJsonContext : JsonSerializerContext;

/// <summary>The other side broke the protocol (bad handshake, malformed or oversized message).</summary>
public sealed class HelperProtocolException(string message) : Exception(message);

/// <summary>
/// One JSON object per line, UTF-8, over any duplex stream (a named pipe in production, an in-memory pipe in tests).
/// Lines are capped at <see cref="MaxLineBytes"/>, so a misbehaving peer can't make the other side buffer without limit.
/// </summary>
public sealed class HelperChannel : IAsyncDisposable
{
    public const int MaxLineBytes = 1024 * 1024;

    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly byte[] _readBuffer = new byte[8192];
    private int _readStart;
    private int _readEnd;

    public HelperChannel(Stream stream) => _stream = stream ?? throw new ArgumentNullException(nameof(stream));

    public async Task WriteAsync<T>(T value, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken = default)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync("\n"u8.ToArray(), cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Reads the next message; null when the other side closed the stream.</summary>
    public async Task<T?> ReadAsync<T>(JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken = default) where T : class
    {
        var line = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (line is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(line, typeInfo) ?? throw new HelperProtocolException("Empty message.");
        }
        catch (JsonException ex)
        {
            throw new HelperProtocolException("Malformed message: " + ex.Message);
        }
    }

    private async Task<byte[]?> ReadLineAsync(CancellationToken cancellationToken)
    {
        var line = new ArrayBufferWriter<byte>();
        while (true)
        {
            if (_readStart == _readEnd)
            {
                _readStart = 0;
                _readEnd = await _stream.ReadAsync(_readBuffer, cancellationToken).ConfigureAwait(false);
                if (_readEnd == 0)
                {
                    return line.WrittenCount == 0 ? null : throw new HelperProtocolException("Stream closed in the middle of a message.");
                }
            }

            var span = _readBuffer.AsSpan(_readStart, _readEnd - _readStart);
            var nl = span.IndexOf((byte)'\n');
            var take = nl < 0 ? span : span[..nl];
            if (line.WrittenCount + take.Length > MaxLineBytes)
            {
                throw new HelperProtocolException($"Message longer than {MaxLineBytes} bytes.");
            }

            line.Write(take);
            _readStart += take.Length + (nl < 0 ? 0 : 1);
            if (nl >= 0)
            {
                var written = line.WrittenSpan;
                if (written.Length > 0 && written[^1] == (byte)'\r')
                {
                    written = written[..^1];
                }

                if (written.Length == 0)
                {
                    continue; // tolerate blank lines
                }

                return written.ToArray();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stream.DisposeAsync().ConfigureAwait(false);
        _writeLock.Dispose();
    }

    internal static string NewId() => Guid.NewGuid().ToString("N");

    internal static bool FixedTimeEquals(string a, string b) =>
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
