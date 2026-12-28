#nullable enable
using System.Text.Json;

namespace Nabard;

/// <summary>The card table in force. The built-in one is in every APK; a published one is used only between phones that say they have loaded it.</summary>
public sealed class CardSet
{
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true, PropertyNameCaseInsensitive = true };
    public static readonly CardSet BuiltIn = new(0, BattleCore.Cards);

    /// <summary>0 is the built-in table.</summary>
    public int Version { get; }
    public IReadOnlyList<CardDef> Cards { get; }
    /// <summary>Names the rules of a battle: Battle.cs, cards.json and, after a plus sign, the published table.</summary>
    public string Core => Version == 0 ? BattleCore.Version : $"{BattleCore.Version}+{Version}";

    private CardSet(int version, IReadOnlyList<CardDef> cards) => (Version, Cards) = (version, cards);
    public static CardSet Read(int version, string json) => new(version, JsonSerializer.Deserialize<List<CardDef>>(json, Json)!);
    public string Write() => JsonSerializer.Serialize(Cards, Json);

    /// <summary>Null when a battle can be fought with these cards, otherwise the first problem. Only numbers may differ from the built-in table.</summary>
    public string? Problem()
    {
        if (Cards.Count != BattleCore.Cards.Count || Cards.Select(c => c.id).Distinct().Count() != Cards.Count) return "همه‌ی کارت‌ها باید یک بار باشند";
        foreach (var c in Cards)
        {
            var was = BattleCore.Cards.FirstOrDefault(x => x.id == c.id);
            if (was is null) return $"کارت {c.id} در بازی نیست";
            if (c.type != was.type || c.rarity != was.rarity || c.targets != was.targets || c.fly != was.fly) return $"نوع، کمیابی و هدف {was.name} فقط با نسخه‌ی تازه‌ی بازی عوض می‌شود";
            if (c.cost is < 1 or > 10 || c.count is < 0 or > 20 || c.arena is < 1 or > 15) return $"هزینه، تعداد یا آرنای {was.name} بیرون از حد است";
            foreach (var (now, old) in new[] { (c.hp, was.hp), (c.dmg, was.dmg), (c.hit, was.hit), (c.speed, was.speed), (c.range, was.range) })
                if (!float.IsFinite(now) || now < 0 || (old > 0 && (now < old * .3f || now > old * 3f)) || (old == 0 && now != 0)) return $"یکی از عددهای {was.name} بیش از سه برابر با نسخه‌ی اصلی فرق دارد";
        }
        return null;
    }
}
