// SPDX-License-Identifier: Apache-2.0
using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BleLoc.Server.Services.Ui;

/// <summary>Reads pixel dimensions from PNG, JPEG, GIF, WebP and SVG headers without an imaging library.</summary>
public static partial class ImageSize
{
    public static (int Width, int Height)? Read(byte[] data, string fileName)
    {
        if (data.Length >= 24 && data[0] == 0x89 && data[1] == 'P' && data[2] == 'N' && data[3] == 'G')
            return (BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20)));
        if (data.Length >= 10 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F')
            return (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6)), BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8)));
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8) return Jpeg(data);
        if (data.Length >= 30 && data[0] == 'R' && data[1] == 'I' && data[8] == 'W' && data[9] == 'E') return WebP(data);
        if (fileName.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return Svg(System.Text.Encoding.UTF8.GetString(data));
        return null;
    }

    private static (int, int)? Jpeg(byte[] d)
    {
        var i = 2;
        while (i + 9 < d.Length)
        {
            if (d[i] != 0xFF) { i++; continue; }
            var marker = d[i + 1];
            var len = (d[i + 2] << 8) | d[i + 3];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                return ((d[i + 7] << 8) | d[i + 8], (d[i + 5] << 8) | d[i + 6]);
            i += 2 + len;
        }
        return null;
    }

    private static (int, int)? WebP(byte[] d)
    {
        var chunk = System.Text.Encoding.ASCII.GetString(d, 12, 4);
        return chunk switch
        {
            "VP8X" => (1 + (d[24] | d[25] << 8 | d[26] << 16), 1 + (d[27] | d[28] << 8 | d[29] << 16)),
            "VP8 " => (BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(26)) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(28)) & 0x3FFF),
            "VP8L" => (1 + ((d[22] << 8 | d[21]) & 0x3FFF), 1 + (((d[24] & 0xF) << 10) | (d[23] << 2) | ((d[22] & 0xC0) >> 6))),
            _ => null,
        };
    }

    private static (int, int)? Svg(string text)
    {
        var w = SvgAttr().Match(text) is { Success: true } wm ? wm : null;
        var vb = ViewBox().Match(text);
        if (vb.Success)
        {
            var parts = vb.Groups[1].Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4 && double.TryParse(parts[2], CultureInfo.InvariantCulture, out var vw) && double.TryParse(parts[3], CultureInfo.InvariantCulture, out var vh))
                return ((int)Math.Round(vw), (int)Math.Round(vh));
        }
        if (w is not null && double.TryParse(w.Groups[1].Value, CultureInfo.InvariantCulture, out var ww) && double.TryParse(w.Groups[2].Value, CultureInfo.InvariantCulture, out var hh))
            return ((int)ww, (int)hh);
        return null;
    }

    [GeneratedRegex("<svg[^>]*?width=\"([0-9.]+)[a-z]*\"[^>]*?height=\"([0-9.]+)[a-z]*\"", RegexOptions.IgnoreCase)]
    private static partial Regex SvgAttr();

    [GeneratedRegex("viewBox=\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex ViewBox();
}
