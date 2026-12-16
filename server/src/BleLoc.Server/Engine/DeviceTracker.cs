// SPDX-License-Identifier: Apache-2.0
namespace BleLoc.Server.Engine;

/// <summary>State of one tracked device: RSSI filters per node, particle filter and room.</summary>
public sealed class DeviceTracker(DeviceModel device, Random rng)
{
    public DeviceModel Device { get; set; } = device;
    public Dictionary<string, KalmanRssiFilter> Filters { get; } = [];
    public ParticleFilter Particles { get; } = new(rng);
    public RoomTracker Room { get; } = new();
    public double LastSeen { get; private set; } = double.NegativeInfinity;
    public double LastStep { get; set; } = double.NegativeInfinity;
    public int? AdvertisedTxPower { get; private set; }
    public PositionEstimate? Position { get; set; }
    public (double X, double Y, double Rms)? Lateration { get; set; }
    public (int Floor, double X, double Y)? Fingerprint { get; set; }
    public bool Home { get; set; }
    /// <summary>Time of the oldest advertisement that went into the current estimate (latency measurement).</summary>
    public double PendingAdvertTime { get; set; } = double.NaN;
    public byte[]? LastAddress { get; private set; }
    public uint FindMyStatus { get; private set; }

    public void Add(MeasurementEvent m)
    {
        if (!Filters.TryGetValue(m.NodeId, out var f)) Filters[m.NodeId] = f = new KalmanRssiFilter();
        f.Update(m.Rssi, m.Time);
        LastSeen = Math.Max(LastSeen, m.Time);
        if (m.TxPower is not null) AdvertisedTxPower = m.TxPower;
        if (m.Address is not null) LastAddress = m.Address;
        if (m.FindMyStatus != 0) FindMyStatus = m.FindMyStatus;
        if (double.IsNaN(PendingAdvertTime) || m.Time < PendingAdvertTime) PendingAdvertTime = m.Time;
    }

    /// <summary>Fresh filtered values of placed nodes.</summary>
    public List<Observation> Observations(SiteModel site, double now)
    {
        var list = new List<Observation>(Filters.Count);
        foreach (var (nodeId, f) in Filters)
        {
            if (!f.IsInitialised || f.Age(now) > site.Settings.MeasurementMaxAgeSeconds) continue;
            if (!site.NodesById.TryGetValue(nodeId, out var node)) continue;
            list.Add(new Observation(node.Index, f.Value, f.VarianceAt(now)));
        }
        return list;
    }
}
