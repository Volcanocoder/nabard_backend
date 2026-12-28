using System.Text.Json;
using Nabard.Data;
using Nabard.LiveConfig;
using Nabard.Players;
using Nabard.Shared;
using Npgsql;

namespace Nabard.Economy;

/// <summary>Every way a player's belongings change. One request is one transaction under the lock of that player's wallet.</summary>
public sealed class Bank(NpgsqlDataSource db, EconomyState now, LiveState live) : IMatchRules
{
    public bool On => live.Current.Features.ServerEconomy;

    /// <summary>The same key gives the same answer again and changes nothing. The answer always carries the belongings after it.</summary>
    public Task<JsonElement> Act(string player, string key, Func<Purse, object?> work, Func<NpgsqlConnection, Task>? also = null)
    {
        if (!On) throw new Refused(409, "ECONOMY_OFF", "اقتصاد سرور هنوز روشن نشده است.");
        if (key.Length is 0 or > 80) throw Refused.Bad("سرآیند Idempotency-Key لازم است.");
        return db.InTransaction(async c =>
        {
            var purse = await Purse.Open(c, now.Economy, player);
            var before = await c.One("select answer::text from player_requests where player_id = $1 and key = $2", r => r.GetString(0), player, key);
            if (before is not null) return JsonDocument.Parse(before).RootElement.Clone();
            var result = work(purse);
            await purse.Close();
            if (also is not null) await also(c);
            var answer = JsonSerializer.Serialize(new { result, me = View(purse) }, EconomyConfig.Json);
            await c.Run("insert into player_requests (player_id, key, answer) values ($1, $2, $3::json)", player, key, answer);
            return JsonDocument.Parse(answer).RootElement.Clone();
        });
    }

    /// <summary>For the server's own reasons (a purchase, a message, an admin). True the first time this key is used.</summary>
    public static async Task<bool> Once(NpgsqlConnection c, EconomyConfig e, string player, string key, Action<Purse> work)
    {
        var purse = await Purse.Open(c, e, player);
        if (await c.Run("insert into player_requests (player_id, key, answer) values ($1, $2, '{}') on conflict do nothing", player, key) == 0) return false;
        work(purse);
        await purse.Close();
        return true;
    }

    public Task<object> Look(string player)
    {
        if (!On) throw new Refused(409, "ECONOMY_OFF", "اقتصاد سرور هنوز روشن نشده است.");
        return db.InTransaction(async c =>
        {
            var purse = await Purse.Open(c, now.Economy, player);
            await purse.Close();
            return View(purse);
        });
    }

    /// <summary>What to tell a player whose deck holds a card that is closed now, or null.</summary>
    public string? ClosedCard(IEnumerable<string> deck) => deck.FirstOrDefault(live.Current.ClosedCards.Contains) is { } id ? $"«{BattleCore.Cards.First(c => c.id == id).name}» فعلاً بسته است. کارت دیگری به جایش بگذار" : null;

    // ---- what the phone sees

