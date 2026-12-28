using System.Text.Json;
using Nabard.Data;
using Nabard.Shared;
using Npgsql;

namespace Nabard.Economy;

public sealed class OwnedCard
{
    public int Level { get; set; }
    public int Shards { get; set; }
    public int Armor { get; set; }
    public int Power { get; set; }
    public bool Evolved { get; set; }
    public int Used { get; set; }
    public int Mastery { get; set; }
    internal bool Changed;
}

public sealed class ChestSlot { public int Type { get; set; } public DateTime? StartedAt { get; set; } }

/// <summary>
/// Everything one player owns, held under one row lock. It is changed in memory and written by Close, together with
/// one ledger row for each change. Nothing else in the server writes these tables.
/// </summary>
public sealed class Purse
{
    private readonly NpgsqlConnection _c;
    private readonly EconomyConfig _e;
    private readonly long[] _have = new long[3];
    private readonly List<(string Currency, long Delta, long Balance, string Reason, string Ref, int? Admin)> _rows = [];
    private readonly Dictionary<string, OwnedCard> _cards = [];

    public static readonly string[] Currencies = ["gold", "gems", "steel"];
    private static readonly string[] Names = ["زر", "گوهر", "پولاد"];

    public string Player { get; }
    public int Trophies { get; private set; }
    public int Xp { get; set; }
    public PlayerState State { get; private set; } = new();
    public ChestSlot?[] Chests { get; } = new ChestSlot?[4];
    private bool _chestsChanged;
    public DateTime Now { get; } = DateTime.UtcNow;
    public Random Luck => Random.Shared;
    public EconomyConfig Rules => _e;

    private Purse(NpgsqlConnection c, EconomyConfig e, string player) => (_c, _e, Player) = (c, e, player);

    public long Gold => _have[0];
    public long Gems => _have[1];
    public long Steel => _have[2];
    public int Arena => Economy.Rules.Arena(_e, Trophies);
    public int Level => Economy.Rules.PlayerLevel(Xp);
    public IReadOnlyDictionary<string, OwnedCard> Owned => _cards;

    /// <summary>A card nobody touched yet is owned at its start level.</summary>
    public OwnedCard Card(string id)
    {
        if (!BattleCore.CardIds.Contains(id)) throw Refused.Bad("این کارت وجود ندارد.");
        if (!_cards.TryGetValue(id, out var card)) _cards[id] = card = new OwnedCard { Level = Economy.Rules.StartLevel(_e, id) };
        return card;
    }
    public OwnedCard Change(string id) { var card = Card(id); card.Changed = true; return card; }

    /// <summary>Locks the player's row. The first time, the wallet is made from the phone's last save, within limits.</summary>
    public static async Task<Purse> Open(NpgsqlConnection c, EconomyConfig e, string player)
    {
        var p = new Purse(c, e, player);
        if (!await p.Read())
        {
            await p.Make();
            if (!await p.Read()) throw Refused.Missing("این بازیکن پیدا نشد.");
        }
        p.State.Roll(p.Now);
        return p;
    }

    private async Task<bool> Read()
    {
        var w = await _c.One("""
            select w.gold, w.gems, w.steel, w.xp, w.state::text, p.trophies from wallets w join players p on p.id = w.player_id where w.player_id = $1 for update of w
            """, r => new { Have = new[] { r.GetInt64(0), r.GetInt64(1), r.GetInt64(2) }, Xp = r.GetInt32(3), State = r.GetString(4), Trophies = r.GetInt32(5) }, Player);
        if (w is null) return false;
        w.Have.CopyTo(_have, 0);
        (Xp, Trophies, State) = (w.Xp, w.Trophies, JsonSerializer.Deserialize<PlayerState>(w.State, EconomyConfig.Json)!);
        foreach (var (id, card) in await _c.Rows("select card, level, shards, armor, power, evolved, used, mastery from player_cards where player_id = $1",
                     r => (r.GetString(0), new OwnedCard { Level = r.GetInt16(1), Shards = r.GetInt32(2), Armor = r.GetInt16(3), Power = r.GetInt16(4), Evolved = r.GetBoolean(5), Used = r.GetInt32(6), Mastery = r.GetInt16(7) }), Player)) _cards[id] = card;
        foreach (var (slot, chest) in await _c.Rows("select slot, type, started_at from player_chests where player_id = $1", r => (r.GetInt16(0), new ChestSlot { Type = r.GetInt16(1), StartedAt = r.Maybe<DateTime?>(2) }), Player)) Chests[slot] = chest;
        return true;
    }

