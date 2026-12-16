// SPDX-License-Identifier: Apache-2.0
using System.Text;
using System.Text.RegularExpressions;

namespace BleLoc.Server.Services.Ui;

public static partial class Slug
{
    /// <summary>"Küche Ost" → "kueche_ost". Used for room, floor and device ids.</summary>
    public static string From(string text, int max = 40)
    {
        var s = text.Trim().ToLowerInvariant()
            .Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss");
        s = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in s)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(c);
        s = Invalid().Replace(sb.ToString(), "_").Trim('_');
        if (s.Length > max) s = s[..max].Trim('_');
        return string.IsNullOrEmpty(s) ? "x" : s;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex Invalid();
}
