using DeviceLab.Server.Feed;
using DeviceLab.Server.Reader;

namespace DeviceLab.Tests;

public class ReadingLogTests
{
    private static ReadingLog NewLog(int window = 50, int capacity = 256)
        => new("reader-01", window, capacity, TimeProvider.System, new FeedHooks());

    private static void AppendMany(IReadingLog log, int count)
    {
        for (var i = 0; i < count; i++) log.Append(PathModel.At);
    }

    /// <summary>Everything queued so far. Subscribe and Append write synchronously, so no waiting is needed.</summary>
    internal static List<ServerMessage> Drain(Subscription subscription)
    {
        var messages = new List<ServerMessage>();
        while (subscription.Messages.TryRead(out var message)) messages.Add(message);
        return messages;
    }

    private static long[] Seqs(IEnumerable<ServerMessage> messages)
        => messages.OfType<Reading>().Select(r => r.Seq).ToArray();

    private static long[] Range(long from, long to) => Enumerable.Range((int)from, (int)(to - from + 1)).Select(i => (long)i).ToArray();

    [Fact]
    public void Fresh_EmptyLog_GetsLiveZero()
    {
        using var sub = NewLog().Subscribe(null);
        Assert.Equal([new Live(0)], Drain(sub));
    }

    [Fact]
    public void Fresh_NonEmpty_StartsFromNewest()
    {
        var log = NewLog();
        AppendMany(log, 5);
        using var sub = log.Subscribe(null);

        var messages = Drain(sub);

        Assert.Equal(2, messages.Count);
        Assert.Equal(5, Assert.IsType<Reading>(messages[0]).Seq);
        Assert.Equal(new Live(5), messages[1]);
    }

    [Fact]
    public void Resume_InsideWindow_ReplaysFromLastSeqInclusive()
    {
        var log = NewLog();
        AppendMany(log, 20);
        using var sub = log.Subscribe(10);

        var messages = Drain(sub);

        Assert.Equal(new Replay(10, 20), messages[0]);
        Assert.Equal(Range(10, 20), Seqs(messages));
        Assert.Equal(new Live(20), messages[^1]);
        Assert.Equal(13, messages.Count);
    }

    [Fact]
    public void Resume_ThenAppend_DeliversLiveOnce()
    {
        var log = NewLog();
        AppendMany(log, 20);
        using var sub = log.Subscribe(10);
        Drain(sub);

        log.Append(PathModel.At);

        var after = Drain(sub);
        Assert.Equal([21L], Seqs(after));
        Assert.Single(after);
    }

    [Fact]
    public void Resume_OutsideWindow_SendsGapThenOldest()
    {
        var log = NewLog(window: 50);
        AppendMany(log, 100);
        using var sub = log.Subscribe(10);

        var messages = Drain(sub);

        Assert.Equal(new Gap(11, 50), messages[0]);
        Assert.Equal(new Replay(51, 100), messages[1]);
        Assert.Equal(Range(51, 100), Seqs(messages));
        Assert.Equal(new Live(100), messages[^1]);
        Assert.Equal(51, log.OldestSeq);
    }

    [Fact]
    public void Resume_JustBeforeOldest_NoGapNoOverlap()
    {
        var log = NewLog(window: 50);
        AppendMany(log, 100);
        using var sub = log.Subscribe(50);

        var messages = Drain(sub);

        Assert.DoesNotContain(messages, m => m is Gap);
        Assert.Equal(new Replay(51, 100), messages[0]);
        Assert.Equal(Range(51, 100), Seqs(messages));
    }

    [Fact]
    public void Resume_AheadOfLatest_LiveOnly()
    {
        var log = NewLog();
        AppendMany(log, 20);
        using var sub = log.Subscribe(99);
        Assert.Equal([new Live(20)], Drain(sub));
    }

    [Fact]
    public void Resume_EmptyLog_GetsLiveZero()
    {
        using var sub = NewLog().Subscribe(7);
        Assert.Equal([new Live(0)], Drain(sub));
    }

    [Fact]
    public void Append_CoordinatesComeFromPositionFunction()
    {
        var log = NewLog();
        Reading last = null!;
        for (var i = 0; i < 15; i++) last = log.Append(PathModel.At);

        Assert.Equal(15, last.Seq);
        Assert.Equal("reader-01", last.DeviceId);
        Assert.Equal((78.28, 50.00), (last.X, last.Y));
    }

    [Fact]
    public async Task SlowSubscriber_IsRemovedWithOverflow()
    {
        var log = NewLog(window: 50, capacity: 56);
        using var slow = log.Subscribe(null);
        using var fast = log.Subscribe(null);
        var fastMessages = new List<ServerMessage>(Drain(fast));

        for (var i = 0; i < 60; i++)
        {
            log.Append(PathModel.At);
            fastMessages.AddRange(Drain(fast));
        }

        Drain(slow); // the queue keeps what it already holds; completion follows once that is read
        await Assert.ThrowsAsync<SubscriberOverflowException>(() => slow.Messages.Completion);
        Assert.Equal(1, log.SubscriberCount);
        Assert.Equal(new Live(0), fastMessages[0]);
        Assert.Equal(Range(1, 60), Seqs(fastMessages));
    }

    [Fact]
    public void Dispose_Unsubscribes()
    {
        var log = NewLog();
        var sub = log.Subscribe(null);
        Assert.Equal(1, log.SubscriberCount);

        sub.Dispose();

        Assert.Equal(0, log.SubscriberCount);
    }

    [Fact]
    public void StreamId_IsTwelveHexCharacters()
        => Assert.Matches("^[0-9a-f]{12}$", NewLog().StreamId);
}
