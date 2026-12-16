// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol;
using BleLoc.Protocol.V1;

namespace BleLoc.Simulation;

/// <summary>
/// Reference implementation of the node-side device id derivation (docs/protocol.md,
/// "Device ids"). The simulator uses it to behave like the firmware.
/// </summary>
public static class AdvertDecoder
{
    public static Measurement? Decode(byte[] address, bool randomAddress, byte[]? manufacturerData, int rssi, int? txPower,
        IReadOnlyList<(string Id, byte[] Irk)> irks, bool reportUnresolvedRpa)
    {
        var m = new Measurement { Rssi = rssi };
        var hex = Hex.Lower(address);

        if (randomAddress && Irk.IsResolvablePrivate(address))
        {
            foreach (var (id, irk) in irks)
            {
                if (!Irk.Resolves(irk, address)) continue;
                m.DeviceId = DeviceIds.ForIrk(id);
                return m;
            }
        }

        if (manufacturerData is { Length: >= 4 } md && md[0] == 0x4C && md[1] == 0x00)
        {
            if (md[2] == 0x02 && md[3] == 0x15 && md.Length >= 25)
            {
                var uuid = new Guid(md.AsSpan(4, 16), bigEndian: true);
                var major = (md[20] << 8) | md[21];
                var minor = (md[22] << 8) | md[23];
                m.DeviceId = DeviceIds.ForIBeacon(uuid, major, minor);
                m.TxPower = (sbyte)md[24];
                m.HasTxPower = true;
                return m;
            }
            if (md[2] == 0x12 && md.Length >= 27)
            {
                m.DeviceId = DeviceIds.ForFindMy(address);
                m.Address = Google.Protobuf.ByteString.CopyFrom(address);
                m.AddressType = 1;
                m.FindmyStatus = md[4];
                m.FindmyKeyFragment = Google.Protobuf.ByteString.CopyFrom(md, 5, 22);
                return m;
            }
        }

        if (!randomAddress || (address[0] & 0xC0) == 0xC0)
        {
            m.DeviceId = DeviceIds.ForMac(address);
            if (txPower is not null) { m.TxPower = txPower.Value; m.HasTxPower = true; }
            return m;
        }

        if (Irk.IsResolvablePrivate(address) && reportUnresolvedRpa)
        {
            m.DeviceId = DeviceIds.Rpa + hex;
            return m;
        }
        return null;
    }
}
