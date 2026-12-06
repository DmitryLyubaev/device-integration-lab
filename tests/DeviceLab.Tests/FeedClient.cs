using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using DeviceLab.Server.Feed;

namespace DeviceLab.Tests;

/// <summary>
/// A test browser for <c>/feed</c>: a background loop turns frames into <see cref="ServerMessage"/>s,
/// so tests wait on messages and close events, never on time.
/// </summary>
internal sealed class FeedClient : IAsyncDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly WebSocket _socket;
    private readonly Channel<ServerMessage> _inbox = Channel.CreateUnbounded<ServerMessage>();
    private readonly TaskCompletionSource<WebSocketCloseStatus?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _pump;

    private FeedClient(WebSocket socket)
    {
        _socket = socket;
        _pump = Task.Run(PumpAsync);
    }

    public static async Task<FeedClient> ConnectRawAsync(LabFactory lab)
    {
        var socket = await lab.Server.CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/feed"), CancellationToken.None);
        return new FeedClient(socket);
    }

    public static async Task<FeedClient> ConnectAsync(LabFactory lab, Resume resume)
    {
        var client = await ConnectRawAsync(lab);
        await client.SendResumeAsync(resume);
        return client;
    }

    /// <summary>Over a real socket, for a lab started with Kestrel (the in-memory server cannot simulate a vanished browser).</summary>
    public static async Task<FeedClient> ConnectOverNetworkAsync(Uri baseAddress, Resume resume)
    {
        var socket = new ClientWebSocket();
        var uri = new UriBuilder(baseAddress) { Scheme = "ws", Path = "/feed" }.Uri;
        await socket.ConnectAsync(uri, CancellationToken.None);
        var client = new FeedClient(socket);
        await client.SendResumeAsync(resume);
        return client;
    }

    private Task SendResumeAsync(Resume resume)
        => SendRawAsync(JsonSerializer.Serialize(
            new { type = "resume", resume.DeviceId, resume.StreamId, resume.LastSeq }, FeedJson.Options));

    public Task SendRawAsync(string text)
        => _socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    public async Task<ServerMessage> NextAsync()
    {
        using var timeout = new CancellationTokenSource(Patience);
        try
        {
            return await _inbox.Reader.ReadAsync(timeout.Token);
        }
        catch (ChannelClosedException)
        {
            throw new InvalidOperationException($"Socket closed ({_socket.CloseStatus}) while a message was expected.");
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("No message within 5 s.");
        }
    }

    /// <summary>Messages up to and including the first one that matches <paramref name="stop"/>.</summary>
    public async Task<List<ServerMessage>> UntilAsync(Func<ServerMessage, bool> stop)
    {
        var messages = new List<ServerMessage>();
        while (true)
        {
            var message = await NextAsync();
            messages.Add(message);
            if (stop(message)) return messages;
        }
    }

    /// <summary>The close status the server sent, or null if the socket ended without one.</summary>
    public Task<WebSocketCloseStatus?> ClosedStatusAsync() => _closed.Task.WaitAsync(Patience);

    /// <summary>Starts a normal close and waits for the server's reply.</summary>
    public async Task CloseAsync()
    {
        await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "test close", CancellationToken.None);
        await ClosedStatusAsync();
    }

    public void Abort() => _socket.Abort();

    private async Task PumpAsync()
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                using var text = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(buffer, CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        _closed.TrySetResult(result.CloseStatus);
                        if (_socket.State == WebSocketState.CloseReceived)
                            await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                        return;
                    }
                    text.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                _inbox.Writer.TryWrite(FeedJson.Deserialize(Encoding.UTF8.GetString(text.ToArray())));
            }
        }
        catch (Exception)
        {
            // The socket ended without a close frame, or the server was gone before our close reply.
            // Tests see this as a null close status or a missing message, never as a silent pass.
        }
        finally
        {
            _closed.TrySetResult(null);
            _inbox.Writer.TryComplete();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open) _socket.Abort();
        await _pump.WaitAsync(Patience).ConfigureAwait(false);
        _socket.Dispose();
    }
}
