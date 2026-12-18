// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol;
using BleLoc.Server.Data;
using BleLoc.Server.Engine;
using BleLoc.Server.Services;
using BleLoc.Simulation;

namespace BleLoc.Tests;

public sealed record AccuracyResult(
    int Samples,
    double MedianError,
    double P90Error,
    double FloorAccuracy,
    double RoomAccuracy,
    double MedianLatency,
    double P95Latency,
    int RoomChanges = 0,
    int TrueRoomChanges = 0)
{
    public override string ToString() =>
        $"n={Samples} median={MedianError:0.00} m p90={P90Error:0.00} m floor={FloorAccuracy:P1} room={(double.IsNaN(RoomAccuracy) ? "n/a" : RoomAccuracy.ToString("P1"))} latency median={MedianLatency * 1000:0} ms p95={P95Latency * 1000:0} ms room changes={RoomChanges} (true {TrueRoomChanges})";
}

/// <summary>
/// Runs a scenario faster than real time directly against the LocalizationCore and compares
/// the estimates with the ground truth of the simulator.
/// </summary>
public static class AccuracyHarness
{
    public const double Tick = 0.05;

    public static AccuracyResult Run(Scenario scenario, SiteModel site, double duration, string? onlyDevice = null, double warmup = 10, int seed = 7)
    {
        var world = new SimulationWorld(scenario);
        var core = new LocalizationCore(site, seed);
        var irks = scenario.Devices.Where(d => d.Type == "irk" && d.Register)
            .Select(d => (ScenarioImporter.IrkId(Hex.Parse(d.Secret)), Hex.Parse(d.Secret))).ToList();
        var deviceById = scenario.Devices.ToDictionary(d => d.Id);

        var errors = new List<double>();
        var latencies = new List<double>();
        int floorHits = 0, floorTotal = 0, roomHits = 0, roomTotal = 0, roomChanges = 0, trueRoomChanges = 0;
        var lastRoom = new Dictionary<string, string?>();
        var lastTrueRoom = new Dictionary<string, string?>();
        var nextTick = 0.0;

        for (var t = Tick; t <= duration; t += Tick)
        {
            var batch = new List<MeasurementEvent>();
            foreach (var a in world.AdvanceTo(t))
            {
                var m = AdvertDecoder.Decode(a.Address, a.RandomAddress, a.ManufacturerData, (int)a.Rssi, a.TxPower, irks, false);
                if (m is null) continue;
                batch.Add(new MeasurementEvent(NodeId.Parse(a.NodeId).ToString(), m.DeviceId, m.Rssi, m.HasTxPower ? m.TxPower : null, a.Time, t,
                    m.Address.Length == 6 ? m.Address.ToByteArray() : null, m.FindmyStatus));
            }

            var estimates = core.Process(batch, t).ToList();
            if (t >= nextTick)
            {
                nextTick = t + 0.5;
                estimates.AddRange(core.Tick(t));
            }

            if (t < warmup) continue;
            foreach (var e in estimates)
            {
                if (onlyDevice is not null && e.DeviceId != onlyDevice) continue;
                if (!deviceById.ContainsKey(e.DeviceId) || e.X is null) continue;
                if (e.LatencySeconds is { } l) latencies.Add(l);
                var truth = world.PositionOf(e.DeviceId, t);
                floorTotal++;
                if (truth.Floor == e.FloorId)
                {
                    floorHits++;
                    errors.Add(Math.Sqrt(Math.Pow(truth.X - e.X.Value, 2) + Math.Pow(truth.Y - e.Y!.Value, 2)));
                }
                var trueRoom = RoomAt(scenario, truth);
                if (lastRoom.TryGetValue(e.DeviceId, out var before) && before != e.RoomId) roomChanges++;
                lastRoom[e.DeviceId] = e.RoomId;
                if (lastTrueRoom.TryGetValue(e.DeviceId, out var trueBefore) && trueBefore != trueRoom) trueRoomChanges++;
                lastTrueRoom[e.DeviceId] = trueRoom;
                if (trueRoom is not null && !NearRoomBorder(scenario, truth, 0.75))
                {
                    roomTotal++;
                    if (trueRoom == e.RoomId) roomHits++;
                }
            }
        }

        errors.Sort();
        latencies.Sort();
        return new AccuracyResult(
            errors.Count,
            CalibrationService.Percentile(errors, 0.5),
            CalibrationService.Percentile(errors, 0.9),
            floorTotal == 0 ? 0 : (double)floorHits / floorTotal,
            roomTotal == 0 ? double.NaN : (double)roomHits / roomTotal,
            CalibrationService.Percentile(latencies, 0.5),
            CalibrationService.Percentile(latencies, 0.95),
            roomChanges,
            trueRoomChanges);
    }

