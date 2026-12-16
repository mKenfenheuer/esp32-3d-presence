// SPDX-License-Identifier: Apache-2.0
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace BleLoc.Protocol;

/// <summary>Frame types, see docs/protocol.md.</summary>
public enum FrameType : byte
{
    Measurements = 0x01,
    Heartbeat = 0x02,
    Hello = 0x03,
    Config = 0x04,
    Command = 0x05,
    Enrolled = 0x06,
    Ack = 0x07,
}

/// <summary>One decoded datagram without its HMAC.</summary>
public sealed record Frame(FrameType Type, NodeId Node, uint Sequence, uint Timestamp, byte[] Payload);

/// <summary>Encodes and verifies the signed UDP frame.</summary>
public static class FrameCodec
{
    public const int HeaderSize = 18;
    public const int MacSize = 16;
    public const int MaxFrameSize = 1200;
    public const int MaxPayloadSize = MaxFrameSize - HeaderSize - MacSize;
    public const byte Version = 1;
    public const int KeySize = 32;

    public static byte[] Encode(Frame frame, ReadOnlySpan<byte> key)
    {
        if (frame.Payload.Length > MaxPayloadSize)
            throw new ArgumentException($"Payload exceeds {MaxPayloadSize} bytes.", nameof(frame));

        var buffer = new byte[HeaderSize + frame.Payload.Length + MacSize];
        buffer[0] = (byte)'B';
        buffer[1] = (byte)'P';
        buffer[2] = Version;
        buffer[3] = (byte)frame.Type;
        frame.Node.WriteTo(buffer.AsSpan(4, 6));
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(10, 4), frame.Sequence);
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(14, 4), frame.Timestamp);
        frame.Payload.CopyTo(buffer.AsSpan(HeaderSize));

        var signed = buffer.AsSpan(0, HeaderSize + frame.Payload.Length);
        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(key, signed, mac);
        mac[..MacSize].CopyTo(buffer.AsSpan(HeaderSize + frame.Payload.Length));
        return buffer;
    }

    /// <summary>Parses the header without checking the HMAC. Use it to look up the node key.</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out Frame? frame)
    {
        frame = null;
        if (data.Length < HeaderSize + MacSize || data.Length > MaxFrameSize) return false;
        if (data[0] != (byte)'B' || data[1] != (byte)'P' || data[2] != Version) return false;
        var type = (FrameType)data[3];
        if (!Enum.IsDefined(type)) return false;

        frame = new Frame(
            type,
            NodeId.Read(data.Slice(4, 6)),
            BinaryPrimitives.ReadUInt32BigEndian(data.Slice(10, 4)),
            BinaryPrimitives.ReadUInt32BigEndian(data.Slice(14, 4)),
            data[HeaderSize..^MacSize].ToArray());
        return true;
    }

    /// <summary>Checks the truncated HMAC in constant time.</summary>
    public static bool Verify(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key)
    {
        if (data.Length < HeaderSize + MacSize) return false;
        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(key, data[..^MacSize], mac);
        return CryptographicOperations.FixedTimeEquals(mac[..MacSize], data[^MacSize..]);
    }

    /// <summary>First four bytes of SHA-256 over the Config payload, big-endian.</summary>
    public static uint ConfigHash(ReadOnlySpan<byte> configPayload)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(configPayload, hash);
        return BinaryPrimitives.ReadUInt32BigEndian(hash);
    }

    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(KeySize);
}
