using DeviceLab.Server.Feed;
using DeviceLab.Server.Reader;

namespace DeviceLab.Tests;

/// <summary>
/// A reading emitted on another thread while a browser is switching from replay to live.
/// The hook fires at the worst moment: history copied, subscriber not yet registered.
/// </summary>
public class TransitionRaceTests
{
    private sealed record Outcome(bool AppendFinishedInsideHook, List<ServerMessage> Messages);

    private static Outcome Run(Func<FeedHooks, IReadingLog> create)
    {
        var hooks = new FeedHooks();
        var log = create(hooks);
        for (var i = 0; i < 20; i++) log.Append(PathModel.At);

        var appendFinished = false;
        hooks.AfterHistoryCopied = () =>
        {
            hooks.AfterHistoryCopied = null; // one shot
            using var started = new ManualResetEventSlim();
            var emit = Task.Run(() => { started.Set(); log.Append(PathModel.At); });
            // Only start the clock once the other thread is about to append, so a slow thread pool
            // cannot make "the append did not finish" look like proof of the lock.
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)), "emitting thread never started");
            // A correct log holds its lock here, so this append cannot finish until Subscribe returns.
            appendFinished = emit.Wait(TimeSpan.FromMilliseconds(500));
        };

        using var subscription = log.Subscribe(10);
        SpinWait.SpinUntil(() => log.LatestSeq == 21, TimeSpan.FromSeconds(5));
        log.Append(PathModel.At); // sentinel: seq 22

        return new Outcome(appendFinished, ReadingLogTests.Drain(subscription));
    }

    private static long[] SeqsAfterLive(List<ServerMessage> messages)
        => messages.SkipWhile(m => m is not Live).OfType<Reading>().Select(r => r.Seq).ToArray();

    [Fact]
    public void ReadingLog_TransitionEmit_ArrivesOnceAfterLive()
    {
        var outcome = Run(hooks => new ReadingLog("reader-01", 50, 256, TimeProvider.System, hooks));

        Assert.False(outcome.AppendFinishedInsideHook); // the transition is atomic
        Assert.Equal(new Live(20), outcome.Messages.Single(m => m is Live));
        Assert.Equal([21L, 22L], SeqsAfterLive(outcome.Messages));
        Assert.Single(outcome.Messages, m => m is Reading { Seq: 21 });
    }

    [Fact]
    public void NaiveLog_TransitionEmit_IsLost()
    {
        var outcome = Run(hooks => new NaiveReadingLog(hooks));

        Assert.True(outcome.AppendFinishedInsideHook);
        Assert.Equal([22L], SeqsAfterLive(outcome.Messages));
        Assert.DoesNotContain(outcome.Messages, m => m is Reading { Seq: 21 });
    }
}
