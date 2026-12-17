// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol;

namespace BleLoc.Simulation;

/// <summary>One advertisement as one node receives it.</summary>
public sealed record SimulatedAdvert(
    double Time,
    string NodeId,
    string DeviceKey,
    byte[] Address,
    bool RandomAddress,
    double Rssi,
    int? TxPower,
    byte[]? ManufacturerData,
    string TrueFloor,
    double TrueX,
    double TrueY,
    byte[]? ServiceData = null);

/// <summary>Ground truth of one device at a time.</summary>
public readonly record struct TruePosition(string Floor, double X, double Y);

/// <summary>
/// Moves the virtual devices and produces received advertisements with a log-distance
/// path loss, wall and floor attenuation, receiver offset, Gaussian noise and random loss.
/// </summary>
public sealed class SimulationWorld
{
    private readonly Scenario _scenario;
    private readonly Random _rng;
    private readonly Dictionary<string, ScenarioFloor> _floors;
    private readonly List<DeviceState> _devices;
    private readonly HashSet<string> _failedNodes = [];

    public SimulationWorld(Scenario scenario)
    {
        _scenario = scenario;
        _rng = new Random(scenario.Radio.Seed);
        _floors = scenario.Floors.ToDictionary(f => f.Id);
        _devices = scenario.Devices.Select(d => new DeviceState(d, _rng)).ToList();
    }

    public double Time { get; private set; }
    public Scenario Scenario => _scenario;

    /// <summary>Overrides the path of a device, e.g. when a UI test moves it.</summary>
    public void Teleport(string deviceId, string floor, double x, double y)
    {
        var d = _devices.First(d => d.Config.Id == deviceId);
        d.Override = new TruePosition(floor, x, y);
    }

    public void ReleaseOverride(string deviceId) => _devices.First(d => d.Config.Id == deviceId).Override = null;

    public void FailNode(string nodeId) => _failedNodes.Add(nodeId);

    public void RestoreNode(string nodeId) => _failedNodes.Remove(nodeId);

    public bool IsNodeFailed(string nodeId, double time)
        => _failedNodes.Contains(nodeId) || _scenario.Nodes.Any(n => n.Id == nodeId && n.FailAt is not null && time >= n.FailAt);

    public TruePosition PositionOf(string deviceId, double time) => _devices.First(d => d.Config.Id == deviceId).PositionAt(time);

    /// <summary>Address the device currently advertises (rotates for IRK and Find My devices).</summary>
    public byte[] AddressOf(string deviceId, double time) => _devices.First(d => d.Config.Id == deviceId).AddressAt(time);

    /// <summary>Advances the world to the given time and returns all received advertisements.</summary>
    public List<SimulatedAdvert> AdvanceTo(double time)
    {
        var result = new List<SimulatedAdvert>();
        foreach (var d in _devices)
        {
            while (d.NextAdvert <= time)
            {
                var t = d.NextAdvert;
                d.NextAdvert += d.Config.AdvertIntervalMs / 1000.0 * (0.9 + _rng.NextDouble() * 0.2);
                var pos = d.PositionAt(t);
                if (!_floors.TryGetValue(pos.Floor, out var floor)) continue;
                var address = d.AddressAt(t);
                foreach (var node in _scenario.Nodes)
                {
                    if (IsNodeFailed(node.Id, t)) continue;
                    if (_rng.NextDouble() < _scenario.Radio.DropRate) continue;
                    var rssi = Rssi(d.Config, floor, pos.X, pos.Y, node);
                    if (rssi < _scenario.Radio.MinRssi) continue;
                    result.Add(new SimulatedAdvert(t, node.Id, d.Config.Id, address, d.RandomAddress, Math.Round(rssi),
                        d.TxPower, d.ManufacturerData(t), pos.Floor, pos.X, pos.Y, d.ServiceData()));
                }
            }
        }
        Time = time;
        result.Sort((a, b) => a.Time.CompareTo(b.Time));
        return result;
    }

    private readonly Dictionary<string, double> _nextBeacon = [];