    public static string? RoomAt(Scenario scenario, TruePosition p)
    {
        var floor = scenario.Floors.FirstOrDefault(f => f.Id == p.Floor);
        return floor?.Rooms
            .Select(r => (r, poly: r.Polygon.Select(q => new Point2(q[0], q[1])).ToList()))
            .OrderBy(x => Geometry.PolygonArea(x.poly))
            .FirstOrDefault(x => Geometry.Contains(x.poly, p.X, p.Y)).r?.Id;
    }

    /// <summary>Positions close to a room border are ambiguous even for a perfect system; tests skip them.</summary>
    private static bool NearRoomBorder(Scenario scenario, TruePosition p, double margin)
    {
        var room = RoomAt(scenario, p);
        foreach (var (dx, dy) in new[] { (margin, 0.0), (-margin, 0.0), (0.0, margin), (0.0, -margin) })
            if (RoomAt(scenario, p with { X = p.X + dx, Y = p.Y + dy }) != room) return true;
        return false;
    }

    /// <summary>Simulates the radio map survey: a reference tag stands still at grid points for 10 s each.</summary>
    public static List<FingerprintSample> Survey(Scenario scenario, double spacing = 1.0, double seconds = 10, double refRssi = -65)
    {
        var samples = new List<FingerprintSample>();
        foreach (var floor in scenario.Floors)
        {
            var points = new List<(double X, double Y)>();
            for (var x = spacing / 2; x < floor.Width; x += spacing)
                for (var y = spacing / 2; y < floor.Depth; y += spacing)
                    if (RoomAt(scenario, new TruePosition(floor.Id, x, y)) is not null) points.Add((x, y));

            foreach (var (x, y) in points)
            {
                var probe = new Scenario
                {
                    Floors = scenario.Floors,
                    Nodes = scenario.Nodes,
                    Radio = new ScenarioRadio
                    {
                        Exponent = scenario.Radio.Exponent, NoiseSigmaDb = scenario.Radio.NoiseSigmaDb, FloorAttenuationDb = scenario.Radio.FloorAttenuationDb,
                        DropRate = scenario.Radio.DropRate, MinRssi = scenario.Radio.MinRssi, CarryHeight = scenario.Radio.CarryHeight,
                        Seed = HashCode.Combine(floor.Id, x, y),
                    },
                    Devices = [new ScenarioDevice { Id = "survey", Type = "mac", Secret = "c0ffee000001", TxRefRssi = refRssi, AdvertIntervalMs = 100, Path = [new() { Floor = floor.Id, X = x, Y = y }] }],
                };
                var world = new SimulationWorld(probe);
                foreach (var group in world.AdvanceTo(seconds).GroupBy(a => a.NodeId))
                {
                    var values = group.Select(a => a.Rssi).ToList();
                    if (values.Count < 5) continue;
                    var mean = values.Average();
                    samples.Add(new FingerprintSample
                    {
                        FloorId = floor.Id, X = x, Y = y, NodeId = NodeId.Parse(group.Key).ToString(),
                        MeanRssi = mean, StdDev = Math.Sqrt(values.Average(v => (v - mean) * (v - mean))), Count = values.Count, DeviceRefRssi = refRssi,
                    });
                }
            }
        }
        return samples;
    }
}
