// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using System.Text.Json;
using BleLoc.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Services;

/// <summary>A level of the Digital Twin layout as the integration sends it (centimetres).</summary>
public sealed record TwinLevelBody(string Id, string? Name, string? Kind, string? FloorId, double Elevation, double? Height, List<JsonElement>? Elements);
public sealed record TwinLayoutBody(int Revision, List<TwinLevelBody>? Levels);

/// <summary>What became of the layout: the floor of each storey and the origin of the metre grid in Digital Twin centimetres.</summary>
public sealed record TwinFloorMap(string Id, string LevelId, string Name);
public sealed record TwinOrigin(double X, double Y);
public sealed record TwinStatus(bool Active, int Revision, TwinOrigin Origin, IReadOnlyList<TwinFloorMap> Floors, DateTime? ImportedAt);

/// <summary>The 2D drawing of a storey for the map, in BLE-Loc metres.</summary>
public sealed record TwinDrawing(
    IReadOnlyList<TwinDrawWall> Walls, IReadOnlyList<TwinDrawOpening> Doors, IReadOnlyList<TwinDrawOpening> Windows,
    IReadOnlyList<TwinDrawShape> Shapes, IReadOnlyList<TwinDrawColumn> Columns, IReadOnlyList<TwinDrawLabel> Labels);
public sealed record TwinDrawWall(double X1, double Y1, double X2, double Y2, double Thickness);
/// <summary>A door or window: the span on its wall, the wall thickness, and for doors kind, swing side and hinge.</summary>
public sealed record TwinDrawOpening(double X1, double Y1, double X2, double Y2, double Thickness, string? Kind, int Swing, string? Hinge);
public sealed record TwinDrawShape(string Kind, string? Name, double[][] Points);
public sealed record TwinDrawColumn(double X, double Y, double Size, string Shape);
public sealed record TwinDrawLabel(double X, double Y, string Text, double Size);

public sealed class TwinException(string message) : Exception(message);

/// <summary>
/// Takes floors, rooms, walls and stairs from the Digital Twin integration. Levels whose elevations differ by
/// 50 cm or less form one storey and become one floor, like in Digital Twin. While a layout is active,
/// Digital Twin owns the geometry and the floor plan editor is read-only; node positions stay in BLE-Loc.
/// </summary>
public sealed class TwinService(IServiceScopeFactory scopes, SiteModelProvider site, ILogger<TwinService> log)
{
    private const string KeyActive = "twin.active";
    private const string KeyOrigin = "twin.origin";
    private const string KeyFloors = "twin.floors";
    private const string KeyRevision = "twin.revision";
    private const string KeyImported = "twin.imported";
    private const string KeyDrawing = "twin.drawing.";
    private const double StoreyGap = 50;
    private const double Margin = 100;

    private static readonly string[] Kinds = ["floor", "basement", "attic", "garage", "other"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _active;
    private bool _loaded;

    /// <summary>True while Digital Twin owns the floor plans.</summary>
    public bool Active
    {
        get
        {
            if (!_loaded) LoadFlag();
            return _active;
        }
    }

    private void LoadFlag()
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _active = db.Settings.AsNoTracking().Any(s => s.Key == KeyActive && s.Value == "1");
        _loaded = true;
    }

