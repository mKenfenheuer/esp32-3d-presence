// SPDX-License-Identifier: Apache-2.0
using static Microsoft.Playwright.Assertions;

namespace BleLoc.UiTests;

[Collection("server")]
public sealed class HistoryTests(ServerFixture server)
{
    [Fact]
    public async Task TimelineAndPlayback()
    {
        var page = await server.NewPageAsync();
        var until = DateTime.UtcNow.AddSeconds(30);
        await page.GotoAsync("/History?deviceId=iphone-max");
        while (await page.GetByTestId("stay").CountAsync() == 0 || await page.Locator("[data-sample-count]").InnerTextAsync() is "0" or "1")
        {
            Assert.True(DateTime.UtcNow < until, "no history recorded");
            await Task.Delay(2000);
            await page.ReloadAsync();
            await Expect(page.Locator("[data-module=history][data-ready=true]")).ToBeAttachedAsync();
        }
        await Expect(page.GetByTestId("timeline-bar")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("playback-dot")).ToBeAttachedAsync();

        var start = await page.GetByTestId("playback-time").InnerTextAsync();
        await page.GetByTestId("playback-play").ClickAsync();
        await Expect(page.GetByTestId("playback-time")).Not.ToHaveTextAsync(start, new() { Timeout = 10_000 });
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task DiagnosticsShowsRssiAndLatency()
    {
        var page = await server.NewPageAsync();
        await page.GotoAsync("/Diagnostics");
        await page.GetByTestId("diag-device").SelectOptionAsync("keys-max");
        await Expect(page.GetByTestId("rssi-table").Locator("tr").First).Not.ToContainTextAsync("Keine aktuellen", new() { Timeout = 10_000 });
        await Expect(page.GetByTestId("latency-median")).ToContainTextAsync("ms");
        await page.Context.CloseAsync();
    }
}
