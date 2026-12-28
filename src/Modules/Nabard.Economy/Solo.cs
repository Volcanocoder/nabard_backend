using System.Text.Json;
using Nabard.Data;
using Nabard.LiveConfig;
using Nabard.Shared;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Nabard.Economy;

/// <summary>
/// Battles against the computer run on the phone. The server chooses the opponent and the seed, and afterwards plays the
/// phone's moves again: a result that the moves do not lead to brings nothing.
/// </summary>
public sealed class Solo(NpgsqlDataSource db, Bank bank, EconomyState now, LiveState live, ILogger<Solo> log)
{
    private static readonly JsonSerializerOptions Fields = new() { IncludeFields = true };
    private static readonly SemaphoreSlim Replays = new(1);     // never more than one core

    public sealed record Setup(List<string> deck0, List<string> deck1, int level0, int level1, int seed, int tower0, int tower1,
        Dictionary<string, int> lv0, Dictionary<string, int> arm0, Dictionary<string, int> pw0, List<string> evo0,
        string mode = "", float elixirMul = 1, float startElixir = 5, bool sudden = false, bool rage = false, bool two = false, List<string>? mate0 = null, List<string>? mate1 = null, List<string>? draft = null);
    public sealed record Move(int k, int i, float x, float y);

    /// <summary>
    /// Mode: empty, "two" (a computer on each side helps), "league", or a challenge. A draft answers with 16 cards in pairs: the player
    /// takes one of each of the first four pairs, and of the last four the first card is the player's.
    /// </summary>
    public async Task<object> Start(string player, int cards, string? mode)
    {
        if (!bank.On) throw new Refused(409, "ECONOMY_OFF", "اقتصاد سرور هنوز روشن نشده است.");
        mode ??= "";
        var kind = Challenges.All.FirstOrDefault(k => k.Id == mode);
        if (kind is null && mode is not ("" or "two" or "league")) throw Refused.Bad("این نبرد شناخته نشد.");
        var set = now.Cards.Version == cards ? now.Cards : CardSet.BuiltIn;
        return await db.InTransaction(async c =>
        {
            var p = await Purse.Open(c, now.Economy, player);
            var s = p.State;
            if (mode == "league" && p.Trophies < p.Rules.League.Trophies) throw Refused.Bad($"لیگ از {p.Rules.League.Trophies} نشان باز می‌شود.");
            if (kind is not null && !Challenges.Open(s, p.Now).Contains(mode)) throw Refused.Bad("این چالش هفته‌ی دیگری باز می‌شود.");
            if (kind is { Draft: true } && s.Unfinished is { } same)       // the window was closed or the answer got lost: the same cards again
            {
                var kept = await c.One("select setup::text, core from solo_battles where id = $1 and finished_at is null and created_at > now() - interval '2 minutes' and setup->>'mode' = 'draft'", r => new { Setup = r.GetString(0), Core = r.GetString(1) }, same);
                if (kept is not null && kept.Core == set.Core) return new { id = same, setup = JsonSerializer.Deserialize<Setup>(kept.Setup, Fields), cards = set.Version };
            }
            await Forfeit(c, p);

            var deck = s.Decks.ElementAtOrDefault(s.Deck) is { Count: 8 } own && Bank.DeckProblem(p, own) is null ? own : [.. Bank.FirstCards];
            if (kind is not { Draft: true } && bank.ClosedCard(deck) is { } closed) throw Refused.Bad(closed);
            var cap = kind?.Cap ?? 0;
            var level = cap > 0 ? cap : (int)Math.Round(deck.Average(id => p.Card(id).Level));
            var foe = cap > 0 ? cap : Math.Clamp(level - p.Luck.Next(2) - (s.Counts.GetValueOrDefault("play") < 2 ? 2 : 0) + (kind?.Foe ?? 0), 1, 16);     // the first two are easy
            var draft = kind is { Draft: true } ? set.Cards.Where(k => !live.Current.ClosedCards.Contains(k.id)).OrderBy(_ => p.Luck.Next()).Take(16).Select(k => k.id).ToList() : null;
            var mine = draft ?? deck;
            Dictionary<string, int> Of(Func<OwnedCard, int> what, int capped) => mine.ToDictionary(id => id, id => cap > 0 ? capped : what(p.Card(id)));
            var setup = new Setup(draft is null ? deck : [], draft is not null ? [] : kind is { Mirror: true } ? deck : ComputerDeck(p.Luck, set), level, foe, p.Luck.Next(1, int.MaxValue), s.Tower, p.Luck.Next(3),
                Of(k => k.Level, cap), Of(k => k.Armor, 0), Of(k => k.Power, 0), [.. mine.Where(id => p.Card(id).Evolved).Take(draft is null ? 2 : 0)],
                mode, kind?.Elixir ?? 1, kind?.Start ?? 5, kind?.Sudden ?? false, kind?.Rage ?? false, mode == "two", mode == "two" ? ComputerDeck(p.Luck, set) : null, mode == "two" ? ComputerDeck(p.Luck, set) : null, draft);
            var id = Guid.CreateVersion7();
            if (kind is not null || mode == "league") s.Unfinished = id;
            await p.Close();
            await c.Run("insert into solo_battles (id, player_id, core, setup) values ($1, $2, $3, $4::jsonb)", id, player, set.Core, JsonSerializer.Serialize(setup, Fields));
            return (object)new { id, setup, cards = set.Version };
        });
    }

