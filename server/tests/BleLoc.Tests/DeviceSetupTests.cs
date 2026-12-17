// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Text;
using System.Text.Json;
using BleLoc.Protocol.V1;
using BleLoc.Server.Data;
using BleLoc.Server.Engine;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BleLoc.Tests;

/// <summary>"Add device": scan session, candidates by name, pairing at the nearest node.</summary>
[Collection("server")]
public class DeviceSetupTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private const string NodeId = "b10c00000001";

    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    /// <summary>Feeds advertisements of one device as node b10c00000001 received them.</summary>
    private void Advertise(string deviceId, byte[]? address, bool random, bool connectable, uint company, string? name)
    {
        var clock = server.App.Services.GetRequiredService<EngineClock>();
        var queue = server.App.Services.GetRequiredService<MeasurementQueue>();
        var now = clock.Now;
        queue.Write([.. Enumerable.Range(0, 5).Select(i => new MeasurementEvent(NodeId, deviceId, -55 - i, null, now, now, address, 0, name, random, connectable, company))]);
    }

    private async Task<JsonElement> Candidate(string id)
    {
        JsonElement found = default;
        await ServerFixture.WaitUntil(() =>
        {
            var list = JsonDocument.Parse(server.Http.GetStringAsync("/api/v1/setup/candidates").Result).RootElement.GetProperty("candidates");
            found = list.EnumerateArray().FirstOrDefault(c => c.GetProperty("id").GetString() == id);
            return found.ValueKind == JsonValueKind.Object;
        }, TimeSpan.FromSeconds(10), $"candidate {id}");
        return found;
    }

    private async Task<JsonElement> WaitDone(string setupId)
    {
        JsonElement status = default;
        await ServerFixture.WaitUntil(() =>
        {
            status = JsonDocument.Parse(server.Http.GetStringAsync($"/api/v1/setup/{setupId}").Result).RootElement;
            return status.GetProperty("state").GetString() != "waiting";
        }, TimeSpan.FromSeconds(15), "setup to finish");
        return status;
    }

    private async Task<TrackedDevice?> Stored(string id)
    {
        using var scope = server.App.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id);
    }

    [Fact]
    public async Task Scan_session_makes_nodes_report_names()
    {
        var host = server.Simulation.Host!;
        await ServerFixture.WaitUntil(() => host.Nodes[NodeId].Connected, TimeSpan.FromSeconds(15), "node config");

        var start = await server.Http.PostAsync("/api/v1/setup/scan", null);
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        await ServerFixture.WaitUntil(() => host.Nodes[NodeId].Config!.ReportNames && host.Nodes[NodeId].Config!.ReportUnresolvedRpa,
            TimeSpan.FromSeconds(10), "nodes to report names");
        Assert.True(JsonDocument.Parse(await server.Http.GetStringAsync("/api/v1/setup/candidates")).RootElement.GetProperty("active").GetBoolean());

        Assert.Equal(HttpStatusCode.OK, (await server.Http.DeleteAsync("/api/v1/setup/scan")).StatusCode);
        await ServerFixture.WaitUntil(() => !host.Nodes[NodeId].Config!.ReportNames, TimeSpan.FromSeconds(10), "nodes to stop reporting names");
    }

    [Fact]
    public async Task Private_device_is_paired_by_the_nearest_node()
    {
        var node = server.Simulation.Host!.Nodes[NodeId];
        await ServerFixture.WaitUntil(() => node.Connected, TimeSpan.FromSeconds(15), "node config");
        var irk = Enumerable.Range(0x40, 16).Select(i => (byte)i).ToArray();
        node.EnrollmentResult = (irk, "Max iPhone");

        var address = new byte[] { 0x5a, 0x11, 0x22, 0x33, 0x44, 0x55 };
        Advertise("rpa:5a1122334455", address, random: true, connectable: true, company: 0x004C, name: "Max iPhone");
        var c = await Candidate("rpa:5a1122334455");
        Assert.Equal("Max iPhone", c.GetProperty("label").GetString());
        Assert.Equal("Apple", c.GetProperty("vendor").GetString());
        Assert.Equal("private", c.GetProperty("kind").GetString());
        Assert.Equal("pair", c.GetProperty("method").GetString());
        Assert.Equal(NodeId, c.GetProperty("node_id").GetString());

        var post = await server.Http.PostAsync("/api/v1/setup", Body("{\"candidate_id\":\"rpa:5a1122334455\",\"name\":\"Max iPhone\",\"person\":\"Max\"}"));
        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        var started = JsonDocument.Parse(await post.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("waiting", started.GetProperty("state").GetString());
        Assert.Equal("pair", started.GetProperty("method").GetString());

        var pair = node.Commands.Last(cmd => cmd.Action == Command.Types.Action.Pair);
        Assert.Equal(address, pair.PairAddress.ToByteArray());
        Assert.Equal(1u, pair.PairAddressType);

        var done = await WaitDone(started.GetProperty("id").GetString()!);
        Assert.Equal("done", done.GetProperty("state").GetString());
        var deviceId = done.GetProperty("device_id").GetString()!;
        var device = await Stored(deviceId);
        Assert.NotNull(device);
        Assert.StartsWith("irk:", device!.Identifier);
        Assert.Equal(irk, device.Irk);
        Assert.Equal("Max iPhone", device!.Name);
        Assert.Equal(DeviceKind.Person, device.Kind);
        Assert.Equal("Max", device.Person);
    }

    [Fact]
    public async Task Watch_that_cannot_start_a_pairing_is_paired_by_the_node()
    {
        // Older node firmware: no address bytes, no connectable flag. A Pebble cannot pair from its own
        // settings, so the user picks "node sends pairing request"; the address comes from the id.
        var node = server.Simulation.Host!.Nodes[NodeId];
        await ServerFixture.WaitUntil(() => node.Connected, TimeSpan.FromSeconds(15), "node config");
        node.EnrollmentResult = (Enumerable.Range(0x70, 16).Select(i => (byte)i).ToArray(), "Pebble");
        Advertise("rpa:4c0011223344", null, random: true, connectable: false, company: 0, name: "Pebble Time 2");
        var c = await Candidate("rpa:4c0011223344");
        Assert.Equal("phone", c.GetProperty("method").GetString());
        Assert.True(c.GetProperty("can_node_pair").GetBoolean());
        Assert.True(c.GetProperty("can_phone_pair").GetBoolean());

        var post = await server.Http.PostAsync("/api/v1/setup", Body("{\"candidate_id\":\"rpa:4c0011223344\",\"method\":\"pair\"}"));
        var started = JsonDocument.Parse(await post.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("pair", started.GetProperty("method").GetString());
        var pair = node.Commands.Last(cmd => cmd.Action == Command.Types.Action.Pair);
        Assert.Equal(new byte[] { 0x4c, 0x00, 0x11, 0x22, 0x33, 0x44 }, pair.PairAddress.ToByteArray());
        Assert.Equal(1u, pair.PairAddressType);
        Assert.Equal("done", (await WaitDone(started.GetProperty("id").GetString()!)).GetProperty("state").GetString());
    }

    private async Task<JsonElement> Status(string setupId) =>
        JsonDocument.Parse(await server.Http.GetStringAsync($"/api/v1/setup/{setupId}")).RootElement;

    [Fact]
    public async Task Unreachable_watch_is_asked_again_until_it_accepts()
    {
        // A Pebble connected to a phone sends only non-connectable advertisements. The node's connection
        // attempt times out; the server keeps retrying until the phone lets the watch go.
        var node = server.Simulation.Host!.Nodes[NodeId];
        await ServerFixture.WaitUntil(() => node.Connected, TimeSpan.FromSeconds(15), "node config");
        node.EnrollmentResult = (Enumerable.Range(0x90, 16).Select(i => (byte)i).ToArray(), "Pebble");
        node.PairError = "connect 13";
        try
        {
            Advertise("rpa:4c0011229999", null, random: true, connectable: false, company: 0, name: "Pebble Time LE 1234");
            await Candidate("rpa:4c0011229999");
            var post = await server.Http.PostAsync("/api/v1/setup", Body("{\"candidate_id\":\"rpa:4c0011229999\",\"method\":\"pair\"}"));
            var id = JsonDocument.Parse(await post.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;

            JsonElement status = default;
            await ServerFixture.WaitUntil(() =>
            {
                status = Status(id).Result;
                return status.GetProperty("attempts").GetInt32() >= 3;
            }, TimeSpan.FromSeconds(20), "repeated attempts");
            Assert.Equal("waiting", status.GetProperty("state").GetString());
            Assert.Contains("Bluetooth am Handy aus", status.GetProperty("hint").GetString());

            node.PairError = null;  // the phone turned Bluetooth off
            var done = await WaitDone(id);
            Assert.Equal("done", done.GetProperty("state").GetString());
            Assert.Equal("mdi:watch", (await Stored(done.GetProperty("device_id").GetString()!))!.Icon);
        }
        finally
        {
            node.PairError = null;
        }
    }

    [Fact]
    public async Task Unreachable_watch_fails_with_the_fix_after_the_retry_window()
    {
        var node = server.Simulation.Host!.Nodes[NodeId];
        await ServerFixture.WaitUntil(() => node.Connected, TimeSpan.FromSeconds(15), "node config");
        node.PairError = "connect 13";
        var window = DeviceSetupService.RetryWindow;
        DeviceSetupService.RetryWindow = TimeSpan.FromSeconds(3);
        try
        {
            Advertise("rpa:4c0011228888", null, random: true, connectable: true, company: 0, name: "Pebble Time LE 5678");
            await Candidate("rpa:4c0011228888");
            var post = await server.Http.PostAsync("/api/v1/setup", Body("{\"candidate_id\":\"rpa:4c0011228888\",\"method\":\"pair\"}"));
            var started = JsonDocument.Parse(await post.Content.ReadAsStringAsync()).RootElement;
            var status = await WaitDone(started.GetProperty("id").GetString()!);
            Assert.Equal("failed", status.GetProperty("state").GetString());
            Assert.Contains("Bluetooth am Handy", status.GetProperty("error").GetString());
        }
        finally
        {
            node.PairError = null;
            DeviceSetupService.RetryWindow = window;
        }
    }

    [Fact]
    public async Task Icon_and_name_change_through_the_api()
    {
        Advertise("mac:c0ffee0000aa", [0xc0, 0xff, 0xee, 0x00, 0x00, 0xaa], random: false, connectable: false, company: 0, name: null);
        await Candidate("mac:c0ffee0000aa");
        var post = await server.Http.PostAsync("/api/v1/setup", Body("{\"candidate_id\":\"mac:c0ffee0000aa\",\"name\":\"Schlüssel\"}"));
        var id = JsonDocument.Parse(await post.Content.ReadAsStringAsync()).RootElement.GetProperty("device_id").GetString()!;

        var bad = await server.Http.PatchAsync($"/api/v1/devices/{id}", Body("{\"icon\":\"watch\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var ok = await server.Http.PatchAsync($"/api/v1/devices/{id}", Body("{\"icon\":\"mdi:key\",\"name\":\"Schlüsselbund\"}"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var stored = (await Stored(id))!;
        Assert.Equal("mdi:key", stored.Icon);
        Assert.Equal("Schlüsselbund", stored.Name);
    }

    [Fact]
    public async Task Fixed_address_is_added_at_once()
    {
        Advertise("mac:c0ffee000001", [0xc0, 0xff, 0xee, 0x00, 0x00, 0x01], random: false, connectable: false, company: 0x0499, name: null);
        var c = await Candidate("mac:c0ffee000001");
        Assert.Equal("Ruuvi-Gerät", c.GetProperty("label").GetString());
        Assert.Equal("add", c.GetProperty("method").GetString());

        var post = await server.Http.PostAsync("/api/v1/setup", Body("{\"candidate_id\":\"mac:c0ffee000001\",\"name\":\"Kühlschrank-Sensor\"}"));
        var status = JsonDocument.Parse(await post.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("done", status.GetProperty("state").GetString());
        var device = await Stored(status.GetProperty("device_id").GetString()!);
        Assert.Equal("Kühlschrank-Sensor", device!.Name);
        Assert.Equal("mac:c0ffee000001", device.Identifier);
        Assert.Equal(DeviceKind.Item, device.Kind);

        // The same device a second time is refused.
        var again = await server.Http.PostAsync("/api/v1/setup", Body("{\"candidate_id\":\"mac:c0ffee000001\"}"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Nodes_own_advertisements_are_no_candidates()
    {
        // b10c00000001 + 2: the Bluetooth address the ESP32 derives from the node's base MAC.
        Advertise("mac:b10c00000003", [0xb1, 0x0c, 0x00, 0x00, 0x00, 0x03], random: false, connectable: true, company: 0, name: "BLE-Loc");
        Advertise("mac:c0ffee000099", [0xc0, 0xff, 0xee, 0x00, 0x00, 0x99], random: false, connectable: false, company: 0, name: "Probe");
        await Candidate("mac:c0ffee000099");
        var list = await server.Http.GetStringAsync("/api/v1/setup/candidates");
        Assert.DoesNotContain("mac:b10c00000003", list);
    }

    [Fact]
    public async Task Unknown_candidate_and_setup_are_reported()
    {
        var post = await server.Http.PostAsync("/api/v1/setup", Body("{\"candidate_id\":\"rpa:000000000000\"}"));
        Assert.Equal(HttpStatusCode.Conflict, post.StatusCode);
        Assert.Contains("nicht mehr in Reichweite", await post.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await server.Http.GetAsync("/api/v1/setup/nope")).StatusCode);
    }
}
