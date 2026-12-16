// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using System.Net;
using BleLoc.Protocol;

namespace BleLoc.Simulation;

/// <summary>Runs a scenario in real time: virtual nodes send signed UDP frames to a server.</summary>
public sealed class SimulatorHost : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly Stopwatch _clock = new();
    private Task? _loop;

    public SimulatorHost(Scenario scenario, IPEndPoint server)
    {
        World = new SimulationWorld(scenario);
        Nodes = scenario.Nodes.ToDictionary(n => n.Id, n => new VirtualNode(n.Id, Hex.Parse(n.Key), server) { Name = n.Name });
    }

    public SimulationWorld World { get; }
    public IReadOnlyDictionary<string, VirtualNode> Nodes { get; }
    public double Elapsed => _clock.Elapsed.TotalSeconds;

    /// <summary>Adds a node that is not part of the scenario file, e.g. a new node in a UI test.</summary>
    public VirtualNode AddNode(string nodeId, byte[] key, IPEndPoint server)
    {
        var node = new VirtualNode(nodeId, key, server);
        ((Dictionary<string, VirtualNode>)Nodes)[nodeId] = node;
        if (_clock.IsRunning) node.Start();
        return node;
    }

    public void Start()
    {
        _clock.Start();
        foreach (var n in Nodes.Values) n.Start();
        _loop = Task.Run(Loop);
    }

    private async Task Loop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { await Task.Delay(20, _cts.Token); } catch (OperationCanceledException) { return; }
            var now = Elapsed;
            var beacons = new Dictionary<string, (Guid, int, int, int)>();
            foreach (var (id, n) in Nodes)
                if (n.Config is { BeaconEnabled: true, BeaconUuid.Length: 16 } c)
                    beacons[id] = (new Guid(c.BeaconUuid.Span, bigEndian: true), (int)c.BeaconMajor, (int)c.BeaconMinor, c.BeaconTxRefRssi);
            foreach (var advert in World.AdvanceTo(now).Concat(World.AdvanceBeacons(now, beacons)))
                if (Nodes.TryGetValue(advert.NodeId, out var node))
                    node.Enqueue(advert, now);
            foreach (var (id, node) in Nodes) node.Paused = World.IsNodeFailed(id, now);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null) { try { await _loop; } catch (Exception) { } }
        foreach (var n in Nodes.Values) await n.DisposeAsync();
        _cts.Dispose();
    }
}