    public static object View(Purse p)
    {
        var (e, s) = (p.Rules, p.State);
        return new
        {
            now = p.Now, gold = p.Gold, gems = p.Gems, steel = p.Steel, xp = p.Xp, level = p.Level, trophies = p.Trophies, arena = p.Arena + 1,
            cards = BattleCore.Cards.Select(def =>
            {
                var k = p.Card(def.id);
                var top = k.Level >= e.Cards.MaxLevel;
                return new
                {
                    def.id, k.Level, k.Shards, k.Armor, k.Power, k.Evolved, k.Used, k.Mastery, open = Open(p, def),
                    needShards = top ? (int?)null : Rules.ShardsFor(e, k.Level), needGold = top ? (int?)null : Rules.GoldFor(e, k.Level)
                };
            }),
            decks = s.Decks, deck = s.Deck, tower = s.Tower,
            chests = p.Chests.Select(k => k is null ? null : new { k.Type, k.StartedAt, readyAt = k.StartedAt?.AddMinutes(e.Chests[k.Type].Minutes) }),
            missions = s.Missions.Select(m => new { m.Kind, m.Count, done = Math.Clamp(s.Counts.GetValueOrDefault(m.Kind) - m.From, 0, m.Count), m.Reward }),
            gift = new { ready = s.GiftDay != s.Day, next = e.DailyGifts[s.Gifts % 7], day = s.Gifts % 7 + 1 },
            quest = new { step = s.Quests, wins = p.State.Counts.GetValueOrDefault("win"), need = Rules.QuestWins(e, s.Quests), reward = Rules.QuestReward(e, s.Quests) },
            road = Enumerable.Range(0, Rules.RoadStops).Select(i => new { trophies = Rules.RoadTrophies(e, i), reward = Rules.RoadReward(i), taken = s.Road.Contains(i) }),
            pass = new { season = s.PassSeason, crowns = s.PassCrowns, perStep = e.Pass.CrownsPerStep, taken = s.PassTaken, steps = Enumerable.Range(0, e.Pass.Steps).Select(Rules.PassReward) },
            deals = Rules.Deals(e, Iran.Day(p.Now), p.Arena).Select((d, i) => new { d.Card, d.Shards, d.Gold, taken = s.DealsTaken.Contains(i) }),
            stats = new { battles = s.Counts.GetValueOrDefault("play"), wins = s.Counts.GetValueOrDefault("win"), losses = s.Counts.GetValueOrDefault("lose"), crowns = s.Counts.GetValueOrDefault("crowns"), best = Math.Max(s.BestTrophies, p.Trophies) },
            league = new { s.League.Season, s.League.Level, s.League.Step, s.League.Boost, s.League.Best, need = e.League.Steps[s.League.Level], open = p.Trophies >= e.League.Trophies },
            challenge = new { s.Challenge.Id, s.Challenge.Wins, s.Challenge.Losses, open = Challenges.Open(s, p.Now), until = Challenges.WeekEnds(p.Now) },
            adRewardsLeft = Math.Max(0, e.AdRewardsPerDay - s.AdRewards)
        };
    }

    // ---- cards

    public static object? Upgrade(Purse p, string id)
    {
        var card = p.Change(id);
        if (card.Level >= p.Rules.Cards.MaxLevel) throw Refused.Bad("این کارت به آخرین سطح رسیده است.");
        var (shards, gold) = (Rules.ShardsFor(p.Rules, card.Level), Rules.GoldFor(p.Rules, card.Level));
        p.TakeShards(id, shards, "upgrade", id);
        p.Take("gold", gold, "upgrade", id);
        card.Level++;
        p.Count("upgrade");
        return new { card.Level };
    }

    public static object? Strengthen(Purse p, string id, bool armor)
    {
        var card = p.Change(id);
        var (step, levels, costs) = armor ? (card.Armor, p.Rules.Cards.ArmorLevels, p.Rules.Cards.ArmorSteel) : (card.Power, p.Rules.Cards.PowerLevels, p.Rules.Cards.PowerGems);
        if (step >= 3) throw Refused.Bad("به آخرین پله رسیده است.");
        if (card.Level < levels[step]) throw Refused.Bad($"کارت باید سطح {levels[step]} باشد.");
        if (!armor && p.State.Quests <= step) throw Refused.Bad($"اول خوان {step + 1} رستم را بگیر.");
        p.Take(armor ? "steel" : "gems", costs[step], armor ? "armor" : "power", id);
        if (armor) card.Armor++; else card.Power++;
        return null;
    }

    public static object? Evolve(Purse p, string id)
    {
        var card = p.Change(id);
        if (card.Evolved) throw Refused.Bad("این کارت تکامل یافته است.");
        if (card.Level < p.Rules.Cards.EvolveLevel) throw Refused.Bad($"کارت باید سطح {p.Rules.Cards.EvolveLevel} باشد.");
        p.Take("gold", p.Rules.Cards.EvolveGold, "evolve", id);
        p.Take("gems", p.Rules.Cards.EvolveGems, "evolve", id);
        card.Evolved = true;
        return null;
    }

