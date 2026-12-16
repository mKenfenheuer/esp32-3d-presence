// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Data;
using BleLoc.Server.Engine;
using BleLoc.Server.Services;
using BleLoc.Simulation;

namespace BleLoc.Tests;

internal static class TestSite
{
    public static string ScenarioPath
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (dir is not null && !File.Exists(Path.Combine(dir, "scenarios", "demo-house.json"))) dir = Path.GetDirectoryName(dir);
            return Path.Combine(dir ?? throw new FileNotFoundException("scenarios/demo-house.json"), "scenarios", "demo-house.json");
        }
    }

    public static Scenario Demo() => Scenario.Load(ScenarioPath);

    public static SiteModel Build(Scenario scenario, EngineSettings? settings = null, IEnumerable<FingerprintSample>? fingerprints = null,
        Action<List<Node>>? adjustNodes = null)
    {
        var (floors, nodes, devices) = ScenarioImporter.ToEntities(scenario);
        adjustNodes?.Invoke(nodes);
        return SiteModel.Build(settings ?? new EngineSettings(), floors, nodes, devices, fingerprints ?? []);
    }

    /// <summary>Simple one-floor site: 10 × 8 m, two rooms split at x = 5 with a door, four corner nodes.</summary>
    public static Scenario TwoRooms(double noise = 3, int seed = 1)
    {
        string Key(int i) => new string((char)('0' + i), 64);
        return new Scenario
        {
            Floors =
            [
                new ScenarioFloor
                {
                    Id = "eg", Name = "EG", Width = 10, Depth = 8,
                    Rooms =
                    [
                        new ScenarioRoom { Id = "west", Name = "West", Polygon = [[0, 0], [5, 0], [5, 8], [0, 8]] },
                        new ScenarioRoom { Id = "ost", Name = "Ost", Polygon = [[5, 0], [10, 0], [10, 8], [5, 8]] },
                    ],
                    Walls = [new ScenarioWall { X1 = 5, Y1 = 0, X2 = 5, Y2 = 3.5 }, new ScenarioWall { X1 = 5, Y1 = 4.5, X2 = 5, Y2 = 8 }],
                },
            ],
            Nodes =
            [
                new ScenarioNode { Id = "000000000001", Name = "NW", Floor = "eg", X = 0.2, Y = 0.2, Key = Key(1) },
                new ScenarioNode { Id = "000000000002", Name = "SW", Floor = "eg", X = 0.2, Y = 7.8, Key = Key(2) },
                new ScenarioNode { Id = "000000000003", Name = "NO", Floor = "eg", X = 9.8, Y = 0.2, Key = Key(3) },
                new ScenarioNode { Id = "000000000004", Name = "SO", Floor = "eg", X = 9.8, Y = 7.8, Key = Key(4) },
                new ScenarioNode { Id = "000000000005", Name = "W", Floor = "eg", X = 4.8, Y = 0.2, Key = Key(5) },
                new ScenarioNode { Id = "000000000006", Name = "O", Floor = "eg", X = 5.2, Y = 7.8, Key = Key(6) },
            ],
            Devices =
            [
                new ScenarioDevice
                {
                    Id = "tag", Name = "Tag", Kind = "item", Type = "mac", Secret = "c00000000001", TxRefRssi = -65, AdvertIntervalMs = 100,
                    Speed = 0.8, Path = [new() { Floor = "eg", X = 2, Y = 2, Pause = 20 }, new() { Floor = "eg", X = 4.5, Y = 4 }, new() { Floor = "eg", X = 5.5, Y = 4 }, new() { Floor = "eg", X = 8, Y = 6, Pause = 20 }, new() { Floor = "eg", X = 5.5, Y = 4 }, new() { Floor = "eg", X = 4.5, Y = 4 }],
                },
            ],
            Radio = new ScenarioRadio { NoiseSigmaDb = noise, Seed = seed, DropRate = 0.05 },
        };
    }
}
