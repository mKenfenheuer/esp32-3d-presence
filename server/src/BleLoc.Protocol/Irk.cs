// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;

namespace BleLoc.Protocol;

/// <summary>
/// Resolvable private address functions after Bluetooth Core Specification
/// Vol 3, Part H, 2.2.2. All byte arrays are MSB first.
/// </summary>
public static class Irk
{
    /// <summary>ah(k, r) = e(k, r') mod 2^24 with r' = 13 zero bytes || prand.</summary>
    public static byte[] Ah(ReadOnlySpan<byte> irk, ReadOnlySpan<byte> prand)
    {
        if (irk.Length != 16) throw new ArgumentException("IRK must be 16 bytes.", nameof(irk));
        if (prand.Length != 3) throw new ArgumentException("prand must be 3 bytes.", nameof(prand));

        Span<byte> block = stackalloc byte[16];
        prand.CopyTo(block[13..]);
        using var aes = Aes.Create();
        aes.Key = irk.ToArray();
        var output = aes.EncryptEcb(block, PaddingMode.None);
        return output[13..];
    }

    /// <summary>True if the 6-byte address is a resolvable private address that this IRK resolves.</summary>
    public static bool Resolves(ReadOnlySpan<byte> irk, ReadOnlySpan<byte> address)
    {
        if (address.Length != 6 || !IsResolvablePrivate(address)) return false;
        var hash = Ah(irk, address[..3]);
        return hash.AsSpan().SequenceEqual(address[3..]);
    }

    /// <summary>Two most significant bits 01 mark a resolvable private address.</summary>
    public static bool IsResolvablePrivate(ReadOnlySpan<byte> address) => (address[0] & 0xC0) == 0x40;

    /// <summary>Generates a resolvable private address for the IRK (used by the simulator).</summary>
    public static byte[] CreateResolvableAddress(ReadOnlySpan<byte> irk)
    {
        var prand = RandomNumberGenerator.GetBytes(3);
        prand[0] = (byte)((prand[0] & 0x3F) | 0x40);
        var hash = Ah(irk, prand);
        return [.. prand, .. hash];
    }
}
