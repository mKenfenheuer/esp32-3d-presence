// SPDX-License-Identifier: Apache-2.0
using static Microsoft.Playwright.Assertions;

namespace BleLoc.UiTests;

[Collection("server")]
public sealed class CalibrationTests(ServerFixture server)
{
    [Fact]
    public async Task SurveyPointAndCheckPointValidation()
    {
        var page = await server.NewPageAsync();
        await page.GotoAsync("/Calibration");

        // Radio map: the reference tag lies in the hallway (1.0 / 5.5).
        await Expect(page.Locator("[data-module=survey][data-ready=true]")).ToBeAttachedAsync();
        await page.GetByTestId("survey-device").SelectOptionAsync("keys-max");
        await page.Locator("[data-module=survey] [data-floor-tab=eg]").ClickAsync();
        await ServerFixture.ClickMapAsync(page, "survey-map", 1.0, 5.5);
        await Expect(page.GetByTestId("survey-status")).ToHaveAttributeAsync("data-done", "true", new() { Timeout = 30_000 });
        await Expect(page.GetByTestId("survey-status")).ToContainTextAsync("Fertig");
        await Expect(page.GetByTestId("survey-point").First).ToBeAttachedAsync();

        // Check point at the same spot, then a 10 s validation.
        await Expect(page.Locator("[data-module=checkpoints][data-ready=true]")).ToBeAttachedAsync();
        await page.GetByTestId("checkpoint-name").FillAsync("Flur Garderobe");
        await page.Locator("[data-module=checkpoints] [data-floor-tab=eg]").ClickAsync();
        await ServerFixture.ClickMapAsync(page, "checkpoint-map", 1.0, 5.5);
        await Expect(page.GetByTestId("checkpoint-list")).ToContainTextAsync("Flur Garderobe");

        await page.GetByTestId("validation-device").SelectOptionAsync("keys-max");
        await page.GetByTestId("checkpoint-list").Locator("[data-testid^=validate-]").First.ClickAsync();
        await Expect(page.GetByTestId("validation-status")).ToHaveAttributeAsync("data-done", "true", new() { Timeout = 30_000 });
        await Expect(page.GetByTestId("validation-status")).ToContainTextAsync("Median");
        await Expect(page.GetByTestId("room-error-flur_eg")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        await page.Context.CloseAsync();
    }
}