    /// <summary>Closing the game in the middle of a league or challenge battle is a loss. Not when the rules changed meanwhile.</summary>
    private async Task Forfeit(Npgsql.NpgsqlConnection c, Purse p)
    {
        if (p.State.Unfinished is not { } id) return;
        p.State.Unfinished = null;
        var left = await c.One("update solo_battles set finished_at = now(), winner = 1 where id = $1 and finished_at is null returning setup->>'mode', core", r => new { Mode = r.GetString(0), Core = r.GetString(1) }, id);
        if (left is null || left.Core != BattleCore.Version && left.Core != now.Cards.Core) return;
        if (left.Mode == "league") Challenges.AfterLeague(p.Rules, p.State.League, false); else Challenges.After(p.Rules, p.State, left.Mode, false);
        p.Count("play"); p.Count("lose");
    }

    public async Task<JsonElement> Finish(string player, Guid id, List<Move>? moves, List<int>? picks, int? gaveUp, int? seen)
    {
        if (moves is null || moves.Count > 1500 || moves.Any(m => m.k is < 0 or > 12_000 || m.i is not (>= 0 and <= 3 or >= 10 and <= 12) || !(m.x is >= 0 and <= Battle.W) || !(m.y is >= 0 and <= Battle.H))) throw Refused.Bad("حرکت‌ها درست نیست.");
        if (gaveUp is < 0 or > 12_000) throw Refused.Bad("حرکت‌ها درست نیست.");
        for (var i = 1; i < moves.Count; i++) if (moves[i].k < moves[i - 1].k) throw Refused.Bad("حرکت‌ها درست نیست.");
        (string Setup, string Core, DateTime At, bool Done) row;
        await using (var c = await db.OpenConnectionAsync())
        {
            var found = await c.Rows("select setup::text, core, created_at, finished_at is not null from solo_battles where id = $1 and player_id = $2", r => (r.GetString(0), r.GetString(1), r.GetDateTime(2), r.GetBoolean(3)), id, player);
            row = found.Count == 1 ? found[0] : throw Refused.Missing("این نبرد پیدا نشد.");
        }
        if (row.Done) return await bank.Act(player, "solo:" + id, _ => throw Refused.Bad("این نبرد قبلاً حساب شده است."));     // the kept answer
        var set = row.Core == BattleCore.Version ? CardSet.BuiltIn : row.Core == now.Cards.Core ? now.Cards : throw new Refused(409, "OLD_RULES", "قانون نبرد عوض شده است؛ این نبرد حساب نمی‌شود.");
        if (row.At < DateTime.UtcNow.AddHours(-2)) throw new Refused(409, "TOO_LATE", "این نبرد قدیمی است.");

        var setup = JsonSerializer.Deserialize<Setup>(row.Setup, Fields)!;
        if (setup.draft is { } pool)
        {
            if (picks is not { Count: 4 } || picks.Any(x => x is not (0 or 1))) throw Refused.Bad("چهار کارت را برگزین.");
            int Taken(int pair) => pair < 4 ? picks[pair] : 0;
            setup = setup with { deck0 = [.. Enumerable.Range(0, 8).Select(i => pool[i * 2 + Taken(i)])], deck1 = [.. Enumerable.Range(0, 8).Select(i => pool[i * 2 + 1 - Taken(i)])] };
        }
        await Replays.WaitAsync();
        Battle b;
        try { b = await Task.Run(() => Play(setup, set, moves, gaveUp)); } finally { Replays.Release(); }
        if (DateTime.UtcNow < row.At.AddSeconds(b.ticks / 30.0 * .8)) throw Refused.Bad("این نبرد زودتر از حد ممکن تمام شده است.");

        if (seen is { } phone && phone != b.winner) log.LogWarning("Solo battle {Id}: the phone saw winner {Phone}, the server {Server}", id, phone, b.winner);

        return await bank.Act(player, "solo:" + id, p =>
        {
            if (p.State.Unfinished == id) p.State.Unfinished = null;
            bool? won = b.winner switch { 0 => true, 1 => false, _ => null };
            var plain = setup.mode is "" or "two";
            var before = p.Trophies;
            if (plain && won is { } w && p.Trophies < p.Rules.Battle.SoloTrophyLimit) p.MoveTrophies(Rules.TrophyChange(p.Rules, p.Trophies, w, b.crowns[0]));
            var xp = p.Xp;
            var reward = Bank.AfterBattle(p, won, b.crowns[0], b.plays0, id.ToString(), chests: plain);
            var prize = new Reward();
            if (setup.mode == "league") Challenges.AfterLeague(p.Rules, p.State.League, won);
            else if (!plain) prize = p.Give(Challenges.After(p.Rules, p.State, setup.mode, won), "challenge", setup.mode);
            return new { winner = b.winner, crowns = b.crowns, trophies = p.Trophies - before, xp = p.Xp - xp, reward, prize };
        }, c => c.Run("update solo_battles set finished_at = now(), winner = $2, crowns = $3 where id = $1", id, (short)b.winner, (short)b.crowns[0]));
    }

