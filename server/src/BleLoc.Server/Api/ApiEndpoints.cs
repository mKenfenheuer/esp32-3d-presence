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
        MapRoutes(app.MapGroup("/api/v1").RequireAuthorization(p => p.AddAuthenticationSchemes(AuthSchemes.ApiKey).RequireAuthenticatedUser()));

        // The web UI calls the same endpoints with its own login: the cookie, or Home Assistant ingress.
        var ui = app.MapGroup("/ui/api").RequireAuthorization(p => p.AddAuthenticationSchemes(AuthSchemes.Cookie, AuthSchemes.Ingress).RequireAuthenticatedUser());
        ui.AddEndpointFilter(UiRequestFilterAsync);
        // A fresh request token for an open page whose token no longer matches its cookie, for
        // example after a mobile app dropped the session cookie while the page stayed open.
        ui.MapGet("/csrf", (HttpContext http, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery)
            => Json(new { token = antiforgery.GetAndStoreTokens(http).RequestToken }));
        MapRoutes(ui);
    }

    /// <summary>
    /// Guards the web UI's copy of the API against other sites: changing requests need the antiforgery token,
    /// and the live socket must come from the page's own origin when the browser sends the login cookie.
    /// </summary>
    private static async ValueTask<object?> UiRequestFilterAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var options = http.RequestServices.GetRequiredService<IOptions<BleLocOptions>>().Value;
        var ingress = IngressAuthenticationHandler.IsIngressRequest(http, options);
        if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
        {
            if (!ingress && http.WebSockets.IsWebSocketRequest && http.Request.Headers.Origin is { Count: > 0 } origin
                && (!Uri.TryCreate(origin.ToString(), UriKind.Absolute, out var uri) || !string.Equals(uri.Authority, http.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
                return Error("Foreign origin.", StatusCodes.Status403Forbidden);
            return await next(context);
        }
        try
        {
            await http.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>().ValidateRequestAsync(http);
        }
        catch (Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException)
        {
            // The page fetches a fresh token from /ui/api/csrf and repeats the request once.
            return Results.Json(new { error = "The page is outdated, reload it.", code = "antiforgery" }, LiveState.Json,
                statusCode: StatusCodes.Status400BadRequest);
        }
        return await next(context);
    }

    private static void MapRoutes(RouteGroupBuilder api)
    {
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
        api.MapPut("/nodes/{id}/position", SetNodePositionAsync);
        api.MapGet("/placement", (NodePlacementService placement) => Json(placement.Suggestions));
        api.MapPost("/nodes/{id}/placement", ApplyPlacementAsync);
        api.MapPatch("/devices/{id}", UpdateDeviceAsync);
        api.MapGet("/trackers", (TrackerService trackers) => Json(trackers.List()));
        api.MapGet("/trackers/{id}", (string id, TrackerService trackers) => trackers.Get(id) is { } t ? Json(t) : Results.NotFound());
        api.MapPost("/trackers/{id}/sound", async (string id, TrackerService trackers, CancellationToken ct) =>
        {
            var (ok, message) = await trackers.SoundAsync(id, ct);
            return ok ? Json(new { ok = true, status = message }) : Error(message, StatusCodes.Status409Conflict);
        });
        api.MapGet("/site", async (HttpContext http, AppDbContext db, NodeRuntime runtime, CancellationToken ct) =>
            Json(await Services.Ui.GeometryService.LoadAsync(db, runtime, "", ct,
                planRoute: http.Request.Path.StartsWithSegments("/ui") ? "/ui/api/plans/" : "/api/v1/plans/")));
        api.MapGet("/plans/{floorId}", PlanImageAsync);
        api.MapGet("/twin", async (TwinService twin, CancellationToken ct) => Json(await twin.StatusAsync(ct)));
        api.MapPut("/twin", async (TwinLayoutBody layout, TwinService twin, CancellationToken ct) =>
        {
            try { return Json(await twin.ImportAsync(layout, ct)); }
            catch (TwinException ex) { return Error(ex.Message, StatusCodes.Status422UnprocessableEntity); }
        });
        api.MapDelete("/twin", async (TwinService twin, CancellationToken ct) =>
        {
            await twin.ReleaseAsync(ct);
            return Json(await twin.StatusAsync(ct));
        });
        api.MapGet("/discovered", (NodeDiscovery discovery, NodeRuntime runtime) => Json(discovery.Unadopted()
            .Where(d => !(runtime.Nodes.TryGetValue(d.Id, out var s) && s.Online))
            .Select(d => new { d.Id, Address = d.Address.ToString(), d.Port, d.Board, d.Firmware, d.Name, d.LastSeen })));
        api.MapPost("/discovered/adopt", AdoptDiscoveredAsync);
        api.MapPost("/setup/scan", async (DeviceSetupService setup, CancellationToken ct) =>
        {
            await setup.StartScanAsync(ct);
            return Json(new { ok = true, until = setup.ScanUntil });
        });
        api.MapDelete("/setup/scan", async (DeviceSetupService setup, CancellationToken ct) =>
        {
            await setup.StopScanAsync(ct);
            return Json(new { ok = true });
        });
        api.MapGet("/setup/candidates", async (DeviceSetupService setup, CancellationToken ct) =>
        {
            if (setup.ScanActive) await setup.StartScanAsync(ct);
            return Json(new { active = setup.ScanActive, candidates = setup.Candidates() });
        });
        api.MapPost("/setup", async (SetupRequest request, DeviceSetupService setup, CancellationToken ct) =>
        {
            try { return Json(await setup.StartAsync(request, ct)); }
            catch (SetupException ex) { return Error(ex.Message, StatusCodes.Status409Conflict); }
        });
        api.MapGet("/setup/{id}", async (string id, DeviceSetupService setup, CancellationToken ct) =>
            await setup.PollAsync(id, ct) is { } status ? Json(status) : Error("Unknown setup.", StatusCodes.Status404NotFound));
        api.MapDelete("/setup/{id}", async (string id, DeviceSetupService setup, CancellationToken ct) =>
        {
            await setup.CancelAsync(id, ct);
            return Json(new { ok = true });
        });
        api.MapPut("/ha/registry", (HaRegistryUpdate update, HaRegistry registry) =>
        {
            registry.Update(update);
            return Json(new { ok = true, floors = registry.Floors.Count, areas = registry.Areas.Count });
        });
        api.MapGet("/ha/registry", (HaRegistry registry) => Json(new { floors = registry.Floors, areas = registry.Areas, updated_at = registry.UpdatedAt }));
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

    public sealed record DeviceBody(string? Name, string? Icon);
    public sealed record PositionBody(string? FloorId, double? X, double? Y, double? Z);
    public sealed record AdoptHostBody(string Host, int? Port, string? Name, string? Admin);

    /// <summary>Places a node; floor_id null takes it off the plan. z alone changes only the height.</summary>
    private static async Task<IResult> SetNodePositionAsync(string id, PositionBody body, AppDbContext db, SiteModelProvider site, CancellationToken ct)
    {
        var node = await db.Nodes.FindAsync([id], ct);
        if (node is null) return Error("Unknown node.", StatusCodes.Status404NotFound);
        if (body.FloorId is null)
        {
            node.FloorId = null;
            node.X = null;
            node.Y = null;
        }
        else
        {
            if (await db.Floors.FindAsync([body.FloorId], ct) is null) return Error("Unknown floor.", StatusCodes.Status404NotFound);
            if (body.X is not double x || body.Y is not double y || !double.IsFinite(x) || !double.IsFinite(y))
                return Error("x and y in metres are required.");
            node.FloorId = body.FloorId;
            node.X = Math.Round(x, 2);
            node.Y = Math.Round(y, 2);
        }
        if (body.Z is double z)
        {
            if (!double.IsFinite(z) || z < 0 || z > 10) return Error("z lies between 0 and 10 m.");
            node.Z = Math.Round(z, 2);
        }
        await db.SaveChangesAsync(ct);
        site.Invalidate();
        return Json(new { ok = true });
    }

    /// <summary>Puts a node where the placement suggestion says; its height stays.</summary>
    private static async Task<IResult> ApplyPlacementAsync(string id, NodePlacementService placement, AppDbContext db, SiteModelProvider site, CancellationToken ct)
    {
        if (placement.For(id) is not { } s) return Error("No placement suggestion for this node yet.", StatusCodes.Status404NotFound);
        return await SetNodePositionAsync(id, new PositionBody(s.FloorId, s.X, s.Y, null), db, site, ct);
    }

    /// <summary>Renames a device or changes its icon (mdi:…); other fields stay.</summary>
    private static async Task<IResult> UpdateDeviceAsync(string id, DeviceBody body, AppDbContext db, SiteModelProvider site, CancellationToken ct)
    {
        var device = await db.Devices.FindAsync([id], ct);
        if (device is null) return Error("Unknown device.", StatusCodes.Status404NotFound);
        if (body.Icon is { } icon)
        {
            if (!icon.StartsWith("mdi:", StringComparison.Ordinal) || icon.Length > 64) return Error("icon is an mdi: icon.");
            device.Icon = icon;
        }
        if (!string.IsNullOrWhiteSpace(body.Name)) device.Name = body.Name.Trim();
        await db.SaveChangesAsync(ct);
        await site.RebuildAsync(ct);
        return Json(new { ok = true });
    }

    private static async Task<IResult> PlanImageAsync(string floorId, AppDbContext db, IOptions<BleLocOptions> options, CancellationToken ct)
    {
        var floor = await db.Floors.FindAsync([floorId], ct);
        if (floor?.PlanImage is null) return Results.NotFound();
        var path = Path.Combine(options.Value.DataDir, "plans", Path.GetFileName(floor.PlanImage));
        if (!File.Exists(path)) return Results.NotFound();
        if (!new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider().TryGetContentType(path, out var type)) type = "application/octet-stream";
        return Results.File(Path.GetFullPath(path), type);
    }

    /// <summary>Adopts a node over its HTTP API (found via /discovered or typed in), as the web UI does.</summary>
    private static async Task<IResult> AdoptDiscoveredAsync(AdoptHostBody body, NodeAdoptionService adoption, CancellationToken ct)
    {
        var result = await adoption.AdoptAsync(body.Host ?? "", body.Port ?? 80, body.Name, body.Admin, ct);
        return result.Ok ? Json(new { ok = true, id = result.NodeId }) : Error(result.Error!, StatusCodes.Status409Conflict);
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
