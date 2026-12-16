// SPDX-License-Identifier: Apache-2.0
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using BleLoc.Protocol;
using BleLoc.Server.Data;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Services;
using BleLoc.Server.Transport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Api;

/// <summary>REST and WebSocket API, see docs/api.md.</summary>
public static class ApiEndpoints
{
    public static void MapBleLocApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization(p => p.AddAuthenticationSchemes(AuthSchemes.ApiKey).RequireAuthenticatedUser());

        api.MapGet("/info", (LiveState live) => Json(live.Info));
        api.MapGet("/state", (LiveState live) => Json(live.Snapshot()));
        api.MapGet("/devices", (LiveState live) => Json(live.Devices()));
        api.MapGet("/devices/{id}", (string id, LiveState live) => live.Device(id) is { } d ? Json(d) : Results.NotFound());
        api.MapGet("/rooms", (LiveState live) => Json(live.Rooms()));
        api.MapGet("/nodes", (LiveState live) => Json(live.Nodes()));
        api.MapGet("/devices/{id}/history", async (string id, DateTime? from, DateTime? to, AppDbContext db, CancellationToken ct) =>
        {
            var f = (from ?? DateTime.UtcNow.AddDays(-1)).ToUniversalTime();
            var t = (to ?? DateTime.UtcNow).ToUniversalTime();
            var stays = await db.RoomStays.AsNoTracking()
                .Where(s => s.DeviceId == id && s.To >= f && s.From <= t)
                .OrderBy(s => s.From)
                .Select(s => new { device_id = s.DeviceId, room_id = s.RoomId, floor_id = s.FloorId, from = s.From, to = s.To })
                .ToListAsync(ct);
            return Json(stays);
        });
        api.MapPost("/nodes/{id}/adopt", AdoptNodeAsync);
        api.MapPost("/nodes/{id}/identify", IdentifyNodeAsync);
        api.MapPost("/nodes/{id}/update", UpdateNodeAsync);
        api.Map("/ws", HandleWebSocketAsync);
    }

    private static IResult Json(object value) => Results.Json(value, LiveState.Json);

    private static IResult Error(string message, int status = StatusCodes.Status400BadRequest)
        => Results.Json(new { error = message }, LiveState.Json, statusCode: status);

    /// <summary>Makes the status LED of a node blink so it can be found.</summary>
    private static async Task<IResult> IdentifyNodeAsync(string id, int? seconds, UdpTransport udp, CancellationToken ct)
    {
        var duration = (uint)Math.Clamp(seconds ?? 10, 1, 120);
        var cmd = new BleLoc.Protocol.V1.Command { Action = BleLoc.Protocol.V1.Command.Types.Action.Identify, IdentifyS = duration };
        var ack = await udp.SendCommandAsync(id, cmd, ct);
        if (ack is null) return Error("The node is offline or did not answer.", StatusCodes.Status504GatewayTimeout);
        if (ack.Result != BleLoc.Protocol.V1.Ack.Types.Result.Ok)
            return Error($"The node rejected the command: {ack.Result} {ack.Message}".TrimEnd(), StatusCodes.Status409Conflict);
        return Json(new { ok = true, seconds = duration });
    }

    /// <summary>Starts the update of a node to the newest firmware for its board (202), see docs/api.md.</summary>
    private static async Task<IResult> UpdateNodeAsync(string id, NodeUpdateService updates, CancellationToken ct)
    {
        var result = await updates.StartAsync(id, null, ct);
        return result.Ok
            ? Results.Json(new { ok = true, version = result.Version }, LiveState.Json, statusCode: StatusCodes.Status202Accepted)
            : Error(result.Error!, result.Status);
    }

    /// <summary>Creates the node or rotates its key and returns the key for provisioning.</summary>
    private static async Task<IResult> AdoptNodeAsync(string id, HttpRequest request, NodeProvisioningService provisioning,
        UdpTransport udp, NodeRuntime runtime, IOptions<BleLocOptions> options, CancellationToken ct)
    {
        if (!NodeId.TryParse(id, out var nodeId)) return Error("The node id consists of 12 hex characters (base MAC).");
        // A connected node holds the current key. A new key would lock it out the
        // next time it restarts, because it refuses a second adoption.
        if (runtime.Nodes.TryGetValue(nodeId.ToString(), out var status) && status.Online)
            return Error("The node is connected to this server and adopted already.", StatusCodes.Status409Conflict);

        // The body is optional; read it by hand so an empty body passes with any content type.
        AdoptRequest? body = null;
        if (request.ContentLength != 0 && request.HasJsonContentType())
        {
            try { body = await request.ReadFromJsonAsync<AdoptRequest>(LiveState.Json, ct); }
            catch (JsonException) { return Error("The request body is not valid JSON."); }
        }
        var name = body?.Name?.Trim();
        if (name is { Length: > 32 }) return Error("The node name is limited to 32 characters.");
        var (node, created) = await provisioning.AdoptAsync(nodeId, name, ct);
        var udpPort = udp.BoundPort > 0 ? udp.BoundPort : options.Value.UdpPort;
        return Json(new AdoptResponse(node.Id, Hex.Lower(node.Key), created, udpPort));
    }

    private sealed record AdoptRequest(string? Name);
    private sealed record AdoptResponse(string Id, string Key, bool Created, int UdpPort);

    private static async Task HandleWebSocketAsync(HttpContext context, LiveState live, ILoggerFactory loggers)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var log = loggers.CreateLogger("BleLoc.Api.WebSocket");
        var immediate = Channel.CreateBounded<string>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });
        var pendingDevices = new Dictionary<string, DeviceDto>();
        var lastSent = new Dictionary<string, DateTime>();
        var gate = new object();

        void OnEvent(LiveEvent e)
        {
            if (e is { Type: "device", Data: DeviceDto d })
            {
                lock (gate) pendingDevices[d.Id] = d;
                return;
            }
            immediate.Writer.TryWrite(Serialize(e));
        }

        live.Event += OnEvent;
        try
        {
            await SendAsync(socket, Serialize(new LiveEvent("snapshot", live.Snapshot())), context.RequestAborted);
            var receive = DrainAsync(socket, context.RequestAborted);
            while (socket.State == WebSocketState.Open && !context.RequestAborted.IsCancellationRequested && !receive.IsCompleted)
            {
                await Task.WhenAny(Task.Delay(100, context.RequestAborted), receive).ContinueWith(_ => { });
                while (immediate.Reader.TryRead(out var msg)) await SendAsync(socket, msg, context.RequestAborted);

                // At most two device messages per second and device; always send the newest state.
                List<DeviceDto> due;
                var now = DateTime.UtcNow;
                lock (gate)
                {
                    due = pendingDevices.Values.Where(d => !lastSent.TryGetValue(d.Id, out var t) || now - t >= TimeSpan.FromMilliseconds(500)).ToList();
                    foreach (var d in due) { pendingDevices.Remove(d.Id); lastSent[d.Id] = now; }
                }
                foreach (var d in due) await SendAsync(socket, Serialize(new LiveEvent("device", d)), context.RequestAborted);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            log.LogDebug(ex, "WebSocket closed");
        }
        finally
        {
            live.Event -= OnEvent;
        }
    }

    private static string Serialize(LiveEvent e) =>
        e.Data is null
            ? JsonSerializer.Serialize(new { type = e.Type }, LiveState.Json)
            : JsonSerializer.Serialize(new { type = e.Type, data = e.Data }, LiveState.Json);

    private static Task SendAsync(WebSocket socket, string message, CancellationToken ct)
        => socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, ct);

    /// <summary>Reads and discards client messages so close frames are handled.</summary>
    private static async Task DrainAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[1024];
        while (socket.State == WebSocketState.Open)
        {
            var r = await socket.ReceiveAsync(buffer, ct);
            if (r.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ct);
                return;
            }
        }
    }
}
