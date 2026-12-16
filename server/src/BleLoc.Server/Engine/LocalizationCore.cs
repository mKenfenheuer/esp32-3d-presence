// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol;

namespace BleLoc.Server.Engine;

/// <summary>Result of one update for one device. Times are engine seconds.</summary>
public sealed record DeviceEstimate(
    string DeviceId,
    bool Home,
    int? FloorIndex,
    string? FloorId,
    string? RoomId,
    double? X,
    double? Y,
    double? Z,
    double? Uncertainty,
    double Confidence,
    double LastSeen,
    bool RoomChanged,
    double? LatencySeconds);

/// <summary>Receives every measurement on the engine thread, e.g. calibration collectors.</summary>
public interface IMeasurementObserver
{
    void OnMeasurement(MeasurementEvent measurement, SiteModel site);
}

/// <summary>A Find My tag changed its address and the engine linked the new address to the device.</summary>
public sealed record IdentifierChange(string DeviceId, string OldIdentifier, string NewIdentifier);

/// <summary>Device seen by the nodes but not registered. Kept in memory only.</summary>
public sealed class NearbyDevice(string id)
{
    public string Id { get; } = id;
    public double FirstSeen { get; set; } = double.NaN;
    public double LastSeen { get; set; }
    public string? Name { get; set; }
    public int? TxPower { get; set; }
    public uint FindMyStatus { get; set; }
    /// <summary>Last address (6 bytes, MSB first) if the node sent one (Find My, device setup).</summary>
    public byte[]? Address { get; set; }
    public bool AddressRandom { get; set; }
    /// <summary>Seen with a connectable advertisement while the server asked for details (device setup).</summary>
    public bool Connectable { get; set; }
    public uint CompanyId { get; set; }
    public Dictionary<string, double> RssiByNode { get; } = [];
    public int Count { get; set; }

    public void Add(MeasurementEvent m)
    {
        if (double.IsNaN(FirstSeen)) FirstSeen = m.Time;
        LastSeen = Math.Max(LastSeen, m.Time);
        if (m.Name is { Length: > 0 }) Name = m.Name;
        if (m.TxPower is not null) TxPower = m.TxPower;
        if (m.FindMyStatus != 0) FindMyStatus = m.FindMyStatus;
        if (m.Address is { Length: 6 })
        {
            Address = m.Address;
            AddressRandom = m.AddressRandom;
        }
        if (m.Connectable) Connectable = true;
        if (m.CompanyId != 0) CompanyId = m.CompanyId;
        RssiByNode[m.NodeId] = RssiByNode.TryGetValue(m.NodeId, out var old) ? 0.7 * old + 0.3 * m.Rssi : m.Rssi;
        Count++;
    }

    public double MaxRssi => RssiByNode.Count == 0 ? -127 : RssiByNode.Values.Max();
}

/// <summary>
/// The localisation pipeline without I/O: Kalman filter per device and node, particle
/// filter per device, room hysteresis, away detection and Find My address hand-over.
/// Not thread-safe; the LocalizationService calls it from one thread.
/// </summary>
public sealed class LocalizationCore
{
    public const double StepInterval = 0.1;
    private const int MaxNearby = 1000;
    private const double NearbyForgetSeconds = 300;
    private const double FindMyDecisionSeconds = 2.0;
    private const double FindMyLostWindowSeconds = 900;
    private const double FindMyMaxProfileDistanceDb = 8;
    private const double FindMyAmbiguityMarginDb = 3;

    private readonly Random _rng;
    private readonly Dictionary<string, DeviceTracker> _trackers = [];
    private readonly Dictionary<string, string> _aliases = [];   // reported identifier → device id
    private readonly Dictionary<string, NearbyDevice> _nearby = [];
    private readonly List<IMeasurementObserver> _observers = [];
    private readonly List<IdentifierChange> _identifierChanges = [];

    public LocalizationCore(SiteModel site, int? seed = null)
    {
        _rng = seed is null ? new Random() : new Random(seed.Value);
        Site = site;
        RebuildAliases();
    }

    public SiteModel Site { get; private set; }
    public IReadOnlyDictionary<string, DeviceTracker> Trackers => _trackers;
    public IReadOnlyDictionary<string, NearbyDevice> Nearby => _nearby;

    public void AddObserver(IMeasurementObserver observer) => _observers.Add(observer);
    public void RemoveObserver(IMeasurementObserver observer) => _observers.Remove(observer);

    public void UpdateSite(SiteModel site)
    {
        var geometryChanged = site.Floors.Count != Site.Floors.Count || site.Nodes.Count != Site.Nodes.Count
            || !site.Floors.Select(f => (f.Id, f.Width, f.Depth)).SequenceEqual(Site.Floors.Select(f => (f.Id, f.Width, f.Depth)));
        Site = site;
        foreach (var id in _trackers.Keys.Where(id => !site.DevicesById.ContainsKey(id)).ToList()) _trackers.Remove(id);
        foreach (var t in _trackers.Values)
        {
            t.Device = site.DevicesById[t.Device.Id];
            if (geometryChanged) { t.Particles.Reset(); t.Room.Reset(); }
        }
        RebuildAliases();
    }

