// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Data;
using BleLoc.Server.Engine;
using BleLoc.Server.Services;

namespace BleLoc.Tests;

public class AlgorithmTests
{
    [Fact]
    public void Path_loss_distance_and_rssi_are_inverse()
    {
        foreach (var d in new[] { 0.5, 1.0, 2.5, 7.0 })
        {
            var rssi = PathLoss.Rssi(d, -65, 2.7);
            Assert.Equal(d, PathLoss.Distance(rssi, -65, 2.7), 6);
        }
        Assert.Equal(-65, PathLoss.Rssi(1, -65, 2.7), 6);
    }

    [Fact]
    public void Kalman_filter_reduces_noise_and_follows_a_step()
    {
        var rng = new Random(3);
        var f = new KalmanRssiFilter();
        var errors = new List<double>();
        for (var i = 0; i < 200; i++)
        {
            var t = i * 0.1;
            var truth = t < 10 ? -70.0 : -60.0;
            f.Update(truth + Gaussian(rng) * 5, t);
            if (t is > 5 and < 10) errors.Add(Math.Abs(f.Value - truth));
        }
        Assert.True(errors.Average() < 2.5, $"mean filtered error {errors.Average():0.00} dB");
        Assert.InRange(f.Value, -63, -57);
    }

    [Fact]
    public void Kalman_filter_resets_after_a_gap()
    {
        var f = new KalmanRssiFilter();
        f.Update(-80, 0);
        f.Update(-80, 0.1);
        f.Update(-50, 30);
        Assert.Equal(-50, f.Value);
    }

    [Fact]
    public void Multilateration_recovers_exact_position()
    {
        var nodes = new[] { (0.0, 0.0), (10.0, 0.0), (0.0, 8.0), (10.0, 8.0) };
        var truth = (X: 3.2, Y: 5.1);
        var ranges = nodes.Select(n => new RangeObservation(n.Item1, n.Item2, 1.0,
            Math.Sqrt(Math.Pow(n.Item1 - truth.X, 2) + Math.Pow(n.Item2 - truth.Y, 2)), 0.5)).ToList();
        var r = Multilateration.Solve(ranges, 1.0);
        Assert.NotNull(r);
        Assert.Equal(truth.X, r.Value.X, 2);
        Assert.Equal(truth.Y, r.Value.Y, 2);
        Assert.Null(Multilateration.Solve(ranges.Take(2).ToList(), 1.0));
    }

    [Fact]
    public void Geometry_point_in_polygon_and_segments()
    {
        var square = new List<Point2> { new(0, 0), new(4, 0), new(4, 4), new(0, 4) };
        Assert.True(Geometry.Contains(square, 2, 2));
        Assert.False(Geometry.Contains(square, 5, 2));
        Assert.True(Geometry.SegmentsIntersect(0, 0, 4, 4, 0, 4, 4, 0));
        Assert.False(Geometry.SegmentsIntersect(0, 0, 1, 1, 2, 2, 3, 0));
        Assert.Equal(16, Geometry.PolygonArea(square), 6);
    }

    [Fact]
    public void Room_tracker_needs_share_and_hold_time()
    {
        var s = new EngineSettings { RoomSwitchShare = 0.6, RoomSwitchHoldSeconds = 0.5 };
        var tracker = new RoomTracker();
        PositionEstimate E(double a, double b) => new(0, 0, 0, 0, 0, [1], [a, b], 1 - a - b);

        Assert.True(tracker.Update(E(0.9, 0.1), s, 0));
        Assert.Equal(0, tracker.Current);

        // 55 % for the other room is not enough.
        Assert.False(tracker.Update(E(0.45, 0.55), s, 1));
        Assert.False(tracker.Update(E(0.45, 0.55), s, 3));
        Assert.Equal(0, tracker.Current);

        // 70 % has to hold for 0.5 s.
        Assert.False(tracker.Update(E(0.3, 0.7), s, 4));
        Assert.False(tracker.Update(E(0.3, 0.7), s, 4.3));
        Assert.True(tracker.Update(E(0.3, 0.7), s, 4.6));
        Assert.Equal(1, tracker.Current);

        // A short spike back does not flip the room.
        Assert.False(tracker.Update(E(0.8, 0.2), s, 5));
        Assert.False(tracker.Update(E(0.2, 0.8), s, 5.2));
        Assert.Equal(1, tracker.Current);
    }

