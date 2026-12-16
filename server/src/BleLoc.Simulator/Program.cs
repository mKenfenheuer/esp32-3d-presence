// SPDX-License-Identifier: Apache-2.0
// Node simulator: runs the virtual nodes of a scenario against a BLE-Loc server over UDP.
// The server must know the node keys, e.g. by importing the same scenario (BleLoc:SeedScenario).
using System.Net;
using System.Net.Sockets;
using BleLoc.Simulation;

var scenarioPath = Arg("--scenario") ?? Environment.GetEnvironmentVariable("SIM_SCENARIO") ?? "scenarios/demo-house.json";
var serverArg = Arg("--server") ?? Environment.GetEnvironmentVariable("SIM_SERVER") ?? "127.0.0.1:47900";

var parts = serverArg.Split(':');
var host = parts[0];
var port = parts.Length > 1 ? int.Parse(parts[1]) : 47900;
var address = IPAddress.TryParse(host, out var ip)
    ? ip
    : (await Dns.GetHostAddressesAsync(host)).First(a => a.AddressFamily == AddressFamily.InterNetwork);

var scenario = Scenario.Load(scenarioPath);
await using var sim = new SimulatorHost(scenario, new IPEndPoint(address, port));
sim.Start();
Console.WriteLine($"Simulating {scenario.Nodes.Count} nodes and {scenario.Devices.Count} devices against {address}:{port}. Ctrl+C stops.");

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.Cancel();
while (!stop.IsCancellationRequested)
{
    try { await Task.Delay(TimeSpan.FromSeconds(10), stop.Token); }
    catch (OperationCanceledException) { break; }
    var connected = sim.Nodes.Values.Count(n => n.Connected);
    Console.WriteLine($"{DateTime.Now:HH:mm:ss} {connected}/{sim.Nodes.Count} nodes connected, t={sim.Elapsed:0} s");
}

string? Arg(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
