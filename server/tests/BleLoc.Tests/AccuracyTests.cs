// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Engine;
using Xunit.Abstractions;

namespace BleLoc.Tests;

/// <summary>
/// Accuracy and latency regression with the simulator (design document, "Teststrategie").
/// The thresholds sit slightly below the values measured when the tests were written, so
/// a worse algorithm fails the build.
/// </summary>
public class AccuracyTests(ITestOutputHelper output)
{
    [Fact]
    public void Two_rooms_tag_without_radio_map()
    {
        var scenario = TestSite.TwoRooms();
        var r = AccuracyHarness.Run(scenario, TestSite.Build(scenario), duration: 120);
        output.WriteLine(r.ToString());
        Assert.True(r.MedianError < 0.6, r.ToString());
        Assert.True(r.P90Error < 2.0, r.ToString());
        Assert.True(r.RoomAccuracy > 0.92, r.ToString());
        Assert.True(r.P95Latency < 0.2, r.ToString());
    }

    [Fact]
    public void Demo_house_all_devices()
    {
        var scenario = TestSite.Demo();
        var r = AccuracyHarness.Run(scenario, TestSite.Build(scenario), duration: 240);
        output.WriteLine(r.ToString());
        Assert.True(r.FloorAccuracy > 0.97, r.ToString());
        Assert.True(r.RoomAccuracy > 0.84, r.ToString());
        Assert.True(r.MedianError < 0.8, r.ToString());
        Assert.True(r.P90Error < 1.8, r.ToString());
    }

    [Fact]
    public void Radio_map_improves_the_demo_house()
    {
        var scenario = TestSite.Demo();
        // Real receivers have unknown offsets; the radio map captures them implicitly.
        var plain = AccuracyHarness.Run(scenario, TestSite.Build(scenario), duration: 180, onlyDevice: "keys-max");
        var survey = AccuracyHarness.Survey(scenario);
        var mapped = AccuracyHarness.Run(scenario, TestSite.Build(scenario, fingerprints: survey), duration: 180, onlyDevice: "keys-max");
        output.WriteLine("without map: " + plain);
        output.WriteLine("with map:    " + mapped);
        Assert.True(mapped.MedianError < plain.MedianError, $"{mapped} vs {plain}");
        Assert.True(mapped.MedianError < 0.45, mapped.ToString());
    }

    [Fact]
    public void Find_my_tag_survives_address_rotation()
    {
        var scenario = TestSite.Demo();
        var tag = scenario.Devices.Single(d => d.Id == "airtag-backpack");
        tag.RotateAddressSeconds = 60;
        var site = TestSite.Build(scenario);
        var world = new BleLoc.Simulation.SimulationWorld(scenario);
        var core = new LocalizationCore(site, 1);
        var changes = new List<IdentifierChange>();
        var lastSeenTag = 0.0;
        for (var t = 0.05; t <= 300; t += 0.05)
        {
            var batch = world.AdvanceTo(t)
                .Select(a => (a, m: BleLoc.Simulation.AdvertDecoder.Decode(a.Address, a.RandomAddress, a.ManufacturerData, (int)a.Rssi, a.TxPower, [], false)))
                .Where(x => x.m is not null)
                .Select(x => new MeasurementEvent(BleLoc.Protocol.NodeId.Parse(x.a.NodeId).ToString(), x.m!.DeviceId, x.m.Rssi, null, x.a.Time, t, x.m.Address.ToByteArray(), x.m.FindmyStatus))
                .ToList();
            core.Process(batch, t);
            changes.AddRange(core.TakeIdentifierChanges());
            if (core.Trackers.TryGetValue("airtag-backpack", out var tr)) lastSeenTag = tr.LastSeen;
        }
        output.WriteLine($"{changes.Count} hand-overs, last seen {lastSeenTag:0} s");
        Assert.True(changes.Count >= 3, $"only {changes.Count} hand-overs");
        Assert.True(lastSeenTag > 290, $"tag lost at {lastSeenTag:0} s");
    }
}