    /// <summary>
    /// Own iBeacons of the nodes (node-to-node calibration). The caller passes the beacon
    /// identity each node received in its CONFIG; nodes without one stay silent.
    /// </summary>
    public List<SimulatedAdvert> AdvanceBeacons(double time, IReadOnlyDictionary<string, (Guid Uuid, int Major, int Minor, int TxRef)> beacons, double intervalSeconds = 1.0)
    {
        var result = new List<SimulatedAdvert>();
        foreach (var tx in _scenario.Nodes)
        {
            if (!beacons.TryGetValue(tx.Id, out var b) || IsNodeFailed(tx.Id, time)) continue;
            if (!_nextBeacon.TryGetValue(tx.Id, out var next)) next = _rng.NextDouble() * intervalSeconds;
            if (next > time) { _nextBeacon[tx.Id] = next; continue; }
            _nextBeacon[tx.Id] = next + intervalSeconds;

            var data = new byte[25];
            data[0] = 0x4C; data[2] = 0x02; data[3] = 0x15;
            b.Uuid.ToByteArray(bigEndian: true).CopyTo(data, 4);
            data[20] = (byte)(b.Major >> 8); data[21] = (byte)b.Major;
            data[22] = (byte)(b.Minor >> 8); data[23] = (byte)b.Minor;
            data[24] = unchecked((byte)(sbyte)b.TxRef);
            var address = new byte[6];
            NodeIdBytes(tx.Id).CopyTo(address, 0);
            address[0] |= 0xC0;
            var txFloor = _floors[tx.Floor];
            var beaconDevice = new ScenarioDevice { TxRefRssi = b.TxRef };
            foreach (var rx in _scenario.Nodes)
            {
                if (rx.Id == tx.Id || IsNodeFailed(rx.Id, time) || _rng.NextDouble() < _scenario.Radio.DropRate) continue;
                // The transmitting node sits at its mounting height, not at carry height.
                var rssi = Rssi(beaconDevice, txFloor, tx.X, tx.Y, rx, tx.Z - _scenario.Radio.CarryHeight);
                if (rssi < _scenario.Radio.MinRssi) continue;
                result.Add(new SimulatedAdvert(next, rx.Id, "node:" + tx.Id, address, true, Math.Round(rssi), b.TxRef, data, tx.Floor, tx.X, tx.Y));
            }
        }
        return result;
    }

    private static byte[] NodeIdBytes(string id) => NodeId.Parse(id).ToBytes();

    private double Rssi(ScenarioDevice device, ScenarioFloor floor, double x, double y, ScenarioNode node, double heightOffset = 0)
    {
        var nodeFloor = _floors[node.Floor];
        var z = floor.Elevation + _scenario.Radio.CarryHeight + heightOffset;
        var nz = nodeFloor.Elevation + node.Z;
        var d = Math.Sqrt((x - node.X) * (x - node.X) + (y - node.Y) * (y - node.Y) + (z - nz) * (z - nz));
        var loss = 10 * _scenario.Radio.Exponent * Math.Log10(Math.Max(d, 0.3));
        if (floor.Id == node.Floor)
        {
            foreach (var w in floor.Walls)
                if (Intersects(node.X, node.Y, x, y, w)) loss += w.AttenuationDb;
        }
        else
        {
            loss += _scenario.Radio.FloorAttenuationDb * Math.Max(1, Math.Abs(floor.Level - nodeFloor.Level));
        }
        return device.TxRefRssi + node.TrueRxOffset - loss + Gaussian() * _scenario.Radio.NoiseSigmaDb;
    }

