// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BleLoc.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BleLoc.Tests;

/// <summary>Floor plans from the Digital Twin integration (PUT /api/v1/twin).</summary>
[Collection("server")]
public class TwinTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    /// <summary>
    /// A small Digital Twin layout in centimetres: ground floor and garage at 0 (one storey), the garden at -5 and the
    /// roof are no floors, the upper floor at 290. The house starts at x = -200, left of Digital Twin's origin.
    /// </summary>
    private static object Layout(bool annex = false) => new
    {
        revision = 7,
        levels = new object[]
        {
            new
            {
                id = "lvl_ground", name = "Erdgeschoss", kind = "floor", floor_id = "erdgeschoss", elevation = 0, height = 260,
                elements = new object[]
                {
                    new { id = "w_south", type = "wall", x1 = -200, y1 = 600, x2 = 800, y2 = 600, thickness = 30 },
                    new { id = "w_mid", type = "wall", x1 = 300, y1 = 0, x2 = 300, y2 = 600, thickness = 12 },
                    new { id = "d1", type = "door", wall = "w_mid", offset = 300, width = 100, kind = "swing", swing = 1, hinge = "start" },
                    new { id = "win1", type = "window", wall = "w_south", offset = 200, width = 120 },
                    new { id = "r_kitchen", type = "room", name = "Küche", area_id = "kueche", points = new[] { new[] { -200, 0 }, new[] { 300, 0 }, new[] { 300, 600 }, new[] { -200, 600 } } },
                    new { id = "r_living", type = "room", name = "Wohnzimmer", area_id = "wohnzimmer", points = new[] { new[] { 300, 0 }, new[] { 800, 0 }, new[] { 800, 600 }, new[] { 300, 600 } } },
                    new { id = "s1", type = "shape", kind = "stairs", name = "Treppe", points = new[] { new[] { 600, 100 }, new[] { 700, 100 }, new[] { 700, 400 }, new[] { 600, 400 } } },
                    new { id = "lamp", type = "device", x = 100, y = 100, entity = "light.kitchen" },
                    // An annex to the left, drawn later.
                    annex ? new { id = "w_annex", type = "wall", x1 = -350.0, y1 = 0.0, x2 = -350.0, y2 = 600.0, thickness = 20.0 } : (object)new { id = "t", type = "tree", x = 0.0, y = 0.0, r = 100.0 },
                },
            },
            new
            {
                id = "lvl_garage", name = "Garage", kind = "garage", floor_id = (string?)null, elevation = 0, height = 250,
                elements = new object[]
                {
                    new { id = "r_garage", type = "room", name = "Garage", area_id = "garage", points = new[] { new[] { 800, 0 }, new[] { 1300, 0 }, new[] { 1300, 600 }, new[] { 800, 600 } } },
                },
            },
            new
            {
                id = "lvl_upper", name = "Obergeschoss", kind = "floor", floor_id = "obergeschoss", elevation = 290, height = 250,
                elements = new object[]
                {
                    new { id = "r_bed", type = "room", name = "Schlafzimmer", area_id = "schlafzimmer", points = new[] { new[] { -200, 0 }, new[] { 800, 0 }, new[] { 800, 600 }, new[] { -200, 600 } } },
                    new { id = "o1", type = "shape", kind = "opening", points = new[] { new[] { 600, 100 }, new[] { 700, 100 }, new[] { 700, 400 }, new[] { 600, 400 } } },
                },
            },
            new { id = "lvl_attic", name = "Dachboden", kind = "attic", floor_id = (string?)null, elevation = 580, height = 200, elements = Array.Empty<object>() },
        },
    };

    private AppDbContext Db() => server.App.Services.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    [Fact]
    public async Task Layout_becomes_floors_rooms_walls_and_stairs()
    {
        // A floor drawn in BLE-Loc, linked to the same Home Assistant floor as Digital Twin's ground floor, with a node on it.
        string placed;
        using (var db = Db())
        {
            db.Floors.Add(new Floor
            {
                Id = "drawn_eg", Name = "EG (gezeichnet)", HaFloorId = "erdgeschoss",
                Rooms = [new Room { Id = "drawn_kueche", Name = "Küche", HaAreaId = "kueche", Polygon = [new(2, 1), new(4, 1), new(4, 3), new(2, 3)] }],
            });
            var node = await db.Nodes.OrderBy(n => n.Id).FirstAsync();
            node.FloorId = "drawn_eg";
            node.X = 3;
            node.Y = 2;
            placed = node.Id;
            await db.SaveChangesAsync();
        }

        var r = await server.Http.PutAsJsonAsync("/api/v1/twin", Layout());
        r.EnsureSuccessStatusCode();
        var status = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(status.GetProperty("active").GetBoolean());
        Assert.Equal(-300, status.GetProperty("origin").GetProperty("x").GetDouble());
        Assert.Equal(-100, status.GetProperty("origin").GetProperty("y").GetDouble());
        var maps = status.GetProperty("floors").EnumerateArray().ToDictionary(f => f.GetProperty("id").GetString()!, f => f.GetProperty("level_id").GetString()!);
        Assert.Equal(["lvl_ground", "lvl_upper"], maps.Keys.Order());

        using var check = Db();
        var floors = await check.Floors.Include(f => f.Rooms).Include(f => f.Walls).Include(f => f.Zones).OrderBy(f => f.Level).ToListAsync();
        Assert.Equal(["lvl_ground", "lvl_upper"], floors.Select(f => f.Id));
        var ground = floors[0];
        Assert.Equal(0, ground.Level);
        Assert.Equal("erdgeschoss", ground.HaFloorId);
        Assert.Equal(1, floors[1].Level);
        Assert.Equal(2.9, floors[1].Elevation, 3);

        // Garage rooms join the ground floor; coordinates are metres from the origin.
        Assert.Equal(["Garage", "Küche", "Wohnzimmer"], ground.Rooms.Select(x => x.Name).Order());
        var kitchen = ground.Rooms.Single(x => x.Name == "Küche");
        Assert.Equal("kueche", kitchen.HaAreaId);
        Assert.Equal(new Point2(1, 1), kitchen.Polygon[0]);

        // The door cuts a 1 m gap into the inner wall; the window is a weak segment of the outer wall.
        var inner = ground.Walls.Where(w => w.X1 == 6 && w.X2 == 6).OrderBy(w => w.Y1).ToList();
        Assert.Equal(2, inner.Count);
        Assert.Equal(3.5, inner[0].Y2, 3);
        Assert.Equal(4.5, inner[1].Y1, 3);
        Assert.All(inner, w => Assert.Equal(3, w.AttenuationDb));
        Assert.Contains(ground.Walls, w => w.AttenuationDb == 2);
        Assert.Contains(ground.Walls, w => w.AttenuationDb == 9);
        Assert.Single(ground.Zones);
        Assert.Single(floors[1].Zones);

        // The node sat in the middle of the drawn kitchen; it moves to the middle of Digital Twin's kitchen (same area).
        // Nodes of other floors had no matching room and wait to be placed.
        var moved = await check.Nodes.AsNoTracking().SingleAsync(n => n.Id == placed);
        Assert.Equal("lvl_ground", moved.FloorId);
        Assert.Equal(3.5, moved.X!.Value, 3);
        Assert.Equal(4, moved.Y!.Value, 3);
        Assert.False(await check.Nodes.AnyAsync(n => n.FloorId != null && n.FloorId != "lvl_ground" && n.FloorId != "lvl_upper"));

        // The site carries the drawing for the map.
        var site = await server.Http.GetFromJsonAsync<JsonElement>("/api/v1/site");
        var floor = site.GetProperty("floors").EnumerateArray().First(f => f.GetProperty("id").GetString() == "lvl_ground");
        Assert.Equal("twin", floor.GetProperty("source").GetString());
        var drawing = floor.GetProperty("drawing");
        Assert.Single(drawing.GetProperty("doors").EnumerateArray());
        Assert.Single(drawing.GetProperty("windows").EnumerateArray());
        Assert.Single(drawing.GetProperty("shapes").EnumerateArray());

        // An annex to the left moves the origin by 2 m; placed nodes keep their place in the house.
        var before = moved.X!.Value;
        (await server.Http.PutAsJsonAsync("/api/v1/twin", Layout(annex: true))).EnsureSuccessStatusCode();
        var after = (await Db().Nodes.AsNoTracking().SingleAsync(n => n.Id == placed)).X!.Value;
        Assert.Equal(before + 2, after, 3);
        var status2 = await server.Http.GetFromJsonAsync<JsonElement>("/api/v1/twin");
        Assert.Equal(-500, status2.GetProperty("origin").GetProperty("x").GetDouble());
    }

    [Fact]
    public async Task Release_hands_the_floors_back_to_the_editor()
    {
        (await server.Http.PutAsJsonAsync("/api/v1/twin", Layout())).EnsureSuccessStatusCode();
        var twin = server.App.Services.GetRequiredService<BleLoc.Server.Services.TwinService>();
        Assert.True(twin.Active);

        await server.Http.DeleteAsync("/api/v1/twin");
        Assert.False(twin.Active);
        var status = await server.Http.GetFromJsonAsync<JsonElement>("/api/v1/twin");
        Assert.False(status.GetProperty("active").GetBoolean());
        // The floors stay as they were imported.
        Assert.True(await Db().Floors.AnyAsync(f => f.Id == "lvl_ground"));
    }

    [Fact]
    public async Task Empty_layout_is_refused()
    {
        var r = await server.Http.PutAsJsonAsync("/api/v1/twin", new { revision = 1, levels = new[] { new { id = "lvl_x", name = "Leer", kind = "floor", elevation = 0, elements = Array.Empty<object>() } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
    }
}
