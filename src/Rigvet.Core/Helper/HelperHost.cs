using System.Text.Json;
using Rigvet.Core.Safety;

namespace Rigvet.Core.Helper;

/// <summary>Lets a running operation report progress and log lines back to the app.</summary>
public interface IHelperReporter
{
    void Progress(double fraction, string? text = null);

    void Log(string text);
}

/// <summary>
/// One command of the elevated helper (format, flash, clean). Implementations live in the platform project, run inside the
/// elevated process, and must validate the payload and repeat the safety checks themselves: the app is not trusted.
/// Throw <see cref="HelperCommandException"/> to refuse or fail with a message for the user.
/// </summary>
public interface IHelperCommandHandler
{
    /// <summary>One of <see cref="HelperCommands.Operations"/>.</summary>
    string Command { get; }

    Task<JsonElement?> HandleAsync(HelperRequest request, IHelperReporter reporter, CancellationToken cancellationToken);
}

/// <summary>An expected failure or refusal, shown to the user as-is (e.g. "The disk changed since you selected it").</summary>
public sealed class HelperCommandException(string message) : Exception(message);

/// <summary>
/// The elevated side: accepts exactly one client, checks the handshake nonce, then runs one operation at a time.
/// Unknown commands are refused. Closing the stream cancels the running operation and ends the helper.
/// </summary>
public sealed class HelperHost
{
    private readonly Dictionary<string, IHelperCommandHandler> _handlers;
    private readonly string _nonce;
    private readonly PingResult _ping;
    private readonly AuditLog? _audit;

    public HelperHost(IEnumerable<IHelperCommandHandler> handlers, string nonce, PingResult ping, AuditLog? audit = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(nonce);
        _handlers = new Dictionary<string, IHelperCommandHandler>(StringComparer.Ordinal);
        foreach (var h in handlers)
        {
            if (!HelperCommands.Operations.Contains(h.Command))
            {
                throw new ArgumentException($"'{h.Command}' is not on the helper's command list.", nameof(handlers));
            }

            _handlers.Add(h.Command, h);
        }

        _nonce = nonce;
        _ping = ping;
        _audit = audit;
    }

    /// <returns>0 after a normal session, 2 if the handshake failed.</returns>
    public async Task<int> RunAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        await using var channel = new HelperChannel(stream);
        var ctx = HelperJsonContext.Default;

        HelperRequest? hello;
        try
        {
            hello = await channel.ReadAsync(ctx.HelperRequest, cancellationToken).ConfigureAwait(false);
        }
        catch (HelperProtocolException)
        {
            return 2;
        }

        if (hello is null || hello.Command != HelperCommands.Hello || hello.Payload is not { } hp
            || hp.Deserialize(ctx.HelloPayload) is not { } payload
            || payload.ProtocolVersion != HelperCommands.ProtocolVersion
            || !HelperChannel.FixedTimeEquals(payload.Nonce, _nonce))
        {
            _audit?.Append(new AuditEntry(DateTimeOffset.Now, "helper", null, "handshake", "refused", false, "bad hello"));
            return 2;
        }

        await channel.WriteAsync(new HelperMessage(hello.Id, HelperMessageKind.Ready), ctx.HelperMessage, cancellationToken).ConfigureAwait(false);

        Task? running = null;
        CancellationTokenSource? runningCts = null;
        string? runningId = null;
        try
        {
            while (true)
            {
                HelperRequest? request;
                try
                {
                    request = await channel.ReadAsync(ctx.HelperRequest, cancellationToken).ConfigureAwait(false);
                }
                catch (HelperProtocolException)
                {
                    break;
                }

                if (request is null)
                {
                    break; // app closed the pipe
                }

                if (running is { IsCompleted: true })
                {
                    running = null;
                    runningId = null;
                    runningCts?.Dispose();
                    runningCts = null;
                }

                switch (request.Command)
                {
                    case HelperCommands.Cancel:
                        if (runningCts is not null && (request.Id == runningId || string.IsNullOrEmpty(request.Id)))
                        {
                            await runningCts.CancelAsync().ConfigureAwait(false);
                        }

                        continue;

                    case HelperCommands.Ping:
                        await channel.WriteAsync(
                            new HelperMessage(request.Id, HelperMessageKind.Result, Payload: JsonSerializer.SerializeToElement(_ping, ctx.PingResult)),
                            ctx.HelperMessage, cancellationToken).ConfigureAwait(false);
                        continue;
                }

                if (!_handlers.TryGetValue(request.Command, out var handler))
                {
                    await channel.WriteAsync(new HelperMessage(request.Id, HelperMessageKind.Error, Text: $"Unknown command '{request.Command}'."),
                        ctx.HelperMessage, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (running is not null)
                {
                    await channel.WriteAsync(new HelperMessage(request.Id, HelperMessageKind.Error, Text: "Another operation is still running."),
                        ctx.HelperMessage, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                runningCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                runningId = request.Id;
                running = RunOperationAsync(channel, handler, request, runningCts.Token);
            }
        }
        finally
        {
            if (runningCts is not null)
            {
                await runningCts.CancelAsync().ConfigureAwait(false);
            }

            if (running is not null)
            {
                try
                {
                    await running.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Already reported (or the pipe is gone); the helper is exiting anyway.
                }
            }

            runningCts?.Dispose();
        }

        return 0;
    }

    private static async Task RunOperationAsync(HelperChannel channel, IHelperCommandHandler handler, HelperRequest request, CancellationToken ct)
    {
        var ctx = HelperJsonContext.Default;
        var reporter = new Reporter(channel, request.Id);
        HelperMessage final;
        try
        {
            var result = await Task.Run(() => handler.HandleAsync(request, reporter, ct), ct).ConfigureAwait(false);
            final = new HelperMessage(request.Id, HelperMessageKind.Result, Payload: result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            final = new HelperMessage(request.Id, HelperMessageKind.Cancelled, Text: "Cancelled.");
        }
        catch (HelperCommandException ex)
        {
            final = new HelperMessage(request.Id, HelperMessageKind.Error, Text: ex.Message);
        }
#pragma warning disable CA1031 // The helper must answer every request, whatever the handler threw.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            final = new HelperMessage(request.Id, HelperMessageKind.Error, Text: $"{ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            await channel.WriteAsync(final, ctx.HelperMessage, CancellationToken.None).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The app went away; nothing left to tell.
        }
    }

    private sealed class Reporter(HelperChannel channel, string id) : IHelperReporter
    {
        private long _lastProgressTicks;

        public void Progress(double fraction, string? text = null)
        {
            // At most ~10 progress messages per second; the last one before a Result always gets through via Log/Result.
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastProgressTicks) < 100 && fraction < 1)
            {
                return;
            }

            Interlocked.Exchange(ref _lastProgressTicks, now);
            Send(new HelperMessage(id, HelperMessageKind.Progress, Math.Clamp(fraction, 0, 1), text));
        }

        public void Log(string text) => Send(new HelperMessage(id, HelperMessageKind.Log, Text: text));

        private void Send(HelperMessage message)
        {
            try
            {
                channel.WriteAsync(message, HelperJsonContext.Default.HelperMessage).GetAwaiter().GetResult();
            }
            catch (IOException)
            {
                // Pipe closed; the operation will be cancelled by the host loop.
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
