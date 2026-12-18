// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol;
using BleLoc.Server.Data;

namespace BleLoc.Server.Engine;

/// <summary>Tunable values of the localisation engine. Stored as settings, see SettingsService.</summary>
public sealed record EngineSettings
{
    public double DefaultRefRssi { get; init; } = -65;
    public double DefaultAbsorption { get; init; } = 2.7;
    public double BeaconTxRefRssi { get; init; } = -59;
    public double FloorAttenuationDb { get; init; } = 15;
    public double CarryHeight { get; init; } = 1.0;
    public double MaxSpeed { get; init; } = 1.5;
    public int ParticleCount { get; init; } = 600;
    public double RoomSwitchShare { get; init; } = DefaultRoomSwitchShare;
    public const double DefaultRoomSwitchShare = 0.7;
    /// <summary>Default before 0.7.3; stored settings that still carry it move to the new default.</summary>
    public const double LegacyRoomSwitchShare = 0.6;
    public double RoomSwitchHoldSeconds { get; init; } = DefaultRoomSwitchHoldSeconds;
    public const double DefaultRoomSwitchHoldSeconds = 4;
    /// <summary>Default before 0.7.3; stored settings that still carry it move to the new default.</summary>
    public const double LegacyRoomSwitchHoldSeconds = 0.5;
    /// <summary>A room this clearly ahead switches after ClearRoomSwitchHoldSeconds instead of the full hold time.</summary>
    public double RoomSwitchClearShare { get; init; } = 0.85;
    public const double ClearRoomSwitchHoldSeconds = 0.5;
    public double AwayTimeoutSeconds { get; init; } = 120;
    public double MeasurementMaxAgeSeconds { get; init; } = 6;
    public double ModelSigmaDb { get; init; } = 5;
    public double LikelihoodTempering { get; init; } = 0.35;
    /// <summary>Prior of the unknown transmit offset of uncalibrated devices, in dB.</summary>
    public double DeviceBiasSigmaDb { get; init; } = 6;
    /// <summary>Remaining offset uncertainty after the 1 m reference calibration, in dB.</summary>
    public double CalibratedBiasSigmaDb { get; init; } = 2;
    public Guid BeaconUuid { get; init; } = Guid.Parse("b1e10c00-0000-4000-8000-000000000001");
    /// <summary>A foreign tracker away from its owner raises an alert after this many minutes in the house; 0 = never.</summary>
    public double TrackerAlertMinutes { get; init; } = 30;
}

public sealed class RoomModel(int index, Room room, int floorIndex)
{
    public int Index { get; } = index;
    public string Id { get; } = room.Id;
    public string Name { get; } = room.Name;
    public string? HaAreaId { get; } = room.HaAreaId;
    public int FloorIndex { get; } = floorIndex;
    public IReadOnlyList<Point2> Polygon { get; } = room.Polygon;
}

public sealed record WallModel(double X1, double Y1, double X2, double Y2, double AttenuationDb);

public sealed class FloorModel
{
    public const double CellSize = 0.5;

