// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using BleLoc.Protocol;
using BleLoc.Protocol.V1;

namespace BleLoc.Server.Services;

/// <summary>
/// Result of a bonding at a node: the IRK of a device with private addresses, or
/// only its identity address (IrkHex null) for a device with a fixed address.
/// </summary>
public sealed record EnrolledIrk(string NodeId, string? IrkHex, string? Name, string? AddressHex, DateTime ReceivedAt, string? Error = null)
{
    /// <summary>The node gave up a pairing as central (connect timeout, rejected, disconnected).</summary>
    public bool Failed => Error is not null;
}

/// <summary>Collects IRKs from node enrollment. The UI creates the device from a received IRK.</summary>
public sealed class EnrollmentService(ILogger<EnrollmentService> log)
{
    private readonly ConcurrentQueue<EnrolledIrk> _received = new();
    private readonly ConcurrentDictionary<string, DateTime> _attempts = new();

    /// <summary>Marks a new pairing or enrollment command to a node: its next failure counts even if it repeats the last one.</summary>
    public void Attempt(string nodeId) => _attempts[nodeId] = DateTime.UtcNow;

    public event Action<EnrolledIrk>? Received;

    public IReadOnlyList<EnrolledIrk> Recent => _received.Where(r => DateTime.UtcNow - r.ReceivedAt < TimeSpan.FromMinutes(30)).Reverse().ToList();

    public void OnEnrolled(string nodeId, Enrolled enrolled)
    {
        if (!string.IsNullOrEmpty(enrolled.Error))
        {
            // The node resends the frame until acknowledged: drop copies, but not the failure of a newer attempt.
            var attempt = _attempts.TryGetValue(nodeId, out var a) ? a : DateTime.MinValue;
            if (_received.Any(r => r.NodeId == nodeId && r.Error == enrolled.Error && r.ReceivedAt >= attempt
                && DateTime.UtcNow - r.ReceivedAt < TimeSpan.FromSeconds(10))) return;
            _received.Enqueue(new EnrolledIrk(nodeId, null, null, null, DateTime.UtcNow, enrolled.Error));
            while (_received.Count > 20) _received.TryDequeue(out _);
            log.LogInformation("Node {Node} could not pair: {Error}", nodeId, enrolled.Error);
            return;
        }
        if (enrolled.Irk.Length != 16 && !(enrolled.Irk.Length == 0 && enrolled.Address.Length == 6))
        {
            log.LogWarning("Node {Node} sent an IRK with {Length} bytes", nodeId, enrolled.Irk.Length);
            return;
        }
        var e = new EnrolledIrk(nodeId, enrolled.Irk.Length == 16 ? Hex.Lower(enrolled.Irk.Span) : null, string.IsNullOrEmpty(enrolled.Name) ? null : enrolled.Name,
            enrolled.Address.Length == 6 ? Hex.Lower(enrolled.Address.Span) : null, DateTime.UtcNow);
        // A node repeats ENROLLED until acknowledged; keep one entry per IRK.
        if (_received.Any(r => !r.Failed && r.IrkHex == e.IrkHex && r.AddressHex == e.AddressHex && DateTime.UtcNow - r.ReceivedAt < TimeSpan.FromMinutes(1))) return;
        _received.Enqueue(e);
        while (_received.Count > 20) _received.TryDequeue(out _);
        log.LogInformation("Node {Node} enrolled a device ({Name})", nodeId, e.Name ?? "unnamed");
        Received?.Invoke(e);
    }
}
