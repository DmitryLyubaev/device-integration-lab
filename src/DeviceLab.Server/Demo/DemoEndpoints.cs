using DeviceLab.Server.Feed;
using DeviceLab.Server.Reader;
using Microsoft.Extensions.Options;
using ReaderService = DeviceLab.Server.Reader.Reader;

namespace DeviceLab.Server.Demo;

/// <summary>Endpoints the viewer and the tests use. Demo-only: there is no sign-in in this lab.</summary>
public static class DemoEndpoints
{
    public const int MaxEmit = 1000;

    public static void MapDemoEndpoints(this IEndpointRouteBuilder app)
    {
        var demo = app.MapGroup("/demo");

        demo.MapPost("/emit", (ReaderService reader, IReadingLog log, int? count) =>
        {
            var n = count ?? 1;
            if (n is < 1 or > MaxEmit) return Results.BadRequest(new { error = $"count must be 1-{MaxEmit}" });
            for (var i = 0; i < n; i++) reader.EmitNext();
            return Results.Ok(new { latestSeq = log.LatestSeq });
        });

        demo.MapGet("/config", (IOptions<ReaderOptions> reader, IOptions<FeedOptions> feed) => Results.Ok(new
        {
            deviceId = reader.Value.DeviceId,
            mode = reader.Value.Mode.ToString(),
            ratePerSecond = reader.Value.RatePerSecond,
            replayWindow = feed.Value.ReplayWindow,
        }));

        demo.MapGet("/path", () => Results.Ok(
            Enumerable.Range(1, PathModel.Period).Select(seq =>
            {
                var (x, y) = PathModel.At(seq);
                return new { seq, x, y };
            })));
    }
}
