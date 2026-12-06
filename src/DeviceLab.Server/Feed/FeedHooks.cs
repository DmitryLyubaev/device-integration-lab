namespace DeviceLab.Server.Feed;

/// <summary>Test seams. They stay null in normal runs.</summary>
public sealed class FeedHooks
{
    /// <summary>
    /// Runs inside <see cref="ReadingLog.Subscribe"/> after the history and the live marker are queued
    /// and before the subscriber is registered.
    /// </summary>
    public Action? AfterHistoryCopied { get; set; }

    /// <summary>Runs after a feed connection has released its subscription.</summary>
    public Action? SubscriptionDisposed { get; set; }
}
