using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Nabard.Players;

public static class Names
{
    /// <summary>One line, no control or text-direction characters, at most max letters. The half-space of Persian stays.</summary>
    public static string Clean(string? s, int max = 24)
    {
        var text = new StringBuilder();
        foreach (var ch in s ?? "")
        {
            var kind = char.GetUnicodeCategory(ch);
            if (ch == '\u200c') text.Append(ch);
            else if (kind is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) text.Append(' ');
            else if (kind is not UnicodeCategory.Format) text.Append(ch);
        }
        var clean = text.ToString().Trim();
        if (clean.Length <= max) return clean;
        return clean[..(char.IsHighSurrogate(clean[max - 1]) ? max - 1 : max)].Trim();
    }

    public static string NewId(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));
    public static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