    private async Task Make()
    {
        var known = await _c.One("select profile from players where id = $1", r => new { Profile = r.Maybe<string>(0) }, Player);
        if (known is null) return;
        var old = PhoneSave.Read(known.Profile, _e);
        var made = await _c.Run("insert into wallets (player_id, gold, gems, steel, xp, state, flagged) values ($1, $2, $3, $4, $5, $6::jsonb, $7) on conflict do nothing",
            Player, old.Gold, old.Gems, old.Steel, old.Xp, JsonSerializer.Serialize(old.State, EconomyConfig.Json), old.Flag);
        if (made == 0) return;                                                       // another request was faster
        var why = known.Profile is null ? "start" : "import";
        foreach (var (currency, amount) in new[] { ("gold", old.Gold), ("gems", old.Gems), ("steel", old.Steel) })
            await _c.Run("insert into ledger (player_id, currency, delta, balance, reason) values ($1, $2, $3, $3, $4)", Player, currency, amount, why);
        foreach (var (id, card) in old.Cards)
        {
            await WriteCard(id, card);
            if (card.Shards > 0) await _c.Run("insert into ledger (player_id, currency, delta, balance, reason) values ($1, $2, $3, $3, $4)", Player, "card:" + id, (long)card.Shards, why);
        }
        for (var i = 0; i < old.Chests.Count; i++) await _c.Run("insert into player_chests (player_id, slot, type) values ($1, $2, $3)", Player, (short)i, (short)old.Chests[i]);
    }

    // ---- changes

    public void Give(string currency, long amount, string reason, string @ref = "", int? admin = null)
    {
        if (amount == 0) return;
        if (amount < 0) throw new InvalidOperationException("use Take");
        var i = Array.IndexOf(Currencies, currency);
        _have[i] += amount;
        _rows.Add((currency, amount, _have[i], reason, @ref, admin));
    }

    public void Take(string currency, long amount, string reason, string @ref = "", int? admin = null)
    {
        if (amount == 0) return;
        if (amount < 0) throw new InvalidOperationException("use Give");
        var i = Array.IndexOf(Currencies, currency);
        if (_have[i] < amount) throw new Refused(409, "NOT_ENOUGH_" + currency.ToUpperInvariant(), $"{Names[i]} کافی نیست.");
        _have[i] -= amount;
        _rows.Add((currency, -amount, _have[i], reason, @ref, admin));
    }

    public void GiveShards(string id, int n, string reason, string @ref = "", int? admin = null)
    {
        if (n <= 0) return;
        var card = Change(id);
        card.Shards += n;
        _rows.Add(("card:" + id, n, card.Shards, reason, @ref, admin));
    }

    public void TakeShards(string id, int n, string reason, string @ref = "", int? admin = null)
    {
        var card = Change(id);
        if (card.Shards < n) throw new Refused(409, "NOT_ENOUGH_SHARDS", "قطعه‌ی این کارت کافی نیست.");
        card.Shards -= n;
        if (n > 0) _rows.Add(("card:" + id, -n, card.Shards, reason, @ref, admin));
    }

    /// <summary>Only for battles against the computer; the match store writes the others.</summary>
    public void MoveTrophies(int change) { _trophyMove += change; Trophies = Math.Max(0, Trophies + change); }
    private int _trophyMove;

    public bool HasRoom => Chests.Any(k => k is null);

    /// <summary>False when all four places are full.</summary>
    public bool AddChest(int type)
    {
        var i = Array.IndexOf(Chests, null);
        if (i < 0) return false;
        Chests[i] = new ChestSlot { Type = type };
        return _chestsChanged = true;
    }
    public void StartChest(int slot) { Chests[slot]!.StartedAt = Now; _chestsChanged = true; }
    public void RemoveChest(int slot) { Chests[slot] = null; _chestsChanged = true; }

    /// <summary>With mustFit a chest without room refuses everything; otherwise the chest becomes what it would have held.</summary>
    public Reward Give(Reward r, string reason, string @ref = "", bool mustFit = false, int? admin = null)
    {
        if (r.Chest is { } type && !AddChest(type))
        {
            if (mustFit) throw new Refused(409, "NO_CHEST_ROOM", "جای خالی صندوق نداری.");
            var inside = Economy.Rules.OpenChest(_e, type, Luck);
            var cards = new Dictionary<string, int>(r.Cards ?? []);
            foreach (var (id, n) in inside.Cards!) cards[id] = cards.GetValueOrDefault(id) + n;
            r = new Reward(r.Gold + inside.Gold, r.Gems + inside.Gems, r.Steel + inside.Steel, null, cards);
        }
        Give("gold", r.Gold, reason, @ref, admin);
        Give("gems", r.Gems, reason, @ref, admin);
        Give("steel", r.Steel, reason, @ref, admin);
        foreach (var (id, n) in r.Cards ?? []) GiveShards(id, n, reason, @ref, admin);
        return r;
    }

