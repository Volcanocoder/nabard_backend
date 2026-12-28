using System.Text.Json;
using Nabard.Data;
using Nabard.Economy;
using Nabard.Shared;

namespace Nabard.Admin;

/// <summary>What the panel shows about the servers, one player's story, and which phones differ.</summary>
public sealed partial class Reports
{
    public async Task<object> Health()
    {
        await using var c = await db.OpenConnectionAsync();
        var servers = await c.Rows("select host, online, battles, slow_ms, errors, at > now() - interval '40 seconds', at from server_status where at > now() - interval '1 day' order by host",
            r => new { host = r.GetString(0), online = r.GetInt32(1), battles = r.GetInt32(2), slow = r.GetInt32(3), errors = r.GetInt32(4), up = r.GetBoolean(5), at = r.GetDateTime(6) });
        var jobs = await c.Rows("select name, last_ok, last_failed, problem, took_ms from jobs order by name", r => new { name = r.GetString(0), ok = r.Maybe<DateTime?>(1), failed = r.Maybe<DateTime?>(2), problem = r.Maybe<string>(3), took = r.GetInt32(4) });
        var alerts = await c.Rows("select key, title, details, since, ended_at from alerts where ended_at is null or ended_at > now() - interval '7 days' order by ended_at is null desc, since desc limit 50",
            r => new { key = r.GetString(0), title = r.GetString(1), details = r.GetString(2), since = r.GetDateTime(3), ended = r.Maybe<DateTime?>(4) });
        var size = (await c.Rows("select pg_database_size(current_database()) / 1048576", r => r.GetInt64(0)))[0];
        return new { servers, jobs, alerts, databaseMb = size };
    }

    public async Task<int> WrongBalances()
    {
        await using var c = await db.OpenConnectionAsync();
        return (await c.Rows("""
            with sums as (select player_id, currency, sum(delta) n from ledger group by 1, 2),
                 have as (select player_id, 'gold' currency, gold n from wallets union all select player_id, 'gems', gems from wallets union all select player_id, 'steel', steel from wallets union all select player_id, 'card:' || card, shards from player_cards)
            select count(*)::int from have h left join sums s using (player_id, currency) where h.n <> coalesce(s.n, 0)
            """, r => r.GetInt32(0)))[0];
    }

    /// <summary>Everything that happened to one player, newest first. Before: where the last page ended.</summary>
    public async Task<object> Timeline(string id, DateTimeOffset? before)
    {
        await using var c = await db.OpenConnectionAsync();
        var rows = await c.Rows("""
            select kind, title, details::text, at from (
                select 'battle' kind, m.mode title, jsonb_build_object('won', case when m.winner < 0 then null else m.winner = s.side end, 'trophies', s.trophies, 'reason', m.reason) details, m.ended_at at from match_players s join matches m on m.id = s.match_id where s.player_id = $1 and m.ended_at < $2
                union all select 'solo', coalesce(nullif(setup->>'mode', ''), 'solo'), jsonb_build_object('won', case when winner < 0 then null else winner = 0 end), finished_at from solo_battles where player_id = $1 and finished_at < $2
                union all select 'purchase', title, jsonb_build_object('status', status, 'rial', amount_rial, 'store', store), created_at from purchases where player_id = $1 and created_at < $2
                union all select 'money', reason, jsonb_object_agg(currency, delta), at from ledger where player_id = $1 and at < $2 and reason not in ('battle', 'challenge') group by reason, ref, at
                union all select 'admin', action, jsonb_build_object('admin', admin_name, 'reason', reason), at from admin_audit where target = 'player:' || $1 and at < $2
                union all select 'ticket', subject, jsonb_build_object('status', status), created_at from tickets where player_id = $1 and created_at < $2
                union all select 'message', m.title, jsonb_build_object('opened', x.opened_at is not null, 'claimed', x.claimed_at is not null), m.send_at from message_players x join messages m on m.id = x.message_id where x.player_id = $1 and m.status = 'sent' and m.send_at < $2
                union all select 'report', r.kind, jsonb_build_object('status', r.status), r.created_at from reports r where r.target_id = $1 and r.created_at < $2
                union all select 'born', '', '{}', created_at from players where id = $1 and created_at < $2
            ) x order by at desc limit 51
            """, r => new { kind = r.GetString(0), title = r.GetString(1), details = J(r.GetString(2)), at = r.GetDateTime(3) }, id, (before ?? DateTimeOffset.UtcNow.AddDays(1)).UtcDateTime);
        return new { rows = rows.Take(50), more = rows.Count > 50 };
    }

    /// <summary>Which phones fight a different battle than the server, by model and version.</summary>
    public async Task<object> Differing(int days)
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.Rows("""
            select coalesce(s.device, 'نامعلوم'), coalesce(s.app_version, 0), count(*)::int, count(s.desync_tick)::int, min(s.desync_tick) from match_players s join matches m on m.id = s.match_id
            where m.ended_at > now() - $1 * interval '1 day' group by 1, 2 having count(s.desync_tick) > 0 order by 4 desc limit 50
            """, r => new { device = r.GetString(0), version = r.GetInt32(1), battles = r.GetInt32(2), differ = r.GetInt32(3), tick = r.Maybe<int?>(4) }, Math.Clamp(days, 1, 180));
    }

    /// <summary>Do players who may see advertising come back less? Two groups of new players from the last month, by whether a placement was open to them.</summary>
    public async Task<object> AdEffect()
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.Rows("""
            with born as (select p.id, (p.created_at at time zone 'Asia/Tehran')::date d, exists (select 1 from player_ads a where a.player_id = p.id) seen from players p
                          where p.created_at between now() - interval '38 days' and now() - interval '8 days' and not p.imported and exists (select 1 from player_days x where x.player_id = p.id and x.day > (p.created_at at time zone 'Asia/Tehran')::date))
            select seen, count(*)::int, count(*) filter (where exists (select 1 from player_days x where x.player_id = id and x.day = d + 7))::int, count(*) filter (where exists (select 1 from player_days x where x.player_id = id and x.day between d + 5 and d + 8))::int from born group by seen order by seen
            """, r => new { seen = r.GetBoolean(0), players = r.GetInt32(1), day7 = r.GetInt32(2), week = r.GetInt32(3) });
    }

    public async Task<object> News()
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.Rows("select id, title, text, image, published_at, created_by, updated_at from news order by coalesce(published_at, created_at) desc limit 100",
            r => new { id = r.GetInt64(0), title = r.GetString(1), text = r.GetString(2), image = r.Maybe<string>(3), publishedAt = r.Maybe<DateTime?>(4), by = r.GetString(5), updatedAt = r.GetDateTime(6) });
    }
}