    [Fact]
    public void Room_tracker_holds_a_narrow_lead_longer_than_a_clear_one()
    {
        // Defaults since 0.7.3, chosen after a phone near the Wohnen/Waschküche wall flipped
        // rooms ten times in seven minutes with 62–79 % for the wrong room.
        var s = new EngineSettings();
        var tracker = new RoomTracker();
        PositionEstimate E(double a, double b) => new(0, 0, 0, 0, 0, [1], [a, b], 1 - a - b);
        tracker.Update(E(0.9, 0.1), s, 0);

        // 65 % for the neighbour room never switches.
        for (var t = 1.0; t < 20; t += 0.5) Assert.False(tracker.Update(E(0.35, 0.65), s, t));

        // 75 % has to hold for the full 4 s.
        Assert.False(tracker.Update(E(0.25, 0.75), s, 20));
        Assert.False(tracker.Update(E(0.25, 0.75), s, 23.5));
        Assert.True(tracker.Update(E(0.25, 0.75), s, 24));
        Assert.Equal(1, tracker.Current);

        // Walking through a door: 90 % switches after half a second.
        Assert.False(tracker.Update(E(0.9, 0.1), s, 30));
        Assert.True(tracker.Update(E(0.9, 0.1), s, 30.5));
        Assert.Equal(0, tracker.Current);
    }

    [Fact]
    public void Old_default_room_switch_settings_move_to_the_new_defaults()
    {
        var legacy = new EngineSettings { RoomSwitchShare = 0.6, RoomSwitchHoldSeconds = 0.5, MaxSpeed = 2 };
        var migrated = SettingsService.Migrate(legacy);
        Assert.Equal(0.7, migrated.RoomSwitchShare);
        Assert.Equal(4, migrated.RoomSwitchHoldSeconds);
        Assert.Equal(2, migrated.MaxSpeed);

        // Values someone chose on purpose stay.
        var custom = SettingsService.Migrate(new EngineSettings { RoomSwitchShare = 0.65, RoomSwitchHoldSeconds = 2 });
        Assert.Equal(0.65, custom.RoomSwitchShare);
        Assert.Equal(2, custom.RoomSwitchHoldSeconds);
    }

    [Fact]
    public void Particle_filter_respects_walls_and_walkable_area()
    {
        var site = TestSite.Build(TestSite.TwoRooms());
        var floor = site.Floors[0];
        Assert.True(floor.CrossesWall(4, 1, 6, 1));
        Assert.False(floor.CrossesWall(4, 4, 6, 4));
        Assert.True(floor.Walkable[floor.Cell(2, 2)]);

        var demo = TestSite.Build(TestSite.Demo());
        var garden = demo.Floors.First(f => f.Id == "garten");
        Assert.False(garden.Walkable[garden.Cell(2, 2)]);
        Assert.True(garden.Walkable[garden.Cell(6, 15)]);
        Assert.Equal(ZoneKind.Passage, garden.ZoneAt(8.25, 10.0));
    }

    [Fact]
    public void Node_calibration_finds_receiver_offsets()
    {
        var scenario = TestSite.TwoRooms(noise: 2);
        scenario.Nodes[0].TrueRxOffset = 4;
        scenario.Nodes[3].TrueRxOffset = -3;
        var site = TestSite.Build(scenario);
        var world = new BleLoc.Simulation.SimulationWorld(scenario);
        var beacons = site.Nodes.ToDictionary(n => n.Id, n => (site.Settings.BeaconUuid, 1, Array.IndexOf(site.Nodes.ToArray(), n) + 1, -59));

        var pairs = new Dictionary<(string, string), List<double>>();
        for (var t = 0.5; t <= 120; t += 0.5)
            foreach (var a in world.AdvanceBeacons(t, beacons))
            {
                var tx = a.DeviceKey["node:".Length..];
                if (!pairs.TryGetValue((a.NodeId, tx), out var list)) pairs[(a.NodeId, tx)] = list = [];
                list.Add(a.Rssi);
            }

        var results = NodeCalibrator.Fit(site, pairs.ToDictionary(p => p.Key, p => p.Value.ToArray()));
        Assert.Equal(6, results.Count);
        var n1 = results.Single(r => r.NodeId == "000000000001");
        var n4 = results.Single(r => r.NodeId == "000000000004");
        var n2 = results.Single(r => r.NodeId == "000000000002");
        Assert.InRange(n1.RxOffset - n2.RxOffset, 2, 6);
        Assert.InRange(n4.RxOffset - n2.RxOffset, -5, -1);
        Assert.All(results, r => Assert.InRange(r.Absorption, 2.0, 3.5));
    }

    [Fact]
    public void History_keeps_one_sample_per_second_while_moving_and_one_per_half_minute_while_still()
    {
        var t0 = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        PositionSample At(double seconds, float x, string floor = "eg") => new() { DeviceId = "d", Time = t0.AddSeconds(seconds), FloorId = floor, X = x, Y = 0 };
        var last = At(0, 1);
        Assert.True(HistoryService.Worth(last, null));
        Assert.False(HistoryService.Worth(At(0.5, 3), last));
        Assert.True(HistoryService.Worth(At(1, 1.5f), last));
        Assert.False(HistoryService.Worth(At(10, 1.1f), last));
        Assert.True(HistoryService.Worth(At(10, 1.1f, "og"), last));
        Assert.True(HistoryService.Worth(At(30, 1), last));
    }

    private static double Gaussian(Random rng) => Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
}
