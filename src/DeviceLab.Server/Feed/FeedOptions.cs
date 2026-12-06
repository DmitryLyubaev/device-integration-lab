namespace DeviceLab.Server.Feed;

public sealed class FeedOptions
{
    public const string Section = "Feed";

    /// <summary>How many recent readings can be replayed.</summary>
    public int ReplayWindow { get; set; } = 50;

    /// <summary>Per-browser queue size. Must hold a full replay plus its markers.</summary>
    public int SubscriberCapacity { get; set; } = 256;

    /// <summary>How long a new connection may take to send its resume frame.</summary>
    public int ResumeTimeoutMs { get; set; } = 5000;
}
