using DeviceLab.Server.Demo;
using DeviceLab.Server.Feed;
using DeviceLab.Server.Reader;
using Microsoft.Extensions.Options;
using ReaderService = DeviceLab.Server.Reader.Reader;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOptions<ReaderOptions>()
    .Bind(builder.Configuration.GetSection(ReaderOptions.Section))
    .Validate(o => o.RatePerSecond is > 0 and <= 100, "Reader:RatePerSecond must be between 0 and 100.")
    .ValidateOnStart();
builder.Services.AddOptions<FeedOptions>()
    .Bind(builder.Configuration.GetSection(FeedOptions.Section))
    .Validate(o => o.ReplayWindow >= 1, "Feed:ReplayWindow must be at least 1.")
    .Validate(o => o.SubscriberCapacity >= o.ReplayWindow + 3, "Feed:SubscriberCapacity must be at least ReplayWindow + 3.")
    .Validate(o => o.ResumeTimeoutMs > 0, "Feed:ResumeTimeoutMs must be positive.")
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<FeedHooks>();
builder.Services.AddSingleton<IReadingLog>(sp =>
{
    var reader = sp.GetRequiredService<IOptions<ReaderOptions>>().Value;
    var feed = sp.GetRequiredService<IOptions<FeedOptions>>().Value;
    return new ReadingLog(reader.DeviceId, feed.ReplayWindow, feed.SubscriberCapacity,
        sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<FeedHooks>());
});
builder.Services.AddSingleton<ReaderService>();
builder.Services.AddHostedService<ReaderLoop>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
app.Map("/feed", FeedEndpoint.HandleAsync);
app.MapDemoEndpoints();

app.Run();

public partial class Program;
