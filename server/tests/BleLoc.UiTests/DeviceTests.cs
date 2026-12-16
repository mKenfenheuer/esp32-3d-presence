// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace BleLoc.UiTests;

[Collection("server")]
public sealed class DeviceTests(ServerFixture server)
{
    [Fact]
    public async Task EnrolDeviceByIrk()
    {
        var page = await server.NewPageAsync();
        await page.GotoAsync("/Devices");
        var form = page.GetByTestId("form-irk");
        await form.Locator("[name=Name]").FillAsync("Tablet Anna");
        await form.Locator("[name=Person]").FillAsync("Anna");
        await form.Locator("[name=Irk]").FillAsync("00112233445566778899aabbccddeeff");
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(page.GetByTestId("flash")).ToContainTextAsync("Tablet Anna");
        await Expect(page.GetByTestId("device-row-tablet_anna")).ToContainTextAsync("irk:");
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task EnrolDeviceByAddress()
    {
        var page = await server.NewPageAsync();
        const string id = "mac:f0e1d2c3b4a5";
        var until = DateTime.UtcNow.AddSeconds(20);
        await page.GotoAsync("/Devices");
        while (await page.Locator($"[data-testid=nearby-select] option[value='{id}']").CountAsync() == 0)
        {
            Assert.True(DateTime.UtcNow < until, "guest phone did not appear in the nearby list");
            await Task.Delay(1000);
            await page.ReloadAsync();
        }
        await page.GetByTestId("add-address").ClickAsync();
        var form = page.GetByTestId("form-address");
        await form.Locator("[name=Name]").FillAsync("Gast Telefon");
        await form.Locator("[name=Identifier]").SelectOptionAsync(id);
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(page.GetByTestId("device-row-gast_telefon")).ToContainTextAsync(id);
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task EnrolFindMyTag()
    {
        var localization = server.Services.GetRequiredService<LocalizationService>();
        var page = await server.NewPageAsync();
        await page.GotoAsync("/Devices");

        for (var attempt = 0; ; attempt++)
        {
            // The tag lies at the node with the strongest reception; pick that node like a user would.
            var until = DateTime.UtcNow.AddSeconds(30);
            NearbyDto? tag;
            while ((tag = localization.Nearby.FirstOrDefault(n => n.Id.StartsWith("findmy:") && n.StrongestNode is not null)) is null)
            {
                Assert.True(DateTime.UtcNow < until, "Find My tag not received");
                await Task.Delay(500);
            }
            await page.ReloadAsync();
            await page.GetByTestId("add-findmy").ClickAsync();
            var form = page.GetByTestId("form-findmy");
            await form.Locator("[name=Name]").FillAsync("Rucksack");
            await form.Locator("[name=NodeId]").SelectOptionAsync(tag.StrongestNode!);
            await form.Locator("button[type=submit]").ClickAsync();
            if (await page.GetByTestId("device-row-rucksack").CountAsync() > 0) break;
            Assert.True(attempt < 3, "Find My enrolment failed: " + await page.GetByTestId("flash-error").InnerTextAsync());
        }
        await Expect(page.GetByTestId("device-row-rucksack")).ToContainTextAsync("findmy:");
        await page.Context.CloseAsync();
    }
}
