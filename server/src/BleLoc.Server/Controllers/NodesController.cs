// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol;
using BleLoc.Protocol.V1;
using BleLoc.Server.Data;
using BleLoc.Server.Services;
using BleLoc.Server.Transport;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Controllers;

public sealed record NodeRow(Data.Node Node, NodeStatus? Status, string? FloorName);
public sealed record NodesViewModel(IReadOnlyList<NodeRow> Nodes, IReadOnlyList<PendingNode> Pending, IReadOnlyList<Floor> Floors, IReadOnlyList<FirmwareImage> Firmware, IReadOnlyList<DiscoveredNode> Discovered);

public sealed class NodeForm
{
    public string Name { get; set; } = "";
    public string? FloorId { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }
    public double Z { get; set; } = 1.2;
    public bool LedEnabled { get; set; }
    public bool Enabled { get; set; }
}

/// <summary>Places a node. Without a floor the node leaves the plan; without Z it keeps its height.</summary>
public sealed record PositionRequest(string Id, string? FloorId, double? X, double? Y, double? Z = null);

public sealed record NodeIdRequest(string Id);

public sealed class NodesController(AppDbContext db, NodeRuntime runtime, UdpTransport udp, SiteModelProvider site, LiveState live, NodeProvisioningService provisioning, NodeDiscovery discovery) : UiController
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var floors = await db.Floors.AsNoTracking().OrderBy(f => f.Level).ThenBy(f => f.SortOrder).ToListAsync(ct);
        var nodes = await db.Nodes.AsNoTracking().OrderBy(n => n.Name).ThenBy(n => n.Id).ToListAsync(ct);
        var rows = nodes.Select(n => new NodeRow(n, runtime.Nodes.TryGetValue(n.Id, out var s) ? s : null, floors.FirstOrDefault(f => f.Id == n.FloorId)?.Name)).ToList();
        var known = nodes.Select(n => n.Id).ToHashSet();
        var pending = runtime.Pending.Values.Where(p => !known.Contains(p.Id)).OrderByDescending(p => p.LastSeen).ToList();
        var firmware = await db.Firmware.AsNoTracking().OrderByDescending(f => f.UploadedAt).ToListAsync(ct);
        // A node that is connected already announces adopted=0 for a moment after joining Wi-Fi.
        var discovered = discovery.Unadopted().Where(d => !(runtime.Nodes.TryGetValue(d.Id, out var st) && st.Online)).ToList();
        return View(new NodesViewModel(rows, pending, floors, firmware, discovered));
    }

    /// <summary>
    /// Adopts a node over its local HTTP API: found via mDNS, or by the IP address the user
    /// types in. Key and server address go straight to the node.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Adopt(string host, int? port, string? name, string? admin, [FromServices] NodeAdoptionService adoption, CancellationToken ct)
    {
        var result = await adoption.AdoptAsync(host ?? "", port ?? 80, name, admin, ct);
        if (result.Ok) Flash($"Knoten {result.NodeId} übernommen. Er startet neu und meldet sich in wenigen Sekunden.");
        else FlashError(result.Error!);
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Adds a node (pending or typed in) and shows its key once.</summary>
    [HttpPost]
    public async Task<IActionResult> Add(string id, string? name, CancellationToken ct)
    {
        if (!NodeId.TryParse(id, out var nodeId))
        {
            FlashError("Die Knoten-ID besteht aus 12 Hex-Zeichen (Basis-MAC), z. B. 24:0A:C4:12:34:56.");
            return RedirectToAction(nameof(Index));
        }
        var key = nodeId.ToString();
        if (await db.Nodes.AnyAsync(n => n.Id == key, ct))
        {
            FlashError("Dieser Knoten existiert bereits.");
            return RedirectToAction(nameof(Index));
        }
        var node = await provisioning.CreateAsync(nodeId, name, ct);
        TempData["NodeKey"] = Hex.Lower(node.Key);
        return RedirectToAction(nameof(Key), new { id = key });
    }

    public async Task<IActionResult> Key(string id, CancellationToken ct)
    {
        var node = await db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id, ct);
        if (node is null) return NotFound();
        ViewBag.Key = TempData["NodeKey"] as string;
        return View(node);
    }

    [HttpPost]
    public async Task<IActionResult> RegenerateKey(string id, CancellationToken ct)
    {
        var node = await provisioning.RotateKeyAsync(id, ct);
        if (node is null) return NotFound();
        TempData["NodeKey"] = Hex.Lower(node.Key);
        return RedirectToAction(nameof(Key), new { id });
    }

    public async Task<IActionResult> Edit(string id, CancellationToken ct)
    {
        var node = await db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id, ct);
        if (node is null) return NotFound();
        ViewBag.Floors = await db.Floors.AsNoTracking().OrderBy(f => f.Level).ThenBy(f => f.SortOrder).ToListAsync(ct);
        ViewBag.Status = runtime.Nodes.TryGetValue(id, out var s) ? s : null;
        return View(node);
    }

    [HttpPost]
    public async Task<IActionResult> Edit(string id, NodeForm form, CancellationToken ct)
    {
        var node = await db.Nodes.FindAsync([id], ct);
        if (node is null) return NotFound();
        node.Name = (form.Name ?? "").Trim();
        node.FloorId = string.IsNullOrEmpty(form.FloorId) ? null : form.FloorId;
        node.X = form.X;
        node.Y = form.Y;
        node.Z = form.Z;
        node.LedEnabled = form.LedEnabled;
        node.Enabled = form.Enabled;
        await db.SaveChangesAsync(ct);
        live.NodeNames[id] = string.IsNullOrEmpty(node.Name) ? id : node.Name;
        await site.RebuildAsync(ct);
        _ = udp.SendConfigAsync(id);
        Flash("Knoten gespeichert.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Position([FromBody] PositionRequest r, CancellationToken ct)
    {
        var node = await db.Nodes.FindAsync([r.Id], ct);
        if (node is null) return JsonError("Knoten nicht gefunden.", 404);
        if (r.FloorId is null)
        {
            node.FloorId = null;
            node.X = null;
            node.Y = null;
        }
        else
        {
            var floor = await db.Floors.FindAsync([r.FloorId], ct);
            if (floor is null) return JsonError("Etage nicht gefunden.", 404);
            if (r.X is not double x || r.Y is not double y || !double.IsFinite(x) || !double.IsFinite(y))
                return JsonError("Die Position braucht X und Y in Metern.");
            node.FloorId = r.FloorId;
            node.X = Math.Round(x, 2);
            node.Y = Math.Round(y, 2);
        }
        if (r.Z is double z)
        {
            if (!double.IsFinite(z) || z < 0 || z > 10) return JsonError("Die Höhe liegt zwischen 0 und 10 m.");
            node.Z = Math.Round(z, 2);
        }
        await db.SaveChangesAsync(ct);
        site.Invalidate();
        return Json(new { ok = true });
    }

    /// <summary>Lets the LED blink from the placement map, so the node on the plan can be matched to the device.</summary>
    [HttpPost]
    public async Task<IActionResult> Identify([FromBody] NodeIdRequest r, CancellationToken ct)
    {
        var cmd = new Protocol.V1.Command { Action = Protocol.V1.Command.Types.Action.Identify, IdentifyS = 10 };
        var ack = await udp.SendCommandAsync(r.Id, cmd, ct);
        if (ack is null) return JsonError("Der Knoten hat nicht geantwortet.", 504);
        if (ack.Result != Ack.Types.Result.Ok) return JsonError($"Der Knoten meldet: {ack.Result} {ack.Message}".TrimEnd(), 409);
        return Json(new { ok = true });
    }

    [HttpPost]
    public async Task<IActionResult> SendCommand(string id, string action, int? firmwareId, CancellationToken ct)
    {
        var cmd = new Protocol.V1.Command();
        switch (action)
        {
            case "identify":
                cmd.Action = Protocol.V1.Command.Types.Action.Identify;
                cmd.IdentifyS = 10;
                break;
            case "reboot":
                cmd.Action = Protocol.V1.Command.Types.Action.Reboot;
                break;
            case "update":
            case "update-latest":
            {
                var updates = HttpContext.RequestServices.GetRequiredService<NodeUpdateService>();
                FirmwareOffer? image = null;
                if (action == "update")
                {
                    var fw = firmwareId is null ? null : await db.Firmware.FindAsync([firmwareId.Value], ct);
                    if (fw is null) { FlashError("Bitte ein Firmware-Image auswählen."); return RedirectToAction(nameof(Index)); }
                    image = new FirmwareOffer(fw.Version, fw.Board, "firmware/" + fw.FileName, fw.Sha256, fw.Size, false);
                }
                var result = await updates.StartAsync(id, image, ct);
                if (result.Ok) Flash($"Update auf {result.Version} gestartet. Der Knoten lädt die Firmware und startet in etwa einer Minute neu.");
                else FlashError(result.Error!);
                return RedirectToAction(nameof(Index));
            }
            default:
                return BadRequest();
        }

        var ack = await udp.SendCommandAsync(id, cmd, ct);
        if (ack is null) FlashError("Der Knoten hat nicht geantwortet.");
        else if (ack.Result != Ack.Types.Result.Ok) FlashError($"Der Knoten meldet: {ack.Result} {ack.Message}");
        else Flash(action == "identify" ? "Der Knoten blinkt 10 Sekunden." : "Der Knoten startet neu.");
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Updates every online node for which a newer image exists.</summary>
    [HttpPost]
    public async Task<IActionResult> UpdateAll([FromServices] NodeUpdateService updates, [FromServices] FirmwareService firmware, CancellationToken ct)
    {
        var due = runtime.Nodes.Where(n => n.Value.Online && firmware.UpdateFor(n.Value.Board, n.Value.Firmware) is not null).Select(n => n.Key).ToList();
        if (due.Count == 0) { Flash("Alle erreichbaren Knoten haben die neueste Firmware."); return RedirectToAction(nameof(Index)); }
        var failed = new List<string>();
        foreach (var id in due)
        {
            var result = await updates.StartAsync(id, null, ct);
            if (!result.Ok) failed.Add($"{id}: {result.Error}");
        }
        if (failed.Count == 0) Flash($"Update für {due.Count} Knoten gestartet. Sie starten nacheinander neu.");
        else FlashError($"Update für {due.Count - failed.Count} von {due.Count} Knoten gestartet. " + string.Join(" ", failed));
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Delete(string id, CancellationToken ct)
    {
        await db.Nodes.Where(n => n.Id == id).ExecuteDeleteAsync(ct);
        await db.Fingerprints.Where(f => f.NodeId == id).ExecuteDeleteAsync(ct);
        live.NodeNames.TryRemove(id, out _);
        await udp.ReloadKeysAsync(ct);
        // Without its key the node can no longer report; drop its status so snapshots stop listing it.
        runtime.Nodes.TryRemove(id, out _);
        site.Invalidate();
        live.Publish(new LiveEvent("removed", new { kind = "node", id }));
        Flash("Knoten gelöscht.");
        return RedirectToAction(nameof(Index));
    }
}
