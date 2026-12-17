// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using System.Net;

namespace BleLoc.Server.Transport;

/// <summary>Live state of a node that the server knows (has a key for).</summary>
public sealed class NodeStatus(string id)
{
    public string Id { get; } = id;
    public bool Online { get; set; }
    public DateTime? LastSeen { get; set; }
    public DateTime? LastHeartbeat { get; set; }
    public IPEndPoint? Endpoint { get; set; }
    public IPAddress? LocalAddress { get; set; }
    public string? Firmware { get; set; }
    /// <summary>Progress or last error of a firmware update, from the heartbeat (firmware 0.3.2 and later).</summary>
    public string? OtaStatus { get; set; }
    /// <summary>Result of the last tracker command ("sound &lt;address&gt; ok"), from the heartbeat (firmware 0.4.0).</summary>
    public string? ActionStatus { get; set; }
    public DateTime? ActionStatusAt { get; set; }
    public string? Board { get; set; }
    /// <summary>
    /// ESPHome device with the bleloc component: it only scans. Pairing, tracker sounds and
    /// firmware updates stay with nodes that run the BLE-Loc firmware.
    /// </summary>
    public bool IsEsphome => Board?.StartsWith("esphome", StringComparison.OrdinalIgnoreCase) == true;
    public string? Chip { get; set; }
    public int? WifiRssi { get; set; }
    public uint FreeHeap { get; set; }
    public uint UptimeSeconds { get; set; }
    public uint ReportedConfigHash { get; set; }
    public uint DroppedOnNode { get; set; }
    public uint TrackedDevices { get; set; }
    public long FramesReceived { get; set; }
    public long FramesLost { get; set; }
    public long FramesRejected { get; set; }
    public uint HeartbeatIntervalS { get; set; } = 10;

    // Session (docs/protocol.md, "Sessions and replay protection").
    public bool HasSession { get; set; }
    public uint Session { get; set; }
    public uint BootCount { get; set; }
    public uint LastSequence { get; set; }
    public uint ClockOffset { get; set; }
    public uint? Challenge { get; set; }
    public DateTime ChallengeSent { get; set; }
    public DateTime LastHelloRequest { get; set; }
    public uint ServerSequence { get; set; }

    public double LossRate => FramesReceived + FramesLost == 0 ? 0 : (double)FramesLost / (FramesReceived + FramesLost);
}

/// <summary>A node id that sent frames but has no key yet. Memory only.</summary>
public sealed record PendingNode(string Id, IPEndPoint Endpoint, DateTime FirstSeen, DateTime LastSeen, int Frames);

public sealed class NodeRuntime
{
    public ConcurrentDictionary<string, NodeStatus> Nodes { get; } = new();
    public ConcurrentDictionary<string, PendingNode> Pending { get; } = new();

    /// <summary>Raised when online state, firmware or another displayed value changes.</summary>
    public event Action<NodeStatus>? StatusChanged;

    public NodeStatus Get(string id) => Nodes.GetOrAdd(id, i => new NodeStatus(i));

    public void RaiseChanged(NodeStatus status) => StatusChanged?.Invoke(status);

    public void SeenPending(string id, IPEndPoint endpoint)
    {
        var now = DateTime.UtcNow;
        Pending.AddOrUpdate(id, _ => new PendingNode(id, endpoint, now, now, 1), (_, p) => p with { Endpoint = endpoint, LastSeen = now, Frames = p.Frames + 1 });
        foreach (var old in Pending.Values.Where(p => now - p.LastSeen > TimeSpan.FromMinutes(10)).ToList()) Pending.TryRemove(old.Id, out _);
    }
}
