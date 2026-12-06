using System.Threading.Channels;
using DeviceLab.Server.Feed;

namespace DeviceLab.Tests;

/// <summary>
/// Deliberately wrong: copies the history, releases the lock, then registers the subscriber
/// ("snapshot, then subscribe"). A reading appended in between is in neither. Exists only so
/// <see cref="TransitionRaceTests"/> can show its race test catches that bug.
/// </summary>
internal sealed class NaiveReadingLog(FeedHooks hooks) : IReadingLog
{
    private readonly object _gate = new();
    private readonly List<Reading> _readings = [];
    private readonly List<Channel<ServerMessage>> _subscribers = [];

    public string DeviceId => "reader-01";
    public string StreamId => "naive";
    public long OldestSeq { get { lock (_gate) return _readings.Count == 0 ? 0 : _readings[0].Seq; } }
    public long LatestSeq { get { lock (_gate) return _readings.Count; } }
    public int SubscriberCount { get { lock (_gate) return _subscribers.Count; } }

    public Reading Append(Func<long, (double X, double Y)> positionFor)
    {
        lock (_gate)
        {
            var seq = _readings.Count + 1L;
            var (x, y) = positionFor(seq);
            var reading = new Reading(DeviceId, seq, x, y, DateTimeOffset.UnixEpoch);
            _readings.Add(reading);
            foreach (var channel in _subscribers) channel.Writer.TryWrite(reading);
            return reading;
        }
    }

    public Subscription Subscribe(long? lastSeq)
    {
        var channel = Channel.CreateUnbounded<ServerMessage>();
        var from = lastSeq ?? 0;

        lock (_gate)
        {
            var latest = _readings.Count;
            channel.Writer.TryWrite(new Replay(from, latest));
            foreach (var reading in _readings.Where(r => r.Seq >= from)) channel.Writer.TryWrite(reading);
            channel.Writer.TryWrite(new Live(latest));
        }

        hooks.AfterHistoryCopied?.Invoke(); // the gap: the lock is not held here

        lock (_gate) _subscribers.Add(channel);
        return new Subscription(channel.Reader, () => { lock (_gate) _subscribers.Remove(channel); });
    }
}