    public void Count(string kind, int n = 1) { if (n > 0) State.Counts[kind] = State.Counts.GetValueOrDefault(kind) + n; }

    // ---- writing

    public async Task Close()
    {
        while (State.Missions.Count < _e.MissionSlots) State.Missions.Add(Economy.Rules.NewMission(State, Level, Luck));
        await _c.Run("update wallets set gold = $2, gems = $3, steel = $4, xp = $5, state = $6::jsonb where player_id = $1", Player, Gold, Gems, Steel, Xp, JsonSerializer.Serialize(State, EconomyConfig.Json));
        if (_trophyMove != 0) await _c.Run("update players set trophies = greatest(0, trophies + $2) where id = $1", Player, _trophyMove);
        _trophyMove = 0;
        foreach (var (id, card) in _cards) if (card.Changed) { await WriteCard(id, card); card.Changed = false; }
        if (_chestsChanged)
        {
            await _c.Run("delete from player_chests where player_id = $1", Player);
            for (var i = 0; i < 4; i++) if (Chests[i] is { } k) await _c.Run("insert into player_chests (player_id, slot, type, started_at) values ($1, $2, $3, $4)", Player, (short)i, (short)k.Type, k.StartedAt);
            _chestsChanged = false;
        }
        if (_rows.Count > 0)
            await _c.Run("""
                insert into ledger (player_id, currency, delta, balance, reason, ref, admin_id)
                select $1, * from unnest($2::text[], $3::bigint[], $4::bigint[], $5::text[], $6::text[], $7::int[])
                """, Player, _rows.Select(r => r.Currency).ToArray(), _rows.Select(r => r.Delta).ToArray(), _rows.Select(r => r.Balance).ToArray(), _rows.Select(r => r.Reason).ToArray(), _rows.Select(r => r.Ref).ToArray(), _rows.Select(r => r.Admin).ToArray());
        _rows.Clear();
    }

    private Task<int> WriteCard(string id, OwnedCard k) => _c.Run("""
        insert into player_cards (player_id, card, level, shards, armor, power, evolved, used, mastery) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
        on conflict (player_id, card) do update set level = excluded.level, shards = excluded.shards, armor = excluded.armor, power = excluded.power, evolved = excluded.evolved, used = excluded.used, mastery = excluded.mastery
        """, Player, id, (short)k.Level, k.Shards, (short)k.Armor, (short)k.Power, k.Evolved, k.Used, (short)k.Mastery);
}

/// <summary>Reads the Profile that the phone saved. It came from the phone, so everything is limited and odd values are pointed out.</summary>
internal static class PhoneSave
{
    internal sealed class Result { public long Gold, Gems, Steel; public int Xp; public PlayerState State = new(); public string? Flag; public Dictionary<string, OwnedCard> Cards = []; public List<int> Chests = []; }

