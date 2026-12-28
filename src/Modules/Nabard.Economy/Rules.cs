namespace Nabard.Economy;

/// <summary>What the economy decides, without a clock, a database or luck of its own: easy to test and to simulate.</summary>
public static class Rules
{
    public static readonly IReadOnlyDictionary<string, int> RarityOf = BattleCore.Cards.ToDictionary(c => c.id, c => Array.IndexOf(EconomyConfig.Rarities, c.rarity));

    public static int StartLevel(EconomyConfig e, string card) => e.Cards.StartLevels[RarityOf[card]];
    public static int ShardsFor(EconomyConfig e, int level) => (int)Math.Round(e.Cards.ShardBase * Math.Pow(e.Cards.ShardGrowth, level - 1));
    public static int GoldFor(EconomyConfig e, int level) => ShardsFor(e, level) * e.Cards.GoldPerShard;

    /// <summary>0 is the first arena.</summary>
    public static int Arena(EconomyConfig e, int trophies) => Math.Max(0, Array.FindLastIndex(e.Arenas, t => trophies >= t));
    public static int PlayerLevel(int xp) => 1 + (int)Math.Sqrt(xp / 40.0);

    public static int TrophyChange(EconomyConfig e, int trophies, bool won, int crowns)
    {
        if (won) return e.Battle.WinTrophies + crowns * e.Battle.TrophiesPerCrown;
        var floor = e.Battle.KeepArena ? e.Arenas[Arena(e, trophies)] : 0;
        return -Math.Min(e.Battle.LossTrophies, Math.Max(0, trophies - floor));
    }

    /// <summary>The road of trophies: two stops in each arena.</summary>
    public const int RoadStops = 30;
    public static int RoadTrophies(EconomyConfig e, int stop)
    {
        var (i, j) = (stop / 2, stop % 2);
        var from = e.Arenas[i];
        var to = i < e.Arenas.Length - 1 ? e.Arenas[i + 1] : from + 600;
        return (from + (to - from) * (j + 1) / 3) / 10 * 10;
    }
    public static Reward RoadReward(int stop)
    {
        var i = stop / 2;
        return stop % 2 == 0 ? new(300 + i * 150) : i % 2 == 0 ? new(Gems: 10 + i * 3) : new(Steel: 60 + i * 30);
    }

    public static Reward PassReward(int step) => step % 5 == 4 ? new(Gems: 20 + step * 3) : step % 2 == 0 ? new(300 + step * 60) : new(Steel: 60 + step * 20);

    /// <summary>The seven labours start again after the seventh, harder and richer.</summary>
    public static int QuestWins(EconomyConfig e, int i) { var round = i / 7; return e.Quest[^1].Count * round * (round + 1) / 2 + e.Quest[i % 7].Count * (round + 1); }
    public static Reward QuestReward(EconomyConfig e, int i)
    {
        var (r, round) = (e.Quest[i % 7].Reward, i / 7);
        return new(r.Gold * (round + 1), r.Gems + r.Gems * round / 2, r.Steel * (round + 1), r.Chest is { } c ? Math.Min(4, c + (round > 0 ? 1 : 0)) : null);
    }

    private static readonly string[] MissionKinds = ["play", "win", "deploy", "crowns", "spell", "three", "upgrade", "chest"];
    private static readonly int[] MissionBase = [3, 2, 25, 4, 6, 1, 1, 2], MissionWeight = [3, 4, 2, 3, 2, 5, 3, 2];
    /// <summary>Endless missions, a little harder for a stronger player.</summary>
    public static Mission NewMission(PlayerState s, int level, Random luck)
    {
        var free = MissionKinds.Where(k => s.Missions.All(m => m.Kind != k)).ToArray();
        var number = s.MissionNumber++;
        var kind = free[(number * 5 + 1) % free.Length];
        var i = Array.IndexOf(MissionKinds, kind);
        var hard = 1 + Math.Min(9, level * .22) * (.75 + .5 * luck.NextDouble());
        var count = Math.Max(1, (int)Math.Round(MissionBase[i] * (kind is "three" or "upgrade" ? 1 + (hard - 1) * .45 : hard)));
        if (kind == "deploy") count = count / 5 * 5;
        var value = MissionWeight[i] * (double)count / MissionBase[i] * (1 + level * .06);
        var reward = (number % 4) switch
        {
            0 => new Reward((int)(value * 70) / 10 * 10), 1 => new(Gems: Math.Max(5, (int)(value * 4))), 2 => new(Steel: (int)(value * 16) / 5 * 5), _ => new(Chest: value < 5 ? 1 : value < 11 ? 2 : 3)
        };
        return new Mission { Kind = kind, Count = count, From = s.Counts.GetValueOrDefault(kind), Reward = reward, Xp = 15 + 5 * Math.Min(5, 1 + level / 4) };
    }