    private void RebuildAliases()
    {
        // Keep run-time Find My links for devices that still exist.
        var keep = _aliases.Where(a => Site.DevicesById.ContainsKey(a.Value) && a.Key.StartsWith(DeviceIds.FindMy, StringComparison.Ordinal))
            .ToDictionary(a => a.Key, a => a.Value);
        _aliases.Clear();
        foreach (var (identifier, device) in Site.DevicesByIdentifier) _aliases[identifier] = device.Id;
        foreach (var (k, v) in keep) _aliases.TryAdd(k, v);
        foreach (var id in _aliases.Keys) _nearby.Remove(id);
    }

    /// <summary>Changes since the last call; the service persists them.</summary>
    public IReadOnlyList<IdentifierChange> TakeIdentifierChanges()
    {
        var list = _identifierChanges.ToList();
        _identifierChanges.Clear();
        return list;
    }

    public IReadOnlyList<DeviceEstimate> Process(IEnumerable<MeasurementEvent> batch, double now)
    {
        var dirty = new HashSet<DeviceTracker>();
        foreach (var m in batch)
        {
            foreach (var o in _observers) o.OnMeasurement(m, Site);
            if (Site.BeaconToNode.ContainsKey(m.DeviceId)) continue;

            if (_aliases.TryGetValue(m.DeviceId, out var deviceId) && Site.DevicesById.TryGetValue(deviceId, out var device))
            {
                if (!_trackers.TryGetValue(deviceId, out var tracker))
                    _trackers[deviceId] = tracker = new DeviceTracker(device, _rng);
                tracker.Add(m);
                dirty.Add(tracker);
                continue;
            }

            if (!_nearby.TryGetValue(m.DeviceId, out var nearby))
            {
                if (_nearby.Count >= MaxNearby) EvictNearby(now);
                _nearby[m.DeviceId] = nearby = new NearbyDevice(m.DeviceId);
            }
            nearby.Add(m);
        }

        TryFindMyHandover(now, dirty);

        var results = new List<DeviceEstimate>();
        foreach (var tracker in dirty)
        {
            if (now - tracker.LastStep < StepInterval) continue;
            var estimate = Step(tracker, now);
            if (estimate is not null) results.Add(estimate);
        }
        return results;
    }

    /// <summary>Forces a step for every device with fresh data and handles the away timeout.</summary>
    public IReadOnlyList<DeviceEstimate> Tick(double now)
    {
        var results = new List<DeviceEstimate>();
        foreach (var tracker in _trackers.Values)
        {
            var away = now - tracker.LastSeen > Site.Settings.AwayTimeoutSeconds;
            if (away && tracker.Home)
            {
                tracker.Home = false;
                tracker.Position = null;
                tracker.Particles.Reset();
                tracker.Room.Reset();
                results.Add(ToEstimate(tracker, roomChanged: true, latency: null));
            }
            else if (!away && now - tracker.LastStep > 0.5 && now - tracker.LastSeen < Site.Settings.MeasurementMaxAgeSeconds)
            {
                var estimate = Step(tracker, now);
                if (estimate is not null) results.Add(estimate);
            }
        }

        foreach (var id in _nearby.Where(n => now - n.Value.LastSeen > NearbyForgetSeconds).Select(n => n.Key).ToList())
            _nearby.Remove(id);
        return results;
    }

    private DeviceEstimate? Step(DeviceTracker tracker, double now)
    {
        tracker.LastStep = now;
        var wasHome = tracker.Home;
        tracker.Home = true;
        var obs = tracker.Observations(Site, now);
        if (obs.Count == 0 || Site.Floors.Count == 0)
        {
            var latencyNone = double.IsNaN(tracker.PendingAdvertTime) ? (double?)null : now - tracker.PendingAdvertTime;
            tracker.PendingAdvertTime = double.NaN;
            return wasHome ? null : ToEstimate(tracker, roomChanged: true, latencyNone);
        }

        var refRssi = Site.RefRssiFor(tracker.Device, tracker.AdvertisedTxPower);
        tracker.Particles.BiasSigma = tracker.Device.RefRssi is null ? Site.Settings.DeviceBiasSigmaDb : Site.Settings.CalibratedBiasSigmaDb;
        tracker.Particles.Step(Site, obs, refRssi, now);
        var position = tracker.Particles.Estimate(Site);
        tracker.Position = position;
        tracker.Lateration = Lateration(obs, refRssi, position.FloorIndex);
        tracker.Fingerprint = RadioMapEstimator.Estimate(Site, obs, refRssi);
        var changed = tracker.Room.Update(position, Site.Settings, now) || !wasHome;

        var latency = double.IsNaN(tracker.PendingAdvertTime) ? (double?)null : now - tracker.PendingAdvertTime;
        tracker.PendingAdvertTime = double.NaN;
        return ToEstimate(tracker, changed, latency);
    }

