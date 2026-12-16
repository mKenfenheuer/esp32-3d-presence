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
