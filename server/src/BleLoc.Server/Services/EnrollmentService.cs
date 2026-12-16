// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using BleLoc.Protocol;
using BleLoc.Protocol.V1;

namespace BleLoc.Server.Services;

/// <summary>IRK received from a node after a phone bonded with it.</summary>
public sealed record EnrolledIrk(string NodeId, string IrkHex, string? Name, string? AddressHex, DateTime ReceivedAt);

/// <summary>Collects IRKs from node enrollment. The UI creates the device from a received IRK.</summary>
public sealed class EnrollmentService(ILogger<EnrollmentService> log)
{
    private readonly ConcurrentQueue<EnrolledIrk> _received = new();

    public event Action<EnrolledIrk>? Received;

    public IReadOnlyList<EnrolledIrk> Recent => _received.Where(r => DateTime.UtcNow - r.ReceivedAt < TimeSpan.FromMinutes(30)).Reverse().ToList();

    public void OnEnrolled(string nodeId, Enrolled enrolled)
    {
        if (enrolled.Irk.Length != 16)
        {
            log.LogWarning("Node {Node} sent an IRK with {Length} bytes", nodeId, enrolled.Irk.Length);
            return;
        }
        var e = new EnrolledIrk(nodeId, Hex.Lower(enrolled.Irk.Span), string.IsNullOrEmpty(enrolled.Name) ? null : enrolled.Name,
            enrolled.Address.Length == 6 ? Hex.Lower(enrolled.Address.Span) : null, DateTime.UtcNow);
        // A node repeats ENROLLED until acknowledged; keep one entry per IRK.
        if (_received.Any(r => r.IrkHex == e.IrkHex && DateTime.UtcNow - r.ReceivedAt < TimeSpan.FromMinutes(1))) return;
        _received.Enqueue(e);
        while (_received.Count > 20) _received.TryDequeue(out _);
        log.LogInformation("Node {Node} enrolled a device ({Name})", nodeId, e.Name ?? "unnamed");
        Received?.Invoke(e);
    }
}
