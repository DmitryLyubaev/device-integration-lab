using DeviceLab.Server.Feed;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using ReaderService = DeviceLab.Server.Reader.Reader;

namespace DeviceLab.Tests;

/// <summary>
/// The whole app in memory with the reader in manual mode: nothing is emitted unless a test asks.
/// Create one per test so each test gets a fresh log.
/// </summary>
public sealed class LabFactory(int replayWindow = 50, int subscriberCapacity = 256, int resumeTimeoutMs = 5000)
    : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Reader:Mode", "Manual");
        builder.UseSetting("Feed:ReplayWindow", replayWindow.ToString());
        builder.UseSetting("Feed:SubscriberCapacity", subscriberCapacity.ToString());
        builder.UseSetting("Feed:ResumeTimeoutMs", resumeTimeoutMs.ToString());
    }

    public ReaderService Reader => Services.GetRequiredService<ReaderService>();
    public IReadingLog Log => Services.GetRequiredService<IReadingLog>();
    public FeedHooks Hooks => Services.GetRequiredService<FeedHooks>();
}