    public async Task<TwinStatus> StatusAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await StatusAsync(db, ct);
    }

    private static async Task<TwinStatus> StatusAsync(AppDbContext db, CancellationToken ct)
    {
        var settings = await db.Settings.AsNoTracking().Where(s => s.Key.StartsWith("twin.") && !s.Key.StartsWith(KeyDrawing)).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        var active = settings.GetValueOrDefault(KeyActive) == "1";
        var origin = ParseOrigin(settings.GetValueOrDefault(KeyOrigin)) ?? new TwinOrigin(0, 0);
        var floors = settings.TryGetValue(KeyFloors, out var f) ? JsonSerializer.Deserialize<List<TwinFloorMap>>(f, Json) ?? [] : [];
        var revision = int.TryParse(settings.GetValueOrDefault(KeyRevision), out var r) ? r : 0;
        DateTime? imported = DateTime.TryParse(settings.GetValueOrDefault(KeyImported), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
        return new TwinStatus(active, revision, origin, active ? floors : [], imported);
    }

    /// <summary>Drawings of all floors that came from Digital Twin, by floor id.</summary>
    public static async Task<Dictionary<string, TwinDrawing>> DrawingsAsync(AppDbContext db, CancellationToken ct)
    {
        var rows = await db.Settings.AsNoTracking().Where(s => s.Key.StartsWith(KeyDrawing)).ToListAsync(ct);
        var result = new Dictionary<string, TwinDrawing>();
        foreach (var row in rows)
        {
            try
            {
                if (JsonSerializer.Deserialize<TwinDrawing>(row.Value, Json) is { } d) result[row.Key[KeyDrawing.Length..]] = d;
            }
            catch (JsonException) { /* skip a broken entry */ }
        }
        return result;
    }

    /// <summary>Replaces floors, rooms, walls and stairs with the layout and returns the mapping.</summary>
    public async Task<TwinStatus> ImportAsync(TwinLayoutBody layout, CancellationToken ct)
    {
        var storeys = Storeys(layout.Levels ?? []);
        if (storeys.Count == 0) throw new TwinException("The Digital Twin layout has no floor with rooms or walls yet.");

        await _gate.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var settings = await db.Settings.Where(s => s.Key.StartsWith("twin.")).ToDictionaryAsync(s => s.Key, ct);

            // Origin of the metre grid: kept between imports so node positions stay put, moved only when the house grows to the left or top.
            var (minX, minY) = Bounds(storeys);
            var origin = ParseOrigin(settings.GetValueOrDefault(KeyOrigin)?.Value);
            var wanted = new TwinOrigin(Math.Floor((minX - Margin) / 100) * 100, Math.Floor((minY - Margin) / 100) * 100);
            double shiftX = 0, shiftY = 0;
            if (origin is null) origin = wanted;
            else if (minX < origin.X || minY < origin.Y)
            {
                var moved = new TwinOrigin(Math.Min(origin.X, wanted.X), Math.Min(origin.Y, wanted.Y));
                shiftX = (origin.X - moved.X) / 100;
                shiftY = (origin.Y - moved.Y) / 100;
                origin = moved;
            }

            var floors = await db.Floors.Include(f => f.Rooms).Include(f => f.Walls).Include(f => f.Zones).ToListAsync(ct);
            var nodes = await db.Nodes.ToListAsync(ct);
            var wasActive = settings.GetValueOrDefault(KeyActive)?.Value == "1";
            var maps = new List<TwinFloorMap>();
            var levelRank = LevelRanks(storeys);
            var newRooms = new Dictionary<string, List<Room>>();

            foreach (var storey in storeys)
            {
                var main = storey.Main;
                var floor = floors.FirstOrDefault(f => f.Id == main.Id);
                if (floor is null)
                {
                    floor = new Floor { Id = main.Id };
                    db.Floors.Add(floor);
                    floors.Add(floor);
                }
                floor.Name = Trim(main.Name ?? main.Id, 60);
                floor.Level = levelRank[storey];
                floor.SortOrder = 0;
                floor.Elevation = Math.Round(main.Elevation / 100, 3);
                floor.Height = Math.Round((main.Height is > 0 ? main.Height.Value : 260) / 100, 3);
                floor.HaFloorId = storey.Levels.Select(l => l.FloorId).FirstOrDefault(id => !string.IsNullOrEmpty(id));
                floor.PlanImage = null;
                floor.PlanWidthPx = floor.PlanHeightPx = 0;

                var built = Build(storey, origin);
                floor.WidthM = Math.Max(2, Math.Round(built.MaxX + 1, 2));
                floor.DepthM = Math.Max(2, Math.Round(built.MaxY + 1, 2));

                db.Rooms.RemoveRange(floor.Rooms);
                db.Walls.RemoveRange(floor.Walls);
                db.Zones.RemoveRange(floor.Zones);
                foreach (var room in built.Rooms) { room.FloorId = floor.Id; db.Rooms.Add(room); }
                newRooms[floor.Id] = built.Rooms;
                foreach (var wall in built.Walls) { wall.FloorId = floor.Id; db.Walls.Add(wall); }
                foreach (var zone in built.Zones) { zone.FloorId = floor.Id; db.Zones.Add(zone); }
                Upsert(db, settings, KeyDrawing + floor.Id, JsonSerializer.Serialize(built.Drawing, Json));
                maps.Add(new TwinFloorMap(floor.Id, main.Id, floor.Name));
            }

            // Floors that are no longer in the layout. On the first import these are the floors drawn in BLE-Loc, in their own
            // coordinates: a node moves into the Digital Twin room of the same Home Assistant area, at the same relative spot.
            // Nodes without such a room wait to be placed again.
            var keep = maps.Select(m => m.Id).ToHashSet();
            foreach (var old in floors.Where(f => !keep.Contains(f.Id)).ToList())
            {
                foreach (var node in nodes.Where(n => n.FloorId == old.Id))
                {
                    var moved = false;
                    if (node.X is double nx && node.Y is double ny
                        && old.Rooms.FirstOrDefault(r => r.HaAreaId is not null && r.Polygon.Count >= 3 && Engine.Geometry.Contains(r.Polygon, nx, ny)) is { } from)
                    {
                        var to = newRooms.SelectMany(kv => kv.Value.Select(r => (FloorId: kv.Key, Room: r))).FirstOrDefault(x => x.Room.HaAreaId == from.HaAreaId);
                        if (to.Room is not null)
                        {
                            var (fx0, fy0, fx1, fy1) = Box(from.Polygon);
                            var (tx0, ty0, tx1, ty1) = Box(to.Room.Polygon);
                            var u = fx1 > fx0 ? (nx - fx0) / (fx1 - fx0) : 0.5;
                            var v = fy1 > fy0 ? (ny - fy0) / (fy1 - fy0) : 0.5;
                            node.FloorId = to.FloorId;
                            node.X = Math.Round(tx0 + u * (tx1 - tx0), 3);
                            node.Y = Math.Round(ty0 + v * (ty1 - ty0), 3);
                            moved = true;
                        }
                    }
                    if (!moved) { node.FloorId = null; node.X = null; node.Y = null; }
                }
                await db.Fingerprints.Where(s => s.FloorId == old.Id).ExecuteDeleteAsync(ct);
                await db.CheckPoints.Where(s => s.FloorId == old.Id).ExecuteDeleteAsync(ct);
                if (settings.Remove(KeyDrawing + old.Id, out var drawing)) db.Settings.Remove(drawing);
                db.Floors.Remove(old);
            }

            if (shiftX != 0 || shiftY != 0)
            {
                foreach (var node in nodes.Where(n => n.FloorId is not null && keep.Contains(n.FloorId) && n.X is not null && n.Y is not null))
                {
                    node.X += shiftX;
                    node.Y += shiftY;
                }
                await db.Fingerprints.ExecuteUpdateAsync(s => s.SetProperty(x => x.X, x => x.X + shiftX).SetProperty(x => x.Y, x => x.Y + shiftY), ct);
                await db.CheckPoints.ExecuteUpdateAsync(s => s.SetProperty(x => x.X, x => x.X + shiftX).SetProperty(x => x.Y, x => x.Y + shiftY), ct);
            }

            Upsert(db, settings, KeyActive, "1");
            Upsert(db, settings, KeyOrigin, FormattableString.Invariant($"{origin.X},{origin.Y}"));
            Upsert(db, settings, KeyFloors, JsonSerializer.Serialize(maps, Json));
            Upsert(db, settings, KeyRevision, layout.Revision.ToString(CultureInfo.InvariantCulture));
            Upsert(db, settings, KeyImported, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await db.SaveChangesAsync(ct);
            _active = true;
            _loaded = true;
            if (!wasActive) log.LogInformation("Floor plans now come from Digital Twin: {Floors}", string.Join(", ", maps.Select(m => m.Name)));
            site.Invalidate();
            return await StatusAsync(db, ct);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Hands the floors back to BLE-Loc's own editor; they keep their last state.</summary>
    public async Task ReleaseAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Settings.Where(s => s.Key == KeyActive).ExecuteDeleteAsync(ct);
        _active = false;
        _loaded = true;
        site.Invalidate();
    }

    // ------------------------------------------------------------------ layout to floors

    private sealed record Storey(List<TwinLevelBody> Levels)
    {
        public TwinLevelBody Main => Levels.FirstOrDefault(l => (l.Kind ?? "floor") == "floor") ?? Levels[0];
    }

    private static List<Storey> Storeys(IEnumerable<TwinLevelBody> levels)
    {
        var result = new List<Storey>();
        foreach (var level in levels.Where(l => Kinds.Contains(l.Kind ?? "floor") && !string.IsNullOrWhiteSpace(l.Id) && l.Id.Length <= 40)
                     .OrderBy(l => l.Elevation))
        {
            var last = result.LastOrDefault();
            if (last is not null && Math.Abs(level.Elevation - last.Levels[0].Elevation) <= StoreyGap) last.Levels.Add(level);
            else result.Add(new Storey([level]));
        }
        // A storey without walls or rooms (an empty attic) is no floor to locate in.
        return result.Where(s => s.Levels.Any(l => (l.Elements ?? []).Any(e => Type(e) is "wall" or "room"))).ToList();
    }

    /// <summary>Floor numbers: the storey nearest to elevation 0 is 0, those above count up, those below down.</summary>
    private static Dictionary<Storey, int> LevelRanks(List<Storey> storeys)
    {
        var ground = storeys.Select((s, i) => (s, i)).MinBy(x => Math.Abs(x.s.Main.Elevation)).i;
        return storeys.Select((s, i) => (s, i)).ToDictionary(x => x.s, x => x.i - ground);
    }

    private static (double MinX, double MinY) Bounds(List<Storey> storeys)
    {
        double minX = double.MaxValue, minY = double.MaxValue;
        foreach (var e in storeys.SelectMany(s => s.Levels).SelectMany(l => l.Elements ?? []))
            foreach (var (x, y) in PointsOf(e))
            {
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
            }
        return minX == double.MaxValue ? (0, 0) : (minX, minY);
    }

    private sealed record Built(List<Room> Rooms, List<Wall> Walls, List<Zone> Zones, TwinDrawing Drawing, double MaxX, double MaxY);

    private static Built Build(Storey storey, TwinOrigin origin)
    {
        double M(double cm, double o) => Math.Round((cm - o) / 100, 3);
        double MX(double x) => M(x, origin.X);
        double MY(double y) => M(y, origin.Y);

        var rooms = new List<Room>();
        var walls = new List<Wall>();
        var zones = new List<Zone>();
        var drawWalls = new List<TwinDrawWall>();
        var doors = new List<TwinDrawOpening>();
        var windows = new List<TwinDrawOpening>();
        var shapes = new List<TwinDrawShape>();
        var columns = new List<TwinDrawColumn>();
        var labels = new List<TwinDrawLabel>();
        double maxX = 0, maxY = 0;
        void Grow(double x, double y) { maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); }

        var elements = storey.Levels.SelectMany(l => l.Elements ?? []).ToList();
        var openings = elements.Where(e => Type(e) is "door" or "window").GroupBy(e => Str(e, "wall") ?? "").ToDictionary(g => g.Key, g => g.ToList());

        foreach (var e in elements)
        {
            switch (Type(e))
            {
                case "room":
                {
                    var pts = Points(e).Select(p => new Point2(MX(p.X), MY(p.Y))).ToList();
                    if (pts.Count < 3 || Str(e, "id") is not { Length: > 0 and <= 40 } id) break;
                    foreach (var p in pts) Grow(p.X, p.Y);
                    rooms.Add(new Room { Id = id, Name = Trim(Str(e, "name") ?? "Raum", 60), HaAreaId = Str(e, "area_id"), Polygon = pts });
                    break;
                }
                case "wall":
                {
                    if (Num(e, "x1") is not { } x1 || Num(e, "y1") is not { } y1 || Num(e, "x2") is not { } x2 || Num(e, "y2") is not { } y2) break;
                    var len = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
                    if (len < 1) break;
                    var thickness = Num(e, "thickness") ?? 20;
                    var ux = (x2 - x1) / len;
                    var uy = (y2 - y1) / len;
                    // Spans of the openings along the wall, like openingGeometry in Digital Twin.
                    var spans = new List<(double Start, double End, bool Door, JsonElement El)>();
                    foreach (var op in openings.GetValueOrDefault(Str(e, "id") ?? "\0") ?? [])
                    {
                        var isDoor = Type(op) == "door";
                        var w = Math.Min(Num(op, "width") ?? (isDoor ? 90 : 120), len);
                        var start = Math.Clamp((Num(op, "offset") ?? 0) - w / 2, 0, len - w);
                        spans.Add((start, start + w, isDoor, op));
                    }
                    spans.Sort((a, b) => a.Start.CompareTo(b.Start));

                    var db = thickness <= 12 ? 3 : thickness <= 20 ? 5 : 9;
                    var at = 0.0;
                    void Segment(double s0, double s1, double attenuation)
                    {
                        if (s1 - s0 < 1) return;
                        walls.Add(new Wall { X1 = MX(x1 + ux * s0), Y1 = MY(y1 + uy * s0), X2 = MX(x1 + ux * s1), Y2 = MY(y1 + uy * s1), AttenuationDb = attenuation });
                    }
                    foreach (var span in spans)
                    {
                        if (span.Start > at)
                        {
                            Segment(at, span.Start, db);
                            drawWalls.Add(new TwinDrawWall(MX(x1 + ux * at), MY(y1 + uy * at), MX(x1 + ux * span.Start), MY(y1 + uy * span.Start), Math.Round(thickness / 100, 3)));
                        }
                        // A window still blocks a little; an open door does not.
                        if (!span.Door) Segment(span.Start, span.End, 2);
                        var opening = new TwinDrawOpening(MX(x1 + ux * span.Start), MY(y1 + uy * span.Start), MX(x1 + ux * span.End), MY(y1 + uy * span.End),
                            Math.Round(thickness / 100, 3), Str(span.El, "kind"), (int)(Num(span.El, "swing") ?? 1), Str(span.El, "hinge"));
                        (span.Door ? doors : windows).Add(opening);
                        at = Math.Max(at, span.End);
                    }
                    if (at < len)
                    {
                        Segment(at, len, db);
                        drawWalls.Add(new TwinDrawWall(MX(x1 + ux * at), MY(y1 + uy * at), MX(x2), MY(y2), Math.Round(thickness / 100, 3)));
                    }
                    Grow(MX(x1), MY(y1));
                    Grow(MX(x2), MY(y2));
                    break;
                }
                case "shape":
                {
                    var kind = Str(e, "kind") ?? "other";
                    var pts = Points(e).Select(p => new[] { MX(p.X), MY(p.Y) }).ToArray();
                    if (pts.Length < 3) break;
                    shapes.Add(new TwinDrawShape(kind, Str(e, "name"), pts));
                    if (kind is "stairs" or "opening")
                        zones.Add(new Zone { Kind = ZoneKind.Stairs, Name = Trim(Str(e, "name") is { Length: > 0 } n ? n : "Treppe", 60), Polygon = pts.Select(p => new Point2(p[0], p[1])).ToList() });
                    break;
                }
                case "column" when Num(e, "x") is { } cx && Num(e, "y") is { } cy:
                    columns.Add(new TwinDrawColumn(MX(cx), MY(cy), Math.Round((Num(e, "size") ?? 20) / 100, 3), Str(e, "shape") ?? "round"));
                    break;
                case "label" when Num(e, "x") is { } lx && Num(e, "y") is { } ly && Str(e, "text") is { Length: > 0 } text:
                    labels.Add(new TwinDrawLabel(MX(lx), MY(ly), Trim(text, 80), Math.Round((Num(e, "size") ?? 30) / 100, 3)));
                    break;
            }
        }
        return new Built(rooms, walls, zones, new TwinDrawing(drawWalls, doors, windows, shapes, columns, labels), maxX, maxY);
    }

    // ------------------------------------------------------------------ helpers

    private static string? Type(JsonElement e) => Str(e, "type");

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static double? Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    private static List<Point2> Points(JsonElement e)
    {
        var result = new List<Point2>();
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("points", out var pts) || pts.ValueKind != JsonValueKind.Array) return result;
        foreach (var p in pts.EnumerateArray())
            if (p.ValueKind == JsonValueKind.Array && p.GetArrayLength() >= 2 && p[0].TryGetDouble(out var x) && p[1].TryGetDouble(out var y) && double.IsFinite(x) && double.IsFinite(y))
                result.Add(new Point2(x, y));
        return result;
    }

    private static IEnumerable<(double X, double Y)> PointsOf(JsonElement e)
    {
        switch (Type(e))
        {
            case "wall":
                if (Num(e, "x1") is { } x1 && Num(e, "y1") is { } y1) yield return (x1, y1);
                if (Num(e, "x2") is { } x2 && Num(e, "y2") is { } y2) yield return (x2, y2);
                break;
            case "room" or "shape":
                foreach (var p in Points(e)) yield return (p.X, p.Y);
                break;
        }
    }

    private static (double X0, double Y0, double X1, double Y1) Box(IReadOnlyList<Point2> polygon) =>
        (polygon.Min(p => p.X), polygon.Min(p => p.Y), polygon.Max(p => p.X), polygon.Max(p => p.Y));

    private static TwinOrigin? ParseOrigin(string? value)
    {
        var parts = value?.Split(',');
        return parts is { Length: 2 } && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var x) && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var y)
            ? new TwinOrigin(x, y) : null;
    }

    private static void Upsert(AppDbContext db, Dictionary<string, Setting> settings, string key, string value)
    {
        if (settings.TryGetValue(key, out var s)) s.Value = value;
        else
        {
            s = new Setting { Key = key, Value = value };
            db.Settings.Add(s);
            settings[key] = s;
        }
    }

    private static string Trim(string value, int max) => value.Length <= max ? value : value[..max];
}
