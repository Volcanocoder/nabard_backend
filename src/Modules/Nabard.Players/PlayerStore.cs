using System.Text.Json;
using Nabard.Data;
using Npgsql;

namespace Nabard.Players;

public sealed record Player(string Id, string Name, int Trophies, int Wins, int Losses, string? ClanId, DateTime? SuspendedUntil, DateTime? MutedUntil);
public sealed record TopRow(string name, int tro, string clan, bool me, int rank);

public sealed class PlayerStore(NpgsqlDataSource db)
{
    internal const string Columns = "id, name, trophies, wins, losses, clan_id, suspended_until, muted_until";
    internal static Player Read(NpgsqlDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.Maybe<string>(5), r.Maybe<DateTime?>(6), r.Maybe<DateTime?>(7));

    /// <summary>The player this token belongs to, or null.</summary>
    public async Task<Player?> Enter(string? token, string? name)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 200) return null;
        var clean = Names.Clean(name);
        await using var c = await db.OpenConnectionAsync();
        return await c.One($"""
            with p as (update players set last_seen_at = now(), name = case when name_locked then name else coalesce($2, name) end where token_hash = $1 returning *),
                 day as (insert into player_days select (now() at time zone 'Asia/Tehran')::date, id from p on conflict do nothing)
            select {Columns} from p
            """, Read, Names.HashToken(token), clean.Length >= 2 ? clean : null);
    }

    public async Task<(Player Player, string Token)> Create(string? name)
    {
        var clean = Names.Clean(name);
        var token = Names.NewId(32);
        await using var c = await db.OpenConnectionAsync();
        while (true)
        {
            var made = await c.One($"insert into players (id, token_hash, name) values ($1, $2, $3) on conflict (id) do nothing returning {Columns}",
                Read, Names.NewId(5), Names.HashToken(token), clean.Length >= 2 ? clean : "پهلوان");
            if (made is null) continue;
            await c.Run("insert into player_days values ((now() at time zone 'Asia/Tehran')::date, $1)", made.Id);
            return (made, token);
        }
    }

    /// <summary>For HTTP calls: who holds this token. Does not count as a visit.</summary>
    public async Task<Player?> ByToken(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 200) return null;
        await using var c = await db.OpenConnectionAsync();
        return await c.One($"select {Columns} from players where token_hash = $1", Read, Names.HashToken(token));
    }

    public async Task<Player?> Find(string id)
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.One($"select {Columns} from players where id = $1", Read, id);
    }

    // ---- the phone's save

    public async Task<(string Data, long Ts)> GetProfile(string id)
    {
        await using var c = await db.OpenConnectionAsync();
        var row = await c.One("select profile, profile_ts from players where id = $1", r => new { Data = r.Maybe<string>(0), Ts = r.GetInt64(1) }, id);
        return (row?.Data ?? "", row?.Ts ?? 0);
    }

    /// <summary>Null when saved, otherwise the message for the player.</summary>
    public async Task<string?> PutProfile(string id, string? data, long ts)
    {
        var (error, trophies, name) = CheckProfile(data);
        if (error is not null) return error;
        await using var c = await db.OpenConnectionAsync();
        await c.Run("update players set profile = $2, profile_ts = $3, profile_trophies = $4, name = case when name_locked then name else coalesce($5, name) end where id = $1", id, data, ts, trophies, name);
        return null;
    }

    /// <summary>Only limits, not truth: until the economy moves to the server, the phone decides what it owns.</summary>
    public static (string? Error, int Trophies, string? Name) CheckProfile(string? data)
    {
        if (string.IsNullOrEmpty(data) || data.Length > 60_000) return ("داده‌ی پروفایل نامعتبر یا بزرگ است", 0, null);
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return ("پروفایل نامعتبر است", 0, null);
            foreach (var (key, max) in Limits)
                if (root.TryGetProperty(key, out var v) && (!v.TryGetInt64(out var n) || n < 0 || n > max)) return ("مقدار پروفایل بیرون از حد مجاز است", 0, null);
            if (root.TryGetProperty("lv", out var levels) && levels.ValueKind == JsonValueKind.Array)
                foreach (var e in levels.EnumerateArray())
                    if (e.TryGetProperty("v", out var v) && (!v.TryGetInt32(out var n) || n is < 1 or > 16)) return ("سطح کارت نامعتبر است", 0, null);
            if (root.TryGetProperty("deck", out var deck) && deck.ValueKind == JsonValueKind.Array && deck.GetArrayLength() > 8) return ("دسته‌ی نامعتبر", 0, null);

            var name = root.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String ? Names.Clean(nm.GetString()) : "";
            return (null, root.TryGetProperty("tro", out var tro) ? tro.GetInt32() : 0, name.Length >= 2 ? name : null);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return ("پروفایل نامعتبر است", 0, null); }
    }

    private static readonly (string, long)[] Limits = [("gold", 20_000_000), ("gems", 500_000), ("steel", 2_000_000), ("tro", 20_000), ("xp", 50_000_000)];

    // ---- leaderboard: only trophies that this server gave

    public async Task<(List<TopRow> Top, int Rank, int Total, int Mine)> Top(string id)
    {
        await using var c = await db.OpenConnectionAsync();
        var top = await c.Rows("""
            select p.name, p.trophies, coalesce(k.name, ''), p.id = $1, (row_number() over (order by p.trophies desc, p.name, p.id))::int
            from players p left join clans k on k.id = p.clan_id
            where p.suspended_until is null or p.suspended_until < now()
            order by p.trophies desc, p.name, p.id limit 50
            """, r => new TopRow(r.GetString(0), r.GetInt32(1), r.GetString(2), r.GetBoolean(3), r.GetInt32(4)), id);
        var me = await c.One("""
            select m.trophies, (select count(*) from players p where (p.suspended_until is null or p.suspended_until < now()) and p.id <> m.id
                                 and (p.trophies > m.trophies or (p.trophies = m.trophies and (p.name, p.id) < (m.name, m.id))))::int + 1,
                   (select count(*) from players)::int
            from players m where m.id = $1
            """, r => new { Mine = r.GetInt32(0), Rank = r.GetInt32(1), Total = r.GetInt32(2) }, id);
        return (top, me?.Rank ?? 0, me?.Total ?? 0, me?.Mine ?? 0);
    }
}