    private static bool Intersects(double ax, double ay, double bx, double by, ScenarioWall w)
    {
        static double Cross(double ox, double oy, double px, double py, double qx, double qy) => (px - ox) * (qy - oy) - (py - oy) * (qx - ox);
        var d1 = Cross(w.X1, w.Y1, w.X2, w.Y2, ax, ay);
        var d2 = Cross(w.X1, w.Y1, w.X2, w.Y2, bx, by);
        var d3 = Cross(ax, ay, bx, by, w.X1, w.Y1);
        var d4 = Cross(ax, ay, bx, by, w.X2, w.Y2);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    private double Gaussian()
    {
        var u1 = 1.0 - _rng.NextDouble();
        var u2 = _rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    private sealed class DeviceState
    {
        private readonly Random _rng;
        private readonly List<(ScenarioWaypoint Point, double Arrive, double Leave)> _timeline = [];
        private readonly double _period;
        private byte[] _address;
        private double _addressSince;
        private readonly byte[]? _irk;
        private readonly byte[] _findMyKey = new byte[28];

        public DeviceState(ScenarioDevice config, Random rng)
        {
            Config = config;
            _rng = rng;
            NextAdvert = rng.NextDouble() * config.AdvertIntervalMs / 1000.0;

            double t = 0;
            ScenarioWaypoint? prev = null;
            foreach (var p in config.Path)
            {
                if (prev is not null)
                {
                    var dist = Math.Sqrt((p.X - prev.X) * (p.X - prev.X) + (p.Y - prev.Y) * (p.Y - prev.Y));
                    t += dist / Math.Max(0.05, config.Speed);
                }
                _timeline.Add((p, t, t + p.Pause));
                t += p.Pause;
                prev = p;
            }
            if (config.Loop && config.Path.Count > 1)
            {
                var first = config.Path[0];
                var last = config.Path[^1];
                t += Math.Sqrt((first.X - last.X) * (first.X - last.X) + (first.Y - last.Y) * (first.Y - last.Y)) / Math.Max(0.05, config.Speed);
            }
            _period = Math.Max(t, 0.001);

            switch (config.Type)
            {
                case "irk":
                    _irk = Hex.Parse(config.Secret);
                    _address = Irk.CreateResolvableAddress(_irk);
                    RandomAddress = true;
                    break;
                case "findmy":
                    _address = Hex.Parse(config.Secret);
                    _rng.NextBytes(_findMyKey);
                    RandomAddress = true;
                    break;
                case "findhub" or "smarttag" or "dult":
                    _address = Hex.Parse(config.Secret);
                    RandomAddress = true;
                    break;
                case "ibeacon":
                    _address = RandomStatic();
                    RandomAddress = true;
                    break;
                default:
                    _address = Hex.Parse(config.Secret);
                    RandomAddress = (_address[0] & 0xC0) == 0xC0;
                    break;
            }
        }

        public ScenarioDevice Config { get; }
        public double NextAdvert { get; set; }
        public bool RandomAddress { get; }
        public TruePosition? Override { get; set; }
        public int? TxPower => Config.Type == "ibeacon" ? (int)Math.Round(Config.TxRefRssi) : null;

        public byte[] AddressAt(double time)
        {
            if (Config.Type == "irk" && time - _addressSince > 900)
            {
                _address = Irk.CreateResolvableAddress(_irk!);
                _addressSince = time;
            }
            else if (Config.Type is "findhub" or "smarttag" or "dult" && Config.RotateAddressSeconds > 0 && time - _addressSince > Config.RotateAddressSeconds)
            {
                _address = RandomResolvable();
                _addressSince = time;
            }
            else if (Config.Type == "findmy" && Config.RotateAddressSeconds > 0 && time - _addressSince > Config.RotateAddressSeconds)
            {
                _address = RandomStatic();
                _rng.NextBytes(_findMyKey);
                _addressSince = time;
            }
            return _address;
        }

        public byte[]? ManufacturerData(double time)
        {
            switch (Config.Type)
            {
                case "ibeacon":
                {
                    var parts = Config.Secret.Split('-');
                    var uuid = Guid.Parse(string.Join('-', parts[..5]));
                    var major = ushort.Parse(parts[5]);
                    var minor = ushort.Parse(parts[6]);
                    var data = new byte[25];
                    data[0] = 0x4C; data[1] = 0x00; data[2] = 0x02; data[3] = 0x15;
                    uuid.ToByteArray(bigEndian: true).CopyTo(data, 4);
                    data[20] = (byte)(major >> 8); data[21] = (byte)major;
                    data[22] = (byte)(minor >> 8); data[23] = (byte)minor;
                    data[24] = unchecked((byte)(sbyte)Math.Round(Config.TxRefRssi));
                    return data;
                }
                case "findmy":
                {
                    var data = new byte[29];
                    data[0] = 0x4C; data[1] = 0x00; data[2] = 0x12; data[3] = 0x19;
                    data[4] = 0x10; // status
                    Array.Copy(_findMyKey, 6, data, 5, 22);
                    data[27] = 0; data[28] = 0;
                    return data;
                }
                default:
                    return null;
            }
        }

        /// <summary>Service data of a tracker: 16-bit UUID (little-endian) followed by the payload.</summary>
        public byte[]? ServiceData() => Config.Type switch
        {
            // Google Find Hub: frame 0x41 in unwanted-tracking mode (separated), 0x40 otherwise, then a 20-byte EID.
            "findhub" => [0xAA, 0xFE, (byte)(Config.Separated ? 0x41 : 0x40), .. new byte[20]],
            // Samsung SmartTag: state byte and 19 further bytes.
            "smarttag" => [0x5A, 0xFD, 0x60, .. new byte[19]],
            // DULT: network id, flags (bit 0 near owner).
            "dult" => [0xB2, 0xFC, 0x04, (byte)(Config.Separated ? 0x00 : 0x01)],
            // Tile in operation.
            "tile" => [0xED, 0xFE, 0x02, 0x00],
            _ => null,
        };

        private byte[] RandomResolvable()
        {
            var a = new byte[6];
            _rng.NextBytes(a);
            a[0] = (byte)((a[0] & 0x3F) | 0x40);
            return a;
        }

        private byte[] RandomStatic()
        {
            var a = new byte[6];
            _rng.NextBytes(a);
            a[0] |= 0xC0;
            return a;
        }

        public TruePosition PositionAt(double time)
        {
            if (Override is { } o) return o;
            if (_timeline.Count == 0) return new TruePosition("", 0, 0);
            if (_timeline.Count == 1) return new TruePosition(_timeline[0].Point.Floor, _timeline[0].Point.X, _timeline[0].Point.Y);
            var t = Config.Loop ? time % _period : Math.Min(time, _timeline[^1].Leave);

            for (var i = 0; i < _timeline.Count; i++)
            {
                var (p, arrive, leave) = _timeline[i];
                if (t < arrive)
                {
                    var (prev, _, prevLeave) = _timeline[i - 1];
                    return Interpolate(prev, p, (t - prevLeave) / Math.Max(1e-6, arrive - prevLeave));
                }
                if (t <= leave) return new TruePosition(p.Floor, p.X, p.Y);
            }

            // Loop back from the last to the first waypoint.
            var last = _timeline[^1];
            var first = _timeline[0];
            return Interpolate(last.Point, first.Point, (t - last.Leave) / Math.Max(1e-6, _period - last.Leave));
        }

        private static TruePosition Interpolate(ScenarioWaypoint a, ScenarioWaypoint b, double f)
        {
            f = Math.Clamp(f, 0, 1);
            var floor = f < 0.5 ? a.Floor : b.Floor;
            return new TruePosition(floor, a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
        }
    }
}
