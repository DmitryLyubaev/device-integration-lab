using DeviceLab.Server.Reader;
using Microsoft.Playwright;

namespace DeviceLab.BrowserTests;

/// <summary>
/// Records the README demo: frames for the animation plus four stills. Runs only with
/// DEMO_RECORD=1 because it takes about 30 seconds of real time (the reader runs on its timer).
/// The pauses here pace a recording; they assert nothing.
/// </summary>
public class DemoRecording
{
    private const int FrameMs = 200;

    [Fact]
    public async Task Record_Demo()
    {
        if (Environment.GetEnvironmentVariable("DEMO_RECORD") != "1") return;

        var root = RepoRoot();
        var frames = Directory.CreateDirectory(Path.Combine(root, "artifacts", "demo-frames"));
        foreach (var old in frames.GetFiles("*.png")) old.Delete();
        var media = Directory.CreateDirectory(Path.Combine(root, "docs", "media")).FullName;

        await using var lab = new KestrelLab(ReaderMode.Timer);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1000, Height = 640 } });
        var frame = 0;

        async Task Capture(TimeSpan duration, Func<Task<bool>>? until = null)
        {
            var end = DateTime.UtcNow + duration;
            while (DateTime.UtcNow < end)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(frames.FullName, $"{++frame:D4}.png") });
                if (until is not null && await until()) return;
                await Task.Delay(FrameMs);
            }
        }

        Task<bool> StateIs(string state)
            => page.Locator("#status").GetAttributeAsync("data-state").ContinueWith(t => t.Result == state);

        Task Still(string name) => page.ScreenshotAsync(new() { Path = Path.Combine(media, name) });

        await page.GotoAsync(lab.BaseAddress.ToString());
        await page.Locator("#status[data-state=live]").WaitForAsync();
        await Capture(TimeSpan.FromSeconds(4));
        await Still("live.png");

        await page.ClickAsync("#btn-drop");
        await page.Locator("#status[data-state=disconnected]").WaitForAsync();
        await Capture(TimeSpan.FromSeconds(1.5));
        await Still("disconnected.png");
        await Capture(TimeSpan.FromSeconds(10), () => StateIs("recovered"));
        await Capture(TimeSpan.FromSeconds(2));
        await Still("recovered.png");

        await page.ClickAsync("#btn-drop-long");
        await Capture(TimeSpan.FromSeconds(20), () => StateIs("recovered"));
        await Capture(TimeSpan.FromSeconds(3));
        await Still("recovered-gap.png");

        Assert.True(frame > 50, $"only {frame} frames captured");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DeviceLab.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