    public static Result Read(string? json, EconomyConfig e)
    {
        var fresh = new Result { Gold = e.Start.Gold, Gems = e.Start.Gems, Steel = e.Start.Steel, Chests = [0] };
        if (string.IsNullOrEmpty(json)) return fresh;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var odd = new List<string>();
            int Number(string key, int otherwise = 0) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? Math.Max(0, n) : otherwise;
            int Limited(string key, int otherwise, int limit) { var n = Number(key, otherwise); if (n > limit) odd.Add($"{key}={n}"); return Math.Min(n, limit); }
            Dictionary<string, int> Pairs(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(x => x.TryGetProperty("k", out var k) && k.ValueKind == JsonValueKind.String && x.TryGetProperty("v", out var n) && n.TryGetInt32(out _))
                    .GroupBy(x => x.GetProperty("k").GetString()!).ToDictionary(g => g.Key, g => g.First().GetProperty("v").GetInt32()) : [];
            List<string> Texts(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : [];

            var r = new Result { Gold = Limited("gold", (int)e.Start.Gold, e.Import.Gold), Gems = Limited("gems", (int)e.Start.Gems, e.Import.Gems), Steel = Limited("steel", (int)e.Start.Steel, e.Import.Steel), Xp = Math.Min(Number("xp"), 200_000) };
            var used = root.TryGetProperty("mcId", out var names) && root.TryGetProperty("mcN", out var uses) && root.TryGetProperty("mcT", out var taken) && names.ValueKind == JsonValueKind.Array && uses.ValueKind == JsonValueKind.Array && taken.ValueKind == JsonValueKind.Array
                ? names.EnumerateArray().Zip(uses.EnumerateArray(), taken.EnumerateArray()).Where(x => x.First.ValueKind == JsonValueKind.String && x.Second.TryGetInt32(out _) && x.Third.TryGetInt32(out _))
                    .GroupBy(x => x.First.GetString()!).ToDictionary(g => g.Key, g => (Uses: Math.Clamp(g.First().Second.GetInt32(), 0, 5000), Taken: Math.Clamp(g.First().Third.GetInt32(), 0, 3))) : [];
            var (levels, shards, armor, power, evolved) = (Pairs("lv"), Pairs("shards"), Pairs("ar"), Pairs("pw"), Texts("evo").ToHashSet());
            foreach (var id in BattleCore.CardIds)
            {
                var start = Rules.StartLevel(e, id);
                var level = levels.GetValueOrDefault(id, start);
                if (level > e.Import.CardLevel) odd.Add($"{id}={level}");
                var card = new OwnedCard { Level = Math.Clamp(level, start, Math.Max(start, e.Import.CardLevel)), Shards = Math.Clamp(shards.GetValueOrDefault(id), 0, 3000) };
                (int Steps, int[] Need) = (Math.Clamp(armor.GetValueOrDefault(id), 0, 3), e.Cards.ArmorLevels);
                card.Armor = Math.Min(Steps, Need.Count(n => card.Level >= n));
                card.Power = Math.Min(Math.Clamp(power.GetValueOrDefault(id), 0, 3), e.Cards.PowerLevels.Count(n => card.Level >= n));
                card.Evolved = evolved.Contains(id) && card.Level >= e.Cards.EvolveLevel;
                (card.Used, card.Mastery) = used.GetValueOrDefault(id);
                if (card.Used > 0 || card.Level != start || card.Shards > 0 || card.Armor > 0 || card.Power > 0) r.Cards[id] = card;
            }
            bool Playable(List<string> d) => d.Count == 8 && d.Distinct().Count() == 8 && d.All(BattleCore.CardIds.Contains);
            var deck = Texts("deck");
            if (Playable(deck))
            {
                r.State.Deck = Math.Min(Number("dk"), 4);
                for (var i = 0; i < 5; i++) r.State.Decks.Add(i == r.State.Deck ? deck : Texts("deckS" + i) is var other && Playable(other) ? other : []);
            }
            r.State.Tower = Math.Min(Number("towerT"), 2);
            if (root.TryGetProperty("st", out var st) && st.ValueKind == JsonValueKind.Object)
                foreach (var (from, to) in new[] { ("battles", "play"), ("wins", "win"), ("losses", "lose"), ("crowns", "crowns") })
                    if (st.TryGetProperty(from, out var v) && v.TryGetInt32(out var n) && n > 0) r.State.Counts[to] = Math.Min(n, 20_000);
            r.State.Gifts = Math.Min(Number("giftN"), 10_000);
            var season = Iran.Day(DateTime.UtcNow).ToString("yyyy-MM");
            if (root.TryGetProperty("passId", out var pass) && pass.ValueKind == JsonValueKind.String && pass.GetString() == season)
                (r.State.PassSeason, r.State.PassTaken) = (season, Math.Min(Number("passGot"), e.Pass.Steps));
            r.State.PassCrowns = r.State.PassSeason == season ? Math.Min(Number("passC"), e.Pass.Steps * e.Pass.CrownsPerStep) : 0;
            if (root.TryGetProperty("rseason", out var league) && league.ValueKind == JsonValueKind.String && league.GetString() == season)
            {
                var level = Math.Min(Number("rl"), 6);
                r.State.League = new() { Season = season, Level = level, Step = Math.Min(Number("rs"), e.League.Steps[level]), Boost = Math.Clamp(Number("rm", 1), 1, 3), Best = Math.Min(Math.Max(Number("rbest"), level), 6) };
            }
            r.State.Quests = Math.Min(Number("khan"), 70);
            r.State.Road = root.TryGetProperty("road", out var road) && road.ValueKind == JsonValueKind.Array ? [.. road.EnumerateArray().Where(x => x.TryGetInt32(out var n) && n is >= 0 and < Rules.RoadStops).Select(x => x.GetInt32()).Distinct()] : [];
            if (root.TryGetProperty("chests", out var chests) && chests.ValueKind == JsonValueKind.Array)
                r.Chests = [.. chests.EnumerateArray().Take(4).Where(x => x.TryGetProperty("t", out var t) && t.TryGetInt32(out var n) && n is >= 0 and <= 4).Select(x => x.GetProperty("t").GetInt32())];
            if (odd.Count > 0) r.Flag = "انتقال از گوشی، بالاتر از سقف: " + string.Join("، ", odd.Take(8));
            return r;
        }
        catch (Exception x) when (x is JsonException or InvalidOperationException or KeyNotFoundException) { fresh.Flag = "ذخیره‌ی گوشی خوانده نشد"; return fresh; }
    }
}
