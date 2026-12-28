using System.Text.Json;
using Nabard.Data;
using Nabard.Economy;
using Nabard.LiveConfig;
using Nabard.Players;
using Nabard.Shared;
using Npgsql;

namespace Nabard.Services;

/// <summary>What the game asks when it opens: events, advertising, experiments; and the account's own affairs.</summary>
public sealed class Happenings(NpgsqlDataSource db, Bank bank, EconomyState now, LiveState live, Sales sales)
{
    public sealed record Goal(int Count, Reward Reward);

    /// <summary>One call at the start instead of six.</summary>
    public async Task<object> Start(Player me, string? store, int? version, string? source, string? device)
    {
        await using var c = await db.OpenConnectionAsync();
        await c.Run("update players set store = coalesce($2, store), app_version = coalesce($3, app_version), source = coalesce(source, $4), device = coalesce($5, device) where id = $1",
            me.Id, store is not null && live.Current.Stores.ContainsKey(store) ? store.ToLowerInvariant() : null, version is > 0 and < 1_000_000 ? version : null, Names.Clean(source, 40) is { Length: > 0 } s ? s : null, Names.Clean(device, 60) is { Length: > 0 } d ? d : null);
        var ads = await Ads(c, me);
        if (ads.Count > 0) await c.Run("insert into player_ads (player_id) values ($1) on conflict do nothing", me.Id);
        var unread = await c.Rows("select count(*)::int from message_players x join messages m on m.id = x.message_id where x.player_id = $1 and x.opened_at is null and m.status = 'sent' and (m.expires_at is null or m.expires_at > now())", r => r.GetInt32(0), me.Id);
        return new
        {
            id = me.Id, name = me.Name, unread = unread[0], features = live.Current.Features, team = live.Current.Team.Contains(me.Id),
            rules = new { economy = now.Version, cards = now.Cards.Version, core = now.Cards.Core },
            events = await Events(c, me.Id), ads, closedCards = live.Current.ClosedCards, experiments = await Experiments(c, me.Id), products = await sales.ForSale(me.Id)
        };
    }

    // ---- events

    /// <summary>Counted from the saved battles, so nothing extra is written during a battle and nothing can be missed.</summary>
    private const string Progress = """
        (select count(*) filter (where e.metric = 'battles' or m.winner = s.side) + coalesce(sum(m.crowns[s.side + 1]) filter (where e.metric = 'crowns'), 0) - (count(*) filter (where e.metric = 'crowns' and m.winner = s.side))
         from match_players s join matches m on m.id = s.match_id where s.player_id = $1 and m.mode = 'ranked' and m.ended_at >= e.starts_at and m.ended_at < e.ends_at)::int
        """;

    private static async Task<List<object>> Events(NpgsqlConnection c, string player) => await c.Rows($"""
        select e.id, e.title, e.text, e.kind, e.metric, e.goals::text, e.image, e.starts_at, e.ends_at, case when e.starts_at <= now() then {Progress} else 0 end,
               array(select key from player_requests where player_id = $1 and key like 'event:' || e.id || ':%')
        from events e where not e.cancelled and e.ends_at > now() - interval '2 days' and e.starts_at < now() + interval '7 days' order by e.starts_at
        """, r =>
    {
        var taken = r.GetFieldValue<string[]>(10);
        return (object)new
        {
            id = r.GetInt64(0), title = r.GetString(1), text = r.GetString(2), kind = r.GetString(3), metric = r.GetString(4), image = r.Maybe<string>(6), startsAt = r.GetDateTime(7), endsAt = r.GetDateTime(8), done = r.GetInt32(9),
            goals = JsonSerializer.Deserialize<List<Goal>>(r.GetString(5), EconomyConfig.Json)!.Select((g, i) => new { g.Count, g.Reward, taken = taken.Any(k => k.EndsWith(":" + i)) })
        };
    }, player);

    /// <summary>Rewards wait two days after the end.</summary>
    public async Task<JsonElement> ClaimEvent(string player, long id, int goal)
    {
        Goal g;
        await using (var c = await db.OpenConnectionAsync())
        {
            var e = await c.One($"select e.goals::text, {Progress} from events e where e.id = $2 and not e.cancelled and e.starts_at <= now() and e.ends_at > now() - interval '2 days'",
                r => new { Goals = JsonSerializer.Deserialize<List<Goal>>(r.GetString(0), EconomyConfig.Json)!, Done = r.GetInt32(1) }, player, id) ?? throw Refused.Missing("این رویداد باز نیست.");
            if (goal < 0 || goal >= e.Goals.Count) throw Refused.Missing("این جایزه وجود ندارد.");
            g = e.Goals[goal];
            if (e.Done < g.Count) throw Refused.Bad("هنوز به این هدف نرسیده‌ای.");
        }
        return await bank.Act(player, $"event:{id}:{goal}", p => p.Give(g.Reward, "event", id.ToString(), mustFit: true));
    }

    // ---- advertising

