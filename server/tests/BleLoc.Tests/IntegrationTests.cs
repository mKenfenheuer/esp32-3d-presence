// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using BleLoc.Protocol;
using BleLoc.Protocol.V1;
using BleLoc.Server.Services;
using BleLoc.Simulation;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;

namespace BleLoc.Tests;

/// <summary>Server with simulator over real UDP and HTTP (design document, "Integration").</summary>
[Collection("server")]
public class IntegrationTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    [Fact]
    public async Task Nodes_connect_and_receive_their_config()
    {
        var host = server.Simulation.Host!;
        await ServerFixture.WaitUntil(() => host.Nodes.Values.All(n => n.Connected), TimeSpan.FromSeconds(15), "all virtual nodes to receive CONFIG");
        var node = host.Nodes["b10c00000001"];
        Assert.Equal("Küche Nordwest", node.Config!.Name);
        Assert.Single(node.Config.Irks);
        Assert.True(node.Config.BeaconEnabled);
        Assert.True(server.Runtime.Nodes["b10c00000001"].Online);
    }

    [Fact]
    public async Task Api_reports_devices_in_rooms()
    {
        await ServerFixture.WaitUntil(() => server.App.Services.GetRequiredService<LiveState>().Devices().Count(d => d.Home && d.RoomId is not null) >= 4,
            TimeSpan.FromSeconds(30), "four devices with a room");

        var info = JsonDocument.Parse(await server.Http.GetStringAsync("/api/v1/info")).RootElement;
        Assert.Equal(8, info.GetProperty("id").GetString()!.Length);

        var state = JsonDocument.Parse(await server.Http.GetStringAsync("/api/v1/state")).RootElement;
        Assert.Equal(3, state.GetProperty("floors").GetArrayLength());
        var keys = state.GetProperty("devices").EnumerateArray().Single(d => d.GetProperty("id").GetString() == "keys-max");
        Assert.True(keys.GetProperty("home").GetBoolean());
        Assert.Equal("flur_eg", keys.GetProperty("room_id").GetString());
        Assert.Equal("flur", keys.GetProperty("ha_area_id").GetString());
        Assert.Equal("item", keys.GetProperty("kind").GetString());
        Assert.Equal(22, state.GetProperty("nodes").GetArrayLength());
        Assert.Contains(state.GetProperty("rooms").EnumerateArray(), r => r.GetProperty("id").GetString() == "flur_eg");
    }

    [Fact]
    public async Task Api_rejects_missing_or_wrong_key()
    {
        using var anonymous = new HttpClient { BaseAddress = server.Http.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/info")).StatusCode);
        anonymous.DefaultRequestHeaders.Authorization = new("Bearer", "blk_wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/info")).StatusCode);
    }

    [Fact]
    public async Task WebSocket_sends_snapshot_then_device_updates()
    {
        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", "Bearer " + server.ApiKey);
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{server.HttpPort}/api/v1/ws"), CancellationToken.None);
        var first = await ReceiveJson(ws);
        Assert.Equal("snapshot", first.GetProperty("type").GetString());
        Assert.True(first.GetProperty("data").GetProperty("devices").GetArrayLength() >= 4);

        var deviceMessages = 0;
        var until = DateTime.UtcNow.AddSeconds(10);
        while (deviceMessages < 3 && DateTime.UtcNow < until)
            if ((await ReceiveJson(ws)).GetProperty("type").GetString() == "device") deviceMessages++;
        Assert.Equal(3, deviceMessages);
    }

    [Fact]
    public async Task Replayed_and_forged_frames_are_rejected()
    {
        var node = server.Simulation.Host!.Nodes["b10c00000002"];
        await ServerFixture.WaitUntil(() => node.Connected, TimeSpan.FromSeconds(15), "node 2");
        var status = server.Runtime.Nodes["b10c00000002"];
        var key = Hex.Parse(server.Simulation.Host.World.Scenario.Nodes.Single(n => n.Id == "b10c00000002").Key);
        using var udp = new UdpClient();
        var target = new IPEndPoint(IPAddress.Loopback, server.Udp.BoundPort);

        // Old sequence number: replay.
        var rejectedBefore = status.FramesRejected;
        var payload = new Heartbeat { Firmware = "evil" }.ToByteArray();
        var replay = FrameCodec.Encode(new Frame(FrameType.Heartbeat, NodeId.Parse("b10c00000002"), 1, 1000, payload), key);
        await udp.SendAsync(replay, target);

        // Wrong key: forgery.
        var forged = FrameCodec.Encode(new Frame(FrameType.Heartbeat, NodeId.Parse("b10c00000002"), uint.MaxValue - 1, 1000, payload), new byte[32]);
        await udp.SendAsync(forged, target);

        await ServerFixture.WaitUntil(() => status.FramesRejected >= rejectedBefore + 2, TimeSpan.FromSeconds(5), "two rejected frames");
        Assert.NotEqual("evil", status.Firmware);
    }

    [Fact]
    public async Task Unknown_node_appears_as_pending()
    {
        await using var stranger = new VirtualNode("deadbeef0001", new byte[32], new IPEndPoint(IPAddress.Loopback, server.Udp.BoundPort));
        stranger.Start();
        await ServerFixture.WaitUntil(() => server.Runtime.Pending.ContainsKey("deadbeef0001"), TimeSpan.FromSeconds(5), "pending node");
        Assert.False(stranger.Connected);
    }

    [Fact]
    public async Task Node_failure_goes_offline_and_comes_back_after_reboot()
    {
        var host = server.Simulation.Host!;
        var id = "b10c00000016";
        await ServerFixture.WaitUntil(() => host.Nodes[id].Connected && server.Runtime.Nodes[id].Online, TimeSpan.FromSeconds(15), "node online");
        host.World.FailNode(id);
        await ServerFixture.WaitUntil(() => !server.Runtime.Nodes[id].Online, TimeSpan.FromSeconds(40), "node offline after three missed heartbeats");

        host.World.RestoreNode(id);
        host.Nodes[id].Reboot();
        await ServerFixture.WaitUntil(() => server.Runtime.Nodes[id].Online, TimeSpan.FromSeconds(10), "node online again");
        Assert.True(server.Runtime.Nodes[id].BootCount >= 2);
    }

    [Fact]
    public async Task Commands_are_acknowledged()
    {
        var node = server.Simulation.Host!.Nodes["b10c00000003"];
        await ServerFixture.WaitUntil(() => node.Connected, TimeSpan.FromSeconds(15), "node 3");
        var ack = await server.Udp.SendCommandAsync("b10c00000003", new Command { Action = Command.Types.Action.Identify, IdentifyS = 5 });
        Assert.NotNull(ack);
        Assert.Equal(Ack.Types.Result.Ok, ack.Result);
        Assert.Equal(1, node.IdentifyRequests);
    }

    [Fact]
    public async Task Enrollment_delivers_the_irk()
    {
        var node = server.Simulation.Host!.Nodes["b10c00000004"];
        await ServerFixture.WaitUntil(() => node.Connected, TimeSpan.FromSeconds(15), "node 4");
        node.EnrollmentResult = (Hex.Parse("00112233445566778899aabbccddeeff"), "Pixel");
        var enrollment = server.App.Services.GetRequiredService<EnrollmentService>();
        var ack = await server.Udp.SendCommandAsync("b10c00000004", new Command { Action = Command.Types.Action.EnrollStart, EnrollName = "BLE-Loc", EnrollTimeoutS = 60 });
        Assert.Equal(Ack.Types.Result.Ok, ack!.Result);
        await ServerFixture.WaitUntil(() => enrollment.Recent.Any(e => e.IrkHex == "00112233445566778899aabbccddeeff"), TimeSpan.FromSeconds(5), "ENROLLED");
        Assert.Equal("Pixel", enrollment.Recent.First().Name);
    }

    private static async Task<JsonElement> ReceiveJson(ClientWebSocket ws)
    {
        var buffer = new byte[256 * 1024];
        var sb = new StringBuilder();
        WebSocketReceiveResult r;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        do
        {
            r = await ws.ReceiveAsync(buffer, cts.Token);
            sb.Append(Encoding.UTF8.GetString(buffer, 0, r.Count));
        } while (!r.EndOfMessage);
        return JsonDocument.Parse(sb.ToString()).RootElement;
    }
}
