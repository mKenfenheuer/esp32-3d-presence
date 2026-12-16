// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Engine;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace BleLoc.UiTests;

[Collection("server")]
public sealed class DeviceTests(ServerFixture server)
{
    private static Task OpenOtherWays(IPage page) => page.Locator("[data-testid=setup-other] > summary").ClickAsync();

    [Fact]
    public async Task AddDeviceFromTheSearch()
    {
        // A tag with a fixed address next to the first node, sending while the test runs.
        const string id = "mac:c0ffee00beef";
        var clock = server.Services.GetRequiredService<EngineClock>();
        var queue = server.Services.GetRequiredService<MeasurementQueue>();
        var nodeId = server.Simulator.Nodes.Keys.First();
        using var stop = new CancellationTokenSource();
        var sender = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var now = clock.Now;
                queue.Write([new MeasurementEvent(nodeId, id, -60, null, now, now, [0xc0, 0xff, 0xee, 0x00, 0xbe, 0xef], 0, "Testtag", false, false, 0x0499)]);
                await Task.Delay(300);
            }
        });

        var page = await server.NewPageAsync(mobile: true);
        await page.GotoAsync("/Devices");
        await page.GetByTestId("setup-scan").ClickAsync();
        var candidate = page.GetByTestId("setup-candidate").Filter(new() { HasText = "Testtag" });
        await Expect(candidate).ToContainTextAsync("feste Adresse", new() { Timeout = 20_000 });
        await candidate.ClickAsync();
        await Expect(page.Locator("[data-name]")).ToHaveValueAsync("Testtag");
        await page.Locator("[data-name]").FillAsync("Werkzeugkiste");
        await page.GetByTestId("setup-go").ClickAsync();
        await Expect(page.GetByTestId("device-row-werkzeugkiste")).ToBeAttachedAsync(new() { Timeout = 10_000 });
        Assert.Equal(0, await page.EvaluateAsync<int>("document.documentElement.scrollWidth - window.innerWidth"));
        await page.Context.CloseAsync();
        stop.Cancel();
        await sender;
    }

    [Fact]
    public async Task EnrolDeviceByIrk()
    {
        var page = await server.NewPageAsync();
        await page.GotoAsync("/Devices");
        await OpenOtherWays(page);
        await page.GetByTestId("add-irk").ClickAsync();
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
        await OpenOtherWays(page);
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
            await OpenOtherWays(page);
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
