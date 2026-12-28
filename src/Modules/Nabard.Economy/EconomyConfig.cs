using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nabard.Economy;

/// <summary>Gold, gems, steel and at most one chest (type 0 to 4).</summary>
public sealed record Reward(long Gold = 0, long Gems = 0, long Steel = 0, int? Chest = null, Dictionary<string, int>? Cards = null)
{
    [JsonIgnore] public bool Empty => Gold == 0 && Gems == 0 && Steel == 0 && Chest is null && (Cards is null || Cards.Count == 0);
}

/// <summary>Every number of the economy. The defaults are the numbers of Meta.cs in the game; the panel publishes other ones.</summary>
public sealed class EconomyConfig
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public static readonly string[] Rarities = ["عادی", "کمیاب", "حماسی", "افسانه‌ای"];

    public Reward Start { get; set; } = new(2500, 100, 200);
    public int[] Arenas { get; set; } = [0, 300, 600, 1000, 1400, 1800, 2300, 2800, 3400, 4000, 4600, 5200, 5800, 6400, 7000];

    public CardRules Cards { get; set; } = new();
    public sealed class CardRules
    {
        public int MaxLevel { get; set; } = 16;
        /// <summary>By rarity, common first.</summary>
        public int[] StartLevels { get; set; } = [1, 3, 6, 9];
        public double ShardBase { get; set; } = 5;
        public double ShardGrowth { get; set; } = 1.6;
        public int GoldPerShard { get; set; } = 20;
        public int[] ArmorLevels { get; set; } = [9, 11, 13];
        public int[] ArmorSteel { get; set; } = [200, 400, 800];
        public int[] PowerLevels { get; set; } = [9, 11, 13];
        /// <summary>Each step also waits for the same number of labours.</summary>
        public int[] PowerGems { get; set; } = [100, 250, 500];
        public int EvolveLevel { get; set; } = 11;
        public int EvolveGold { get; set; } = 4000;
        public int EvolveGems { get; set; } = 30;
        public int[] MasteryUses { get; set; } = [20, 60, 150];
        public int[] MasteryGold { get; set; } = [300, 900, 2500];
    }

    public BattleRules Battle { get; set; } = new();
    public sealed class BattleRules
    {
        public int WinTrophies { get; set; } = 25;
        public int TrophiesPerCrown { get; set; }
        public int LossTrophies { get; set; } = 20;
        /// <summary>A loss never drops a player below the start of the arena.</summary>
        public bool KeepArena { get; set; }
        public int WinGold { get; set; } = 150;
        public int GoldPerCrown { get; set; } = 50;
        public int LossGold { get; set; } = 40;
        public int DrawGold { get; set; } = 80;
        public int WinXp { get; set; } = 30;
        public int LossXp { get; set; } = 10;
        public int DrawXp { get; set; } = 15;
        public int XpPerCrown { get; set; } = 5;
        /// <summary>Later battles of a day still count for trophies, but bring no gold and no chest.</summary>
        public int RewardedPerDay { get; set; } = 60;
        /// <summary>Battles against the computer move trophies only below this number, so a new player can begin without waiting for a rival. 0 turns it off.</summary>
        public int SoloTrophyLimit { get; set; } = 1000;
        public int[] ChestCycle { get; set; } = [0, 0, 1, 0, 0, 1, 2, 0, 0, 1, 0, 3, 0, 1, 0, 2, 0, 0, 1, 4];
        /// <summary>The best chest comes only from this arena on (1 is the first).</summary>
        public int BestChestArena { get; set; } = 5;
    }

    public ChestType[] Chests { get; set; } =
    [
        new() { Name = "چوبی", Gems = 20, Minutes = 1, GoldFrom = 96, GoldTo = 144, GemsTo = 0, Steel = 0, Kinds = 2, Shards = [20, 10, 5, 2], Skip = [0, 0, .5, .75] },
        new() { Name = "مفرغی", Gems = 50, Minutes = 5, GoldFrom = 291, GoldTo = 437, GemsTo = 3, Steel = 15, Kinds = 3, Shards = [18, 9, 4, 2], Skip = [0, 0, .5, .75] },
        new() { Name = "سیمین", Gems = 100, Minutes = 15, GoldFrom = 557, GoldTo = 835, GemsTo = 6, Steel = 30, Kinds = 4, Shards = [15, 8, 4, 2], Skip = [0, 0, 0, .75] },
        new() { Name = "زرین", Gems = 200, Minutes = 30, GoldFrom = 882, GoldTo = 1323, GemsTo = 9, Steel = 45, Kinds = 5, Shards = [13, 6, 3, 2], Skip = [0, 0, 0, 0] },
        new() { Name = "اسطوره‌ای", Gems = 400, Minutes = 60, GoldFrom = 1261, GoldTo = 1891, GemsTo = 12, Steel = 60, Kinds = 6, Shards = [10, 5, 3, 1], Skip = [0, 0, 0, 0] }
    ];
    public sealed class ChestType
    {
        public string Name { get; set; } = "";
        /// <summary>Price in the shop.</summary>
        public int Gems { get; set; }
        public int Minutes { get; set; }
        public int GoldFrom { get; set; }
        public int GoldTo { get; set; }
        public int GemsTo { get; set; }
        public int Steel { get; set; }
        /// <summary>How many different cards.</summary>
        public int Kinds { get; set; }
        /// <summary>Shards of a drawn card, and the chance that a drawn card is put back, by rarity.</summary>
        public int[] Shards { get; set; } = [];
        public double[] Skip { get; set; } = [];
    }
    /// <summary>One gem shortens an opening chest by this many minutes.</summary>
    public int MinutesPerGem { get; set; } = 6;

    public ShopRules Shop { get; set; } = new();
    public sealed class ShopRules
    {
        public Offer[] Gold { get; set; } = [new(1000, 50), new(5000, 220), new(12000, 480)];
        public Offer[] Steel { get; set; } = [new(200, 2000), new(1000, 9000)];
        /// <summary>Three cards a day, paid in gold: how many shards and the price of one, by rarity.</summary>
        public int[] DealShards { get; set; } = [40, 12, 3, 1];
        public int[] DealPrices { get; set; } = [10, 80, 500, 6000];
    }
    /// <summary>Gold is paid in gems, steel in gold.</summary>
    public sealed record Offer(int Amount, int Price);

    public Reward[] DailyGifts { get; set; } = [new(300), new(Steel: 60), new(Gems: 15), new(800), new(Steel: 150), new(Gems: 30), new(Gems: 60)];
    public Goal[] Quest { get; set; } = [new(1, new(300)), new(3, new(Gems: 20)), new(6, new(Chest: 1)), new(10, new(Steel: 150)), new(15, new(Chest: 2)), new(25, new(Gems: 80)), new(40, new(Chest: 4))];
    public sealed record Goal(int Count, Reward Reward);

    public PassRules Pass { get; set; } = new();
    public sealed class PassRules { public int Steps { get; set; } = 20; public int CrownsPerStep { get; set; } = 8; }

    public LeagueRules League { get; set; } = new();
    public sealed class LeagueRules { public int Trophies { get; set; } = 1000; public int[] Steps { get; set; } = [3, 4, 5, 6, 7, 8, 10]; }
    /// <summary>Paid when a challenge reaches this many wins. The cup has its own reward.</summary>
    public Goal[] ChallengeRewards { get; set; } = [new(3, new(300)), new(6, new(600, 10)), new(9, new(1000, 20)), new(12, new(2000, 50))];
    public Reward CupReward { get; set; } = new(2000, 50);

    public int MissionSlots { get; set; } = 5;
    public Reward AdReward { get; set; } = new(Gems: 2);
    public int AdRewardsPerDay { get; set; } = 5;

    /// <summary>The most that is brought over from the phone's own save the first time.</summary>
    public ImportLimits Import { get; set; } = new();
    public sealed class ImportLimits { public int Gold { get; set; } = 100_000; public int Gems { get; set; } = 3_000; public int Steel { get; set; } = 20_000; public int CardLevel { get; set; } = 13; }

    /// <summary>Null when the numbers make sense, otherwise the first problem, in words.</summary>
    public string? Problem()
    {
        bool Rising(int[] a) => a.Zip(a.Skip(1)).All(p => p.First < p.Second);
        bool Four<T>(T[]? a) => a?.Length == 4;
        bool Fine(Reward? r) => r is not null && r.Gold is >= 0 and <= 1_000_000 && r.Gems is >= 0 and <= 10_000 && r.Steel is >= 0 and <= 100_000 && r.Chest is null or (>= 0 and <= 4) && (r!.Cards is null || r.Cards.All(k => BattleCore.CardIds.Contains(k.Key) && k.Value is > 0 and <= 10_000));
        if (!Fine(Start)) return "دارایی شروع درست نیست";
        if (Arenas.Length != 15 || Arenas[0] != 0 || !Rising(Arenas)) return "آستانه‌ی ۱۵ آرنا باید از صفر شروع شود و بالا برود";
        if (Cards.MaxLevel is < 2 or > 16) return "سقف سطح کارت بین ۲ و ۱۶ است";       // the battle itself knows no more
        if (!Four(Cards.StartLevels) || Cards.StartLevels.Any(l => l < 1 || l > Cards.MaxLevel)) return "سطح شروع کمیابی‌ها درست نیست";
        if (Cards.ShardBase is < 1 or > 1000 || Cards.ShardGrowth is < 1 or > 3 || Cards.GoldPerShard is < 0 or > 10_000) return "هزینه‌ی ارتقا درست نیست";
        foreach (var (levels, costs) in new[] { (Cards.ArmorLevels, Cards.ArmorSteel), (Cards.PowerLevels, Cards.PowerGems), (Cards.MasteryUses, Cards.MasteryGold) })
            if (levels.Length != 3 || costs.Length != 3 || !Rising(levels) || costs.Any(x => x < 0)) return "آبدیدگی، قدرت و مهارت هر کدام سه پله می‌خواهند";
        if (Cards.EvolveGold < 0 || Cards.EvolveGems < 0 || Cards.EvolveLevel is < 1 or > 16) return "هزینه‌ی تکامل درست نیست";
        if (Chests.Length != 5) return "پنج نوع صندوق لازم است";
        foreach (var k in Chests)
            if (k.Name.Length is 0 or > 30 || k.Gems < 0 || k.Minutes is < 0 or > 10_080 || k.GoldFrom < 0 || k.GoldTo < k.GoldFrom || k.GoldTo > 1_000_000 || k.GemsTo is < 0 or > 10_000 || k.Steel is < 0 or > 100_000
                || k.Kinds is < 1 or > 20 || !Four(k.Shards) || k.Shards.Any(x => x is < 1 or > 10_000) || !Four(k.Skip) || k.Skip.Any(x => x is < 0 or > .99)) return $"عددهای صندوق {k.Name} درست نیست";
        if (Battle.ChestCycle.Length is < 1 or > 200 || Battle.ChestCycle.Any(x => x is < 0 or > 4)) return "چرخه‌ی صندوق فقط عدد ۰ تا ۴ دارد";
        if (new[] { Battle.WinTrophies, Battle.TrophiesPerCrown, Battle.LossTrophies, Battle.WinGold, Battle.GoldPerCrown, Battle.LossGold, Battle.DrawGold, Battle.WinXp, Battle.LossXp, Battle.DrawXp, Battle.XpPerCrown }.Any(x => x is < 0 or > 100_000)) return "جایزه‌ی نبرد نمی‌تواند منفی باشد";
        if (Battle.RewardedPerDay is < 1 or > 1000 || MinutesPerGem is < 1 or > 1440) return "سقف روزانه یا سرعت صندوق درست نیست";
        if (Shop.Gold.Concat(Shop.Steel).Any(o => o.Amount < 1 || o.Price < 1) || !Four(Shop.DealShards) || !Four(Shop.DealPrices) || Shop.DealShards.Concat(Shop.DealPrices).Any(x => x < 1)) return "قیمت فروشگاه باید بالاتر از صفر باشد";
        if (DailyGifts.Length != 7 || !DailyGifts.All(Fine)) return "هدیه‌ی روزانه هفت روز دارد";
        if (Quest.Length != 7 || !Rising([.. Quest.Select(q => q.Count)]) || !Quest.All(q => Fine(q.Reward))) return "هفت‌خوان هفت هدف بالارونده دارد";
        if (Pass.Steps is < 1 or > 100 || Pass.CrownsPerStep < 1 || MissionSlots is < 1 or > 8) return "راه فصل یا تعداد مأموریت درست نیست";
        if (Battle.SoloTrophyLimit is < 0 or > 100_000 || League.Trophies < 0 || League.Steps.Length != 7 || League.Steps.Any(x => x is < 1 or > 100)) return "لیگ هفت پله‌ی بالاتر از صفر دارد";
        if (ChallengeRewards.Length is < 1 or > 12 || !Rising([.. ChallengeRewards.Select(g => g.Count)]) || ChallengeRewards.Any(g => g.Count is < 1 or > 12 || !Fine(g.Reward) || g.Reward.Chest is not null) || !Fine(CupReward) || CupReward.Chest is not null) return "جایزه‌ی چالش درست نیست؛ برد ۱ تا ۱۲، بالارونده و بدون صندوق";
        if (!Fine(AdReward) || AdRewardsPerDay is < 0 or > 50) return "جایزه‌ی تبلیغ درست نیست";
        return null;
    }
}
