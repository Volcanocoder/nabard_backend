using System.Globalization;
using System.Text;
using System.Text.Json;
using Nabard.Data;
using Nabard.Economy;
using Nabard.LiveConfig;
using Nabard.Services;
using Nabard.Shared;
using Npgsql;

namespace Nabard.Admin;

/// <summary>What the panel shows about money, shop, messages, help and events.</summary>
public sealed partial class Reports
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>What waits for a person. The panel shows it on the dashboard and beside the menu.</summary>
    public async Task<object> Waiting()
    {
        await using var c = await db.OpenConnectionAsync();
        return (await c.One("""
            select (select count(*) from purchases where status = 'stuck' or status = 'pending' and attempts > 5)::int, (select count(*) from purchases where store_refund)::int,
                   (select count(*) from tickets where status = 'open')::int, (select count(*) from reports where status = 'open')::int,
                   (select count(*) from approvals where status = 'waiting')::int, (select count(*) from wallets where flagged is not null)::int, (select count(*) from alerts where ended_at is null)::int
            """, r => new { purchases = r.GetInt32(0), refunds = r.GetInt32(1), tickets = r.GetInt32(2), reports = r.GetInt32(3), approvals = r.GetInt32(4), flagged = r.GetInt32(5), alerts = r.GetInt32(6) }))!;
    }

    // ---- economy

    private static async Task<object?> Wallet(NpgsqlConnection c, string id)
    {
        var w = await c.One("select gold, gems, steel, xp, flagged, state::text from wallets where player_id = $1", r => new { gold = r.GetInt64(0), gems = r.GetInt64(1), steel = r.GetInt64(2), xp = r.GetInt32(3), flagged = r.Maybe<string>(4), state = J(r.GetString(5)) }, id);
        if (w is null) return null;
        var cards = await c.Rows("select card, level, shards, armor, power, evolved, used from player_cards where player_id = $1 order by level desc, card", r => new { card = r.GetString(0), level = r.GetInt16(1), shards = r.GetInt32(2), armor = r.GetInt16(3), power = r.GetInt16(4), evolved = r.GetBoolean(5), used = r.GetInt32(6) }, id);
        return new { w.gold, w.gems, w.steel, w.xp, w.flagged, decks = w.state.TryGetProperty("decks", out var d) ? d : default(JsonElement?), cards };
    }

    public sealed record LedgerRow(long Id, string PlayerId, string Player, string Currency, long Delta, long Balance, string Reason, string Ref, string? Admin, DateTime At);
    public Task<Page<LedgerRow>> Ledger(string? player, string? currency, string? reason, int page) => Paged("""
        select l.id, l.player_id, p.name, l.currency, l.delta, l.balance, l.reason, l.ref, a.name, l.at from ledger l join players p on p.id = l.player_id left join admins a on a.id = l.admin_id
        where ($1::text is null or l.player_id = $1) and ($2::text is null or l.currency = $2 or $2 = 'cards' and l.currency like 'card:%') and ($3::text is null or l.reason = $3) order by l.id desc
        """, page, r => new LedgerRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetInt64(5), r.GetString(6), r.GetString(7), r.Maybe<string>(8), r.GetDateTime(9)), Empty(player), Empty(currency), Empty(reason));

    public async Task<object> EconomySummary()
    {
        await using var c = await db.OpenConnectionAsync();
        var days = await c.Rows("""
            select (at at time zone 'Asia/Tehran')::date, currency, sum(delta) filter (where delta > 0)::bigint, -sum(delta) filter (where delta < 0)::bigint from ledger
            where at > now() - interval '14 days' and currency in ('gold', 'gems', 'steel') and reason not in ('start', 'import') group by 1, 2 order by 1
            """, r => new { day = r.GetFieldValue<DateOnly>(0), currency = r.GetString(1), made = r.IsDBNull(2) ? 0 : r.GetInt64(2), spent = r.IsDBNull(3) ? 0 : r.GetInt64(3) });
        var reasons = await c.Rows("""
            select currency, reason, sum(delta)::bigint, count(*)::int from ledger where at > now() - interval '1 day' and currency in ('gold', 'gems', 'steel') group by 1, 2 order by abs(sum(delta)) desc limit 30
            """, r => new { currency = r.GetString(0), reason = r.GetString(1), sum = r.GetInt64(2), count = r.GetInt32(3) });
        var middle = await c.One("""
            select count(*)::int, coalesce(percentile_disc(.5) within group (order by gold), 0)::bigint, coalesce(percentile_disc(.5) within group (order by gems), 0)::bigint, coalesce(percentile_disc(.5) within group (order by steel), 0)::bigint from wallets
            """, r => new { wallets = r.GetInt32(0), gold = r.GetInt64(1), gems = r.GetInt64(2), steel = r.GetInt64(3) });
        return new { days, reasons, middle, limits = await Desk.Limits(c) };
    }

    /// <summary>Adds the whole ledger up again. Anyone listed here was changed outside the purse.</summary>
    public async Task<object> Balance()
    {
        await using var c = await db.OpenConnectionAsync();
        var wrong = await c.Rows("""
            with sums as (select player_id, currency, sum(delta) n from ledger group by 1, 2),
                 have as (select player_id, 'gold' currency, gold n from wallets union all select player_id, 'gems', gems from wallets union all select player_id, 'steel', steel from wallets
                          union all select player_id, 'card:' || card, shards from player_cards)
            select h.player_id, p.name, h.currency, h.n::bigint, coalesce(s.n, 0)::bigint from have h join players p on p.id = h.player_id left join sums s using (player_id, currency) where h.n <> coalesce(s.n, 0) limit 100
            """, r => new { id = r.GetString(0), name = r.GetString(1), currency = r.GetString(2), have = r.GetInt64(3), ledger = r.GetInt64(4) });
        var flagged = await c.Rows("select w.player_id, p.name, w.flagged from wallets w join players p on p.id = w.player_id where w.flagged is not null order by w.created_at desc limit 100", r => new { id = r.GetString(0), name = r.GetString(1), why = r.GetString(2) });
        return new { wrong, flagged };
    }

    public async Task<object> Approvals()
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.Rows("select id, admin_id, admin_name, action, target, target_label, reason, body::text, status, decided_by, created_at from approvals order by status = 'waiting' desc, id desc limit 50",
            r => new { id = r.GetInt64(0), adminId = r.GetInt32(1), admin = r.GetString(2), action = r.GetString(3), target = r.GetString(4), label = r.GetString(5), reason = r.GetString(6), gift = J(r.GetString(7)), status = r.GetString(8), decidedBy = r.Maybe<string>(9), at = r.GetDateTime(10) });
    }

    public async Task<List<object>> Notes(string player)
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.Rows("select admin_name, text, at from player_notes where player_id = $1 order by id desc limit 100", r => (object)new { admin = r.GetString(0), text = r.GetString(1), at = r.GetDateTime(2) }, player);
    }

    // ---- numbers in versions

    private static string BuiltIn(string kind) => kind switch { "economy" => JsonSerializer.Serialize(new EconomyConfig(), EconomyConfig.Json), "cards" => CardSet.BuiltIn.Write(), _ => throw Refused.Missing("این نوع تنظیم وجود ندارد.") };

    public async Task<object> Configs(string kind)
    {
        var builtIn = BuiltIn(kind);
        return new { versions = await ConfigStore.List(db, kind), current = await ConfigStore.Published(db, kind) is { } now ? new { version = now.Version, body = J(now.Body) } : new { version = 0, body = J(builtIn) }, builtIn = J(builtIn) };
    }
    public async Task<JsonElement> ConfigBody(string kind, int version)
    {
        if (version == 0) return J(BuiltIn(kind));
        await using var c = await db.OpenConnectionAsync();
        return J(await ConfigStore.Body(c, kind, version) ?? throw Refused.Missing("این نسخه پیدا نشد."));
    }

    public static object Simulate(JsonElement body)
    {
        EconomyConfig e;
        try { e = EconomyState.Parse(body.GetRawText()); } catch (JsonException) { throw Refused.Bad("ساختار عددها درست نیست."); }
        if (e.Problem() is { } wrong) throw Refused.Bad(wrong + ".");
        return Enumerable.Range(0, 5).Select(t => Rules.Simulate(e, t, 5000));
    }

    /// <summary>How often a card is in a ranked deck, and how often such a deck wins. Draws do not count.</summary>
    /// <summary>Arena: 1 to 15, by the trophies before the battle. Core: which numbers were in force.</summary>
    public async Task<object> CardStats(int days, int? arena, string? core)
    {
        var steps = (await ConfigStore.Published(db, "economy") is { } now ? EconomyState.Parse(now.Body) : new EconomyConfig()).Arenas;
        var (low, high) = arena is >= 1 and <= 15 ? (steps[arena.Value - 1], arena < 15 ? steps[arena.Value] : int.MaxValue) : (-1, int.MaxValue);
        await using var c = await db.OpenConnectionAsync();
        var rows = await c.Rows("""
            with decks as (select m.winner = side won, m.setup->('deck' || side) deck from matches m, generate_series(0, 1) side where m.mode = 'ranked' and m.winner >= 0 and m.ended_at > now() - $1 * interval '1 day' and ($4::text is null or m.core = $4)
                              and ($2 < 0 or exists (select 1 from match_players s where s.match_id = m.id and s.side = side and s.before >= $2 and s.before < $3)))
            select card, count(*)::int, count(*) filter (where won)::int, (select count(*) from decks)::int from decks, jsonb_array_elements_text(deck) card group by card
            """, r => new { card = r.GetString(0), decks = r.GetInt32(1), wins = r.GetInt32(2), all = r.GetInt32(3) }, Math.Clamp(days, 1, 180), low, high, Empty(core));
        var cores = await c.Rows("select core, max(ended_at) from matches where ended_at > now() - interval '180 days' group by core order by 2 desc limit 10", r => r.GetString(0));
        var total = rows.FirstOrDefault()?.all ?? 0;
        return new { decks = total, cores, cards = rows.Select(r => new { r.card, r.decks, use = Math.Round(100.0 * r.decks / total, 1), win = Math.Round(100.0 * r.wins / r.decks, 1) }) };
    }

    // ---- sales

    public async Task<object> Products()
    {
        await using var c = await db.OpenConnectionAsync();
        var sold = (await c.Rows("select sku, count(*)::int, sum(amount_rial)::bigint from purchases where status = 'granted' and granted_at > now() - interval '30 days' group by sku", r => (r.GetString(0), (Count: r.GetInt32(1), Rial: r.GetInt64(2))))).ToDictionary(x => x.Item1, x => x.Item2);
        return (await c.Rows($"select {Sales.ProductColumns} from products order by position, sku", Sales.ReadProduct)).Select(p => new { product = p, sold = sold.GetValueOrDefault(p.Sku).Count, rial = sold.GetValueOrDefault(p.Sku).Rial });
    }

    public sealed record PurchaseRow(Guid Id, string PlayerId, string Player, string Store, string Sku, string Title, long AmountRial, string Status, string? Problem, int Attempts, bool StoreRefund, JsonElement? NotReturned, DateTime CreatedAt, DateTime? GrantedAt);
    private const string PurchaseSql = """
        select b.id, b.player_id, p.name, b.store, b.sku, b.title, b.amount_rial, b.status, b.problem, b.attempts, b.store_refund, b.not_returned::text, b.created_at, b.granted_at from purchases b join players p on p.id = b.player_id
        """;
    private static PurchaseRow ReadPurchase(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt64(6), r.GetString(7), r.Maybe<string>(8), r.GetInt32(9), r.GetBoolean(10), r.IsDBNull(11) ? null : J(r.GetString(11)), r.GetDateTime(12), r.Maybe<DateTime?>(13));
    public Task<Page<PurchaseRow>> Purchases(string? q, string? status, int page) => Paged($"""
        {PurchaseSql} where ($1::text is null or lower(p.name) like $1 or b.player_id = $2 or lower(b.sku) like $1 or b.id::text = $2)
          and case $3::text when 'waiting' then b.status in ('pending', 'stuck') when 'storeRefund' then b.store_refund when null then true else $3 is null or b.status = $3 end order by b.created_at desc, b.id
        """, page, ReadPurchase, Like(q), q?.Trim().ToLowerInvariant(), Empty(status));

    public async Task<object> Money()
    {
        await using var c = await db.OpenConnectionAsync();
        var days = await c.Rows("""
            select d::date, coalesce(sum(b.amount_rial), 0)::bigint, count(b.id)::int from generate_series((now() at time zone 'Asia/Tehran')::date - 29, (now() at time zone 'Asia/Tehran')::date, interval '1 day') d
            left join purchases b on b.status = 'granted' and (b.granted_at at time zone 'Asia/Tehran')::date = d::date group by 1 order by 1
            """, r => new { date = r.GetFieldValue<DateOnly>(0), value = r.GetInt64(1), count = r.GetInt32(2) });
        var stores = await c.Rows("select store, sum(amount_rial) filter (where status = 'granted')::bigint, count(*) filter (where status = 'granted')::int, count(*) filter (where status = 'refunded')::int, count(distinct player_id) filter (where status = 'granted')::int from purchases where created_at > now() - interval '30 days' group by 1",
            r => new { store = r.GetString(0), rial = r.IsDBNull(1) ? 0 : r.GetInt64(1), count = r.GetInt32(2), refunded = r.GetInt32(3), buyers = r.GetInt32(4) });
        return new { days, stores };
    }

    /// <summary>For the accountant's spreadsheet. A leading = + - @ would run as a formula there, so such text gets a quote before it.</summary>
    public async Task<string> PurchaseCsv(DateOnly from, DateOnly to)
    {
        static string Cell(string? s) { s ??= ""; if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s; return "\"" + s.Replace("\"", "\"\"") + "\""; }
        await using var c = await db.OpenConnectionAsync();
        var rows = await c.Rows($"{PurchaseSql} where (b.created_at at time zone 'Asia/Tehran')::date between $1 and $2 order by b.created_at limit 100000", ReadPurchase, from, to);
        var text = new StringBuilder("\ufeffid,created_utc,store,sku,title,amount_rial,status,player\r\n");
        foreach (var r in rows) text.Append(CultureInfo.InvariantCulture, $"{r.Id},{r.CreatedAt:yyyy-MM-dd HH:mm:ss},{r.Store},{Cell(r.Sku)},{Cell(r.Title)},{r.AmountRial},{r.Status},{Cell(r.PlayerId)}\r\n");
        return text.ToString();
    }

    // ---- messages

    public Task<Page<object>> Messages(int page) => Paged("""
        select m.id, m.title, m.body, m.level, m.audience::text, m.grants::text, m.status, m.send_at, m.expires_at, m.sent_count, m.created_by,
               (select count(opened_at) from message_players x where x.message_id = m.id)::int, (select count(clicked_at) from message_players x where x.message_id = m.id)::int, (select count(claimed_at) from message_players x where x.message_id = m.id)::int
        from messages m order by m.id desc
        """, page, r => (object)new
    {
        id = r.GetInt64(0), title = r.GetString(1), body = r.GetString(2), level = r.GetString(3), audience = J(r.GetString(4)), grants = r.IsDBNull(5) ? (JsonElement?)null : J(r.GetString(5)), status = r.GetString(6), sendAt = r.GetDateTime(7), expiresAt = r.Maybe<DateTime?>(8),
        sent = r.GetInt32(9), by = r.GetString(10), opened = r.GetInt32(11), clicked = r.GetInt32(12), claimed = r.GetInt32(13)
    });

    // ---- help and conduct

    public Task<Page<object>> Tickets(string? q, string? status, int page) => Paged("""
        select t.id, t.player_id, p.name, t.topic, t.subject, t.status, t.urgent, a.name, t.updated_at from tickets t join players p on p.id = t.player_id left join admins a on a.id = t.assignee_id
        where ($1::text is null or lower(p.name) like $1 or lower(t.subject) like $1 or t.player_id = $2) and ($3::text is null or t.status = $3) order by t.status = 'open' desc, t.urgent and t.status = 'open' desc, t.updated_at desc
        """, page, r => (object)new { id = r.GetInt64(0), playerId = r.GetString(1), player = r.GetString(2), topic = r.GetString(3), subject = r.GetString(4), status = r.GetString(5), urgent = r.GetBoolean(6), assignee = r.Maybe<string>(7), at = r.GetDateTime(8) },
        Like(q), q?.Trim().ToLowerInvariant(), Empty(status));

    public async Task<object> Ticket(long id)
    {
        await using var c = await db.OpenConnectionAsync();
        var ticket = await c.One("""
            select t.id, t.player_id, p.name, t.topic, t.subject, t.status, t.urgent, a.name, t.assignee_id, t.purchase_id, t.created_at, p.store, p.app_version from tickets t join players p on p.id = t.player_id left join admins a on a.id = t.assignee_id where t.id = $1
            """, r => new { id = r.GetInt64(0), playerId = r.GetString(1), player = r.GetString(2), topic = r.GetString(3), subject = r.GetString(4), status = r.GetString(5), urgent = r.GetBoolean(6), assignee = r.Maybe<string>(7), assigneeId = r.Maybe<int?>(8), purchaseId = r.Maybe<Guid?>(9), createdAt = r.GetDateTime(10), store = r.Maybe<string>(11), version = r.Maybe<int?>(12) }, id) ?? throw Refused.Missing("این تیکت پیدا نشد.");
        var lines = await c.Rows("select author, name, text, at from ticket_messages where ticket_id = $1 order by id", r => new { author = r.GetString(0), name = r.GetString(1), text = r.GetString(2), at = r.GetDateTime(3) }, id);
        var purchases = await c.Rows($"{PurchaseSql} where b.player_id = $1 order by b.created_at desc limit 5", ReadPurchase, ticket.playerId);
        var replies = await c.One("select value::text from live_settings where key = 'replies'", r => r.GetString(0));
        return new { ticket, lines, purchases, replies = replies is null ? J("[]") : J(replies) };
    }

    public Task<Page<object>> PlayerReports(string? status, int page) => Paged("""
        select r.id, r.kind, r.text, r.context::text, r.status, r.decided_by, r.created_at, r.target_id, t.name, r.reporter_id, w.name,
               (select count(*) from reports o where o.target_id = r.target_id)::int, (select count(*) from reports o where o.reporter_id = r.reporter_id and o.status = 'dismissed')::int
        from reports r join players t on t.id = r.target_id join players w on w.id = r.reporter_id where r.status = 'open' or $1::text = 'all' order by r.status = 'open' desc, r.id desc
        """, page, r => (object)new
    {
        id = r.GetInt64(0), kind = r.GetString(1), text = r.GetString(2), context = J(r.GetString(3)), status = r.GetString(4), decidedBy = r.Maybe<string>(5), at = r.GetDateTime(6), targetId = r.GetString(7), target = r.GetString(8), reporterId = r.GetString(9), reporter = r.GetString(10),
        against = r.GetInt32(11), wrongBefore = r.GetInt32(12)
    }, Empty(status));

    // ---- advertising, events, experiments

    public async Task<object> Ads()
    {
        await using var c = await db.OpenConnectionAsync();
        var places = await c.Rows("select place, title, network, format, unit_id, second_network, second_unit_id, active, trophies_from, hide_from_buyers from ad_placements order by place", r => new
        {
            place = r.GetString(0), title = r.GetString(1), network = r.GetString(2), format = r.GetString(3), unitId = r.GetString(4), secondNetwork = r.Maybe<string>(5), secondUnitId = r.Maybe<string>(6), active = r.GetBoolean(7), trophiesFrom = r.GetInt32(8), hideFromBuyers = r.GetBoolean(9)
        });
        var days = await c.Rows("select place, network, sum(views)::int, sum(clicks)::int, sum(empty)::int, sum(revenue_rial)::bigint from ad_days where day > (now() at time zone 'Asia/Tehran')::date - 7 group by 1, 2 order by 1, 2",
            r => new { place = r.GetString(0), network = r.GetString(1), views = r.GetInt32(2), clicks = r.GetInt32(3), empty = r.GetInt32(4), rial = r.GetInt64(5) });
        return new { places, days };
    }

    public async Task<object> Events()
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.Rows("""
            select e.id, e.title, e.text, e.kind, e.metric, e.goals::text, e.image, e.starts_at, e.ends_at, e.cancelled,
                   (select count(distinct s.player_id) from matches m join match_players s on s.match_id = m.id where m.mode = 'ranked' and m.ended_at >= e.starts_at and m.ended_at < e.ends_at)::int,
                   (select count(*) from player_requests q where q.key like 'event:' || e.id || ':%')::int
            from events e order by e.starts_at desc limit 100
            """, r => new
        {
            id = r.GetInt64(0), title = r.GetString(1), text = r.GetString(2), kind = r.GetString(3), metric = r.GetString(4), goals = J(r.GetString(5)), image = r.Maybe<string>(6), startsAt = r.GetDateTime(7), endsAt = r.GetDateTime(8), cancelled = r.GetBoolean(9), players = r.GetInt32(10), claimed = r.GetInt32(11)
        });
    }

    /// <summary>Compares the groups only over players who came after the start, so both groups had the same chance.</summary>
    public async Task<object> Experiments()
    {
        await using var c = await db.OpenConnectionAsync();
        var results = await c.Rows("""
            select e.key, coalesce(e.variants[1 + bucket(p.id, e.key || ':variant') % cardinality(e.variants)], ''), count(*)::int,
                   count(*) filter (where exists (select 1 from player_days d where d.player_id = p.id and d.day = (p.created_at at time zone 'Asia/Tehran')::date + 1))::int,
                   count(*) filter (where (p.created_at at time zone 'Asia/Tehran')::date < (now() at time zone 'Asia/Tehran')::date - 1)::int,
                   coalesce(sum(p.wins + p.losses), 0)::int, coalesce(sum((select sum(amount_rial) from purchases b where b.player_id = p.id and b.status = 'granted')), 0)::bigint
            from experiments e join players p on p.created_at >= e.starts_at and p.created_at < coalesce(e.ends_at, now()) and not p.imported and bucket(p.id, e.key) < e.share * 100 group by 1, 2 order by 1, 2
            """, r => new { key = r.GetString(0), variant = r.GetString(1), players = r.GetInt32(2), returned = r.GetInt32(3), couldReturn = r.GetInt32(4), battles = r.GetInt32(5), rial = r.GetInt64(6) });
        var list = await c.Rows("select key, title, variants, share, starts_at, ends_at from experiments order by starts_at desc", r => new { key = r.GetString(0), title = r.GetString(1), variants = r.GetFieldValue<string[]>(2), share = r.GetInt32(3), startsAt = r.GetDateTime(4), endsAt = r.Maybe<DateTime?>(5) });
        return list.Select(x => new { x.key, x.title, x.variants, x.share, x.startsAt, x.endsAt, results = results.Where(r => r.key == x.key) });
    }

    // ---- growth and suspicion

    public async Task<object> Growth()
    {
        await using var c = await db.OpenConnectionAsync();
        var cohorts = await c.Rows("""
            with born as (select id, (created_at at time zone 'Asia/Tehran')::date d from players where created_at > now() - interval '32 days' and not imported)
            select d, count(*)::int, count(*) filter (where exists (select 1 from player_days x where x.player_id = id and x.day = d + 1))::int, count(*) filter (where exists (select 1 from player_days x where x.player_id = id and x.day = d + 7))::int,
                   count(*) filter (where exists (select 1 from player_days x where x.player_id = id and x.day = d + 30))::int from born group by d order by d desc
            """, r => new { day = r.GetFieldValue<DateOnly>(0), players = r.GetInt32(1), day1 = r.GetInt32(2), day7 = r.GetInt32(3), day30 = r.GetInt32(4) });
        var versions = await c.Rows("select coalesce(store, ''), coalesce(app_version, 0), count(*)::int from players where last_seen_at > now() - interval '30 days' and deleted_at is null group by 1, 2 order by 1, 2 desc", r => new { store = r.GetString(0), version = r.GetInt32(1), players = r.GetInt32(2) });
        var sources = await c.Rows("select coalesce(source, ''), count(*)::int, count(*) filter (where wins + losses > 0)::int, count(*) filter (where exists (select 1 from purchases b where b.player_id = p.id and b.status = 'granted'))::int from players p where created_at > now() - interval '30 days' and not imported group by 1 order by 2 desc limit 30",
            r => new { source = r.GetString(0), players = r.GetInt32(1), played = r.GetInt32(2), bought = r.GetInt32(3) });
        return new { today = Iran.Day(DateTime.UtcNow), cohorts, versions, sources };
    }

    /// <summary>Not proof of anything: a list of where to look first.</summary>
    public async Task<object> Suspicious()
    {
        await using var c = await db.OpenConnectionAsync();
        var pairs = await c.Rows("""
            select a.player_id, x.name, b.player_id, y.name, count(*)::int, count(*) filter (where m.winner = a.side)::int
            from matches m join match_players a on a.match_id = m.id join match_players b on b.match_id = m.id and b.player_id > a.player_id join players x on x.id = a.player_id join players y on y.id = b.player_id
            where m.mode = 'ranked' and m.ended_at > now() - interval '7 days' group by 1, 2, 3, 4 having count(*) >= 10 order by 5 desc limit 30
            """, r => new { a = r.GetString(0), aName = r.GetString(1), b = r.GetString(2), bName = r.GetString(3), battles = r.GetInt32(4), aWins = r.GetInt32(5) });
        var winners = await c.Rows("""
            select s.player_id, p.name, count(*)::int, count(*) filter (where m.winner = s.side)::int, count(s.desync_tick)::int, avg(m.ticks / 30)::int
            from matches m join match_players s on s.match_id = m.id join players p on p.id = s.player_id where m.mode = 'ranked' and m.ended_at > now() - interval '7 days' group by 1, 2
            having count(*) >= 20 and count(*) filter (where m.winner = s.side) >= count(*) * .85 or count(s.desync_tick) >= 3 order by 5 desc, 4 desc limit 50
            """, r => new { id = r.GetString(0), name = r.GetString(1), battles = r.GetInt32(2), wins = r.GetInt32(3), desync = r.GetInt32(4), seconds = r.GetInt32(5) });
        return new { pairs, winners };
    }
}
