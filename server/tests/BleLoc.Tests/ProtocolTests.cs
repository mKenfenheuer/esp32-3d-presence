// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol;
using BleLoc.Protocol.V1;
using BleLoc.Simulation;
using Google.Protobuf;

namespace BleLoc.Tests;

/// <summary>Shared test vectors from docs/protocol.md. The firmware checks the same values.</summary>
public class ProtocolTests
{
    private static readonly byte[] Key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    [Fact]
    public void Heartbeat_payload_matches_vector()
    {
        var payload = new Heartbeat { Firmware = "0.1.0", UptimeS = 42 }.ToByteArray();
        Assert.Equal("0a05302e312e30102a", Hex.Lower(payload));
    }

    [Fact]
    public void Frame_encoding_matches_vector()
    {
        var payload = Hex.Parse("0a05302e312e30102a");
        var frame = FrameCodec.Encode(new Frame(FrameType.Heartbeat, NodeId.Parse("240ac4123456"), 7, 123456, payload), Key);
        Assert.Equal("42500102240ac4123456000000070001e2400a05302e312e30102aa46cbeafc83dd1f24e7d5cb56eac7ff0", Hex.Lower(frame));
    }

    [Fact]
    public void Frame_roundtrip_and_tamper_detection()
    {
        var frame = FrameCodec.Encode(new Frame(FrameType.Measurements, NodeId.Parse("aa:bb:cc:dd:ee:ff"), 99, 5, [1, 2, 3]), Key);
        Assert.True(FrameCodec.TryParse(frame, out var parsed));
        Assert.Equal(FrameType.Measurements, parsed!.Type);
        Assert.Equal("aabbccddeeff", parsed.Node.ToString());
        Assert.Equal(99u, parsed.Sequence);
        Assert.Equal(new byte[] { 1, 2, 3 }, parsed.Payload);
        Assert.True(FrameCodec.Verify(frame, Key));

        frame[19] ^= 0x01;
        Assert.False(FrameCodec.Verify(frame, Key));
        var otherKey = (byte[])Key.Clone();
        otherKey[0] ^= 1;
        frame[19] ^= 0x01;
        Assert.False(FrameCodec.Verify(frame, otherKey));
    }

    [Theory]
    [InlineData("")]
    [InlineData("4250")]
    [InlineData("42510102240ac4123456000000070001e2400a05302e312e30102aa46cbeafc83dd1f24e7d5cb56eac7ff0")]
    [InlineData("42500202240ac4123456000000070001e2400a05302e312e30102aa46cbeafc83dd1f24e7d5cb56eac7ff0")]
    [InlineData("42500109240ac4123456000000070001e2400a05302e312e30102aa46cbeafc83dd1f24e7d5cb56eac7ff0")]
    public void Malformed_frames_are_rejected(string hex)
    {
        Assert.False(FrameCodec.TryParse(Hex.Parse(hex), out _));
    }

    [Fact]
    public void Config_hash_matches_vector()
    {
        Assert.Equal(0x83cc9efcu, FrameCodec.ConfigHash(Hex.Parse("0a05302e312e30102a")));
    }

    [Fact]
    public void Ah_matches_bluetooth_specification_sample()
    {
        var hash = Irk.Ah(Hex.Parse("ec0234a357c8ad05341010a60a397d9b"), Hex.Parse("708194"));
        Assert.Equal("0dfbaa", Hex.Lower(hash));
        Assert.True(Irk.Resolves(Hex.Parse("ec0234a357c8ad05341010a60a397d9b"), Hex.Parse("7081940dfbaa")));
        Assert.False(Irk.Resolves(Hex.Parse("ec0234a357c8ad05341010a60a397d9b"), Hex.Parse("7081940dfbab")));
    }

    [Fact]
    public void Generated_resolvable_addresses_resolve_only_with_their_irk()
    {
        var irk = Hex.Parse("00112233445566778899aabbccddeeff");
        var other = Hex.Parse("ffeeddccbbaa99887766554433221100");
        for (var i = 0; i < 50; i++)
        {
            var address = Irk.CreateResolvableAddress(irk);
            Assert.True(Irk.IsResolvablePrivate(address));
            Assert.True(Irk.Resolves(irk, address));
            Assert.False(Irk.Resolves(other, address));
        }
    }

    [Fact]
    public void Device_ids_follow_the_documented_order()
    {
        var irk = Hex.Parse("ec0234a357c8ad05341010a60a397d9b");
        var irks = new List<(string, byte[])> { ("abcd1234", irk) };

        var resolved = AdvertDecoder.Decode(Hex.Parse("7081940dfbaa"), true, null, -60, null, irks, false);
        Assert.Equal("irk:abcd1234", resolved!.DeviceId);

        var beaconData = Hex.Parse("4c000215e2c56db5dffb48d2b060d0f5a71096e000010007c5");
        var beacon = AdvertDecoder.Decode(Hex.Parse("c11122334455"), true, beaconData, -70, null, irks, false);
        Assert.Equal("ibeacon:e2c56db5-dffb-48d2-b060-d0f5a71096e0-1-7", beacon!.DeviceId);
        Assert.Equal(-59, beacon.TxPower);

        var findMy = new byte[29];
        findMy[0] = 0x4C; findMy[2] = 0x12; findMy[3] = 0x19; findMy[4] = 0x10;
        var fm = AdvertDecoder.Decode(Hex.Parse("d2a1b3c4e5f6"), true, findMy, -80, null, irks, false);
        Assert.Equal("findmy:d2a1b3c4e5f6", fm!.DeviceId);
        Assert.Equal(0x10u, fm.FindmyStatus);
        Assert.Equal(22, fm.FindmyKeyFragment.Length);

        Assert.Equal("mac:c41a2b3c4d5e", AdvertDecoder.Decode(Hex.Parse("c41a2b3c4d5e"), true, null, -50, null, irks, false)!.DeviceId);
        Assert.Equal("mac:001a2b3c4d5e", AdvertDecoder.Decode(Hex.Parse("001a2b3c4d5e"), false, null, -50, null, irks, false)!.DeviceId);

        var unresolved = Hex.Parse("4a1122334455");
        Assert.Null(AdvertDecoder.Decode(unresolved, true, null, -50, null, irks, false));
        Assert.Equal("rpa:4a1122334455", AdvertDecoder.Decode(unresolved, true, null, -50, null, irks, true)!.DeviceId);

        // Non-resolvable private addresses (top bits 00) are never reported.
        Assert.Null(AdvertDecoder.Decode(Hex.Parse("0a1122334455"), true, null, -50, null, irks, true));
    }

    [Fact]
    public void Server_config_stays_within_nanopb_limits()
    {
        var cfg = new Config
        {
            Session = uint.MaxValue, Name = new string('x', 31), MinRssi = -100, FlushIntervalMs = 50, HeartbeatIntervalS = 10,
            BeaconEnabled = true, BeaconUuid = ByteString.CopyFrom(new byte[16]), BeaconMajor = 65535, BeaconMinor = 65535,
            BeaconTxRefRssi = -59, ForgetMs = 150000, LedEnabled = true,
        };
        for (var i = 0; i < 24; i++) cfg.Irks.Add(new KnownIrk { Id = new string('a', 15), Irk = ByteString.CopyFrom(new byte[16]) });
        for (var i = 0; i < 8; i++) cfg.IgnorePrefixes.Add(new string('p', 15));
        Assert.True(cfg.CalculateSize() <= FrameCodec.MaxPayloadSize, $"Config needs {cfg.CalculateSize()} bytes");
    }
}
