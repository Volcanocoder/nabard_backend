#nullable enable
using System.Security.Cryptography;
using System.Text.Json;

namespace Nabard;

/// <summary>The card table and the identity of the rules this server runs.</summary>
public static class BattleCore
{
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, PropertyNameCaseInsensitive = true };

    public static readonly IReadOnlyList<CardDef> Cards = JsonSerializer.Deserialize<List<CardDef>>(Read("cards.json"), Json)!;
    public static readonly IReadOnlySet<string> CardIds = Cards.Select(c => c.id).ToHashSet();

    /// <summary>Changes whenever Battle.cs or cards.json changes. A phone with another value plays by other rules.</summary>
    public static readonly string Version = Fingerprint();

    static byte[] Read(string name)
    {
        using var s = typeof(BattleCore).Assembly.GetManifestResourceStream(name)!;
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    static string Fingerprint()
    {
        // Line endings differ between Windows and Linux copies of the same file.
        static string Clean(byte[] b) => System.Text.Encoding.UTF8.GetString(b).Replace("\r", "").TrimStart('\uFEFF');
        var bytes = System.Text.Encoding.UTF8.GetBytes(Clean(Read("Battle.cs")) + "\0" + Clean(Read("cards.json")));
        return Convert.ToHexStringLower(SHA256.HashData(bytes))[..12];
    }

    /// <summary>A fingerprint of the battlefield, bit for bit. Same formula as the first server, so old logs still compare.</summary>
    public static long Hash(Battle b)
    {
        unchecked
        {
            var h = 1469598103934665603L;
            void Mix(long v) => h = (h ^ v) * 1099511628211L;
            foreach (var e in b.ents)
            {
                Mix(e.id); Mix(e.team);
                Mix(BitConverter.SingleToInt32Bits(e.x)); Mix(BitConverter.SingleToInt32Bits(e.y)); Mix(BitConverter.SingleToInt32Bits(e.hp));
                Mix(e.alive ? 1 : 0);
            }
            for (var t = 0; t < 2; t++) Mix(BitConverter.SingleToInt32Bits(b.teams[t].farr));
            return h;
        }
    }
}
