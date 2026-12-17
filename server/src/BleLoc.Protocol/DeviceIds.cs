// SPDX-License-Identifier: Apache-2.0
namespace BleLoc.Protocol;

/// <summary>Helpers for the device id scheme in docs/protocol.md.</summary>
public static class DeviceIds
{
    public const string Irk = "irk:";
    public const string IBeacon = "ibeacon:";
    public const string FindMy = "findmy:";
    public const string Mac = "mac:";
    public const string Rpa = "rpa:";
    /// <summary>Location trackers with a private address (firmware 0.4.0): Google Find Hub, Samsung, DULT, Tile.</summary>
    public const string FindHub = "fmdn:";
    public const string SmartTag = "smarttag:";
    public const string Dult = "dult:";
    public const string Tile = "tile:";

    /// <summary>Ids of trackers whose address changes; the tracker section lists them, the device setup does not.</summary>
    public static bool IsRotatingTracker(string deviceId) =>
        deviceId.StartsWith(FindHub, StringComparison.Ordinal) || deviceId.StartsWith(SmartTag, StringComparison.Ordinal)
        || deviceId.StartsWith(Dult, StringComparison.Ordinal) || deviceId.StartsWith(Tile, StringComparison.Ordinal);

    public static string ForIrk(string irkId) => Irk + irkId;

    public static string ForIBeacon(Guid uuid, int major, int minor) => $"{IBeacon}{uuid:D}-{major}-{minor}";

    public static string ForMac(ReadOnlySpan<byte> address) => Mac + Hex.Lower(address);

    public static string ForFindMy(ReadOnlySpan<byte> address) => FindMy + Hex.Lower(address);

    public static string Kind(string deviceId)
    {
        var colon = deviceId.IndexOf(':');
        return colon < 0 ? "" : deviceId[..(colon + 1)];
    }
}
