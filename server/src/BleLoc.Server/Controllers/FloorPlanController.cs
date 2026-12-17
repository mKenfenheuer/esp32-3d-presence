// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Data;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Services;
using BleLoc.Server.Services.Ui;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Controllers;

public sealed class FloorForm
{
    public string? Id { get; set; }
    public string Name { get; set; } = "";
    public int Level { get; set; }
    public double Elevation { get; set; }
    public double Height { get; set; } = 2.6;
    public double WidthM { get; set; } = 12;
    public double DepthM { get; set; } = 10;
    public string? HaFloorId { get; set; }
}

public sealed record RoomRequest(string FloorId, string Name, string? Id, string? HaAreaId, double[][] Polygon);
public sealed record WallRequest(string FloorId, double X1, double Y1, double X2, double Y2, double AttenuationDb);
public sealed record ZoneRequest(string FloorId, string Kind, string? Name, double[][] Polygon);
public sealed record ScaleRequest(string FloorId, double X1, double Y1, double X2, double Y2, double Distance);
public sealed record DeleteElementRequest(string FloorId, string Kind, string Id);

public sealed class FloorPlanController(AppDbContext db, SiteModelProvider site, IOptions<BleLocOptions> options, TwinService twin) : UiController
{
    private const string TwinOwned = "Die Grundrisse kommen aus Digital Twin. Ändere Etagen, Räume und Wände dort; BLE-Loc übernimmt sie beim Speichern.";