    public required int Index { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required int Level { get; init; }
    public required double Elevation { get; init; }
    public required double Width { get; init; }
    public required double Depth { get; init; }
    public string? HaFloorId { get; init; }
    public required IReadOnlyList<WallModel> Walls { get; init; }
    public required IReadOnlyList<RoomModel> Rooms { get; init; }
    public required IReadOnlyList<(ZoneKind Kind, IReadOnlyList<Point2> Polygon)> Zones { get; init; }

    public int Cols => (int)Math.Ceiling(Width / CellSize);
    public int Rows => (int)Math.Ceiling(Depth / CellSize);
    public int CellCount => Cols * Rows;

    /// <summary>Room index per cell (global room index), -1 outside every room.</summary>
    public int[] CellRoom { get; set; } = [];

    /// <summary>
    /// Cells a device can be in: inside a room or a connecting zone. A floor without rooms
    /// is walkable everywhere. Keeps particles out of walls and outside space.
    /// </summary>
    public bool[] Walkable { get; set; } = [];

    public int Cell(double x, double y)
    {
        var c = Math.Clamp((int)(x / CellSize), 0, Cols - 1);
        var r = Math.Clamp((int)(y / CellSize), 0, Rows - 1);
        return r * Cols + c;
    }

    public (double X, double Y) CellCenter(int cell) => ((cell % Cols + 0.5) * CellSize, (cell / Cols + 0.5) * CellSize);

    public bool CrossesWall(double x1, double y1, double x2, double y2)
    {
        foreach (var w in Walls)
            if (Geometry.SegmentsIntersect(x1, y1, x2, y2, w.X1, w.Y1, w.X2, w.Y2)) return true;
        return false;
    }

    public double WallLoss(double x1, double y1, double x2, double y2)
    {
        double loss = 0;
        foreach (var w in Walls)
            if (Geometry.SegmentsIntersect(x1, y1, x2, y2, w.X1, w.Y1, w.X2, w.Y2)) loss += w.AttenuationDb;
        return loss;
    }

    public ZoneKind? ZoneAt(double x, double y)
    {
        foreach (var (kind, polygon) in Zones)
            if (Geometry.Contains(polygon, x, y)) return kind;
        return null;
    }
}

public sealed class NodeModel
{
    public required int Index { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required int FloorIndex { get; init; }
    public required double X { get; init; }
    public required double Y { get; init; }
    /// <summary>Absolute height (floor elevation + mounting height).</summary>
    public required double Z { get; init; }
    public required double RxOffset { get; init; }
    public required double Absorption { get; init; }
    public required string BeaconDeviceId { get; init; }
}

public sealed record DeviceModel(string Id, string Name, DeviceKind Kind, string? Person, string Icon, string Identifier, double? RefRssi, bool HistoryEnabled);

/// <summary>
/// Expected signal per node and floor cell, relative to the reference RSSI of the device:
/// expected_rssi = device_ref + Gain[cell]. Gain comes from the radio map where surveyed
/// and from the path loss model with wall attenuation elsewhere.
/// </summary>
public sealed class SignalGrid(int cells)
{
    public float[] Gain { get; } = new float[cells];
    public float[] Sigma { get; } = new float[cells];
    public bool[] FromMap { get; } = new bool[cells];
}

/// <summary>Immutable view of the site, rebuilt whenever floors, rooms, nodes or devices change.</summary>
public sealed class SiteModel
{
    public required EngineSettings Settings { get; init; }
    public required IReadOnlyList<FloorModel> Floors { get; init; }
    public required IReadOnlyList<RoomModel> Rooms { get; init; }
    /// <summary>Placed nodes only (with floor and position).</summary>
    public required IReadOnlyList<NodeModel> Nodes { get; init; }
    public required IReadOnlyDictionary<string, NodeModel> NodesById { get; init; }
    public required IReadOnlyDictionary<string, string> BeaconToNode { get; init; }
    public required IReadOnlyDictionary<string, DeviceModel> DevicesByIdentifier { get; init; }
    public required IReadOnlyDictionary<string, DeviceModel> DevicesById { get; init; }
    /// <summary>[node index][floor index] → grid.</summary>
    public required SignalGrid[][] Grids { get; init; }
    public bool HasRadioMap { get; init; }

    public double RefRssiFor(DeviceModel device, int? advertisedMeasuredPower)
        => device.RefRssi ?? (device.Identifier.StartsWith(DeviceIds.IBeacon, StringComparison.Ordinal) && advertisedMeasuredPower is < 0 and > -100
            ? advertisedMeasuredPower.Value
            : Settings.DefaultRefRssi);