    public static Reward OpenChest(EconomyConfig e, int type, Random luck)
    {
        var k = e.Chests[type];
        var cards = new Dictionary<string, int>();
        foreach (var card in RarityOf.Keys.OrderBy(_ => luck.Next()))
        {
            if (cards.Count >= k.Kinds) break;
            if (luck.NextDouble() < k.Skip[RarityOf[card]]) continue;
            cards[card] = k.Shards[RarityOf[card]];
        }
        return new(luck.Next(k.GoldFrom, k.GoldTo + 1), luck.Next(k.GemsTo + 1), k.Steel, null, cards);
    }

    public sealed record Deal(string Card, int Shards, int Gold);
    /// <summary>The same three cards all day for everyone in one arena.</summary>
    public static List<Deal> Deals(EconomyConfig e, DateOnly day, int arena)
    {
        var pool = BattleCore.Cards.Where(c => c.arena <= arena + 1).Select(c => c.id).Order(StringComparer.Ordinal).ToList();
        var luck = new Random(day.DayNumber * 7919 + arena);
        return [.. Enumerable.Range(0, Math.Min(3, pool.Count)).Select(_ =>
        {
            var card = pool[luck.Next(pool.Count)];
            pool.Remove(card);
            var (n, each) = (e.Shop.DealShards[RarityOf[card]], e.Shop.DealPrices[RarityOf[card]]);
            return new Deal(card, n, n * each);
        })];
    }

    /// <summary>What many chests give on average, before anyone sees the new numbers.</summary>
    public static object Simulate(EconomyConfig e, int type, int times)
    {
        var luck = new Random(type + 1);
        double gold = 0, gems = 0; var shards = new double[4]; var seen = new int[4];
        for (var i = 0; i < times; i++)
        {
            var r = OpenChest(e, type, luck);
            gold += r.Gold; gems += r.Gems;
            foreach (var (card, n) in r.Cards!) shards[RarityOf[card]] += n;
            foreach (var rarity in r.Cards.Keys.Select(c => RarityOf[c]).Distinct()) seen[rarity]++;
        }
        return new { type, name = e.Chests[type].Name, gold = Math.Round(gold / times), gems = Math.Round(gems / times, 1), shards = shards.Select(s => Math.Round(s / times, 1)), chance = seen.Select(s => Math.Round(100.0 * s / times, 1)) };
    }
}

public sealed class Mission { public string Kind { get; set; } = ""; public int Count { get; set; } public int From { get; set; } public Reward Reward { get; set; } = new(); public int Xp { get; set; } }

/// <summary>The small things of one player. Kept as one JSON value in the wallet's row, so locking the wallet locks them too.</summary>
public sealed class PlayerState
{
    public List<List<string>> Decks { get; set; } = [];
    public int Deck { get; set; }
    public int Tower { get; set; }
    public int ChestTurn { get; set; }
    /// <summary>Lifetime counts: play, win, lose, crowns, deploy, spell, three, upgrade, chest.</summary>
    public Dictionary<string, int> Counts { get; set; } = [];
    public List<Mission> Missions { get; set; } = [];
    public int MissionNumber { get; set; }
    public string GiftDay { get; set; } = "";
    public int Gifts { get; set; }
    public int Quests { get; set; }
    public List<int> Road { get; set; } = [];
    public string PassSeason { get; set; } = "";
    public int PassCrowns { get; set; }
    public int PassTaken { get; set; }
    /// <summary>The day that the next counters are about.</summary>
    public string Day { get; set; } = "";
    public int Rewarded { get; set; }
    public int AdRewards { get; set; }
    public List<int> DealsTaken { get; set; } = [];

    public LeagueState League { get; set; } = new();
    public ChallengeState Challenge { get; set; } = new();
    /// <summary>A league or challenge battle that has begun. Beginning another one without its result makes it a loss.</summary>
    public Guid? Unfinished { get; set; }
    public int BestTrophies { get; set; }

    public void Roll(DateTime utc)
    {
        var day = Iran.Day(utc).ToString("yyyy-MM-dd");
        if (Day != day) (Day, Rewarded, AdRewards, DealsTaken) = (day, 0, 0, []);
        if (PassSeason != day[..7]) (PassSeason, PassCrowns, PassTaken) = (day[..7], 0, 0);
        if (League.Season != day[..7]) League = new() { Season = day[..7], Best = League.Best, Boost = League.Season == "" ? 1 : League.Level >= 5 ? 3 : League.Level >= 3 ? 2 : 1 };
    }
}

public sealed class LeagueState { public string Season { get; set; } = ""; public int Level { get; set; } public int Step { get; set; } public int Boost { get; set; } = 1; public int Best { get; set; } }
public sealed class ChallengeState { public string Id { get; set; } = ""; public int Wins { get; set; } public int Losses { get; set; } }

public static class Iran
{
    /// <summary>Iran has had no summer time since 2022, so its clock is always UTC+3:30.</summary>
    public static DateOnly Day(DateTime utc) => DateOnly.FromDateTime(utc.AddMinutes(210));
}