    /// <summary>While Digital Twin owns the floor plans, only the overview is open; every change goes through Digital Twin.</summary>
    public override async Task OnActionExecutionAsync(Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context, Microsoft.AspNetCore.Mvc.Filters.ActionExecutionDelegate next)
    {
        var action = (string?)context.RouteData.Values["action"];
        if (twin.Active && action != nameof(Index))
        {
            var json = Request.HasJsonContentType() || Request.Headers.Accept.ToString().Contains("application/json");
            if (json) context.Result = JsonError(TwinOwned, 409);
            else
            {
                TempData["Error"] = TwinOwned;
                context.Result = RedirectToAction(nameof(Index));
            }
            return;
        }
        await next();
    }

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg"];

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var floors = await db.Floors.AsNoTracking().Include(f => f.Rooms).Include(f => f.Walls).OrderBy(f => f.Level).ThenBy(f => f.SortOrder).ThenBy(f => f.Name).ToListAsync(ct);
        ViewBag.Twin = twin.Active ? await twin.StatusAsync(ct) : null;
        return View(floors);
    }

    [HttpPost]
    public async Task<IActionResult> Create(FloorForm form, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(form.Name)) { FlashError("Bitte einen Namen angeben."); return RedirectToAction(nameof(Index)); }
        var id = Slug.From(string.IsNullOrWhiteSpace(form.Id) ? form.Name : form.Id);
        if (await db.Floors.AnyAsync(f => f.Id == id, ct)) { FlashError($"Die Etagen-ID „{id}“ existiert bereits."); return RedirectToAction(nameof(Index)); }
        var floor = new Floor { Id = id, SortOrder = await db.Floors.CountAsync(ct) };
        Apply(floor, form);
        db.Floors.Add(floor);
        await db.SaveChangesAsync(ct);
        site.Invalidate();
        return RedirectToAction(nameof(Edit), new { id });
    }

    public async Task<IActionResult> Edit(string id, CancellationToken ct)
    {
        var floor = await db.Floors.AsNoTracking().Include(f => f.Rooms).FirstOrDefaultAsync(f => f.Id == id, ct);
        return floor is null ? NotFound() : View(floor);
    }

    [HttpPost]
    public async Task<IActionResult> Update(string id, FloorForm form, CancellationToken ct)
    {
        var floor = await db.Floors.FindAsync([id], ct);
        if (floor is null) return NotFound();
        Apply(floor, form);
        await db.SaveChangesAsync(ct);
        site.Invalidate();
        Flash("Etage gespeichert.");
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Delete(string id, CancellationToken ct)
    {
        var floor = await db.Floors.FindAsync([id], ct);
        if (floor is null) return NotFound();
        await db.Nodes.Where(n => n.FloorId == id).ExecuteUpdateAsync(s => s.SetProperty(n => n.FloorId, (string?)null), ct);
        await db.Fingerprints.Where(f => f.FloorId == id).ExecuteDeleteAsync(ct);
        db.Floors.Remove(floor);
        await db.SaveChangesAsync(ct);
        site.Invalidate();
        Flash($"Etage „{floor.Name}“ gelöscht.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [RequestSizeLimit(30_000_000)]
    public async Task<IActionResult> Upload(string id, IFormFile? file, CancellationToken ct)
    {
        var floor = await db.Floors.FindAsync([id], ct);
        if (floor is null) return NotFound();
        var ext = Path.GetExtension(file?.FileName ?? "").ToLowerInvariant();
        if (file is null || file.Length == 0 || !ImageExtensions.Contains(ext))
        {
            FlashError("Bitte ein Bild (PNG, JPEG, GIF, WebP oder SVG) auswählen.");
            return RedirectToAction(nameof(Edit), new { id });
        }

        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        var size = ImageSize.Read(bytes, file.FileName);
        if (size is not { Width: > 0, Height: > 0 })
        {
            FlashError("Die Bildgröße konnte nicht gelesen werden.");
            return RedirectToAction(nameof(Edit), new { id });
        }

        var dir = Path.Combine(options.Value.DataDir, "plans");
        Directory.CreateDirectory(dir);
        if (floor.PlanImage is not null) System.IO.File.Delete(Path.Combine(dir, Path.GetFileName(floor.PlanImage)));
        var name = $"{floor.Id}-{DateTime.UtcNow:yyyyMMddHHmmss}{ext}";
        await System.IO.File.WriteAllBytesAsync(Path.Combine(dir, name), bytes, ct);

        floor.PlanImage = name;
        floor.PlanWidthPx = size.Value.Width;
        floor.PlanHeightPx = size.Value.Height;
        // Start with the current floor width; the scale tool corrects it afterwards.
        floor.PixelsPerMetre = size.Value.Width / Math.Max(1, floor.WidthM);
        await db.SaveChangesAsync(ct);
        site.Invalidate();
        Flash($"Grundriss hochgeladen ({size.Value.Width} × {size.Value.Height} px). Setzen Sie jetzt den Maßstab.");
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> RemovePlan(string id, CancellationToken ct)
    {
        var floor = await db.Floors.FindAsync([id], ct);
        if (floor is null) return NotFound();
        if (floor.PlanImage is not null)
        {
            floor.WidthM = floor.PlanWidthPx / floor.PixelsPerMetre;
            floor.DepthM = floor.PlanHeightPx / floor.PixelsPerMetre;
            System.IO.File.Delete(Path.Combine(options.Value.DataDir, "plans", Path.GetFileName(floor.PlanImage)));
        }
        floor.PlanImage = null;
        await db.SaveChangesAsync(ct);
        site.Invalidate();
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> AddRoom([FromBody] RoomRequest r, CancellationToken ct)
    {
        if (!await db.Floors.AnyAsync(f => f.Id == r.FloorId, ct)) return JsonError("Etage nicht gefunden.", 404);
        if (string.IsNullOrWhiteSpace(r.Name)) return JsonError("Bitte einen Raumnamen angeben.");
        if (r.Polygon is not { Length: >= 3 }) return JsonError("Ein Raum braucht mindestens drei Ecken.");
        var baseId = Slug.From(string.IsNullOrWhiteSpace(r.Id) ? r.Name : r.Id);
        var id = baseId;
        for (var i = 2; await db.Rooms.AnyAsync(x => x.Id == id, ct); i++) id = $"{baseId}_{i}";
        db.Rooms.Add(new Room { Id = id, Name = r.Name.Trim(), FloorId = r.FloorId, HaAreaId = string.IsNullOrWhiteSpace(r.HaAreaId) ? null : r.HaAreaId.Trim(), Polygon = ToPoints(r.Polygon) });
        await db.SaveChangesAsync(ct);
        site.Invalidate();
        return Json(new { id });
    }

    [HttpPost]
    public async Task<IActionResult> AddWall([FromBody] WallRequest w, CancellationToken ct)
    {
        if (!await db.Floors.AnyAsync(f => f.Id == w.FloorId, ct)) return JsonError("Etage nicht gefunden.", 404);
        if (Math.Abs(w.X1 - w.X2) + Math.Abs(w.Y1 - w.Y2) < 0.05) return JsonError("Die Wand ist zu kurz.");
        var wall = new Wall { FloorId = w.FloorId, X1 = w.X1, Y1 = w.Y1, X2 = w.X2, Y2 = w.Y2, AttenuationDb = w.AttenuationDb > 0 ? w.AttenuationDb : 4 };
        db.Walls.Add(wall);
        await db.SaveChangesAsync(ct);
        site.Invalidate();
        return Json(new { id = wall.Id });
    }

    [HttpPost]
    public async Task<IActionResult> AddZone([FromBody] ZoneRequest z, CancellationToken ct)
    {
        if (!await db.Floors.AnyAsync(f => f.Id == z.FloorId, ct)) return JsonError("Etage nicht gefunden.", 404);
        if (z.Polygon is not { Length: >= 3 }) return JsonError("Eine Zone braucht mindestens drei Ecken.");
        var kind = z.Kind == "passage" ? ZoneKind.Passage : ZoneKind.Stairs;
        var zone = new Zone { FloorId = z.FloorId, Kind = kind, Name = string.IsNullOrWhiteSpace(z.Name) ? (kind == ZoneKind.Stairs ? "Treppe" : "Durchgang") : z.Name.Trim(), Polygon = ToPoints(z.Polygon) };
        db.Zones.Add(zone);
        await db.SaveChangesAsync(ct);
        site.Invalidate();
        return Json(new { id = zone.Id });
    }

    /// <summary>Sets the plan scale from two points (in current metres) and their real distance.</summary>
    [HttpPost]
    public async Task<IActionResult> SetScale([FromBody] ScaleRequest s, CancellationToken ct)
    {
        var floor = await db.Floors.FindAsync([s.FloorId], ct);
        if (floor is null) return JsonError("Etage nicht gefunden.", 404);
        var current = Math.Sqrt(Math.Pow(s.X2 - s.X1, 2) + Math.Pow(s.Y2 - s.Y1, 2));
        if (current < 0.01 || s.Distance <= 0) return JsonError("Die beiden Punkte müssen auseinander liegen.");
        if (floor.PlanImage is not null)
        {
            floor.PixelsPerMetre = current * floor.PixelsPerMetre / s.Distance;
        }
        else
        {
            var factor = s.Distance / current;
            floor.WidthM *= factor;
            floor.DepthM *= factor;
        }
        await db.SaveChangesAsync(ct);
        site.Invalidate();
        return Json(new { pixelsPerMetre = floor.PixelsPerMetre });
    }

    [HttpPost]
    public async Task<IActionResult> DeleteElement([FromBody] DeleteElementRequest r, CancellationToken ct)
    {
        switch (r.Kind)
        {
            case "room":
                await db.Rooms.Where(x => x.Id == r.Id && x.FloorId == r.FloorId).ExecuteDeleteAsync(ct);
                break;
            case "wall" when int.TryParse(r.Id, out var wid):
                await db.Walls.Where(x => x.Id == wid && x.FloorId == r.FloorId).ExecuteDeleteAsync(ct);
                break;
            case "zone" when int.TryParse(r.Id, out var zid):
                await db.Zones.Where(x => x.Id == zid && x.FloorId == r.FloorId).ExecuteDeleteAsync(ct);
                break;
            default:
                return JsonError("Unbekanntes Element.");
        }
        site.Invalidate();
        return Json(new { ok = true });
    }

    /// <summary>Updates name and Home Assistant area of a room.</summary>
    [HttpPost]
    public async Task<IActionResult> UpdateRoom(string id, string floorId, string name, string? haAreaId, CancellationToken ct)
    {
        var room = await db.Rooms.FindAsync([id], ct);
        if (room is null) return NotFound();
        if (!string.IsNullOrWhiteSpace(name)) room.Name = name.Trim();
        room.HaAreaId = string.IsNullOrWhiteSpace(haAreaId) ? null : haAreaId.Trim();
        await db.SaveChangesAsync(ct);
        site.Invalidate();
        Flash("Raum gespeichert.");
        return RedirectToAction(nameof(Edit), new { id = floorId });
    }

    private static void Apply(Floor floor, FloorForm form)
    {
        floor.Name = form.Name.Trim();
        floor.Level = form.Level;
        floor.Elevation = form.Elevation;
        floor.Height = form.Height > 0 ? form.Height : 2.6;
        floor.WidthM = Math.Clamp(form.WidthM, 1, 500);
        floor.DepthM = Math.Clamp(form.DepthM, 1, 500);
        floor.HaFloorId = string.IsNullOrWhiteSpace(form.HaFloorId) ? null : form.HaFloorId.Trim();
    }

    private static List<Point2> ToPoints(double[][] polygon) => polygon.Select(p => new Point2(Math.Round(p[0], 2), Math.Round(p[1], 2))).ToList();
}
