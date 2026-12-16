// SPDX-License-Identifier: Apache-2.0
using System.Net;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Transport;
using BleLoc.Simulation;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Services;

/// <summary>Demo and test mode: runs the scenario's virtual nodes against the own UDP port.</summary>
public sealed class SimulationRunner(IOptions<BleLocOptions> options, UdpTransport udp, ILogger<SimulationRunner> log) : IHostedService, IAsyncDisposable
{
    public SimulatorHost? Host { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var sim = options.Value.Simulation;
        if (!sim.Enabled || string.IsNullOrEmpty(sim.Scenario)) return Task.CompletedTask;
        Host = new SimulatorHost(Scenario.Load(sim.Scenario), new IPEndPoint(IPAddress.Loopback, udp.BoundPort));
        Host.Start();
        log.LogInformation("Simulation started with {Nodes} virtual nodes from {Scenario}", Host.Nodes.Count, sim.Scenario);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Host is not null) await Host.DisposeAsync();
        Host = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (Host is not null) await Host.DisposeAsync();
    }
}