    public static object? Mastery(Purse p, string id)
    {
        var card = p.Change(id);
        if (card.Mastery >= 3 || card.Used < p.Rules.Cards.MasteryUses[card.Mastery]) throw Refused.Bad("هنوز به این پله نرسیده‌ای.");
        var gold = p.Rules.Cards.MasteryGold[card.Mastery++];
        p.Give("gold", gold, "mastery", id);
        return new Reward(gold);
    }

    /// <summary>The deck every game begins with.</summary>
    public static readonly string[] FirstCards = ["rakhsh", "kaveh", "tirandaz", "separdar", "tirbaran", "kamankhaneh", "ezhdeha", "gorgan"];
    /// <summary>Playable: its arena is reached, a chest already brought it, or it is in the first deck.</summary>
    public static bool Open(Purse p, CardDef c) => c.arena <= p.Arena + 1 || FirstCards.Contains(c.id) || p.Card(c.id) is var k && (k.Shards > 0 || k.Used > 0 || k.Level > Rules.StartLevel(p.Rules, c.id));

    public static string? DeckProblem(Purse p, IReadOnlyCollection<string>? cards)
    {
        if (cards is not { Count: 8 } || cards.Distinct().Count() != 8 || !cards.All(BattleCore.CardIds.Contains)) return "دسته باید ۸ کارت متفاوت و معتبر باشد";
        var closed = BattleCore.Cards.FirstOrDefault(c => cards.Contains(c.id) && !Open(p, c));
        return closed is null ? null : $"«{closed.name}» در آرنای {closed.arena} باز می‌شود";
    }

    public static object? SaveDeck(Purse p, int slot, List<string>? cards, int? tower)
    {
        if (slot is < 0 or > 4) throw Refused.Bad("پنج جای دسته داری.");
        if (DeckProblem(p, cards) is { } why) throw Refused.Bad(why);
        while (p.State.Decks.Count <= slot) p.State.Decks.Add([]);
        p.State.Decks[slot] = cards!;
        p.State.Deck = slot;
        if (tower is >= 0 and <= 2) p.State.Tower = tower.Value;
        return null;
    }

    // ---- chests

    private static ChestSlot ChestAt(Purse p, int slot) => slot is >= 0 and <= 3 && p.Chests[slot] is { } k ? k : throw Refused.Missing("این جا صندوقی نیست.");
    private static TimeSpan Left(Purse p, ChestSlot k) => k.StartedAt is { } at ? at.AddMinutes(p.Rules.Chests[k.Type].Minutes) - p.Now : TimeSpan.FromMinutes(p.Rules.Chests[k.Type].Minutes);

    public static object? StartChest(Purse p, int slot)
    {
        var k = ChestAt(p, slot);
        if (k.StartedAt is not null) throw Refused.Bad("این صندوق در حال باز شدن است.");
        if (p.Chests.Any(x => x?.StartedAt is not null && Left(p, x) > TimeSpan.Zero)) throw Refused.Bad("یک صندوق دیگر در حال باز شدن است.");
        p.StartChest(slot);
        return null;
    }

    /// <summary>Paid: the rest of the time is bought with gems.</summary>
    public static object? OpenChest(Purse p, int slot, bool paid)
    {
        var k = ChestAt(p, slot);
        var left = Left(p, k);
        if (left > TimeSpan.Zero)
        {
            if (!paid) throw Refused.Bad("هنوز وقتش نرسیده است.");
            p.Take("gems", (long)Math.Ceiling(left.TotalMinutes / p.Rules.MinutesPerGem), "chest.speed", k.Type.ToString());
        }
        else if (k.StartedAt is null) throw Refused.Bad("اول باز کردن صندوق را شروع کن.");
        p.RemoveChest(slot);
        p.Count("chest");
        return p.Give(Rules.OpenChest(p.Rules, k.Type, p.Luck), "chest", k.Type.ToString());
    }

