namespace DeviceLab.Server.Feed;

public interface IReadingLog
{
    string DeviceId { get; }
    string StreamId { get; }

    /// <summary>Oldest reading still available for replay; 0 when empty.</summary>
    long OldestSeq { get; }

    /// <summary>Newest reading; 0 when empty.</summary>
    long LatestSeq { get; }

    int SubscriberCount { get; }

    /// <summary>Assigns the next sequence number, stores the reading and sends it to every subscriber.</summary>
    Reading Append(Func<long, (double X, double Y)> positionFor);

    /// <summary>
    /// Queues the history a browser needs (from <paramref name="lastSeq"/> inclusive), a <see cref="Live"/>
    /// marker, and then every later reading. Pass null for a first connection.
    /// </summary>
    Subscription Subscribe(long? lastSeq);
}
