// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Transport;
using Makaretu.Dns;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Services;

/// <summary>Announces _bleloc._udp (nodes) and _bleloc._tcp (Home Assistant) via mDNS.</summary>
public sealed class MdnsService(IOptions<BleLocOptions> options, SettingsService settings, UdpTransport udp, IServer server, ILogger<MdnsService> log) : BackgroundService
{
    private ServiceDiscovery? _sd;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.MdnsEnabled) return;
        await Task.Delay(500, stoppingToken);
        try
        {
            _sd = new ServiceDiscovery();
            var instance = "bleloc-" + settings.ServerId;
            var udpProfile = new ServiceProfile(instance, "_bleloc._udp", (ushort)udp.BoundPort);
            var tcpProfile = new ServiceProfile(instance, "_bleloc._tcp", (ushort)HttpPort());
            foreach (var p in new[] { udpProfile, tcpProfile })
            {
                p.AddProperty("id", settings.ServerId);
                p.AddProperty("version", LiveState.Version);
                _sd.Advertise(p);
            }
            log.LogInformation("mDNS: announced {Instance} (_bleloc._udp:{Udp}, _bleloc._tcp:{Http})", instance, udp.BoundPort, HttpPort());
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            log.LogWarning(ex, "mDNS announcement failed; nodes need a fixed server address");
        }
    }

    private int HttpPort()
    {
        var addresses = server.Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?.Addresses;
        var first = addresses?.Select(a => new Uri(a.Replace("+", "localhost").Replace("*", "localhost"))).FirstOrDefault();
        return first?.Port ?? options.Value.HttpPort;
    }

    public override void Dispose()
    {
        _sd?.Dispose();
        base.Dispose();
    }
}
