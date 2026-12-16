// SPDX-License-Identifier: Apache-2.0
namespace BleLoc.Protocol;

public static class Hex
{
    public static string Lower(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(bytes);

    public static byte[] Parse(string hex) => Convert.FromHexString(hex.Replace(":", "").Replace("-", "").Replace(" ", ""));

    public static bool TryParse(string? hex, int length, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(hex)) return false;
        try
        {
            bytes = Parse(hex);
            return bytes.Length == length;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
