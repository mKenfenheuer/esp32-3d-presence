// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Text.Json;
using BleLoc.Protocol;
using BleLoc.Protocol.V1;
using BleLoc.Server.Engine;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Services;
using BleLoc.Simulation;
using Microsoft.Extensions.DependencyInjection;

namespace BleLoc.Tests;

/// <summary>Tracker section: AirTag, Find Hub and other trackers the nodes recognize.</summary>
[Collection("server")]
public class TrackerTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private const string NodeId = "b10c00000001";

    /// <summary>Feeds advertisements of one tracker as node b10c00000001 received them, ending secondsAgo before now.</summary>
    private void Advertise(string deviceId, byte[] address, TagNetwork network, bool separated, uint info, double secondsAgo = 0, double span = 0)
    {
        var clock = server.App.Services.GetRequiredService<EngineClock>();
        var queue = server.App.Services.GetRequiredService<MeasurementQueue>();
        var end = clock.Now - secondsAgo;
        var times = span > 0 ? new[] { end - span, end - span / 2, end } : new[] { end - 0.2, end - 0.1, end };
        queue.Write([.. times.Select(t => new MeasurementEvent(NodeId, deviceId, -60, null, t, clock.Now, address, 0, null, true, false, 0,
            network, separated, info))]);
    }

    private async Task<JsonElement> Tracker(string id)
    {
        JsonElement found = default;
        await ServerFixture.WaitUntil(() =>
        {
            var r = server.Http.GetAsync($"/api/v1/trackers/{id}").Result;
            if (r.StatusCode != HttpStatusCode.OK) return false;
            found = JsonDocument.Parse(r.Content.ReadAsStringAsync().Result).RootElement;
            return true;
        }, TimeSpan.FromSeconds(10), $"tracker {id}");
        return found;
    }

    [Fact]
    public async Task Separated_airtag_is_classified_and_can_ring()
    {
        var node = server.Simulation.Host!.Nodes[NodeId];
        await ServerFixture.WaitUntil(() => node.Connected, TimeSpan.FromSeconds(15), "node config");
        var address = Hex.Parse("d1a2b3c4d5e6");
        Advertise("findmy:d1a2b3c4d5e6", address, TagNetwork.AppleFindMy, separated: true, info: 0x10);

        var t = await Tracker("findmy:d1a2b3c4d5e6");
        Assert.Equal("apple", t.GetProperty("network").GetString());
        Assert.Equal("airtag", t.GetProperty("type").GetString());
        Assert.True(t.GetProperty("separated").GetBoolean());
        Assert.False(t.GetProperty("known").GetBoolean());
        Assert.Equal(NodeId, t.GetProperty("node_id").GetString());
        Assert.True(t.GetProperty("can_sound").GetBoolean());

        // Old firmware cannot ring.
        var old = node.Firmware;
        try
        {
            var refused = await server.Http.PostAsync("/api/v1/trackers/findmy:d1a2b3c4d5e6/sound", null);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Contains("0.4.0", await refused.Content.ReadAsStringAsync());

            node.Firmware = "0.4.0";
            await ServerFixture.WaitUntil(() => server.Runtime.Get(NodeId).Firmware == "0.4.0", TimeSpan.FromSeconds(20), "heartbeat with 0.4.0");
            Advertise("findmy:d1a2b3c4d5e6", address, TagNetwork.AppleFindMy, separated: true, info: 0x10);
            var post = await server.Http.PostAsync("/api/v1/trackers/findmy:d1a2b3c4d5e6/sound", null);
            Assert.Equal(HttpStatusCode.OK, post.StatusCode);
            var cmd = node.Commands.Last(c => c.Action == Command.Types.Action.TrackerSound);
            Assert.Equal(address, cmd.PairAddress.ToByteArray());
            Assert.Equal(1u, cmd.PairAddressType);
            Assert.Equal(TrackerNetwork.TrackerAppleFindmy, cmd.Tracker);

            await ServerFixture.WaitUntil(() =>
                Tracker("findmy:d1a2b3c4d5e6").Result.GetProperty("sound_status").GetString() == "ok", TimeSpan.FromSeconds(10), "sound result");
        }
        finally
        {
            node.Firmware = old;
        }
    }

    [Fact]
    public async Task Tracker_near_its_owner_cannot_ring()
    {
        Advertise("fmdn:4a0000000001", Hex.Parse("4a0000000001"), TagNetwork.GoogleFindHub, separated: false, info: 0x40);
        var t = await Tracker("fmdn:4a0000000001");
        Assert.Equal("google", t.GetProperty("network").GetString());
        Assert.Equal("findhub", t.GetProperty("type").GetString());
        Assert.False(t.GetProperty("can_sound").GetBoolean());
        var post = await server.Http.PostAsync("/api/v1/trackers/fmdn:4a0000000001/sound", null);
        Assert.Equal(HttpStatusCode.Conflict, post.StatusCode);
    }

    [Fact]
    public async Task Foreign_tracker_raises_an_alert_after_the_set_time()
    {
        var settings = server.App.Services.GetRequiredService<SettingsService>();
        var before = settings.Engine;
        await settings.SetEngineAsync(before with { TrackerAlertMinutes = 1 });
        await server.App.Services.GetRequiredService<SiteModelProvider>().RebuildAsync();
        try
        {
            // Seen for 30 s: no alert yet. Then for 90 s: alert.
            Advertise("fmdn:4a0000000002", Hex.Parse("4a0000000002"), TagNetwork.GoogleFindHub, separated: true, info: 0x41, span: 30);
            Assert.False((await Tracker("fmdn:4a0000000002")).GetProperty("alert").GetBoolean());
            Advertise("fmdn:4a0000000003", Hex.Parse("4a0000000003"), TagNetwork.GoogleFindHub, separated: true, info: 0x41, span: 90);
            var t = await Tracker("fmdn:4a0000000003");
            Assert.True(t.GetProperty("alert").GetBoolean());
            Assert.True(t.GetProperty("present").GetBoolean());
        }
        finally
        {
            await settings.SetEngineAsync(before);
            await server.App.Services.GetRequiredService<SiteModelProvider>().RebuildAsync();
        }
    }

    [Fact]
    public async Task New_address_continues_the_tracker_that_just_vanished()
    {
        Advertise("dult:5b0000000001", Hex.Parse("5b0000000001"), TagNetwork.Dult, separated: true, info: 4, secondsAgo: 20);
        await Tracker("dult:5b0000000001");
        Advertise("dult:5b0000000002", Hex.Parse("5b0000000002"), TagNetwork.Dult, separated: true, info: 4);
        var t = await Tracker("dult:5b0000000002");
        Assert.Equal("dult:5b0000000001", t.GetProperty("id").GetString());
        Assert.Equal("dult:5b0000000002", t.GetProperty("current_id").GetString());
        Assert.Equal("dult_amazon", t.GetProperty("type").GetString());
        Assert.Equal(1, t.GetProperty("address_changes").GetInt32());
    }

    [Fact]
    public async Task Address_change_without_a_pause_is_joined_once_the_old_address_is_silent()
    {
        // Apple devices start the new address while the old one still trickles in.
        Advertise("tile:7a0000000001", Hex.Parse("7a0000000001"), TagNetwork.Tile, separated: false, info: 0, secondsAgo: 12);
        await Tracker("tile:7a0000000001");
        Advertise("tile:7a0000000002", Hex.Parse("7a0000000002"), TagNetwork.Tile, separated: false, info: 0, secondsAgo: 11);
        var young = await Tracker("tile:7a0000000002");
        Assert.Equal("tile:7a0000000002", young.GetProperty("id").GetString());

        Advertise("tile:7a0000000002", Hex.Parse("7a0000000002"), TagNetwork.Tile, separated: false, info: 0);
        await ServerFixture.WaitUntil(() =>
        {
            var t = Tracker("tile:7a0000000002").Result;
            return t.GetProperty("id").GetString() == "tile:7a0000000001";
        }, TimeSpan.FromSeconds(10), "late handover");
        var joined = await Tracker("tile:7a0000000001");
        Assert.Equal("tile:7a0000000002", joined.GetProperty("current_id").GetString());
        Assert.Equal(1, joined.GetProperty("address_changes").GetInt32());
        var list = JsonDocument.Parse(await server.Http.GetStringAsync("/api/v1/trackers")).RootElement;
        Assert.Single(list.EnumerateArray(), t => t.GetProperty("id").GetString()!.StartsWith("tile:7a00", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_new_addresses_after_one_fell_silent_stay_apart()
    {
        Advertise("smarttag:7b0000000001", Hex.Parse("7b0000000001"), TagNetwork.Samsung, separated: false, info: 0, secondsAgo: 12);
        await Tracker("smarttag:7b0000000001");
        Advertise("smarttag:7b0000000002", Hex.Parse("7b0000000002"), TagNetwork.Samsung, separated: false, info: 0, secondsAgo: 11);
        Advertise("smarttag:7b0000000003", Hex.Parse("7b0000000003"), TagNetwork.Samsung, separated: false, info: 0, secondsAgo: 11);
        await Tracker("smarttag:7b0000000003");
        Advertise("smarttag:7b0000000002", Hex.Parse("7b0000000002"), TagNetwork.Samsung, separated: false, info: 0);
        Advertise("smarttag:7b0000000003", Hex.Parse("7b0000000003"), TagNetwork.Samsung, separated: false, info: 0);
        await Task.Delay(1500);
        Assert.Equal("smarttag:7b0000000002", (await Tracker("smarttag:7b0000000002")).GetProperty("id").GetString());
        Assert.Equal("smarttag:7b0000000003", (await Tracker("smarttag:7b0000000003")).GetProperty("id").GetString());
        Assert.Equal(0, (await Tracker("smarttag:7b0000000001")).GetProperty("address_changes").GetInt32());
    }

    [Fact]
    public void Simulator_decodes_trackers_like_the_firmware()
    {
        var irks = new List<(string, byte[])>();
        var fmdn = AdvertDecoder.Decode(Hex.Parse("4a1122334455"), true, null, -60, null, irks, false, [0xAA, 0xFE, 0x41, .. new byte[20]])!;
        Assert.Equal("fmdn:4a1122334455", fmdn.DeviceId);
        Assert.Equal(TrackerNetwork.TrackerGoogleFindhub, fmdn.Tracker);
        Assert.True(fmdn.TrackerSeparated);
        // An Eddystone UID frame is no tracker, and an unresolved private address stays unreported.
        Assert.Null(AdvertDecoder.Decode(Hex.Parse("4a1122334455"), true, null, -60, null, irks, false, [0xAA, 0xFE, 0x00, .. new byte[17]]));
        // Tile with a fixed address keeps its mac: id.
        var tile = AdvertDecoder.Decode(Hex.Parse("e01122334455"), true, null, -60, null, irks, false, [0xED, 0xFE, 0x02, 0x00])!;
        Assert.Equal("mac:e01122334455", tile.DeviceId);
        Assert.Equal(TrackerNetwork.TrackerTile, tile.Tracker);
        // DULT near its owner.
        var dult = AdvertDecoder.Decode(Hex.Parse("5a1122334455"), true, null, -60, null, irks, false, [0xB2, 0xFC, 0x02, 0x01])!;
        Assert.Equal("dult:5a1122334455", dult.DeviceId);
        Assert.False(dult.TrackerSeparated);
    }

    [Fact]
    public async Task Rotating_trackers_stay_out_of_the_device_setup()
    {
        await server.Http.PostAsync("/api/v1/setup/scan", null);
        Advertise("smarttag:6c0000000001", Hex.Parse("6c0000000001"), TagNetwork.Samsung, separated: false, info: 0x60);
        await Tracker("smarttag:6c0000000001");
        await Task.Delay(1500);
        var list = await server.Http.GetStringAsync("/api/v1/setup/candidates");
        Assert.DoesNotContain("smarttag:6c0000000001", list);
    }
}