    private async Task<List<object>> Ads(NpgsqlConnection c, Player me) => !live.Current.Features.Ads ? [] : await c.Rows("""
        select place, network, format, unit_id, second_network, second_unit_id from ad_placements a
        where active and trophies_from <= $2 and not (hide_from_buyers and exists (select 1 from purchases b where b.player_id = $1 and b.status = 'granted'))
        """, r => (object)new { place = r.GetString(0), network = r.GetString(1), format = r.GetString(2), unit = r.GetString(3), secondNetwork = r.Maybe<string>(4), secondUnit = r.Maybe<string>(5), test = live.Current.Team.Contains(me.Id) }, me.Id, me.Trophies);

    public sealed record AdCount(string? Place, string? Network, int Views, int Clicks, int Empty);
    /// <summary>Told by the phone, so only good for comparing places. The network's own number is the one that pays.</summary>
    public async Task CountAds(List<AdCount>? counts)
    {
        if (counts is null || counts.Count > 10) throw Refused.Bad("گزارش تبلیغ درست نیست.");
        await using var c = await db.OpenConnectionAsync();
        foreach (var a in counts.Where(a => a.Place is not null && a.Network is "adivery" or "tapsell" or "house" && a.Views is >= 0 and <= 200 && a.Clicks is >= 0 and <= 20 && a.Empty is >= 0 and <= 200))
            await c.Run("""
                insert into ad_days (day, place, network, views, clicks, empty) select (now() at time zone 'Asia/Tehran')::date, place, $2, $3, $4, $5 from ad_placements where place = $1
                on conflict (day, place, network) do update set views = ad_days.views + excluded.views, clicks = ad_days.clicks + excluded.clicks, empty = ad_days.empty + excluded.empty
                """, a.Place, a.Network, a.Views, a.Clicks, a.Empty);
    }

    // ---- experiments

    private static async Task<Dictionary<string, string>> Experiments(NpgsqlConnection c, string player) =>
        (await c.Rows("select key, variants[1 + bucket($1, key || ':variant') % cardinality(variants)] from experiments where starts_at <= now() and (ends_at is null or ends_at > now()) and bucket($1, key) < share * 100", r => (r.GetString(0), r.GetString(1)), player)).ToDictionary(x => x.Item1, x => x.Item2);

    // ---- the website's news

    public async Task<object> News()
    {
        await using var c = await db.OpenConnectionAsync();
        return new { news = await c.Rows("select id, title, text, image, published_at from news where published_at <= now() order by published_at desc limit 30", r => new { id = r.GetInt64(0), title = r.GetString(1), text = r.GetString(2), image = r.Maybe<string>(3), at = r.GetDateTime(4) }) };
    }

    // ---- a new phone, and goodbye

    /// <summary>The code that support gave. The old phone is signed out by it.</summary>
    public async Task<object> Recover(string? code)
    {
        var clean = (code ?? "").Trim().ToLowerInvariant().Replace("-", "").Replace(" ", "");
        var token = Names.NewId(32);
        await using var c = await db.OpenConnectionAsync();
        var id = clean.Length < 10 ? null : await c.One("""
            update players set token_hash = $2, recovery_hash = null, recovery_until = null where recovery_hash = $1 and recovery_until > now() and deleted_at is null returning id
            """, r => r.GetString(0), Names.HashToken(clean), Names.HashToken(token));
        if (id is null) throw Refused.Bad("این کد درست نیست یا وقتش گذشته است.");
        await c.Tell(Signals.SignedOut(id));
        return new { token, id };
    }

    /// <summary>Removes the person and keeps the records that others or the books need. Cannot be undone.</summary>
    public static async Task Erase(NpgsqlConnection c, string player)
    {
        var clan = await c.One("select coalesce(clan_id, '') from players where id = $1 and deleted_at is null for update", r => r.GetString(0), player) ?? throw Refused.Missing("این بازیکن پیدا نشد.");
        if (clan.Length > 0)
        {
            await c.Run("select 1 from clans where id = $1 for update", clan);
            await c.Run("update players set clan_id = null, clan_joined_at = null where id = $1", player);
            var next = await c.One("select id from players where clan_id = $1 order by clan_joined_at, id limit 1", r => r.GetString(0), clan);
            if (next is null) await c.Run("delete from clans where id = $1", clan);
            else await c.Run("update clans set owner_id = $2 where id = $1 and owner_id = $3", clan, next, player);
            await c.Tell(Signals.Clan(clan));
        }
        await c.Run("delete from clan_messages where player_id = $1", player);
        await c.Run("delete from tickets where player_id = $1", player);
        await c.Run("delete from player_notes where player_id = $1", player);
        await c.Run("delete from card_requests where player_id = $1", player);
        await c.Run("""
            update players set name = 'حساب حذف‌شده', name_locked = true, token_hash = $2, profile = null, trophies = 0, source = null, device = null, recovery_hash = null, deleted_at = now() where id = $1
            """, player, Names.HashToken(Names.NewId(32)));
        await c.Tell(Signals.SignedOut(player));
    }
    public Task<bool> EraseMe(string player) => db.InTransaction(async c => { await Erase(c, player); return true; });
}
