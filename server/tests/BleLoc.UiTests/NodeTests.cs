// SPDX-License-Identifier: Apache-2.0
using System.Text.RegularExpressions;
using BleLoc.Protocol;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace BleLoc.UiTests;

[Collection("server")]
public sealed class NodeTests(ServerFixture server)
{
    private static async Task ReloadUntilAsync(IPage page, ILocator locator, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (await locator.CountAsync() == 0)
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("Element did not appear: " + locator);
            await Task.Delay(1000);
            await page.ReloadAsync();
        }
    }

    [Fact]
    public async Task ApproveNewNodeAndPlaceIt()
    {
        const string id = "b10c0000ff01";
        // A node with an unknown id (and a key the server does not know) shows up as pending.
        var unknown = server.Simulator.AddNode(id, FrameCodec.NewKey(), server.UdpEndpoint);
        var page = await server.NewPageAsync();
        await page.GotoAsync("/Nodes");
        await ReloadUntilAsync(page, page.GetByTestId($"pending-{id}"), TimeSpan.FromSeconds(15));

        await page.GetByTestId($"pending-{id}").Locator("[name=name]").FillAsync("Keller Werkstatt");
        await page.GetByTestId($"approve-{id}").ClickAsync();
        var key = (await page.GetByTestId("node-key").InnerTextAsync()).Trim();
        Assert.Equal(64, key.Length);

        // Node web page step: the node restarts with the shown key.
        await unknown.DisposeAsync();
        server.Simulator.AddNode(id, Hex.Parse(key), server.UdpEndpoint);

        await page.GotoAsync($"/Nodes/Edit/{id}");
        var form = page.GetByTestId("node-edit");
        await form.Locator("[name=FloorId]").SelectOptionAsync("eg");
        await form.Locator("[name=X]").FillAsync("6");
        await form.Locator("[name=Y]").FillAsync("2");
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(page.GetByTestId($"node-row-{id}")).ToContainTextAsync(new Regex(@"6[.,]0 / 2[.,]0 m"));
        await ReloadUntilAsync(page, page.Locator($"[data-testid=node-status-{id}]:text('online')"), TimeSpan.FromSeconds(20));

        // Drag-and-drop on the placement map moves it.
        await Expect(page.Locator("[data-module=node-placement][data-ready=true]")).ToBeAttachedAsync();
        await page.Locator("[data-module=node-placement] [data-floor-tab=eg]").ClickAsync();
        var map = page.GetByTestId("nodes-map");
        var from = await map.EvaluateAsync<double[]>(Js, new[] { 6.0, 2.0 });
        var to = await map.EvaluateAsync<double[]>(Js, new[] { 7.0, 3.0 });
        await page.Mouse.MoveAsync((float)from[0], (float)from[1]);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync((float)to[0], (float)to[1], new() { Steps = 5 });
        await page.Mouse.UpAsync();
        await Expect(page.Locator($"[data-node-position={id}]")).ToContainTextAsync(new Regex(@"7[.,]0 / 3[.,]0 m"), new() { Timeout = 5000 });
        await page.Context.CloseAsync();
    }

    private const string Js = @"(svg, xy) => { const pt = svg.createSVGPoint(); pt.x = xy[0]; pt.y = xy[1]; const r = pt.matrixTransform(svg.getScreenCTM()); return [r.x, r.y]; }";

    [Fact]
    public async Task FailedNodeIsShownOffline()
    {
        const string id = "b10c00000009";
        var page = await server.NewPageAsync();
        await page.GotoAsync("/Nodes");
        await Expect(page.GetByTestId($"node-status-{id}")).ToHaveTextAsync("online");
        server.World.FailNode(id);
        try
        {
            // Three missed heartbeats (10 s interval) mark the node offline; the list updates live.
            await Expect(page.GetByTestId($"node-status-{id}")).ToHaveTextAsync("offline", new() { Timeout = 60_000 });
            await page.ReloadAsync();
            await Expect(page.GetByTestId($"node-status-{id}")).ToHaveTextAsync("offline");
        }
        finally
        {
            server.World.RestoreNode(id);
            await page.Context.CloseAsync();
        }
    }
}
