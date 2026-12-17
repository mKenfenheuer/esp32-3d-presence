// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using BleLoc.Server.Engine;

namespace BleLoc.Server.Services;

/// <summary>Where a node without position probably hangs. Basis: "radio", "area" or "radio+area".</summary>
public sealed record PlacementSuggestion(
    string NodeId, string FloorId, string FloorName, double X, double Y, string? RoomId, string? RoomName,
    double Accuracy, double FloorShare, int Nodes, int Devices, string Basis, string? HaAreaId, DateTime UpdatedAt,
    IReadOnlyList<PlacementSignal>? Signals = null, IReadOnlyList<string>? OfflineNodes = null);

/// <summary>
/// One signal behind a suggestion. Direction "heard": the new node received a placed node's beacon
/// (value in dBm); "heard_by": a placed node received the new node's beacon (dBm); "device": the new
/// node received a located device (value relative to the device's 1 m reference, in dB; Name is the device).
/// </summary>
public sealed record PlacementSignal(string Direction, string? NodeId, string? Name, string FloorId, double X, double Y, double Value, int Samples);

/// <summary>
/// Suggests a position for nodes that are not on the plan yet. It listens to what a new
/// node hears (beacons of placed nodes, devices whose position the engine knows) and to
/// what placed nodes hear of it (its own beacon), and combines that with the Home
/// Assistant area of its device. The user confirms the suggestion on the map.
/// </summary>
public sealed class NodePlacementService(SiteModelProvider site, LiveState live, HaRegistry registry, ILogger<NodePlacementService> log)
    : BackgroundService, IMeasurementObserver
{
    private const int MaxBeaconSamples = 120;
    private const int MaxBins = 150;
    private const int MaxBinSamples = 40;
    private const double BinSize = 1.0;
    private const double MaxDeviceAge = 3;
    private const double MaxDeviceUncertainty = 2.5;
    private const double DeviceSampleInterval = 1;
    private const double BeaconSigma = 4;
    private const double DeviceSigma = 7;

    private sealed class Bin
    {
        public double SumX, SumY;
        public int Count;
        public readonly Queue<double> Gains = new();
    }

    private sealed class Collector
    {
        public readonly Dictionary<string, Queue<double>> Heard = [];     // placed node id → RSSI of its beacon at the new node
        public readonly Dictionary<string, Queue<double>> HeardBy = [];   // placed node id → RSSI of the new node's beacon there
        public readonly Dictionary<(string Device, int Floor, int Cx, int Cy), Bin> Bins = [];
        public readonly Dictionary<string, double> LastDeviceSample = [];
        public bool Dirty = true;
    }

    private readonly ConcurrentDictionary<string, Collector> _collectors = new();
    private readonly ConcurrentDictionary<string, PlacementSuggestion> _suggestions = new();
    private SiteModel? _unplacedFor;
    private HashSet<string> _unplaced = [];

    public IReadOnlyList<PlacementSuggestion> Suggestions => _suggestions.Values.OrderBy(s => s.NodeId).ToList();

    public PlacementSuggestion? For(string nodeId) => _suggestions.TryGetValue(nodeId, out var s) ? s : null;

    private HashSet<string> Unplaced(SiteModel model)
    {
        if (!ReferenceEquals(model, _unplacedFor))
        {
            _unplaced = model.BeaconToNode.Values.Where(id => !model.NodesById.ContainsKey(id)).ToHashSet();
            _unplacedFor = model;
        }
        return _unplaced;
    }

    /// <summary>Runs on the engine thread for every measurement.</summary>
    public void OnMeasurement(MeasurementEvent m, SiteModel model)
    {
        var unplaced = Unplaced(model);
        if (unplaced.Count == 0) return;

        if (model.BeaconToNode.TryGetValue(m.DeviceId, out var tx))
        {
            if (tx == m.NodeId) return;
            if (unplaced.Contains(m.NodeId) && model.NodesById.ContainsKey(tx))
                Add(Get(m.NodeId), heardBy: false, tx, m.Rssi);
            else if (unplaced.Contains(tx) && model.NodesById.ContainsKey(m.NodeId))
                Add(Get(tx), heardBy: true, m.NodeId, m.Rssi);
            return;
        }

        if (!unplaced.Contains(m.NodeId) || !model.DevicesByIdentifier.TryGetValue(m.DeviceId, out var device)) return;
        if (live.Estimate(device.Id) is not { Home: true, FloorIndex: int fi, X: double x, Y: double y } est) return;
        if (est.Uncertainty is not double u || u > MaxDeviceUncertainty || Math.Abs(m.Time - est.LastSeen) > MaxDeviceAge) return;
        if (fi >= model.Floors.Count) return;

        var c = Get(m.NodeId);
        lock (c)
        {
            // One sample per device and second, so a chatty phone does not outweigh the rest.
            if (c.LastDeviceSample.TryGetValue(device.Id, out var last) && m.Time - last < DeviceSampleInterval) return;
            c.LastDeviceSample[device.Id] = m.Time;
            var key = (device.Id, fi, (int)Math.Floor(x / BinSize), (int)Math.Floor(y / BinSize));
            if (!c.Bins.TryGetValue(key, out var bin))
            {
                if (c.Bins.Count >= MaxBins) return;
                c.Bins[key] = bin = new Bin();
            }
            bin.SumX += x; bin.SumY += y; bin.Count++;
            bin.Gains.Enqueue(m.Rssi - model.RefRssiFor(device, m.TxPower));
            while (bin.Gains.Count > MaxBinSamples) bin.Gains.Dequeue();
            c.Dirty = true;
        }
    }

    private Collector Get(string nodeId) => _collectors.GetOrAdd(nodeId, _ => new Collector());

    private static void Add(Collector c, bool heardBy, string key, double rssi)
    {
        var map = heardBy ? c.HeardBy : c.Heard;
        c.Dirty = true;
        lock (map)
        {
            if (!map.TryGetValue(key, out var q)) map[key] = q = new Queue<double>();
            q.Enqueue(rssi);
            while (q.Count > MaxBeaconSamples) q.Dequeue();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            try { Update(); }
            catch (Exception ex) { log.LogWarning(ex, "Node placement update failed"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Recomputes the suggestions; public for tests.</summary>
    public void Update(DateTime? now = null)
    {
        SiteModel model;
        try { model = site.Current; }
        catch (InvalidOperationException) { return; }
        var unplaced = Unplaced(model);

        foreach (var id in _collectors.Keys.Where(id => !unplaced.Contains(id)).ToList()) _collectors.TryRemove(id, out _);
        foreach (var id in _suggestions.Keys.Where(id => !unplaced.Contains(id)).ToList()) _suggestions.TryRemove(id, out _);

        // Placed nodes that are offline neither send nor hear beacons; the suggestion names them.
        var offline = model.NodesById.Values.Where(n => live.Node(n.Id) is not { Online: true })
            .Select(n => n.Name).Order(StringComparer.CurrentCulture).ToList();

        foreach (var nodeId in unplaced)
        {
            var areaId = registry.NodeAreas.TryGetValue(nodeId, out var a) ? a : null;
            var room = areaId is null ? null : model.Rooms.FirstOrDefault(r => r.HaAreaId == areaId);
            var collector = _collectors.TryGetValue(nodeId, out var c) ? c : null;
            var previous = For(nodeId);
            if (collector is { Dirty: false } && previous is not null && previous.HaAreaId == areaId
                && (previous.OfflineNodes ?? []).SequenceEqual(offline)) continue;

            var (anchors, nodes, devices, signals) = collector is null ? ([], 0, 0, []) : Anchors(model, collector);
            var estimate = NodeLocator.Locate(model, anchors, room?.Index);
            if (estimate is null) { _suggestions.TryRemove(nodeId, out _); continue; }

            var floor = model.Floors[estimate.FloorIndex];
            var roomAt = estimate.RoomIndex >= 0 && estimate.RoomIndex < model.Rooms.Count ? model.Rooms[estimate.RoomIndex] : null;
            var basis = estimate.FromRadio ? room is null ? "radio" : "radio+area" : "area";
            _suggestions[nodeId] = new PlacementSuggestion(nodeId, floor.Id, floor.Name, estimate.X, estimate.Y, roomAt?.Id, roomAt?.Name,
                estimate.Accuracy, estimate.FloorShare, estimate.FromRadio ? nodes : 0, estimate.FromRadio ? devices : 0, basis, areaId,
                now ?? DateTime.UtcNow, signals, offline.Count > 0 ? offline : null);
        }
    }

    /// <summary>
    /// Error of one device bin in dB. More samples at one spot narrow the noise, up to a factor of
    /// two. The device's reference level is a guess unless it was calibrated, and that error is the
    /// same in every bin of the device: it counts once per bin, so many bins of one device do not
    /// add up to more certainty than the device can give.
    /// </summary>
    internal static double DeviceAnchorSigma(int samples, int binsOfDevice, double biasSigma)
    {
        var noise = DeviceSigma / Math.Min(2, Math.Sqrt(samples / 3.0));
        return Math.Sqrt(noise * noise + binsOfDevice * biasSigma * biasSigma);
    }

    private static (List<PlacementAnchor> Anchors, int Nodes, int Devices, List<PlacementSignal> Signals) Anchors(SiteModel model, Collector c)
    {
        var settings = model.Settings;
        var anchors = new List<PlacementAnchor>();
        var signals = new List<PlacementSignal>();
        var nodes = new HashSet<string>();
        lock (c.Heard)
        {
            foreach (var (tx, q) in c.Heard)
            {
                if (q.Count < 10 || !model.NodesById.TryGetValue(tx, out var n)) continue;
                var median = CalibrationService.Median(q);
                anchors.Add(new PlacementAnchor(n.FloorIndex, n.X, n.Y, n.Z, settings.BeaconTxRefRssi, settings.DefaultAbsorption,
                    median, BeaconSigma, true, "node"));
                signals.Add(new PlacementSignal("heard", tx, n.Name, model.Floors[n.FloorIndex].Id, n.X, n.Y, Math.Round(median, 1), q.Count));
                nodes.Add(tx);
            }
        }
        lock (c.HeardBy)
        {
            foreach (var (rx, q) in c.HeardBy)
            {
                if (q.Count < 10 || !model.NodesById.TryGetValue(rx, out var n)) continue;
                var median = CalibrationService.Median(q);
                anchors.Add(new PlacementAnchor(n.FloorIndex, n.X, n.Y, n.Z, settings.BeaconTxRefRssi + n.RxOffset, n.Absorption,
                    median, BeaconSigma, false, "node"));
                signals.Add(new PlacementSignal("heard_by", rx, n.Name, model.Floors[n.FloorIndex].Id, n.X, n.Y, Math.Round(median, 1), q.Count));
                nodes.Add(rx);
            }
        }
        var devices = new HashSet<string>();
        lock (c)
        {
            var usable = c.Bins.Where(e => e.Value.Gains.Count >= 3 && e.Key.Floor < model.Floors.Count
                && model.DevicesById.ContainsKey(e.Key.Device)).ToList();
            var binsPerDevice = usable.GroupBy(e => e.Key.Device).ToDictionary(g => g.Key, g => g.Count());
            foreach (var ((deviceId, fi, _, _), bin) in usable)
            {
                var device = model.DevicesById[deviceId];
                var bias = device.RefRssi is null ? settings.DeviceBiasSigmaDb : settings.CalibratedBiasSigmaDb;
                var sigma = DeviceAnchorSigma(bin.Gains.Count, binsPerDevice[deviceId], bias);
                var (bx, by, gain) = (bin.SumX / bin.Count, bin.SumY / bin.Count, CalibrationService.Median(bin.Gains));
                anchors.Add(new PlacementAnchor(fi, bx, by, model.Floors[fi].Elevation + settings.CarryHeight,
                    0, settings.DefaultAbsorption, gain, sigma, true, "device"));
                signals.Add(new PlacementSignal("device", null, device.Name, model.Floors[fi].Id, Math.Round(bx, 1), Math.Round(by, 1), Math.Round(gain, 1), bin.Gains.Count));
                devices.Add(deviceId);
            }
            c.Dirty = false;
        }
        return (anchors, nodes.Count, devices.Count, signals);
    }
}
