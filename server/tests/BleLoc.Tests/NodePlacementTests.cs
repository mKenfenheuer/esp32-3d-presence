// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Engine;

namespace BleLoc.Tests;

public class NodePlacementTests
{
    private static double Dist(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    /// <summary>Synthetic observations of a node at (x, y) on a floor, from the model the engine uses, with noise.</summary>
    private static List<PlacementAnchor> Observe(SiteModel site, int floorIndex, double x, double y, double rxOffset, double noise, int seed,
        bool beaconsBothWays = true, IEnumerable<(int Floor, double X, double Y)>? devices = null)
    {
        var rng = new Random(seed);
        double Noise() => noise * Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
        var s = site.Settings;
        var floor = site.Floors[floorIndex];
        var z = floor.Elevation + 1.2;
        double Loss(int fi, double ax, double ay) => fi == floorIndex
            ? floor.WallLoss(x, y, ax, ay)
            : s.FloorAttenuationDb * Math.Abs(floor.Level - site.Floors[fi].Level);
        double Dist(double ax, double ay, double az) => Math.Sqrt((x - ax) * (x - ax) + (y - ay) * (y - ay) + (z - az) * (z - az));

        var anchors = new List<PlacementAnchor>();
        foreach (var n in site.Nodes)
        {
            var d = Dist(n.X, n.Y, n.Z);
            var loss = Loss(n.FloorIndex, n.X, n.Y);
            if (d > 15 && n.FloorIndex == floorIndex) continue;
            var heard = s.BeaconTxRefRssi + rxOffset + PathLoss.Gain(d, s.DefaultAbsorption) - loss + Noise();
            if (heard > -100) anchors.Add(new(n.FloorIndex, n.X, n.Y, n.Z, s.BeaconTxRefRssi, s.DefaultAbsorption, heard, 4, true, "node"));
            if (!beaconsBothWays) continue;
            var heardBy = s.BeaconTxRefRssi + n.RxOffset + PathLoss.Gain(d, n.Absorption) - loss + Noise();
            if (heardBy > -100) anchors.Add(new(n.FloorIndex, n.X, n.Y, n.Z, s.BeaconTxRefRssi + n.RxOffset, n.Absorption, heardBy, 4, false, "node"));
        }
        foreach (var (fi, dx, dy) in devices ?? [])
        {
            var dz = site.Floors[fi].Elevation + s.CarryHeight;
            var gain = rxOffset + PathLoss.Gain(Dist(dx, dy, dz), s.DefaultAbsorption) - Loss(fi, dx, dy) + Noise() / 2;
            anchors.Add(new(fi, dx, dy, dz, 0, s.DefaultAbsorption, gain, 5, true, "device"));
        }
        return anchors;
    }

    [Fact]
    public void Node_beacons_place_a_new_node_in_the_right_room()
    {
        var site = TestSite.Build(TestSite.TwoRooms());
        var anchors = Observe(site, 0, 7.5, 3, rxOffset: 4, noise: 2, seed: 3);
        var est = NodeLocator.Locate(site, anchors, roomIndex: null);
        Assert.NotNull(est);
        Assert.True(est.FromRadio);
        Assert.Equal("ost", site.Rooms[est.RoomIndex].Id);
        Assert.True(Dist(est.X - 7.5, est.Y - 3) < 2, $"error {Dist(est.X - 7.5, est.Y - 3):0.0} m");
    }

    [Fact]
    public void A_listen_only_node_is_placed_from_located_devices()
    {
        // ESPHome nodes send no beacon: only what the node hears counts.
        var site = TestSite.Build(TestSite.TwoRooms());
        var walk = new List<(int, double, double)>();
        for (var x = 0.5; x < 10; x += 1) for (var y = 0.5; y < 8; y += 1.5) walk.Add((0, x, y));
        var anchors = Observe(site, 0, 2, 6, rxOffset: -3, noise: 3, seed: 5, beaconsBothWays: false, devices: walk);
        var est = NodeLocator.Locate(site, anchors, roomIndex: null);
        Assert.NotNull(est);
        Assert.Equal("west", site.Rooms[est.RoomIndex].Id);
        Assert.True(Dist(est.X - 2, est.Y - 6) < 2, $"error {Dist(est.X - 2, est.Y - 6):0.0} m");
        Assert.InRange(est.Accuracy, 0.5, 4);
    }

    [Fact]
    public void The_floor_comes_out_right_in_the_demo_house()
    {
        var site = TestSite.Build(TestSite.Demo());
        Assert.True(site.Floors.Count > 1);
        foreach (var target in site.Nodes.Take(6))
        {
            var others = site.Nodes.Where(n => n.Id != target.Id).ToList();
            var reduced = TestSite.Build(TestSite.Demo(), adjustNodes: nodes => nodes.RemoveAll(n => n.Id == target.Id));
            var anchors = Observe(reduced, target.FloorIndex, target.X, target.Y, rxOffset: 2, noise: 2, seed: target.Index);
            var est = NodeLocator.Locate(reduced, anchors, roomIndex: null);
            Assert.NotNull(est);
            Assert.Equal(target.FloorIndex, est.FloorIndex);
            Assert.True(Dist(est.X - target.X, est.Y - target.Y) < 3.5, $"{target.Name}: error {Dist(est.X - target.X, est.Y - target.Y):0.0} m");
            Assert.NotEmpty(others);
        }
    }

    [Fact]
    public void The_home_assistant_area_alone_gives_the_room_centre()
    {
        var site = TestSite.Build(TestSite.TwoRooms());
        var ost = site.Rooms.Single(r => r.Id == "ost");
        var est = NodeLocator.Locate(site, [], ost.Index);
        Assert.NotNull(est);
        Assert.False(est.FromRadio);
        Assert.Equal(ost.Index, est.RoomIndex);
        Assert.InRange(est.X, 7, 8);
        Assert.InRange(est.Y, 3.5, 4.5);
        Assert.Null(NodeLocator.Locate(site, [], null));
    }

    [Fact]
    public void The_area_pulls_an_ambiguous_estimate_into_its_room()
    {
        var site = TestSite.Build(TestSite.TwoRooms());
        // Near the door, with heavy noise: the area decides the side.
        var anchors = Observe(site, 0, 5.6, 4, rxOffset: 0, noise: 6, seed: 11);
        var ost = site.Rooms.Single(r => r.Id == "ost");
        var est = NodeLocator.Locate(site, anchors, ost.Index);
        Assert.NotNull(est);
        Assert.Equal(ost.Index, est.RoomIndex);
    }

    [Fact]
    public void An_uncalibrated_device_does_not_outweigh_the_node_beacons()
    {
        // The new node hangs in the west room. Two phones without calibrated reference level were
        // located in the east room: one reads 12 dB too strong, the other 4 dB too weak. A shared
        // receiver offset cannot explain both, and with the old fixed error of 3.5 dB per spot the
        // strong one pulled the suggestion 2.5 m towards the door.
        var site = TestSite.Build(TestSite.TwoRooms());
        var anchors = Observe(site, 0, 2, 6, rxOffset: 0, noise: 1, seed: 7, beaconsBothWays: false);
        var s = site.Settings;
        var strong = new List<(double X, double Y)>();
        for (var x = 6.0; x < 8; x += 1) for (var y = 2.5; y < 6; y += 1) strong.Add((x, y));
        var weak = new List<(double X, double Y)>();
        for (var x = 8.0; x < 10; x += 1) for (var y = 1.5; y < 7; y += 1.5) weak.Add((x, y));
        foreach (var (spots, bias) in new[] { (strong, 12.0), (weak, -4.0) })
        {
            var sigma = BleLoc.Server.Services.NodePlacementService.DeviceAnchorSigma(40, spots.Count, s.DeviceBiasSigmaDb);
            foreach (var (x, y) in spots)
            {
                var z = s.CarryHeight;
                var d = Math.Sqrt((x - 2) * (x - 2) + (y - 6) * (y - 6) + (z - 1.2) * (z - 1.2));
                var gain = PathLoss.Gain(d, s.DefaultAbsorption) - site.Floors[0].WallLoss(2, 6, x, y) + bias;
                anchors.Add(new(0, x, y, z, 0, s.DefaultAbsorption, gain, sigma, true, "device"));
            }
        }
        var est = NodeLocator.Locate(site, anchors, roomIndex: null);
        Assert.NotNull(est);
        Assert.Equal("west", site.Rooms[est.RoomIndex].Id);
        Assert.True(Dist(est.X - 2, est.Y - 6) < 1.5, $"error {Dist(est.X - 2, est.Y - 6):0.0} m");
    }
}
