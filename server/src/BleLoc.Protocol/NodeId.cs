// SPDX-License-Identifier: Apache-2.0
using System.Globalization;

namespace BleLoc.Protocol;

/// <summary>Six-byte node id (base MAC), printed as 12 lowercase hex characters.</summary>
public readonly record struct NodeId(ulong Value)
{
    public static NodeId Read(ReadOnlySpan<byte> bytes)
    {
        ulong v = 0;
        for (var i = 0; i < 6; i++) v = (v << 8) | bytes[i];
        return new NodeId(v);
    }

    public void WriteTo(Span<byte> target)
    {
        for (var i = 5; i >= 0; i--) target[5 - i] = (byte)(Value >> (8 * i));
    }

    public byte[] ToBytes()
    {
        var b = new byte[6];
        WriteTo(b);
        return b;
    }

    public static NodeId Parse(string text)
    {
        if (!TryParse(text, out var id)) throw new FormatException($"Invalid node id '{text}'.");
        return id;
    }

    public static bool TryParse(string? text, out NodeId id)
    {
        id = default;
        if (text is null) return false;
        var hex = text.Replace(":", "").Replace("-", "").Trim();
        if (hex.Length != 12) return false;
        if (!ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        id = new NodeId(v);
        return true;
    }

    public override string ToString() => Value.ToString("x12", CultureInfo.InvariantCulture);
}
