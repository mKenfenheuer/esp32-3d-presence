// SPDX-License-Identifier: Apache-2.0
namespace BleLoc.Server.Engine;

/// <summary>Filtered RSSI of one node for one device at the time of an update.</summary>
public readonly record struct Observation(int NodeIndex, double Rssi, double Variance);

/// <summary>One advertisement as received by a node, in engine time (seconds).</summary>
public sealed record MeasurementEvent(
    string NodeId,
    string DeviceId,
    double Rssi,
    int? TxPower,
    double Time,
    double ArrivalTime,
    byte[]? Address = null,
    uint FindMyStatus = 0,
    string? Name = null,
    bool AddressRandom = false,
    bool Connectable = false,
    uint CompanyId = 0,
    TagNetwork Tracker = TagNetwork.None,
    bool TrackerSeparated = false,
    uint TrackerInfo = 0);

/// <summary>Network a location tracker reports to, as the node recognized it (firmware 0.4.0, proto TrackerNetwork).</summary>
public enum TagNetwork
{
    None = 0,
    AppleFindMy = 1,
    GoogleFindHub = 2,
    Samsung = 3,
    Tile = 4,
    Dult = 5,
}
