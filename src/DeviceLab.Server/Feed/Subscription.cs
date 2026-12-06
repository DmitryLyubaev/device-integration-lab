using System.Threading.Channels;

namespace DeviceLab.Server.Feed;

/// <summary>One browser's ordered queue. Dispose to stop receiving.</summary>
public sealed class Subscription(ChannelReader<ServerMessage> messages, Action onDispose) : IDisposable
{
    private int _disposed;

    /// <summary>
    /// Completes with <see cref="SubscriberOverflowException"/> if the browser fell too far behind
    /// (after the messages already queued have been read).
    /// </summary>
    public ChannelReader<ServerMessage> Messages { get; } = messages;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) onDispose();
    }
}

public sealed class SubscriberOverflowException()
    : Exception("The subscriber queue was full; the browser must reconnect and resume.");