    public static SiteModel Build(
        EngineSettings settings,
        IEnumerable<Floor> floors,
        IEnumerable<Node> nodes,
        IEnumerable<TrackedDevice> devices,
        IEnumerable<FingerprintSample> fingerprints)
    {
        var floorList = new List<FloorModel>();
        var roomList = new List<RoomModel>();
        foreach (var f in floors.OrderBy(f => f.Level).ThenBy(f => f.SortOrder).ThenBy(f => f.Name))
        {
            var index = floorList.Count;
            var rooms = new List<RoomModel>();
            foreach (var r in f.Rooms.Where(r => r.Polygon.Count >= 3).OrderBy(r => Geometry.PolygonArea(r.Polygon)))
            {
                var rm = new RoomModel(roomList.Count, r, index);
                roomList.Add(rm);
                rooms.Add(rm);
            }

            var width = f.PlanImage is not null && f.PlanWidthPx > 0 && f.PixelsPerMetre > 0 ? f.PlanWidthPx / f.PixelsPerMetre : f.WidthM;
            var depth = f.PlanImage is not null && f.PlanHeightPx > 0 && f.PixelsPerMetre > 0 ? f.PlanHeightPx / f.PixelsPerMetre : f.DepthM;
            var fm = new FloorModel
            {
                Index = index,
                Id = f.Id,
                Name = f.Name,
                Level = f.Level,
                Elevation = f.Elevation,
                Width = Math.Max(1, width),
                Depth = Math.Max(1, depth),
                HaFloorId = f.HaFloorId,
                Walls = f.Walls.Select(w => new WallModel(w.X1, w.Y1, w.X2, w.Y2, w.AttenuationDb)).ToList(),
                Rooms = rooms,
                Zones = f.Zones.Where(z => z.Polygon.Count >= 3).Select(z => (z.Kind, (IReadOnlyList<Point2>)z.Polygon)).ToList(),
            };

            // Smallest room wins where rooms overlap (rooms are ordered by area).
            var cellRoom = new int[fm.CellCount];
            for (var c = 0; c < cellRoom.Length; c++)
            {
                var (x, y) = fm.CellCenter(c);
                cellRoom[c] = -1;
                foreach (var rm in rooms)
                    if (Geometry.Contains(rm.Polygon, x, y)) { cellRoom[c] = rm.Index; break; }
            }
            fm.CellRoom = cellRoom;
            var walkable = new bool[fm.CellCount];
            for (var c = 0; c < walkable.Length; c++)
            {
                var (x, y) = fm.CellCenter(c);
                walkable[c] = rooms.Count == 0 || cellRoom[c] >= 0 || fm.ZoneAt(x, y) is not null;
            }
            fm.Walkable = walkable;
            floorList.Add(fm);
        }

        var floorIndex = floorList.ToDictionary(f => f.Id, f => f.Index);
        var nodeList = new List<NodeModel>();
        var beaconToNode = new Dictionary<string, string>();
        foreach (var n in nodes.Where(n => n.Enabled).OrderBy(n => n.Id))
        {
            var beaconId = DeviceIds.ForIBeacon(settings.BeaconUuid, n.BeaconMajor, n.BeaconMinor);
            beaconToNode[beaconId] = n.Id;
            if (n.FloorId is null || n.X is null || n.Y is null || !floorIndex.TryGetValue(n.FloorId, out var fi)) continue;
            nodeList.Add(new NodeModel
            {
                Index = nodeList.Count,
                Id = n.Id,
                Name = string.IsNullOrEmpty(n.Name) ? n.Id : n.Name,
                FloorIndex = fi,
                X = n.X.Value,
                Y = n.Y.Value,
                Z = floorList[fi].Elevation + n.Z,
                RxOffset = n.RxOffset,
                Absorption = n.Absorption > 0 ? n.Absorption : settings.DefaultAbsorption,
                BeaconDeviceId = beaconId,
            });
        }

        var deviceModels = devices.Where(d => d.Enabled)
            .Select(d => new DeviceModel(d.Id, d.Name, d.Kind, d.Person, d.Icon, d.Identifier, d.RefRssi, d.HistoryEnabled))
            .ToList();

        var samples = fingerprints.ToList();
        var grids = new SignalGrid[nodeList.Count][];
        foreach (var node in nodeList)
        {
            grids[node.Index] = new SignalGrid[floorList.Count];
            foreach (var floor in floorList)
            {
                var floorSamples = samples.Where(s => s.FloorId == floor.Id && s.NodeId == node.Id).ToList();
                grids[node.Index][floor.Index] = BuildGrid(settings, floorList, node, floor, floorSamples);
            }
        }

        return new SiteModel
        {
            Settings = settings,
            Floors = floorList,
            Rooms = roomList,
            Nodes = nodeList,
            NodesById = nodeList.ToDictionary(n => n.Id),
            BeaconToNode = beaconToNode,
            DevicesByIdentifier = deviceModels.ToDictionary(d => d.Identifier),
            DevicesById = deviceModels.ToDictionary(d => d.Id),
            Grids = grids,
            HasRadioMap = samples.Count > 0,
        };
    }

