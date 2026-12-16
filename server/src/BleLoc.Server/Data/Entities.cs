// SPDX-License-Identifier: Apache-2.0
using System.ComponentModel.DataAnnotations;

namespace BleLoc.Server.Data;

/// <summary>Point in floor plan coordinates (metres).</summary>
public readonly record struct Point2(double X, double Y);

public class Floor
{
    [Key, MaxLength(40)] public string Id { get; set; } = "";
    [MaxLength(60)] public string Name { get; set; } = "";
    /// <summary>0 = ground floor, 1 = first floor, -1 = basement. The garden is a floor of its own at level 0.</summary>
    public int Level { get; set; }
    /// <summary>Height of the floor surface above ground in metres.</summary>
    public double Elevation { get; set; }
    /// <summary>Ceiling height in metres, used for node z defaults and the stair transition.</summary>
    public double Height { get; set; } = 2.6;
    [MaxLength(60)] public string? HaFloorId { get; set; }
    /// <summary>File name of the plan image below the data directory, may be null.</summary>
    [MaxLength(200)] public string? PlanImage { get; set; }
    public int PlanWidthPx { get; set; }
    public int PlanHeightPx { get; set; }
    /// <summary>Pixels per metre of the plan image. Defines the coordinate system.</summary>
    public double PixelsPerMetre { get; set; } = 50;
    /// <summary>Plan extent in metres, used when no image exists.</summary>
    public double WidthM { get; set; } = 12;
    public double DepthM { get; set; } = 10;
    public int SortOrder { get; set; }

    public List<Room> Rooms { get; set; } = [];
    public List<Wall> Walls { get; set; } = [];
    public List<Zone> Zones { get; set; } = [];
}

public class Room
{
    [Key, MaxLength(40)] public string Id { get; set; } = "";
    [MaxLength(60)] public string Name { get; set; } = "";
    [MaxLength(40)] public string FloorId { get; set; } = "";
    public Floor? Floor { get; set; }
    [MaxLength(60)] public string? HaAreaId { get; set; }
    /// <summary>Polygon in metres, stored as JSON.</summary>
    public List<Point2> Polygon { get; set; } = [];
}

public class Wall
{
    public int Id { get; set; }
    [MaxLength(40)] public string FloorId { get; set; } = "";
    public Floor? Floor { get; set; }
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    /// <summary>Attenuation in dB, used by the simulator and the path loss prediction.</summary>
    public double AttenuationDb { get; set; } = 4;
}

public enum ZoneKind
{
    /// <summary>Connects floors of different levels.</summary>
    Stairs = 0,
    /// <summary>Connects floors of the same level, e.g. the terrace door between house and garden.</summary>
    Passage = 1,
}

public class Zone
{
    public int Id { get; set; }
    [MaxLength(40)] public string FloorId { get; set; } = "";
    public Floor? Floor { get; set; }
    public ZoneKind Kind { get; set; }
    [MaxLength(60)] public string Name { get; set; } = "";
    public List<Point2> Polygon { get; set; } = [];
}

public class Node
{
    /// <summary>Node id, 12 lowercase hex characters.</summary>
    [Key, MaxLength(12)] public string Id { get; set; } = "";
    [MaxLength(32)] public string Name { get; set; } = "";
    public byte[] Key { get; set; } = [];
    [MaxLength(40)] public string? FloorId { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }
    /// <summary>Height above the floor surface in metres.</summary>
    public double Z { get; set; } = 1.2;
    public bool Enabled { get; set; } = true;
    public bool LedEnabled { get; set; } = true;

    /// <summary>RSSI correction of this receiver in dB.</summary>
    public double RxOffset { get; set; }
    /// <summary>Path loss exponent seen by this receiver.</summary>
    public double Absorption { get; set; } = 2.7;
    public DateTime? CalibratedAt { get; set; }

    /// <summary>iBeacon major/minor of the own beacon, assigned by the server.</summary>
    public int BeaconMajor { get; set; }
    public int BeaconMinor { get; set; }

    public uint LastBootCount { get; set; }
    public uint LastSequence { get; set; }
    [MaxLength(24)] public string? Firmware { get; set; }
    [MaxLength(32)] public string? Board { get; set; }
    [MaxLength(16)] public string? Chip { get; set; }
    public DateTime? LastSeen { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public enum DeviceKind
{
    Person = 0,
    Item = 1,
}

public class TrackedDevice
{
    [Key, MaxLength(40)] public string Id { get; set; } = "";
    [MaxLength(60)] public string Name { get; set; } = "";
    public DeviceKind Kind { get; set; }
    [MaxLength(60)] public string? Person { get; set; }
    [MaxLength(60)] public string Icon { get; set; } = "mdi:cellphone";
    /// <summary>Device id as reported by the nodes, e.g. irk:max-phone, mac:..., ibeacon:..., findmy:....</summary>
    [MaxLength(80)] public string Identifier { get; set; } = "";
    /// <summary>16-byte IRK, MSB first, for irk: identifiers.</summary>
    public byte[]? Irk { get; set; }
    /// <summary>Expected RSSI at 1 m without node offset; null = default or advertised value.</summary>
    public double? RefRssi { get; set; }
    public bool HistoryEnabled { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Radio map sample: mean RSSI of one node at one surveyed point.</summary>
public class FingerprintSample
{
    public int Id { get; set; }
    [MaxLength(40)] public string FloorId { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    [MaxLength(12)] public string NodeId { get; set; } = "";
    public double MeanRssi { get; set; }
    public double StdDev { get; set; }
    public int Count { get; set; }
    /// <summary>Reference RSSI of the survey device at 1 m, to normalise other devices.</summary>
    public double DeviceRefRssi { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Fixed point with known position for validation.</summary>
public class CheckPoint
{
    public int Id { get; set; }
    [MaxLength(60)] public string Name { get; set; } = "";
    [MaxLength(40)] public string FloorId { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    [MaxLength(40)] public string? RoomId { get; set; }
}

public class ValidationResult
{
    public int Id { get; set; }
    public int CheckPointId { get; set; }
    public CheckPoint? CheckPoint { get; set; }
    [MaxLength(40)] public string DeviceId { get; set; } = "";
    public double MedianError { get; set; }
    public double P90Error { get; set; }
    public int Samples { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Stay of a device in a room.</summary>
public class RoomStay
{
    public long Id { get; set; }
    [MaxLength(40)] public string DeviceId { get; set; } = "";
    [MaxLength(40)] public string? RoomId { get; set; }
    [MaxLength(40)] public string? FloorId { get; set; }
    public DateTime From { get; set; }
    public DateTime To { get; set; }
}

/// <summary>Position sample for playback, at most one per second and device.</summary>
public class PositionSample
{
    public long Id { get; set; }
    [MaxLength(40)] public string DeviceId { get; set; } = "";
    public DateTime Time { get; set; }
    [MaxLength(40)] public string? FloorId { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Uncertainty { get; set; }
}

public class ApiKey
{
    public int Id { get; set; }
    [MaxLength(60)] public string Name { get; set; } = "";
    /// <summary>SHA-256 of the key.</summary>
    public byte[] Hash { get; set; } = [];
    [MaxLength(8)] public string Prefix { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsed { get; set; }
    public bool Revoked { get; set; }
}

public class FirmwareImage
{
    public int Id { get; set; }
    [MaxLength(100)] public string FileName { get; set; } = "";
    [MaxLength(24)] public string Version { get; set; } = "";
    [MaxLength(32)] public string? Board { get; set; }
    public byte[] Sha256 { get; set; } = [];
    public long Size { get; set; }
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
}

public class Setting
{
    [Key, MaxLength(60)] public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}