    // ---- the shop that takes the game's own money

    public static object? Buy(Purse p, string kind, int index)
    {
        var shop = p.Rules.Shop;
        switch (kind)
        {
            case "chest" when index is >= 0 and <= 4:
                p.Take("gems", p.Rules.Chests[index].Gems, "shop.chest", index.ToString());
                if (!p.AddChest(index)) throw new Refused(409, "NO_CHEST_ROOM", "جای خالی صندوق نداری.");
                return new Reward(Chest: index);
            case "gold" when index >= 0 && index < shop.Gold.Length:
                p.Take("gems", shop.Gold[index].Price, "shop.gold");
                return p.Give(new Reward(shop.Gold[index].Amount), "shop.gold");
            case "steel" when index >= 0 && index < shop.Steel.Length:
                p.Take("gold", shop.Steel[index].Price, "shop.steel");
                return p.Give(new Reward(Steel: shop.Steel[index].Amount), "shop.steel");
            case "deal" when index is >= 0 and <= 2:
                var deals = Rules.Deals(p.Rules, Iran.Day(p.Now), p.Arena);
                if (index >= deals.Count) goto default;
                if (p.State.DealsTaken.Contains(index)) throw Refused.Bad("این پیشنهاد را امروز خریده‌ای.");
                p.Take("gold", deals[index].Gold, "shop.deal", deals[index].Card);
                p.State.DealsTaken.Add(index);
                return p.Give(new Reward(Cards: new() { [deals[index].Card] = deals[index].Shards }), "shop.deal", deals[index].Card);
            default: throw Refused.Missing("این پیشنهاد در فروشگاه نیست.");
        }
    }

    // ---- rewards that wait to be taken

    public static object? Claim(Purse p, string what, int index)
    {
        var (e, s) = (p.Rules, p.State);
        switch (what)
        {
            case "gift":
                if (s.GiftDay == s.Day) throw Refused.Bad("هدیه‌ی امروز را گرفته‌ای.");
                s.GiftDay = s.Day;
                return p.Give(e.DailyGifts[s.Gifts++ % 7], "gift", mustFit: true);
            case "mission":
                if (index < 0 || index >= s.Missions.Count) throw Refused.Missing("این مأموریت نیست.");
                var m = s.Missions[index];
                if (s.Counts.GetValueOrDefault(m.Kind) - m.From < m.Count) throw Refused.Bad("این مأموریت هنوز تمام نشده است.");
                var got = p.Give(m.Reward, "mission", m.Kind, mustFit: true);
                p.Xp += m.Xp;
                s.Missions.RemoveAt(index);
                s.Missions.Insert(index, Rules.NewMission(s, p.Level, p.Luck));
                return got;
            case "quest":
                if (s.Counts.GetValueOrDefault("win") < Rules.QuestWins(e, s.Quests)) throw Refused.Bad("هنوز به این خوان نرسیده‌ای.");
                return p.Give(Rules.QuestReward(e, s.Quests++), "quest", s.Quests.ToString(), mustFit: true);
            case "road":
                if (index is < 0 or >= Rules.RoadStops || p.Trophies < Rules.RoadTrophies(e, index) || s.Road.Contains(index)) throw Refused.Bad("این جایزه آماده نیست.");
                s.Road.Add(index);
                return p.Give(Rules.RoadReward(index), "road", index.ToString());
            case "pass":
                if (s.PassTaken >= Math.Min(e.Pass.Steps, s.PassCrowns / e.Pass.CrownsPerStep)) throw Refused.Bad("پله‌ی تازه‌ای باز نشده است.");
                return p.Give(Rules.PassReward(s.PassTaken++), "pass", s.PassSeason + ":" + s.PassTaken);
            case "ad":
                if (s.AdRewards >= e.AdRewardsPerDay) throw Refused.Bad("جایزه‌ی تبلیغ امروز تمام شد.");
                s.AdRewards++;
                return p.Give(e.AdReward, "ad", mustFit: true);
            default: throw Refused.Missing("این جایزه وجود ندارد.");
        }
    }

