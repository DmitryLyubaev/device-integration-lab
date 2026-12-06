using System.Net.WebSockets;
using System.Text;
using Microsoft.Extensions.Options;

namespace DeviceLab.Server.Feed;

/// <summary>
/// <c>/feed</c>: the browser sends one <see cref="Resume"/> frame; the server answers with
/// <see cref="Hello"/>, an optional <see cref="Reset"/>, then the subscription's messages in order.
/// One loop sends (WebSocket sends must not overlap); another only watches for the close.
/// </summary>
public static class FeedEndpoint
{
    public const int MaxResumeBytes = 4096;
    public const WebSocketCloseStatus SubscriberTooSlow = (WebSocketCloseStatus)4001;

    public static async Task HandleAsync(
        HttpContext context, IReadingLog log, FeedHooks hooks, IOptions<FeedOptions> options, IHostApplicationLifetime lifetime)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        var token = connection.Token;

        var resume = await ReceiveResumeAsync(socket, TimeSpan.FromMilliseconds(options.Value.ResumeTimeoutMs), token);
        if (resume is null)
        {
            await CloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "expected resume");
            return;
        }
        if (resume.DeviceId != log.DeviceId)
        {
            await CloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "unknown device");
            return;
        }

        var lastSeq = resume.LastSeq;
        await SendAsync(socket, new Hello(log.StreamId, log.OldestSeq, log.LatestSeq), token);
        if (resume.StreamId is not null && resume.StreamId != log.StreamId)
        {
            await SendAsync(socket, new Reset(log.StreamId), token);
            lastSeq = null;
        }

        var subscription = log.Subscribe(lastSeq);
        try
        {
            var watcher = WatchForCloseAsync(socket, connection);
            await foreach (var message in subscription.Messages.ReadAllAsync(token))
            {
                await SendAsync(socket, message, token);
            }
            await watcher;
        }
        catch (Exception e) when (e is SubscriberOverflowException || e.InnerException is SubscriberOverflowException)
        {
            await CloseAsync(socket, SubscriberTooSlow, "subscriber too slow");
        }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            await CloseAsync(socket, WebSocketCloseStatus.EndpointUnavailable, "server stopping");
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException)
        {
            // The browser closed or vanished; answer a close it sent, otherwise just let go.
            if (socket.State == WebSocketState.CloseReceived)
                await CloseAsync(socket, WebSocketCloseStatus.NormalClosure, "bye");
        }
        finally
        {
            subscription.Dispose();
            hooks.SubscriptionDisposed?.Invoke();
        }
    }

    /// <summary>The first frame as a resume, or null if it is malformed, too big, not text, or late.</summary>
    private static async Task<Resume?> ReceiveResumeAsync(WebSocket socket, TimeSpan timeout, CancellationToken token)
    {
        // Cancelling a pending receive aborts the socket, so race it against a delay instead:
        // that leaves the socket open for a proper close frame.
        var receive = ReceiveTextAsync(socket, token);
        var winner = await Task.WhenAny(receive, Task.Delay(timeout, token));
        if (winner != receive)
        {
            _ = receive.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            return null;
        }

        var text = await receive;
        return text is null ? null : FeedJson.TryParseResume(text);
    }

    private static async Task<string?> ReceiveTextAsync(WebSocket socket, CancellationToken token)
    {
        var buffer = new byte[MaxResumeBytes];
        var length = 0;
        while (true)
        {
            if (length == buffer.Length) return null;
            var result = await socket.ReceiveAsync(buffer.AsMemory(length), token);
            if (result.MessageType != WebSocketMessageType.Text) return null;
            length += result.Count;
            if (result.EndOfMessage) return Encoding.UTF8.GetString(buffer, 0, length);
        }
    }

    /// <summary>Reads (and ignores) anything after the resume frame; cancels the connection when the browser closes or vanishes.</summary>
    private static async Task WatchForCloseAsync(WebSocket socket, CancellationTokenSource connection)
    {
        var buffer = new byte[1024];
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, connection.Token);
                if (result.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException)
        {
            // fall through to cancel
        }
        await connection.CancelAsync();
    }

    private static Task SendAsync(WebSocket socket, ServerMessage message, CancellationToken token)
        => socket.SendAsync(Encoding.UTF8.GetBytes(FeedJson.Serialize(message)), WebSocketMessageType.Text, true, token);

    private static async Task CloseAsync(WebSocket socket, WebSocketCloseStatus status, string reason)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await socket.CloseOutputAsync(status, reason, timeout.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException)
        {
            // the browser is already gone
        }
    }
}
