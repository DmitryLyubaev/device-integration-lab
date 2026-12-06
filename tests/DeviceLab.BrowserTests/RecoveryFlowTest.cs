using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DeviceLab.BrowserTests;

/// <summary>
/// The browser recovery flow end to end. The reader is manual, so the test decides exactly which
/// readings exist and when; every wait is on a DOM state, never on a fixed delay.
/// </summary>
public class RecoveryFlowTest
{
    [Fact]
    public async Task Viewer_RecoversDroppedFeed_WithoutGapsOrDuplicates()
    {
        await using var lab = new KestrelLab();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        var page = await browser.NewPageAsync();
        var status = page.Locator("#status");

        await page.GotoAsync(new Uri(lab.BaseAddress, "/?hold=manual").ToString());
        await Expect(status).ToHaveAttributeAsync("data-state", "live");

        await lab.EmitAsync(10);
        await Expect(page.Locator("#last-seq")).ToHaveTextAsync("10");

        await page.ClickAsync("#btn-drop");
        await Expect(status).ToHaveAttributeAsync("data-state", "disconnected");

        await lab.EmitAsync(10); // 11-20 while the browser is away

        await page.ClickAsync("#btn-reconnect");
        await Expect(status).ToHaveAttributeAsync("data-state", "recovered");
        await Expect(page.Locator("#last-seq")).ToHaveTextAsync("20");

        var applied = await page.EvaluateAsync<int[]>("() => window.viewer.appliedSeqs()");
        Assert.Equal(Enumerable.Range(1, 20), applied);
        await Expect(page.Locator("#counter-duplicates")).ToHaveTextAsync("1");
        await Expect(page.Locator("#counter-gaps")).ToHaveTextAsync("0");
        await Expect(page.Locator("#counter-replayed")).ToHaveTextAsync("10");

        var states = await page.EvaluateAsync<string[]>("() => window.viewer.stateHistory()");
        Assert.Equal(["connecting", "live", "disconnected", "connecting", "replaying", "recovered"], states);

        var events = await page.Locator("#events li").EvaluateAllAsync<string[]>("items => items.map(i => i.dataset.event)");
        AssertInOrder(events, "live", "dropped", "replay", "duplicate", "recovered");
    }

    private static void AssertInOrder(string[] actual, params string[] expected)
    {
        var position = 0;
        foreach (var name in expected)
        {
            var found = Array.IndexOf(actual, name, position);
            Assert.True(found >= 0, $"Event '{name}' missing after position {position} in [{string.Join(", ", actual)}]");
            position = found + 1;
        }
    }
}
