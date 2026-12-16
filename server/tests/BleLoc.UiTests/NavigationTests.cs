// SPDX-License-Identifier: Apache-2.0
namespace BleLoc.UiTests;

[Collection("server")]
public sealed class NavigationTests(ServerFixture server)
{
    private static readonly string[] Pages = ["/", "/FloorPlan", "/FloorPlan/Edit/eg", "/Nodes", "/Devices", "/Calibration", "/History", "/Diagnostics", "/Settings"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AllPagesLoadWithoutScriptErrors(bool mobile)
    {
        var page = await server.NewPageAsync(mobile);
        var errors = new List<string>();
        page.PageError += (_, e) => errors.Add(e);
        foreach (var path in Pages)
        {
            var response = await page.GotoAsync(path);
            Assert.Equal(200, response!.Status);
            await page.WaitForLoadStateAsync(Microsoft.Playwright.LoadState.NetworkIdle);
            // Mobile breakpoints: no page may scroll sideways.
            var overflow = await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth > window.innerWidth + 1");
            Assert.False(overflow, $"{path} overflows horizontally");
        }
        Assert.Empty(errors);
        await page.Context.CloseAsync();
    }
}
