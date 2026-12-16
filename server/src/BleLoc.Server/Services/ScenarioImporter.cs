// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol;
using BleLoc.Server.Data;
using BleLoc.Simulation;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Services;

/// <summary>Imports a scenario (floors, rooms, walls, nodes with keys, devices) into an empty database.</summary>
public static class ScenarioImporter
{
    public static async Task<bool> ImportIfEmptyAsync(AppDbContext db, Scenario scenario, CancellationToken ct = default)
    {
        if (await db.Floors.AnyAsync(ct) || await db.Nodes.AnyAsync(ct)) return false;
        Import(db, scenario);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public static void Import(AppDbContext db, Scenario scenario)
    {
        var (floors, nodes, devices) = ToEntities(scenario);
        db.Floors.AddRange(floors);
        db.Nodes.AddRange(nodes);
        db.Devices.AddRange(devices);
    }

    /// <summary>Converts a scenario into entities without a database (tests use it to build a SiteModel).</summary>
    public static (List<Floor> Floors, List<Node> Nodes, List<TrackedDevice> Devices) ToEntities(Scenario scenario)
    {
        var floors = new List<Floor>();
        var order = 0;
        foreach (var f in scenario.Floors)
        {
            floors.Add(new Floor
            {
                Id = f.Id, Name = f.Name, Level = f.Level, Elevation = f.Elevation, Height = f.Height,
                WidthM = f.Width, DepthM = f.Depth, HaFloorId = f.HaFloorId, SortOrder = order++,
                Rooms = f.Rooms.Select(r => new Room
                {
                    Id = r.Id, Name = r.Name, HaAreaId = r.HaAreaId, FloorId = f.Id,
                    Polygon = r.Polygon.Select(p => new Point2(p[0], p[1])).ToList(),
                }).ToList(),
                Walls = f.Walls.Select(w => new Wall { X1 = w.X1, Y1 = w.Y1, X2 = w.X2, Y2 = w.Y2, AttenuationDb = w.AttenuationDb, FloorId = f.Id }).ToList(),
                Zones = f.Zones.Select(z => new Zone
                {
                    FloorId = f.Id, Name = z.Name, Kind = z.Kind == "passage" ? ZoneKind.Passage : ZoneKind.Stairs,
                    Polygon = z.Polygon.Select(p => new Point2(p[0], p[1])).ToList(),
                }).ToList(),
            });
        }

        var minor = 1;
        var nodes = scenario.Nodes.Select(n => new Node
        {
            Id = NodeId.Parse(n.Id).ToString(), Name = n.Name, Key = Hex.Parse(n.Key), FloorId = n.Floor,
            X = n.X, Y = n.Y, Z = n.Z, BeaconMajor = 1, BeaconMinor = minor++,
        }).ToList();

        var devices = scenario.Devices.Where(d => d.Register).Select(d => new TrackedDevice
        {
            Id = d.Id, Name = d.Name, Kind = d.Kind == "item" ? DeviceKind.Item : DeviceKind.Person, Person = d.Person, Icon = d.Icon,
            Identifier = IdentifierFor(d),
            Irk = d.Type == "irk" ? Hex.Parse(d.Secret) : null,
        }).ToList();
        return (floors, nodes, devices);
    }

    public static string IdentifierFor(ScenarioDevice d) => d.Type switch
    {
        "irk" => DeviceIds.ForIrk(IrkId(Hex.Parse(d.Secret))),
        "ibeacon" => DeviceIds.IBeacon + d.Secret.ToLowerInvariant(),
        "findmy" => DeviceIds.ForFindMy(Hex.Parse(d.Secret)),
        _ => DeviceIds.ForMac(Hex.Parse(d.Secret)),
    };

    /// <summary>Short, stable id of an IRK: first 4 bytes of SHA-256 (8 hex characters).</summary>
    public static string IrkId(byte[] irk) => Hex.Lower(System.Security.Cryptography.SHA256.HashData(irk).AsSpan(0, 4));
}
