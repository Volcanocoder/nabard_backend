using System.Text.Json;
using Nabard.Data;
using Nabard.LiveConfig;
using Nabard.Shared;
using Npgsql;

namespace Nabard.Admin;

public sealed record Page<T>(List<T> Rows, bool More);
public sealed record PlayerRow(string Id, string Name, int Trophies, int Wins, int Losses, string? ClanId, string? Clan, DateTime LastSeenAt, DateTime CreatedAt, DateTime? SuspendedUntil, DateTime? MutedUntil);
public sealed record MatchPlayer(string Id, string Name, int Side, int Trophies);
public sealed record MatchRow(Guid Id, string Mode, int Winner, short[] Crowns, int Seconds, string Reason, DateTime EndedAt, List<MatchPlayer> Players, int? DesyncTick);
public sealed record ClanRow(string Id, string Name, string OwnerId, string Owner, int Members, int Trophies, int MessagesToday, DateTime CreatedAt);
public sealed record AuditRow(long Id, DateTime At, string Admin, string Action, string Target, string Label, string Reason, JsonElement Details, string Ip);
public sealed record AdminRow(int Id, string Username, string Name, string Role, bool Totp, bool Disabled, DateTime? LastLoginAt);

/// <summary>Everything the panel shows. Only reads.</summary>
public sealed partial class Reports(NpgsqlDataSource db)
{
    private const int Size = 50;
    private const string Today = "(now() at time zone 'Asia/Tehran')::date";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web), Fields = new() { IncludeFields = true };

    private async Task<Page<T>> Paged<T>(string sql, int page, Func<NpgsqlDataReader, T> read, params object?[] values)
    {
        await using var c = await db.OpenConnectionAsync();
        var rows = await c.Rows($"{sql} limit {Size + 1} offset {(Math.Clamp(page, 1, 400) - 1) * Size}", read, values);
        return new Page<T>(rows.Take(Size).ToList(), rows.Count > Size);
    }

    /// <summary>For "contains" searches: the signs that mean something to LIKE count as plain letters.</summary>
    private static string? Like(string? q) => string.IsNullOrWhiteSpace(q) ? null : "%" + q.Trim().ToLowerInvariant().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    public async Task<object> Overview()
    {
        await using var c = await db.OpenConnectionAsync();
        var live = await c.One("select coalesce(sum(online), 0)::int, coalesce(sum(battles), 0)::int, count(*)::int, max(core) from server_status where at > now() - interval '40 seconds'",
            r => new { online = r.GetInt32(0), battles = r.GetInt32(1), servers = r.GetInt32(2), core = r.Maybe<string>(3) });
        var days = await c.Rows($"""
            select d::date, (select count(*) from player_days p where p.day = d::date)::int
            from generate_series({Today} - 13, {Today}, interval '1 day') d order by 1
            """, r => new { date = r.GetFieldValue<DateOnly>(0), value = r.GetInt32(1) });
        var players = await c.One($"""
            select count(*)::int, count(*) filter (where (created_at at time zone 'Asia/Tehran')::date = {Today} and not imported)::int,
                   count(*) filter (where suspended_until > now())::int, count(*) filter (where muted_until > now())::int,
                   count(*) filter (where (created_at at time zone 'Asia/Tehran')::date = {Today} - 2 and not imported)::int,
                   count(*) filter (where (created_at at time zone 'Asia/Tehran')::date = {Today} - 2 and not imported
                                    and exists (select 1 from player_days d where d.player_id = players.id and d.day = {Today} - 1))::int
            from players
            """, r => new { total = r.GetInt32(0), today = r.GetInt32(1), suspended = r.GetInt32(2), muted = r.GetInt32(3), installed = r.GetInt32(4), returned = r.GetInt32(5) });
        var matches = await c.One($"""
            select count(*)::int, coalesce(avg(ticks) / 30, 0)::int, count(*) filter (where reason = 'disconnect')::int,
                   count(*) filter (where id in (select match_id from match_players where desync_tick is not null))::int
            from matches where ended_at >= {Today}::timestamp at time zone 'Asia/Tehran'
            """, r => new { today = r.GetInt32(0), averageSeconds = r.GetInt32(1), disconnected = r.GetInt32(2), desynced = r.GetInt32(3) });
        return new { live, days, players, matches };
    }

    // ---- players

    private const string PlayerColumns = "p.id, p.name, p.trophies, p.wins, p.losses, p.clan_id, k.name, p.last_seen_at, p.created_at, p.suspended_until, p.muted_until";
    private static PlayerRow ReadPlayer(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.Maybe<string>(5), r.Maybe<string>(6),
        r.GetDateTime(7), r.GetDateTime(8), r.Maybe<DateTime?>(9), r.Maybe<DateTime?>(10));

    public Task<Page<PlayerRow>> Players(string? q, string? status, int page) => Paged($"""
        select {PlayerColumns} from players p left join clans k on k.id = p.clan_id
        where ($1::text is null or lower(p.name) like $1 or p.id = $2 or lower(k.name) like $1)
          and case $3::text when 'suspended' then p.suspended_until > now() when 'muted' then p.muted_until > now() else true end
        order by p.last_seen_at desc, p.id
        """, page, ReadPlayer, Like(q), q?.Trim().ToLowerInvariant(), status);

    public async Task<object> Player(string id, bool withLog)
    {
        await using var c = await db.OpenConnectionAsync();
        var player = await c.One($"select {PlayerColumns} from players p left join clans k on k.id = p.clan_id where p.id = $1", ReadPlayer, id) ?? throw Refused.Missing("این بازیکن پیدا نشد.");
        var more = await c.One("select suspended_reason, name_locked, imported, profile, profile_ts, (select count(*) from players o where o.trophies > players.trophies)::int + 1, store, app_version, source, deleted_at from players where id = $1",
            r => new { SuspendedReason = r.Maybe<string>(0), Locked = r.GetBoolean(1), Imported = r.GetBoolean(2), Profile = r.Maybe<string>(3), Ts = r.GetInt64(4), Rank = r.GetInt32(5), Store = r.Maybe<string>(6), Version = r.Maybe<int?>(7), Source = r.Maybe<string>(8), Deleted = r.Maybe<DateTime?>(9) }, id);
        var log = withLog ? await c.Rows($"{AuditSql} where target = $1 order by id desc limit 50", ReadAudit, "player:" + id) : [];
        return new { player, suspendedReason = more!.SuspendedReason, nameLocked = more.Locked, imported = more.Imported, more.Store, more.Version, more.Source, deleted = more.Deleted, wallet = await Wallet(c, id), rank = more.Rank, save = Save(more.Profile), log, matches = (await Matches(null, id, 1)).Rows };
    }

    /// <summary>What the phone says it owns. Shown as a claim: the server only decides trophies until phase 3.</summary>
    private static object? Save(string? profile)
    {
        if (profile is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(profile);
            long? Number(string key) => doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
            return new { gold = Number("gold"), gems = Number("gems"), steel = Number("steel"), xp = Number("xp") };
        }
        catch (JsonException) { return null; }
    }

    // ---- matches

    public Task<Page<MatchRow>> Matches(string? mode, string? player, int page) => Paged("""
        select m.id, m.mode, m.winner::int, m.crowns, m.ticks / 30, m.reason, m.ended_at,
               coalesce((select jsonb_agg(jsonb_build_object('id', p.id, 'name', p.name, 'side', s.side, 'trophies', s.trophies) order by s.side, s.slot)
                         from match_players s join players p on p.id = s.player_id where s.match_id = m.id), '[]')::text,
               (select min(desync_tick) from match_players s where s.match_id = m.id)
        from matches m
        where ($1::text is null or m.mode = $1 or ($1 = 'desync' and m.id in (select match_id from match_players where desync_tick is not null))) and ($2::text is null or m.id in (select match_id from match_players where player_id = $2))
        order by m.ended_at desc, m.id
        """, page, r => new MatchRow(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetFieldValue<short[]>(3), r.GetInt32(4), r.GetString(5), r.GetDateTime(6),
            JsonSerializer.Deserialize<List<MatchPlayer>>(r.GetString(7), Web)!, r.Maybe<int?>(8)), Empty(mode), Empty(player));

    private static string? Empty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Plays the saved moves again and compares the last state. Rules change between versions, so only matches of the current rules can be checked.</summary>
    public async Task<object> CheckMatch(Guid id)
    {
        await using var c = await db.OpenConnectionAsync();
        var m = await c.One("select mode, core, seed, setup::text, plays::text, ticks, final_hash from matches where id = $1",
            r => new { Mode = r.GetString(0), Core = r.GetString(1), Seed = r.GetInt32(2), Setup = r.GetString(3), Plays = r.GetString(4), Ticks = r.GetInt32(5), Hash = r.GetInt64(6) }, id) ?? throw Refused.Missing("این نبرد پیدا نشد.");
        var parts = m.Core.Split('+');
        if (parts[0] != BattleCore.Version) return new { result = "oldRules", moves = 0 };
        var cards = CardSet.BuiltIn;
        if (parts.Length == 2 && int.TryParse(parts[1], out var version))
            cards = CardSet.Read(version, await ConfigStore.Body(c, "cards", version) ?? throw Refused.Missing("جدول کارت‌های این نبرد پیدا نشد."));
        var s = JsonSerializer.Deserialize<Setup>(m.Setup, Fields)!;
        var again = new BattleRecord
        {
            mode = m.Mode, seed = m.Seed, deck0 = s.deck0 ?? [], deck1 = s.deck1 ?? [], mate0 = s.mate0 ?? [], mate1 = s.mate1 ?? [], level0 = s.level0, level1 = s.level1,
            plays = JsonSerializer.Deserialize<List<BattleRecord.Play>>(m.Plays, Fields)!
        };
        return new { result = await Task.Run(() => again.HashAfter(m.Ticks, cards)) == m.Hash ? "same" : "different", moves = again.plays.Count };
    }
    private sealed record Setup(List<string>? deck0, List<string>? deck1, List<string>? mate0, List<string>? mate1, int level0, int level1);

    // ---- clans

    private const string ClanSql = """
        select k.id, k.name, k.owner_id, o.name, count(p.id)::int, coalesce(sum(p.trophies), 0)::int,
               (select count(*) from clan_messages m where m.clan_id = k.id and m.sent_at > now() - interval '24 hours')::int, k.created_at
        from clans k join players o on o.id = k.owner_id left join players p on p.clan_id = k.id
        """;
    private static ClanRow ReadClan(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetDateTime(7));

    public Task<Page<ClanRow>> Clans(string? q, int page) =>
        Paged($"{ClanSql} where $1::text is null or lower(k.name) like $1 or lower(o.name) like $1 group by k.id, o.name order by 6 desc, k.name", page, ReadClan, Like(q));

    public async Task<object> Clan(string id)
    {
        await using var c = await db.OpenConnectionAsync();
        var clan = await c.One($"{ClanSql} where k.id = $1 group by k.id, o.name", ReadClan, id) ?? throw Refused.Missing("این قبیله پیدا نشد.");
        var members = await c.Rows("select id, name, trophies, clan_joined_at, last_seen_at from players where clan_id = $1 order by trophies desc, name",
            r => new { id = r.GetString(0), name = r.GetString(1), trophies = r.GetInt32(2), joinedAt = r.Maybe<DateTime?>(3), lastSeenAt = r.GetDateTime(4) }, id);
        var messages = await c.Rows("select id, player_id, from_name, text, sent_at from clan_messages where clan_id = $1 order by id desc limit 100",
            r => new { id = r.GetInt64(0), playerId = r.Maybe<string>(1), from = r.GetString(2), text = r.GetString(3), at = r.GetDateTime(4) }, id);
        return new { clan, members, messages };
    }

    // ---- admins and their log

    public async Task<List<AdminRow>> Admins()
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.Rows("select id, username, name, role, totp_confirmed, disabled, last_login_at from admins order by disabled, id",
            r => new AdminRow(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4), r.GetBoolean(5), r.Maybe<DateTime?>(6)));
    }

    private const string AuditSql = "select id, at, admin_name, action, target, target_label, reason, details::text, ip from admin_audit";
    private static AuditRow ReadAudit(NpgsqlDataReader r) => new(r.GetInt64(0), r.GetDateTime(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
        JsonDocument.Parse(r.GetString(7)).RootElement.Clone(), r.GetString(8));
    public Task<Page<AuditRow>> Log(int page) => Paged($"{AuditSql} order by id desc", page, ReadAudit);
}