    // ---- battles

    public int TrophyChange(int trophies, bool won, int crowns) => Rules.TrophyChange(now.Economy, trophies, won, crowns);

    public async Task Settle(NpgsqlConnection c, FinishedMatch m)
    {
        if (!On || m.Mode is not ("ranked" or "coop") || m.Reason is "shutdown" or "error") return;
        foreach (var seat in m.Seats.OrderBy(s => s.PlayerId, StringComparer.Ordinal))
        {
            var purse = await Purse.Open(c, now.Economy, seat.PlayerId);
            AfterBattle(purse, m.Winner < 0 ? null : m.Winner == seat.Side, m.Crowns[seat.Side], seat.Used ?? new Dictionary<string, int>(), m.Id.ToString());
            await purse.Close();
        }
    }

    public static Reward AfterBattle(Purse p, bool? won, int crowns, IReadOnlyDictionary<string, int> used, string @ref, bool chests = true)
    {
        var (b, s) = (p.Rules.Battle, p.State);
        crowns = Math.Clamp(crowns, 0, 3);
        p.Count("play"); p.Count("crowns", crowns);
        p.Count("deploy", used.Values.Sum());
        p.Count("spell", used.Where(u => BattleCore.Cards.First(x => x.id == u.Key).IsSpell).Sum(u => u.Value));
        foreach (var (card, n) in used) p.Change(card).Used += n;
        s.PassCrowns += crowns;
        if (won == true) { p.Count("win"); if (crowns == 3) p.Count("three"); }
        else if (won == false) p.Count("lose");
        s.BestTrophies = Math.Max(s.BestTrophies, p.Trophies);
        p.Xp += won switch { true => b.WinXp, false => b.LossXp, null => b.DrawXp } + crowns * b.XpPerCrown;
        if (s.Rewarded >= b.RewardedPerDay) return new Reward();
        s.Rewarded++;

        int? chest = null;
        if (won == true && chests)
        {
            var type = b.ChestCycle[s.ChestTurn % b.ChestCycle.Length];
            if (type == 4 && p.Arena + 1 < b.BestChestArena) type = 3;
            if (p.HasRoom) (chest, s.ChestTurn) = (type, s.ChestTurn + 1);       // no room: the turn waits, nothing is lost
        }
        return p.Give(new Reward(won switch { true => b.WinGold + crowns * b.GoldPerCrown, false => b.LossGold, null => b.DrawGold }, Chest: chest), "battle", @ref);
    }

    /// <summary>For the ranked queue: the deck must be the player's, and its strength is what the server knows.</summary>
    public Task<(string? Problem, int Level)> CheckDeck(string player, List<string> deck) => db.InTransaction(async c =>
    {
        var purse = await Purse.Open(c, now.Economy, player);
        var why = DeckProblem(purse, deck);
        await purse.Close();
        return (why, why is null ? (int)Math.Round(deck.Average(id => purse.Card(id).Level)) : 1);
    });

    /// <summary>A clan mate gave one card: a shard for one, a little gold for the other.</summary>
    public async Task Donated(string from, string to, string card)
    {
        if (!On) return;
        await db.InTransaction(async c =>
        {
            foreach (var player in new[] { from, to }.Order(StringComparer.Ordinal))
            {
                var purse = await Purse.Open(c, now.Economy, player);
                if (player == to) purse.GiveShards(card, 1, "clan.gift", from);
                else purse.Give("gold", 10, "clan.donate", card);
                await purse.Close();
            }
            return true;
        });
    }
}
