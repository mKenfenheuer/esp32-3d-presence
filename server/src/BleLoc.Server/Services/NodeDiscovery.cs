// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using System.Net;
using Makaretu.Dns;

namespace BleLoc.Server.Services;

/// <summary>A node on the network that announces _bleloc-node._tcp and waits for its adoption.</summary>
public sealed record DiscoveredNode(string Id, IPAddress Address, int Port, string Board, string Firmware, string Name, bool Adopted, DateTime LastSeen);

/// <summary>
/// Unadopted nodes seen via mDNS. Every node announces <c>_bleloc-node._tcp</c> with its id and
/// <c>adopted=0|1</c> in TXT; the web UI offers the unadopted ones for adoption over HTTP.
/// </summary>
public sealed class NodeDiscovery
{
    public const string ServiceType = "_bleloc-node._tcp";
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(3);
    private readonly ConcurrentDictionary<string, DiscoveredNode> _nodes = new();

    /// <summary>Nodes waiting for adoption, newest first.</summary>
    public IReadOnlyList<DiscoveredNode> Unadopted()
    {
        var since = DateTime.UtcNow - MaxAge;
        return _nodes.Values.Where(n => !n.Adopted && n.LastSeen >= since).OrderByDescending(n => n.LastSeen).ToList();
    }

    public void Forget(string id) => _nodes.TryRemove(id, out _);

    public void Add(DiscoveredNode node) => _nodes[node.Id] = node;

    /// <summary>Takes the node records out of an mDNS answer (answers and additional records).</summary>
    public void Observe(Message message, IPEndPoint? sender)
    {
        var records = message.Answers.Concat(message.AdditionalRecords).ToList();
        foreach (var txt in records.OfType<TXTRecord>())
        {
            var instance = txt.Name.ToString();
            if (!instance.Contains("." + ServiceType + ".", StringComparison.OrdinalIgnoreCase)) continue;
            var props = txt.Strings
                .Select(s => s.Split('=', 2))
                .Where(p => p.Length == 2)
                .GroupBy(p => p[0], StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First()[1], StringComparer.OrdinalIgnoreCase);
            if (!props.TryGetValue("id", out var rawId) || !Protocol.NodeId.TryParse(rawId, out var nodeId)) continue;

            var srv = records.OfType<SRVRecord>().FirstOrDefault(r => r.Name.ToString().Equals(instance, StringComparison.OrdinalIgnoreCase));
            var port = srv?.Port ?? 80;
            // The A record of the SRV target, otherwise the sender of the answer.
            var address = srv is null ? null : records.OfType<ARecord>()
                .FirstOrDefault(a => a.Name.ToString().Equals(srv.Target.ToString(), StringComparison.OrdinalIgnoreCase))?.Address;
            address ??= sender?.Address;
            if (address is null) continue;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();

            Add(new DiscoveredNode(
                nodeId.ToString(), address, port,
                props.GetValueOrDefault("board", ""), props.GetValueOrDefault("fw", ""), props.GetValueOrDefault("name", ""),
                props.GetValueOrDefault("adopted", "1") != "0", DateTime.UtcNow));
        }
    }
}
