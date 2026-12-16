// SPDX-License-Identifier: Apache-2.0
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace BleLoc.UiTests;

[Collection("server")]
public sealed class FloorPlanTests(ServerFixture server)
{
    [Fact]
    public async Task UploadPlanSetScaleAndDrawRoom()
    {
        var page = await server.NewPageAsync();
        await page.GotoAsync("/FloorPlan");
        var create = page.GetByTestId("floor-create");
        await create.Locator("[name=Name]").FillAsync("Keller");
        await create.Locator("[name=Level]").FillAsync("-1");
        await create.Locator("[name=Elevation]").FillAsync("-2.5");
        await create.Locator("[name=WidthM]").FillAsync("12");
        await create.Locator("button[type=submit]").ClickAsync();
        await page.WaitForURLAsync("**/FloorPlan/Edit/keller");

        // 600 × 400 px plan → 50 px/m with the 12 m start width.
        await page.GetByTestId("plan-file").SetInputFilesAsync(new FilePayload { Name = "keller.png", MimeType = "image/png", Buffer = TestImages.Png(600, 400) });
        await page.GetByTestId("plan-upload").ClickAsync();
        await Expect(page.GetByTestId("plan-info")).ToContainTextAsync(new Regex(@"600 × 400 px, 50[.,]0 px/m"));

        // Scale: two points 4 m apart in the current scale are really 8 m → 25 px/m.
        await Expect(page.Locator("[data-module=editor][data-ready=true]")).ToBeAttachedAsync();
        await page.GetByTestId("mode-scale").ClickAsync();
        await ServerFixture.ClickMapAsync(page, "editor-map", 1, 1);
        await ServerFixture.ClickMapAsync(page, "editor-map", 5, 1);
        await page.GetByTestId("scale-distance").FillAsync("8");
        await page.RunAndWaitForResponseAsync(() => page.GetByTestId("editor-finish").ClickAsync(), r => r.Url.Contains("/FloorPlan/SetScale"));
        await page.ReloadAsync();
        await Expect(page.GetByTestId("plan-info")).ToContainTextAsync(new Regex(@"25[.,]0 px/m"));

        // Draw a room of 4 × 3 m.
        await Expect(page.Locator("[data-module=editor][data-ready=true]")).ToBeAttachedAsync();
        await page.GetByTestId("mode-room").ClickAsync();
        await page.GetByTestId("room-name").FillAsync("Werkstatt");
        foreach (var (x, y) in new[] { (2.0, 2.0), (6.0, 2.0), (6.0, 5.0), (2.0, 5.0) })
            await ServerFixture.ClickMapAsync(page, "editor-map", x, y);
        await page.GetByTestId("editor-finish").ClickAsync();
        await Expect(page.GetByTestId("room-werkstatt")).ToBeAttachedAsync();
        await page.ReloadAsync();
        await Expect(page.GetByTestId("room-list").Locator("input[value=Werkstatt]")).ToHaveCountAsync(1);
        await page.Context.CloseAsync();
    }
}
