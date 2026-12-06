using System.Threading.Channels;

namespace DeviceLab.Server.Feed;

/// <summary>
/// Recent readings plus the browsers following them. <see cref="Append"/> and <see cref="Subscribe"/>
/// take the same lock, so a reading appended while a browser is joining is either in its replayed
/// history or in its live updates: never both, never neither.
/// </summary>
public sealed class ReadingLog : IReadingLog
{
    private readonly object _gate = new();
    private readonly Queue<Reading> _window = new();
    private readonly List<Channel<ServerMessage>> _subscribers = [];
    private readonly int _replayWindow;
    private readonly int _subscriberCapacity;
    private readonly TimeProvider _time;
    private readonly FeedHooks _hooks;
    private long _latest;

    public ReadingLog(string deviceId, int replayWindow, int subscriberCapacity, TimeProvider time, FeedHooks hooks, string? streamId = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(replayWindow, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(subscriberCapacity, replayWindow + 3);
        DeviceId = deviceId;
        _replayWindow = replayWindow;
        _subscriberCapacity = subscriberCapacity;
        _time = time;
        _hooks = hooks;
        StreamId = streamId ?? Guid.NewGuid().ToString("N")[..12];
    }

    public string DeviceId { get; }
    public string StreamId { get; }

    public long OldestSeq { get { lock (_gate) return _window.Count == 0 ? 0 : _window.Peek().Seq; } }
    public long LatestSeq { get { lock (_gate) return _latest; } }
    public int SubscriberCount { get { lock (_gate) return _subscribers.Count; } }

    public Reading Append(Func<long, (double X, double Y)> positionFor)
    {
        lock (_gate)
        {
            var seq = _latest + 1;
            var (x, y) = positionFor(seq);
            var reading = new Reading(DeviceId, seq, x, y, _time.GetUtcNow());

            _window.Enqueue(reading);
            if (_window.Count > _replayWindow) _window.Dequeue();
            _latest = seq;

            for (var i = _subscribers.Count - 1; i >= 0; i--)
            {
                var channel = _subscribers[i];
                if (channel.Writer.TryWrite(reading)) continue;
                channel.Writer.TryComplete(new SubscriberOverflowException());
                _subscribers.RemoveAt(i);
            }

            return reading;
        }
    }

    public Subscription Subscribe(long? lastSeq)
    {
        var channel = Channel.CreateBounded<ServerMessage>(new BoundedChannelOptions(_subscriberCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

        lock (_gate)
        {
            foreach (var message in History(lastSeq))
            {
                // The capacity check in the constructor guarantees a full replay fits.
                if (!channel.Writer.TryWrite(message)) throw new InvalidOperationException("Replay did not fit the subscriber queue.");
            }

            _hooks.AfterHistoryCopied?.Invoke();
            _subscribers.Add(channel);
        }

        return new Subscription(channel.Reader, () => Remove(channel));
    }

    /// <summary>What a joining browser needs before live updates. Called under the lock.</summary>
    private IEnumerable<ServerMessage> History(long? lastSeq)
    {
        if (_window.Count == 0)
        {
            yield return new Live(_latest);
            yield break;
        }

        var oldest = _window.Peek().Seq;

        if (lastSeq is null)
        {
            yield return _window.Last();
        }
        else if (lastSeq <= _latest)
        {
            var from = Math.Max(lastSeq.Value, oldest);
            if (lastSeq < oldest - 1) yield return new Gap(lastSeq.Value + 1, oldest - 1);
            yield return new Replay(from, _latest);
            foreach (var reading in _window)
            {
                if (reading.Seq >= from) yield return reading;
            }
        }

        yield return new Live(_latest);
    }

    private void Remove(Channel<ServerMessage> channel)
    {
        lock (_gate) _subscribers.Remove(channel);
        channel.Writer.TryComplete();
    }
}
