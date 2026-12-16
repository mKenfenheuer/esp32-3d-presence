// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using BleLoc.Server.Services;
using static Microsoft.Playwright.Assertions;

namespace BleLoc.UiTests;

[Collection("server")]
public sealed class LiveMapTests(ServerFixture server)
{
    [Theory]
    [InlineData(false, "wohnzimmer", "Wohnzimmer", 9.0, 7.0)]
    [InlineData(true, "kueche", "Küche", 2.5, 2.0)]
    public async Task DeviceFollowsTeleportIntoAnotherRoom(bool mobile, string roomId, string roomName, double x, double y)
    {
        const string device = "keys-max";
        var page = await server.NewPageAsync(mobile);
        await Expect(page.Locator("[data-module=live][data-ready=true]")).ToBeAttachedAsync();
        await Expect(page.GetByTestId($"device-item-{device}")).ToBeVisibleAsync();

        // Timestamp at which the server publishes the new room for the device.
        var clock = Stopwatch.StartNew();
        var published = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnEvent(LiveEvent e)
        {
            if (e is { Type: "device", Data: DeviceDto d } && d.Id == device && d.RoomId == roomId) published.TrySetResult(clock.Elapsed.TotalSeconds);
        }
        server.Live.Event += OnEvent;
        try
        {
            server.World.Teleport(device, "eg", x, y);
            var teleported = clock.Elapsed.TotalSeconds;

            await page.WaitForFunctionAsync(
                "([id, name]) => document.querySelector(`[data-testid=device-room-${id}]`)?.textContent === name",
                new object[] { device, roomName },
                new() { PollingInterval = 20, Timeout = 30_000 });
            var shown = clock.Elapsed.TotalSeconds;
            var publishedAt = await published.Task.WaitAsync(TimeSpan.FromSeconds(1));

            Assert.True(shown - publishedAt < 1.0, $"UI followed {shown - publishedAt:0.000} s after the server published the room");
            Assert.True(shown - teleported < 15, $"room change took {shown - teleported:0.0} s after the teleport");

            if (!mobile)
            {
                await Expect(page.GetByTestId($"device-dot-{device}")).ToHaveAttributeAsync("data-room", roomId);
                await Expect(page.GetByTestId($"room-{roomId}")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("occupied|map-room"));
            }
        }
        finally
        {
            server.Live.Event -= OnEvent;
            server.World.ReleaseOverride(device);
            await page.Context.CloseAsync();
        }
    }
}
