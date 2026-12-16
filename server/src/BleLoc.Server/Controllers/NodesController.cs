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
public sealed record NodesViewModel(IReadOnlyList<NodeRow> Nodes, IReadOnlyList<PendingNode> Pending, IReadOnlyList<Floor> Floors, IReadOnlyList<FirmwareImage> Firmware);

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

public sealed record PositionRequest(string Id, string FloorId, double X, double Y);

public sealed class NodesController(AppDbContext db, NodeRuntime runtime, UdpTransport udp, SiteModelProvider site, LiveState live) : UiController
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var floors = await db.Floors.AsNoTracking().OrderBy(f => f.Level).ThenBy(f => f.SortOrder).ToListAsync(ct);
        var nodes = await db.Nodes.AsNoTracking().OrderBy(n => n.Name).ThenBy(n => n.Id).ToListAsync(ct);
        var rows = nodes.Select(n => new NodeRow(n, runtime.Nodes.TryGetValue(n.Id, out var s) ? s : null, floors.FirstOrDefault(f => f.Id == n.FloorId)?.Name)).ToList();
        var known = nodes.Select(n => n.Id).ToHashSet();
        var pending = runtime.Pending.Values.Where(p => !known.Contains(p.Id)).OrderByDescending(p => p.LastSeen).ToList();
        var firmware = await db.Firmware.AsNoTracking().OrderByDescending(f => f.UploadedAt).ToListAsync(ct);
        return View(new NodesViewModel(rows, pending, floors, firmware));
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
        var secret = FrameCodec.NewKey();
        var nextMinor = (await db.Nodes.Select(n => (int?)n.BeaconMinor).MaxAsync(ct) ?? 0) + 1;
        db.Nodes.Add(new Data.Node { Id = key, Name = (name ?? "").Trim(), Key = secret, BeaconMajor = 1, BeaconMinor = nextMinor });
        await db.SaveChangesAsync(ct);
        runtime.Pending.TryRemove(key, out _);
        live.NodeNames[key] = string.IsNullOrWhiteSpace(name) ? key : name.Trim();
        await udp.ReloadKeysAsync(ct);
        site.Invalidate();
        TempData["NodeKey"] = Hex.Lower(secret);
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
        var node = await db.Nodes.FindAsync([id], ct);
        if (node is null) return NotFound();
        node.Key = FrameCodec.NewKey();
        node.LastBootCount = 0;
        node.LastSequence = 0;
        await db.SaveChangesAsync(ct);
        runtime.Nodes.TryRemove(id, out _);
        await udp.ReloadKeysAsync(ct);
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
        node.Name = form.Name.Trim();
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
        if (!await db.Floors.AnyAsync(f => f.Id == r.FloorId, ct)) return JsonError("Etage nicht gefunden.", 404);
        node.FloorId = r.FloorId;
        node.X = Math.Round(r.X, 2);
        node.Y = Math.Round(r.Y, 2);
        await db.SaveChangesAsync(ct);
        site.Invalidate();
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
            {
                var fw = firmwareId is null ? null : await db.Firmware.FindAsync([firmwareId.Value], ct);
                var status = runtime.Nodes.TryGetValue(id, out var s) ? s : null;
                if (fw is null) { FlashError("Bitte ein Firmware-Image auswählen."); return RedirectToAction(nameof(Index)); }
                if (status?.LocalAddress is null) { FlashError("Die Server-Adresse aus Sicht des Knotens ist noch unbekannt."); return RedirectToAction(nameof(Index)); }
                cmd.Action = Protocol.V1.Command.Types.Action.OtaUpdate;
                cmd.Url = $"http://{status.LocalAddress}:{HttpContext.Connection.LocalPort}/firmware/{fw.FileName}";
                cmd.Sha256 = Google.Protobuf.ByteString.CopyFrom(fw.Sha256);
                break;
            }
            default:
                return BadRequest();
        }

        var ack = await udp.SendCommandAsync(id, cmd, ct);
        if (ack is null) FlashError("Der Knoten hat nicht geantwortet.");
        else if (ack.Result != Ack.Types.Result.Ok) FlashError($"Der Knoten meldet: {ack.Result} {ack.Message}");
        else Flash(action switch { "identify" => "Der Knoten blinkt 10 Sekunden.", "reboot" => "Der Knoten startet neu.", _ => "Das Update wurde gestartet." });
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Delete(string id, CancellationToken ct)
    {
        await db.Nodes.Where(n => n.Id == id).ExecuteDeleteAsync(ct);
        await db.Fingerprints.Where(f => f.NodeId == id).ExecuteDeleteAsync(ct);
        live.NodeNames.TryRemove(id, out _);
        await udp.ReloadKeysAsync(ct);
        site.Invalidate();
        Flash("Knoten gelöscht.");
        return RedirectToAction(nameof(Index));
    }
}
