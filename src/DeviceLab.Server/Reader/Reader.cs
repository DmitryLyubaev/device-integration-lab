using DeviceLab.Server.Feed;

namespace DeviceLab.Server.Reader;

/// <summary>The simulated location reader: each reading is the next point on <see cref="PathModel"/>.</summary>
public sealed class Reader(IReadingLog log)
{
    public Reading EmitNext() => log.Append(PathModel.At);
}
