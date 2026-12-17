// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BleLoc.Simulation;

/// <summary>
/// Site and movement description shared by the simulator, the tests and the server's
/// demo seed. Coordinates are metres; all floors share one coordinate system.
/// </summary>
public sealed class Scenario
{
    public List<ScenarioFloor> Floors { get; set; } = [];
    public List<ScenarioNode> Nodes { get; set; } = [];
    public List<ScenarioDevice> Devices { get; set; } = [];
    public ScenarioRadio Radio { get; set; } = new();

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static Scenario Load(string path) =>
        JsonSerializer.Deserialize<Scenario>(File.ReadAllText(path), Json) ?? throw new InvalidDataException($"Empty scenario {path}.");

    public static Scenario Parse(string json) =>
        JsonSerializer.Deserialize<Scenario>(json, Json) ?? throw new InvalidDataException("Empty scenario.");

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}

public sealed class ScenarioFloor
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Level { get; set; }
    public double Elevation { get; set; }
    public double Height { get; set; } = 2.6;
    public double Width { get; set; } = 12;
    public double Depth { get; set; } = 10;
    public string? HaFloorId { get; set; }
    public List<ScenarioRoom> Rooms { get; set; } = [];
    public List<ScenarioWall> Walls { get; set; } = [];
    public List<ScenarioZone> Zones { get; set; } = [];
}

public sealed class ScenarioRoom
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? HaAreaId { get; set; }
    public List<double[]> Polygon { get; set; } = [];
}

public sealed class ScenarioWall
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    public double AttenuationDb { get; set; } = 4;
}

public sealed class ScenarioZone
{
    public string Kind { get; set; } = "stairs";
    public string Name { get; set; } = "";
    public List<double[]> Polygon { get; set; } = [];
}

public sealed class ScenarioNode
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Floor { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; } = 1.2;
    /// <summary>64 hex characters. The server seed uses it as node key.</summary>
    public string Key { get; set; } = "";
    /// <summary>True receiver offset in dB the simulator applies (unknown to the server).</summary>
    public double TrueRxOffset { get; set; }
    /// <summary>Simulate a node that stops sending at this time (seconds), for failure tests.</summary>
    public double? FailAt { get; set; }
}

public sealed class ScenarioDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "person";
    public string? Person { get; set; }
    public string Icon { get; set; } = "mdi:cellphone";
    /// <summary>irk | mac | ibeacon | findmy | findhub | smarttag | dult | tile</summary>
    public string Type { get; set; } = "mac";
    /// <summary>IRK (32 hex) for type irk, address (12 hex) for mac/findmy, uuid-major-minor for ibeacon.</summary>
    public string Secret { get; set; } = "";
    /// <summary>Registered at seed time; false for devices the tests enrol through the UI.</summary>
    public bool Register { get; set; } = true;
    /// <summary>True RSSI at 1 m of this transmitter.</summary>
    public double TxRefRssi { get; set; } = -65;
    public double AdvertIntervalMs { get; set; } = 100;
    /// <summary>Walking speed between waypoints in m/s.</summary>
    public double Speed { get; set; } = 0.8;
    public bool Loop { get; set; } = true;
    /// <summary>Waypoints; "pause" keeps the device at the point for that many seconds.</summary>
    public List<ScenarioWaypoint> Path { get; set; } = [];
    /// <summary>Find My: rotate the address every n seconds (0 = never).</summary>
    public double RotateAddressSeconds { get; set; }
    /// <summary>Trackers: away from the owner (Find Hub frame 0x41, DULT near-owner bit clear).</summary>
    public bool Separated { get; set; } = true;
}

public sealed class ScenarioWaypoint
{
    public string Floor { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Pause { get; set; }
}

public sealed class ScenarioRadio
{
    public double Exponent { get; set; } = 2.7;
    public double NoiseSigmaDb { get; set; } = 4;
    public double FloorAttenuationDb { get; set; } = 15;
    public double DropRate { get; set; } = 0.1;
    public double MinRssi { get; set; } = -100;
    public double CarryHeight { get; set; } = 1.0;
    public int Seed { get; set; } = 42;
}
