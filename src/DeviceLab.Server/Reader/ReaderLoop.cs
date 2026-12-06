using Microsoft.Extensions.Options;

namespace DeviceLab.Server.Reader;

/// <summary>Drives the reader on a timer. Does nothing in <see cref="ReaderMode.Manual"/>.</summary>
public sealed class ReaderLoop(Reader reader, IOptions<ReaderOptions> options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.Mode == ReaderMode.Manual) return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1 / options.Value.RatePerSecond));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken)) reader.EmitNext();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down
        }
    }
}
