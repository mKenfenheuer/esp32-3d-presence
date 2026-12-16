// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using BleLoc.Server;
using BleLoc.Server.Services;
using BleLoc.Server.Transport;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace BleLoc.Tests;

/// <summary>Real server in-process (Kestrel + UDP) with the demo scenario and its virtual nodes.</summary>
public sealed class ServerFixture : IAsyncLifetime
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "bleloc-test-" + Guid.NewGuid().ToString("N")[..8]);
    public WebApplication App { get; private set; } = null!;
    public HttpClient Http { get; private set; } = null!;
    public string ApiKey { get; private set; } = "";
    public int HttpPort { get; private set; }
    public UdpTransport Udp => App.Services.GetRequiredService<UdpTransport>();
    public NodeRuntime Runtime => App.Services.GetRequiredService<NodeRuntime>();
    public SimulationRunner Simulation => App.Services.GetRequiredService<SimulationRunner>();

    public async Task InitializeAsync()
    {
        HttpPort = FreeTcpPort();
        App = Program.Build(
        [
            $"--urls=http://127.0.0.1:{HttpPort}",
            $"--BleLoc:DataDir={_dataDir}",
            "--BleLoc:UdpPort=0",
            "--BleLoc:MdnsEnabled=false",
            "--BleLoc:Simulation:Enabled=true",
            $"--BleLoc:Simulation:Scenario={TestSite.ScenarioPath}",
            "--Logging:LogLevel:Default=Warning",
        ]);
        await Program.InitialiseAsync(App);
        await App.StartAsync();
        var (_, plain) = await App.Services.GetRequiredService<ApiKeyService>().CreateAsync("tests");
        ApiKey = plain;
        Http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{HttpPort}") };
        Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
    }

    public async Task DisposeAsync()
    {
        Http.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
        try { Directory.Delete(_dataDir, true); } catch (IOException) { }
    }

    public static int FreeTcpPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public static async Task WaitUntil(Func<bool> condition, TimeSpan timeout, string what)
    {
        var until = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"Timed out waiting for {what}");
            await Task.Delay(50);
        }
    }
}
