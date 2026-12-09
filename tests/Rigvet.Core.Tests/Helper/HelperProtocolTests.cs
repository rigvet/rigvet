using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Rigvet.Core.Helper;

namespace Rigvet.Core.Tests.Helper;

public sealed class HelperProtocolTests
{
    private const string Nonce = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private static readonly PingResult Ping = new(true, 42, "0.3.0");

    /// <summary>A helper host and a client connected over a local pipe.</summary>
    private static async Task<(HelperClient Client, Task<int> Host)> StartAsync(params IHelperCommandHandler[] handlers)
    {
        var name = "rigvet-test-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var accept = server.WaitForConnectionAsync(TestContext.Current.CancellationToken);
        await client.ConnectAsync(TestContext.Current.CancellationToken);
        await accept;
        var host = new HelperHost(handlers, Nonce, Ping).RunAsync(server, TestContext.Current.CancellationToken);
        return (new HelperClient(client), host);
    }

    private sealed class EchoHandler : IHelperCommandHandler
    {
        public string Command => HelperCommands.CleanPaths;

        public bool? SawDryRun { get; private set; }

        public async Task<JsonElement?> HandleAsync(HelperRequest request, IHelperReporter reporter, CancellationToken cancellationToken)
        {
            SawDryRun = request.DryRun;
            reporter.Log("step one");
            reporter.Progress(1, "done");
            await Task.Yield();
            return request.Payload;
        }
    }

    private sealed class SlowHandler : IHelperCommandHandler
    {
        public string Command => HelperCommands.FlashImage;

        public async Task<JsonElement?> HandleAsync(HelperRequest request, IHelperReporter reporter, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        }
    }

    private sealed class RefusingHandler : IHelperCommandHandler
    {
        public string Command => HelperCommands.FormatDisk;

        public Task<JsonElement?> HandleAsync(HelperRequest request, IHelperReporter reporter, CancellationToken cancellationToken) =>
            throw new HelperCommandException("The disk changed since you selected it.");
    }

    [Fact]
    public async Task Handshake_ping_and_operation_round_trip()
    {
        var echo = new EchoHandler();
        var (client, host) = await StartAsync(echo);
        await using (client)
        {
            await client.HandshakeAsync(Nonce, TestContext.Current.CancellationToken);
            Assert.Equal(Ping, await client.PingAsync(TestContext.Current.CancellationToken));

            var updates = new List<HelperProgress>();
            var payload = JsonSerializer.SerializeToElement(new[] { "a", "b" });
            var result = await client.RunAsync(HelperCommands.CleanPaths, payload, dryRun: true,
                new SyncProgress(updates.Add), TestContext.Current.CancellationToken);
            Assert.Equal("[\"a\",\"b\"]", result?.GetRawText());
            Assert.True(echo.SawDryRun);
            Assert.Contains(updates, u => u is { IsLog: true, Text: "step one" });
            Assert.Contains(updates, u => u is { IsLog: false, Fraction: 1.0 });
        }

        Assert.Equal(0, await host);
    }

    [Fact]
    public async Task Wrong_nonce_is_refused()
    {
        var (client, host) = await StartAsync();
        await using (client)
        {
            await Assert.ThrowsAsync<HelperProtocolException>(() => client.HandshakeAsync(new string('f', 64), TestContext.Current.CancellationToken));
        }

        Assert.Equal(2, await host);
    }

    [Fact]
    public async Task Unknown_command_and_refusal_become_operation_errors()
    {
        var (client, host) = await StartAsync(new RefusingHandler());
        await using (client)
        {
            await client.HandshakeAsync(Nonce, TestContext.Current.CancellationToken);
            var unknown = await Assert.ThrowsAsync<HelperOperationException>(() =>
                client.RunAsync("delete-everything", null, false, null, TestContext.Current.CancellationToken));
            Assert.Contains("Unknown command", unknown.Message, StringComparison.Ordinal);
            var refused = await Assert.ThrowsAsync<HelperOperationException>(() =>
                client.RunAsync(HelperCommands.FormatDisk, null, false, null, TestContext.Current.CancellationToken));
            Assert.Equal("The disk changed since you selected it.", refused.Message);
        }

        Assert.Equal(0, await host);
    }

    [Fact]
    public async Task Cancelling_stops_the_operation_in_the_helper()
    {
        var (client, host) = await StartAsync(new SlowHandler());
        await using (client)
        {
            await client.HandshakeAsync(Nonce, TestContext.Current.CancellationToken);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                client.RunAsync(HelperCommands.FlashImage, null, false, null, cts.Token));

            // The session is still usable afterwards.
            Assert.Equal(Ping, await client.PingAsync(TestContext.Current.CancellationToken));
        }

        Assert.Equal(0, await host);
    }

    [Fact]
    public void Host_rejects_handlers_outside_the_command_list()
    {
        Assert.Throws<ArgumentException>(() => new HelperHost([new BadHandler()], Nonce, Ping));
    }

    [Fact]
    public async Task Oversized_line_is_a_protocol_error()
    {
        var big = new byte[HelperChannel.MaxLineBytes + 10];
        big.AsSpan().Fill((byte)'x');
        await using var channel = new HelperChannel(new MemoryStream(big));
        await Assert.ThrowsAsync<HelperProtocolException>(() =>
            channel.ReadAsync(HelperJsonContext.Default.HelperRequest, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Channel_reads_lines_split_across_reads_and_returns_null_at_end()
    {
        var text = "{\"id\":\"1\",\"command\":\"ping\"}\r\n\n{\"id\":\"2\",\"command\":\"cancel\"}\n";
        await using var channel = new HelperChannel(new MemoryStream(Encoding.UTF8.GetBytes(text)));
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal("ping", (await channel.ReadAsync(HelperJsonContext.Default.HelperRequest, ct))?.Command);
        Assert.Equal("cancel", (await channel.ReadAsync(HelperJsonContext.Default.HelperRequest, ct))?.Command);
        Assert.Null(await channel.ReadAsync(HelperJsonContext.Default.HelperRequest, ct));
    }

    private sealed class BadHandler : IHelperCommandHandler
    {
        public string Command => "rm-rf";

        public Task<JsonElement?> HandleAsync(HelperRequest request, IHelperReporter reporter, CancellationToken cancellationToken) =>
            Task.FromResult<JsonElement?>(null);
    }

    private sealed class SyncProgress(Action<HelperProgress> report) : IProgress<HelperProgress>
    {
        public void Report(HelperProgress value) => report(value);
    }
}