    /// <summary>Runs to its own end, or to the tick where the player gave up.</summary>
    public static Battle Play(Setup s, CardSet cards, List<Move> moves, int? gaveUp = null)
    {
        var b = new Battle(cards.Cards, new BattleConfig
        {
            deck0 = [.. s.deck0], deck1 = [.. s.deck1], level0 = s.level0, level1 = s.level1, seed = s.seed, tower0 = s.tower0, tower1 = s.tower1,
            lv0 = new(s.lv0), arm0 = new(s.arm0), pw0 = new(s.pw0), evo0 = [.. s.evo0],
            elixirMul = s.elixirMul, startElixir = s.startElixir, sudden = s.sudden, rage = s.rage, two = s.two, mate0 = s.mate0, mate1 = s.mate1
        }) { replay = [.. moves.Select(m => new RPlay { k = m.k, t = 0, i = m.i, x = m.x, y = m.y })] };
        for (var t = 0; t < (gaveUp ?? 12_000) && !b.over; t++) { b.Tick(Battle.DT); b.fx.Clear(); }
        if (gaveUp is not null && !b.over) (b.over, b.winner) = (true, 1);
        return b;
    }

    public static List<string> ComputerDeck(Random luck, CardSet set)
    {
        for (var i = 0; i < 200; i++)
        {
            var deck = set.Cards.OrderBy(_ => luck.Next()).Take(8).ToList();
            if (deck.Average(c => c.cost) is >= 3 and <= 4.4 && deck.Count(c => c.IsTroop) >= 5 && deck.Any(c => c.IsTroop && c.targets == "زمین و هوا")) return [.. deck.Select(c => c.id)];
        }
        return ["rakhsh", "kaveh", "tirandaz", "separdar", "tirbaran", "kamankhaneh", "ezhdeha", "gorgan"];
    }
}
