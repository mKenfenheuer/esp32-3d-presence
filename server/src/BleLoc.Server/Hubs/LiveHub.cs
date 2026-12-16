// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace BleLoc.Server.Hubs;

/// <summary>Live updates for the web UI. Messages: "event" with {type, data} as in docs/api.md.</summary>
[Authorize]
public sealed class LiveHub(LiveState live) : Hub
{
    public SnapshotDto Snapshot() => live.Snapshot();
}

/// <summary>Forwards LiveState events to all SignalR clients.</summary>
public sealed class LiveBroadcaster(LiveState live, IHubContext<LiveHub> hub) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        live.Event += Forward;
        return Task.CompletedTask;
    }

    private void Forward(LiveEvent e) => _ = hub.Clients.All.SendAsync("event", e);

    public Task StopAsync(CancellationToken cancellationToken)
    {
        live.Event -= Forward;
        return Task.CompletedTask;
    }
}