    private (double X, double Y, double Rms)? Lateration(List<Observation> obs, double refRssi, int floorIndex)
    {
        var ranges = new List<RangeObservation>();
        foreach (var o in obs)
        {
            var node = Site.Nodes[o.NodeIndex];
            var d = PathLoss.Distance(o.Rssi - node.RxOffset, refRssi, node.Absorption);
            var sigma = PathLoss.DistanceSigma(d, Math.Sqrt(o.Variance + 9), node.Absorption);
            ranges.Add(new RangeObservation(node.X, node.Y, node.Z, d, sigma));
        }
        return Multilateration.Solve(ranges, Site.Floors[floorIndex].Elevation + Site.Settings.CarryHeight);
    }

    private DeviceEstimate ToEstimate(DeviceTracker t, bool roomChanged, double? latency)
    {
        var p = t.Position;
        var floor = p is null ? null : Site.Floors[p.FloorIndex];
        string? roomId = null;
        if (t.Home && t.Room.Current >= 0 && t.Room.Current < Site.Rooms.Count) roomId = Site.Rooms[t.Room.Current].Id;
        return new DeviceEstimate(
            t.Device.Id,
            t.Home,
            p?.FloorIndex,
            floor?.Id,
            roomId,
            p?.X, p?.Y, p?.Z,
            p?.Uncertainty,
            t.Room.Confidence,
            t.LastSeen,
            roomChanged,
            latency);
    }

    private void TryFindMyHandover(double now, HashSet<DeviceTracker> dirty)
    {
        var findMyTrackers = _trackers.Values
            .Where(t => _aliases.Any(a => a.Value == t.Device.Id && a.Key.StartsWith(DeviceIds.FindMy, StringComparison.Ordinal)))
            .Where(t => now - t.LastSeen > FindMyDecisionSeconds && now - t.LastSeen < FindMyLostWindowSeconds)
            .ToList();
        // Registered Find My devices that were never seen since start have no tracker yet.
        if (findMyTrackers.Count == 0) return;

        var pending = _nearby.Values
            .Where(n => n.Id.StartsWith(DeviceIds.FindMy, StringComparison.Ordinal) && now - n.FirstSeen >= FindMyDecisionSeconds && now - n.LastSeen < 5)
            .ToList();

        foreach (var candidate in pending)
        {
            var scores = new List<(DeviceTracker Tracker, double Score)>();
            foreach (var t in findMyTrackers)
            {
                // The old address must have disappeared shortly before the new one appeared.
                if (candidate.FirstSeen - t.LastSeen > 60 || candidate.FirstSeen < t.LastSeen - 5) continue;
                var common = candidate.RssiByNode.Where(kv => t.Filters.ContainsKey(kv.Key)).ToList();
                if (common.Count == 0) continue;
                var score = common.Average(kv => Math.Abs(kv.Value - t.Filters[kv.Key].Value));
                if (t.FindMyStatus != 0 && candidate.FindMyStatus != 0 && (t.FindMyStatus & 0x3F) != (candidate.FindMyStatus & 0x3F)) score += 4;
                if (score <= FindMyMaxProfileDistanceDb) scores.Add((t, score));
            }
            if (scores.Count == 0) continue;
            scores.Sort((a, b) => a.Score.CompareTo(b.Score));
            if (scores.Count > 1 && scores[1].Score - scores[0].Score < FindMyAmbiguityMarginDb) continue;

            var winner = scores[0].Tracker;
            var old = _aliases.Where(a => a.Value == winner.Device.Id).Select(a => a.Key).FirstOrDefault() ?? winner.Device.Identifier;
            _aliases[candidate.Id] = winner.Device.Id;
            _nearby.Remove(candidate.Id);
            foreach (var (node, rssi) in candidate.RssiByNode)
                winner.Add(new MeasurementEvent(node, candidate.Id, rssi, candidate.TxPower, candidate.LastSeen, now, FindMyStatus: candidate.FindMyStatus));
            _identifierChanges.Add(new IdentifierChange(winner.Device.Id, old, candidate.Id));
            findMyTrackers.Remove(winner);
            dirty.Add(winner);
            if (findMyTrackers.Count == 0) break;
        }
    }

    private void EvictNearby(double now)
    {
        foreach (var id in _nearby.OrderBy(n => n.Value.LastSeen).Take(MaxNearby / 10).Select(n => n.Key).ToList())
            _nearby.Remove(id);
    }
}