    private const double MapFullWeightDistance = 1.0;
    private const double MapZeroWeightDistance = 2.5;

    private static SignalGrid BuildGrid(EngineSettings settings, List<FloorModel> floors, NodeModel node, FloorModel floor, List<FingerprintSample> samples)
    {
        var grid = new SignalGrid(floor.CellCount);
        var nodeFloor = floors[node.FloorIndex];
        var z = floor.Elevation + settings.CarryHeight;
        var levelDiff = Math.Abs(floor.Level - nodeFloor.Level);

        for (var c = 0; c < floor.CellCount; c++)
        {
            var (x, y) = floor.CellCenter(c);
            var dx = x - node.X;
            var dy = y - node.Y;
            var dz = z - node.Z;
            var d = Math.Sqrt(dx * dx + dy * dy + dz * dz);

            double loss;
            if (floor.Index == node.FloorIndex) loss = floor.WallLoss(node.X, node.Y, x, y);
            else if (levelDiff == 0) loss = nodeFloor.WallLoss(node.X, node.Y, x, y) + floor.WallLoss(node.X, node.Y, x, y);
            else loss = settings.FloorAttenuationDb * levelDiff;

            var modelGain = node.RxOffset + PathLoss.Gain(d, node.Absorption) - loss;
            var modelSigma = settings.ModelSigmaDb + Math.Min(4, d * 0.25);

            if (samples.Count == 0)
            {
                grid.Gain[c] = (float)modelGain;
                grid.Sigma[c] = (float)modelSigma;
                continue;
            }

            // Inverse distance weighting over nearby survey points.
            double wsum = 0, gsum = 0, ssum = 0, nearest = double.MaxValue;
            foreach (var s in samples)
            {
                var sd = Math.Sqrt((s.X - x) * (s.X - x) + (s.Y - y) * (s.Y - y));
                nearest = Math.Min(nearest, sd);
                if (sd > MapZeroWeightDistance) continue;
                var w = 1.0 / (sd * sd + 0.25);
                wsum += w;
                gsum += w * (s.MeanRssi - s.DeviceRefRssi);
                ssum += w * s.StdDev;
            }

            if (wsum == 0)
            {
                grid.Gain[c] = (float)modelGain;
                grid.Sigma[c] = (float)modelSigma;
                continue;
            }

            var mapGain = gsum / wsum;
            var mapSigma = Math.Max(2.5, ssum / wsum) + nearest * 1.5;
            var blend = Math.Clamp((MapZeroWeightDistance - nearest) / (MapZeroWeightDistance - MapFullWeightDistance), 0, 1);
            grid.Gain[c] = (float)(blend * mapGain + (1 - blend) * modelGain);
            grid.Sigma[c] = (float)(blend * mapSigma + (1 - blend) * modelSigma);
            grid.FromMap[c] = blend > 0.5;
        }
        return grid;
    }
}
