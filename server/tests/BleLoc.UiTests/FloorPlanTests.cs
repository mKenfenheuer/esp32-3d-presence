// SPDX-License-Identifier: Apache-2.0
using System.Text.RegularExpressions;
using BleLoc.Server.Services;
using Microsoft.Extensions.DependencyInjection;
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

    [Fact]
    public async Task HomeAssistantFloorsAndAreasAreChosenFromLists()
    {
        server.Services.GetRequiredService<HaRegistry>().Update(new(
            [new("dachgeschoss", "Dachgeschoss", 2), new("erdgeschoss", "Erdgeschoss", 0)],
            [new("buero", "Büro", "dachgeschoss"), new("kueche", "Küche", "erdgeschoss"), new("garten", "Garten")]));

        var page = await server.NewPageAsync();
        await page.GotoAsync("/FloorPlan");
        var create = page.GetByTestId("floor-create");
        await create.GetByTestId("ha-floor").SelectOptionAsync("dachgeschoss");
        await Expect(create.Locator("[name=Name]")).ToHaveValueAsync("Dachgeschoss");
        await Expect(create.Locator("[name=Level]")).ToHaveValueAsync("2");
        await create.Locator("button[type=submit]").ClickAsync();
        await page.WaitForURLAsync("**/FloorPlan/Edit/dachgeschoss");
        await Expect(page.GetByTestId("ha-floor")).ToHaveValueAsync("dachgeschoss");

        // Areas of the matching HA floor come first; choosing one names the room.
        var area = page.GetByTestId("ha-area");
        await Expect(area.Locator("optgroup").First).ToHaveAttributeAsync("label", "Dachgeschoss");
        await Expect(area.Locator("optgroup").Last).ToHaveAttributeAsync("label", "Ohne Etage");
        await Expect(page.Locator("[data-module=editor][data-ready=true]")).ToBeAttachedAsync();
        await page.GetByTestId("mode-room").ClickAsync();
        await area.SelectOptionAsync("buero");
        await Expect(page.GetByTestId("room-name")).ToHaveValueAsync("Büro");
        foreach (var (x, y) in new[] { (1.0, 1.0), (4.0, 1.0), (4.0, 4.0), (1.0, 4.0) })
            await ServerFixture.ClickMapAsync(page, "editor-map", x, y);
        await page.RunAndWaitForResponseAsync(() => page.GetByTestId("editor-finish").ClickAsync(), r => r.Url.Contains("/FloorPlan/AddRoom"));
        await page.ReloadAsync();
        await Expect(page.GetByTestId("room-list").Locator("select[name=haAreaId]")).ToHaveValueAsync("buero");
        await page.Context.CloseAsync();

        // Mobile: the forms fit without horizontal scrolling.
        var mobile = await server.NewPageAsync(mobile: true);
        foreach (var path in new[] { "/FloorPlan", "/FloorPlan/Edit/dachgeschoss" })
        {
            await mobile.GotoAsync(path);
            Assert.Equal(0, await mobile.EvaluateAsync<int>("document.documentElement.scrollWidth - window.innerWidth"));
        }
        await mobile.Context.CloseAsync();
    }
}
