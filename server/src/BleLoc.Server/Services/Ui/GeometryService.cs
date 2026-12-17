// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Services.Ui;

public sealed record GeoRoom(string Id, string Name, string? HaAreaId, double[][] Polygon);
public sealed record GeoWall(int Id, double X1, double Y1, double X2, double Y2, double AttenuationDb);
public sealed record GeoZone(int Id, string Kind, string Name, double[][] Polygon);
public sealed record GeoPlan(string Url, double Width, double Height);
/// <summary>A floor; Source is "twin" when Digital Twin drew it, and Drawing then holds walls, doors, windows and shapes for the map.</summary>
public sealed record GeoFloor(string Id, string Name, int Level, double Elevation, double Width, double Depth, string? HaFloorId,
    double PixelsPerMetre, GeoPlan? Plan, IReadOnlyList<GeoRoom> Rooms, IReadOnlyList<GeoWall> Walls, IReadOnlyList<GeoZone> Zones,
    string? Source = null, TwinDrawing? Drawing = null);
public sealed record GeoNode(string Id, string Name, string? FloorId, double? X, double? Y, double Z, bool Online);
public sealed record Geometry(IReadOnlyList<GeoFloor> Floors, IReadOnlyList<GeoNode> Nodes);

/// <summary>Floor plan geometry for the SVG maps of the web UI (metres, camelCase JSON).</summary>
public static class GeometryService
{
    public static async Task<Geometry> LoadAsync(AppDbContext db, Transport.NodeRuntime runtime, string pathBase, CancellationToken ct = default, string planRoute = "/Home/Plan/")
    {
        var floors = await db.Floors.AsNoTracking().Include(f => f.Rooms).Include(f => f.Walls).Include(f => f.Zones)
            .OrderBy(f => f.Level).ThenBy(f => f.SortOrder).ThenBy(f => f.Name).ToListAsync(ct);
        var nodes = await db.Nodes.AsNoTracking().OrderBy(n => n.Name).ToListAsync(ct);
        var twinActive = await db.Settings.AsNoTracking().AnyAsync(s => s.Key == "twin.active" && s.Value == "1", ct);
        var drawings = twinActive ? await TwinService.DrawingsAsync(db, ct) : [];

        var geoFloors = floors.Select(f =>
        {
            var hasPlan = f.PlanImage is not null && f.PlanWidthPx > 0 && f.PixelsPerMetre > 0;
            var width = hasPlan ? f.PlanWidthPx / f.PixelsPerMetre : f.WidthM;
            var depth = hasPlan ? f.PlanHeightPx / f.PixelsPerMetre : f.DepthM;
            return new GeoFloor(f.Id, f.Name, f.Level, f.Elevation, Math.Round(width, 3), Math.Round(depth, 3), f.HaFloorId, f.PixelsPerMetre,
                hasPlan ? new GeoPlan($"{pathBase}{planRoute}{Uri.EscapeDataString(f.Id)}?v={Uri.EscapeDataString(f.PlanImage!)}", width, depth) : null,
                f.Rooms.OrderBy(r => r.Name).Select(r => new GeoRoom(r.Id, r.Name, r.HaAreaId, r.Polygon.Select(p => new[] { p.X, p.Y }).ToArray())).ToList(),
                f.Walls.OrderBy(w => w.Id).Select(w => new GeoWall(w.Id, w.X1, w.Y1, w.X2, w.Y2, w.AttenuationDb)).ToList(),
                f.Zones.OrderBy(z => z.Id).Select(z => new GeoZone(z.Id, z.Kind == ZoneKind.Passage ? "passage" : "stairs", z.Name, z.Polygon.Select(p => new[] { p.X, p.Y }).ToArray())).ToList(),
                drawings.TryGetValue(f.Id, out var drawing) ? "twin" : null, drawing);
        }).ToList();

        var geoNodes = nodes.Select(n => new GeoNode(n.Id, string.IsNullOrEmpty(n.Name) ? n.Id : n.Name, n.FloorId, n.X, n.Y, n.Z,
            runtime.Nodes.TryGetValue(n.Id, out var s) && s.Online)).ToList();
        return new Geometry(geoFloors, geoNodes);
    }
}
