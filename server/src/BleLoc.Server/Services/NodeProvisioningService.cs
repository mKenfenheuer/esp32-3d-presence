// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol;
using BleLoc.Server.Data;
using BleLoc.Server.Transport;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Services;

/// <summary>Creates nodes and rotates their keys; shared by the web UI and the adopt API.</summary>
public sealed class NodeProvisioningService(AppDbContext db, NodeRuntime runtime, UdpTransport udp, SiteModelProvider site, LiveState live)
{
    /// <summary>Adds a node with a new key. The caller checks that the id is unused.</summary>
    public async Task<Data.Node> CreateAsync(NodeId id, string? name, CancellationToken ct)
    {
        var key = id.ToString();
        var nextMinor = (await db.Nodes.Select(n => (int?)n.BeaconMinor).MaxAsync(ct) ?? 0) + 1;
        var node = new Data.Node { Id = key, Name = (name ?? "").Trim(), Key = FrameCodec.NewKey(), BeaconMajor = 1, BeaconMinor = nextMinor };
        db.Nodes.Add(node);
        await db.SaveChangesAsync(ct);
        runtime.Pending.TryRemove(key, out _);
        live.NodeNames[key] = string.IsNullOrEmpty(node.Name) ? key : node.Name;
        await udp.ReloadKeysAsync(ct);
        site.Invalidate();
        return node;
    }

    /// <summary>Gives an existing node a new key; returns null if the node does not exist.</summary>
    public async Task<Data.Node?> RotateKeyAsync(string id, CancellationToken ct)
    {
        var node = await db.Nodes.FindAsync([id], ct);
        if (node is null) return null;
        await RotateKeyAsync(node, newName: null, ct);
        return node;
    }

    /// <summary>
    /// Creates the node or rotates the key of an existing one. A non-empty name replaces the
    /// stored name. Returns the node with its new key and whether it was created.
    /// </summary>
    public async Task<(Data.Node Node, bool Created)> AdoptAsync(NodeId id, string? name, CancellationToken ct)
    {
        var node = await db.Nodes.FindAsync([id.ToString()], ct);
        if (node is null) return (await CreateAsync(id, name, ct), true);
        await RotateKeyAsync(node, string.IsNullOrWhiteSpace(name) ? null : name.Trim(), ct);
        return (node, false);
    }

    private async Task RotateKeyAsync(Data.Node node, string? newName, CancellationToken ct)
    {
        node.Key = FrameCodec.NewKey();
        node.LastBootCount = 0;
        node.LastSequence = 0;
        if (newName is not null) node.Name = newName;
        await db.SaveChangesAsync(ct);
        runtime.Nodes.TryRemove(node.Id, out _);
        await udp.ReloadKeysAsync(ct);
        if (newName is not null)
        {
            live.NodeNames[node.Id] = newName;
            site.Invalidate();
        }
    }
}
