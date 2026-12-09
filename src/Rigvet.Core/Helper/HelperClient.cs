using System.Text.Json;

namespace Rigvet.Core.Helper;

/// <summary>Progress or a log line from a running helper operation.</summary>
public sealed record HelperProgress(double? Fraction, string? Text, bool IsLog);

/// <summary>The helper refused or failed the operation; <see cref="Exception.Message"/> is meant for the user.</summary>
public sealed class HelperOperationException(string message) : Exception(message);

/// <summary>
/// The app side of a helper session. One operation at a time. Disposing closes the pipe, which ends the helper
/// (and cancels anything still running there).
/// </summary>
public sealed class HelperClient : IAsyncDisposable
{
    private readonly HelperChannel _channel;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public HelperClient(Stream stream) => _channel = new HelperChannel(stream);

    public async Task HandshakeAsync(string nonce, CancellationToken cancellationToken = default)
    {
        var ctx = HelperJsonContext.Default;
        var id = HelperChannel.NewId();
        var hello = JsonSerializer.SerializeToElement(new HelloPayload(nonce, HelperCommands.ProtocolVersion), ctx.HelloPayload);
        await _channel.WriteAsync(new HelperRequest(id, HelperCommands.Hello, hello), ctx.HelperRequest, cancellationToken).ConfigureAwait(false);
        var reply = await _channel.ReadAsync(ctx.HelperMessage, cancellationToken).ConfigureAwait(false);
        if (reply is not { Kind: HelperMessageKind.Ready } || reply.Id != id)
        {
            throw new HelperProtocolException("The helper did not accept the connection.");
        }
    }

    public async Task<PingResult> PingAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(HelperCommands.Ping, null, false, null, cancellationToken).ConfigureAwait(false);
        return result?.Deserialize(HelperJsonContext.Default.PingResult) ?? throw new HelperProtocolException("Empty ping reply.");
    }

    /// <summary>
    /// Runs one command and waits for its result. Cancelling <paramref name="cancellationToken"/> asks the helper to stop
    /// and then throws <see cref="OperationCanceledException"/> once it has.
    /// </summary>
    /// <exception cref="HelperOperationException">The helper refused or the operation failed.</exception>
    public async Task<JsonElement?> RunAsync(string command, JsonElement? payload, bool dryRun, IProgress<HelperProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        var ctx = HelperJsonContext.Default;
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var id = HelperChannel.NewId();
            await _channel.WriteAsync(new HelperRequest(id, command, payload, dryRun), ctx.HelperRequest, cancellationToken).ConfigureAwait(false);

            // From here on cancellation goes to the helper, and we keep reading until it confirms.
            await using var reg = cancellationToken.Register(() =>
                _ = _channel.WriteAsync(new HelperRequest(id, HelperCommands.Cancel), ctx.HelperRequest, CancellationToken.None));
            while (true)
            {
                var message = await _channel.ReadAsync(ctx.HelperMessage, CancellationToken.None).ConfigureAwait(false)
                    ?? throw new HelperOperationException("The helper closed the connection unexpectedly.");
                if (message.Id != id)
                {
                    continue;
                }

                switch (message.Kind)
                {
                    case HelperMessageKind.Progress:
                        progress?.Report(new HelperProgress(message.Fraction, message.Text, false));
                        break;
                    case HelperMessageKind.Log:
                        progress?.Report(new HelperProgress(null, message.Text, true));
                        break;
                    case HelperMessageKind.Result:
                        return message.Payload;
                    case HelperMessageKind.Cancelled:
                        throw new OperationCanceledException(message.Text, cancellationToken);
                    case HelperMessageKind.Error:
                        throw new HelperOperationException(message.Text ?? "The helper reported an error.");
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _channel.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}
