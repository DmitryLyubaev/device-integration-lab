using System.Net;
using System.Net.WebSockets;
using DeviceLab.Server.Feed;
using DeviceLab.Server.Reader;

namespace DeviceLab.Tests;

public class FeedProtocolTests
{
    private static Resume Fresh => new("reader-01", null, null);

    private static long[] Seqs(IEnumerable<ServerMessage> messages)
        => messages.OfType<Reading>().Select(r => r.Seq).ToArray();

    private static long[] Range(long from, long to)
        => Enumerable.Range((int)from, (int)(to - from + 1)).Select(i => (long)i).ToArray();

    private static void Emit(LabFactory lab, int count)
    {
        for (var i = 0; i < count; i++) lab.Reader.EmitNext();
    }

    [Fact]
    public async Task NormalConnection_ShowsExpectedSequenceAndCoordinates()
    {
        await using var lab = new LabFactory();
        await using var client = await FeedClient.ConnectAsync(lab, Fresh);

        Assert.Equal(new Hello(lab.Log.StreamId, 0, 0), await client.NextAsync());
        Assert.Equal(new Live(0), await client.NextAsync());

        Emit(lab, 5);
        var readings = (await client.UntilAsync(m => m is Reading { Seq: 5 })).Cast<Reading>().ToList();

        Assert.Equal(Range(1, 5), readings.Select(r => r.Seq));
        Assert.All(readings, r =>
        {
            Assert.Equal("reader-01", r.DeviceId);
            Assert.Equal(PathModel.At(r.Seq), (r.X, r.Y));
        });
    }

    [Fact]
    public async Task ControlledDisconnect_ReplaysExactMissingRangeWithOneOverlap()
    {
        await using var lab = new LabFactory();
        string streamId;
        await using (var first = await FeedClient.ConnectAsync(lab, Fresh))
        {
            streamId = Assert.IsType<Hello>(await first.NextAsync()).StreamId;
            await first.UntilAsync(m => m is Live);
            Emit(lab, 10);
            Assert.Equal(Range(1, 10), Seqs(await first.UntilAsync(m => m is Reading { Seq: 10 })));
            await first.CloseAsync();
        }

        Emit(lab, 10); // 11-20 happen while disconnected

        await using var second = await FeedClient.ConnectAsync(lab, new Resume("reader-01", streamId, 10));
        Assert.IsType<Hello>(await second.NextAsync());
        var replay = await second.UntilAsync(m => m is Live);

        Assert.Equal(new Replay(10, 20), replay[0]);
        Assert.Equal(Range(10, 20), Seqs(replay));
        Assert.Equal(new Live(20), replay[^1]);

        lab.Reader.EmitNext(); // sentinel
        Assert.Equal(21, Assert.IsType<Reading>(await second.NextAsync()).Seq);
    }

    [Fact]
    public async Task TransitionEmit_ArrivesOnceAndInOrder()
    {
        await using var lab = new LabFactory();
        Emit(lab, 20);
        lab.Hooks.AfterHistoryCopied = () =>
        {
            lab.Hooks.AfterHistoryCopied = null;
            using var started = new ManualResetEventSlim();
            var emit = Task.Run(() => { started.Set(); lab.Reader.EmitNext(); });
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)), "emitting thread never started");
            Assert.False(emit.Wait(TimeSpan.FromMilliseconds(500)), "append was not held by the subscribe lock");
        };

        await using var client = await FeedClient.ConnectAsync(lab, new Resume("reader-01", lab.Log.StreamId, 10));
        Assert.IsType<Hello>(await client.NextAsync());
        var replay = await client.UntilAsync(m => m is Live);
        var transition = Assert.IsType<Reading>(await client.NextAsync());
        Emit(lab, 1); // sentinel
        var sentinel = Assert.IsType<Reading>(await client.NextAsync());

        Assert.Equal(Range(10, 20), Seqs(replay));
        Assert.Equal(new Live(20), replay[^1]);
        Assert.Equal(21, transition.Seq);
        Assert.Equal(22, sentinel.Seq);
    }

    [Fact]
    public async Task OutsideWindow_SendsGap()
    {
        await using var lab = new LabFactory(replayWindow: 50);
        Emit(lab, 100);

        await using var client = await FeedClient.ConnectAsync(lab, new Resume("reader-01", lab.Log.StreamId, 10));
        var messages = await client.UntilAsync(m => m is Live);

        Assert.Equal(new Hello(lab.Log.StreamId, 51, 100), messages[0]);
        Assert.Equal(new Gap(11, 50), messages[1]);
        Assert.Equal(new Replay(51, 100), messages[2]);
        Assert.Equal(Range(51, 100), Seqs(messages));
        Assert.Equal(new Live(100), messages[^1]);
    }

    [Fact]
    public async Task StaleStreamId_SendsResetThenFreshBaseline()
    {
        await using var lab = new LabFactory();
        Emit(lab, 5);

        await using var client = await FeedClient.ConnectAsync(lab, new Resume("reader-01", "old-run", 400));
        var messages = await client.UntilAsync(m => m is Live);

        Assert.Equal(4, messages.Count);
        Assert.IsType<Hello>(messages[0]);
        Assert.Equal(new Reset(lab.Log.StreamId), messages[1]);
        Assert.Equal(5, Assert.IsType<Reading>(messages[2]).Seq);
        Assert.Equal(new Live(5), messages[3]);
    }

    [Theory]
    [InlineData("hello?")]
    [InlineData("""{"type":"other","deviceId":"reader-01"}""")]
    [InlineData("""{"type":"resume","deviceId":"reader-01","lastSeq":-4}""")]
    public async Task MalformedFirstFrame_ClosesWithPolicyViolation(string frame)
    {
        await using var lab = new LabFactory();
        await using var client = await FeedClient.ConnectRawAsync(lab);

        await client.SendRawAsync(frame);

        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.ClosedStatusAsync());
        Assert.Equal(0, lab.Log.SubscriberCount);
    }

    [Fact]
    public async Task SilentClient_IsClosedAfterResumeTimeout()
    {
        await using var lab = new LabFactory(resumeTimeoutMs: 200);
        await using var client = await FeedClient.ConnectRawAsync(lab);

        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.ClosedStatusAsync());
        Assert.Equal(0, lab.Log.SubscriberCount);
    }

    [Fact]
    public async Task UnknownDevice_ClosesWithPolicyViolation()
    {
        await using var lab = new LabFactory();
        await using var client = await FeedClient.ConnectAsync(lab, new Resume("reader-99", null, null));

        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.ClosedStatusAsync());
        Assert.Equal(0, lab.Log.SubscriberCount);
    }

    [Fact]
    public async Task AbortMidReplay_ReleasesSubscription()
    {
        await using var lab = new LabFactory();
        lab.UseKestrel(0);
        lab.StartServer();
        Emit(lab, 50);
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lab.Hooks.SubscriptionDisposed = () => disposed.TrySetResult();

        await using var client = await FeedClient.ConnectOverNetworkAsync(
            lab.ClientOptions.BaseAddress, new Resume("reader-01", lab.Log.StreamId, 1));
        for (var i = 0; i < 3; i++) await client.NextAsync();
        Assert.Equal(1, lab.Log.SubscriberCount);

        client.Abort();

        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, lab.Log.SubscriberCount);
    }

    [Fact]
    public async Task NonWebSocketRequest_Returns400()
    {
        await using var lab = new LabFactory();
        var response = await lab.CreateClient().GetAsync("/feed");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
