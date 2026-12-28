using Microsoft.Extensions.Options;
using Nabard.Data;
using Npgsql;

namespace Nabard.Game.Host.Online;

/// <summary>
/// The other game servers. They share the queue through PostgreSQL: two phones that wait on different servers are brought
/// together by asking one of them to connect to the other's server ("move"). With one server nothing here is used.
/// </summary>
public sealed class Neighbours(NpgsqlDataSource db, IOptions<OnlineOptions> options, ILogger<Neighbours> log)
{
    public string Me { get; } = options.Value.Node;
    private volatile string[] _others = [];

    public bool Alone => _others.Length == 0;
    /// <summary>A server that takes new battles, for phones that this one sends away.</summary>
    public string? Other => _others is { Length: > 0 } o ? o[Random.Shared.Next(o.Length)] : null;

    /// <summary>Runs with every status report.</summary>
    public async Task Look(NpgsqlConnection c) =>
        _others = Me == "" ? [] : [.. await c.Rows("select node from server_status where node <> '' and node <> $1 and at > now() - interval '25 seconds'", r => r.GetString(0), Me)];

    /// <summary>A note that every other server hears. Long notes do not fit and are dropped: the phone reads the rest when it opens the page.</summary>
    public async Task Tell(string note)
    {
        if (Alone) return;
        note = $"from:{Me}|{note}";
        if (System.Text.Encoding.UTF8.GetByteCount(note) > 7900) return;
        try { await using var c = await db.OpenConnectionAsync(); await c.Tell(note); } catch (NpgsqlException e) { log.LogWarning("The other servers were not told: {Why}", e.Message); }
    }

    public sealed record Waiting(string Player, string Node, int Trophies, int Cards, DateTime Since);
    /// <summary>Host keeps its phone; the other phone comes with the ticket.</summary>
    public sealed record Meeting(string Ticket, string Host, string Stays, string Comes);

    /// <summary>Puts this server's waiting phones into the shared list and, if no other server is doing it now, pairs phones of different servers.</summary>
    public async Task Share(IReadOnlyList<Waiting> mine) => await db.InTransaction(async c =>
    {
        await c.Run("delete from waiting_players where node = $1 and not (player_id = any($2))", Me, mine.Select(w => w.Player).ToArray());
        if (mine.Count > 0)
            await c.Run("""
                insert into waiting_players (player_id, node, trophies, cards, since) select *  from unnest($1::text[], $2::text[], $3::int[], $4::int[], $5::timestamptz[])
                on conflict (player_id) do update set node = excluded.node, trophies = excluded.trophies, cards = excluded.cards, since = excluded.since, at = now()
                """, mine.Select(w => w.Player).ToArray(), mine.Select(_ => Me).ToArray(), mine.Select(w => w.Trophies).ToArray(), mine.Select(w => w.Cards).ToArray(), mine.Select(w => w.Since).ToArray());
        if (!(await c.Rows("select pg_try_advisory_xact_lock(727002)", r => r.GetBoolean(0)))[0]) return false;
        var now = (await c.Rows("select now()", r => r.GetDateTime(0)))[0];
        var all = await c.Rows("select player_id, node, trophies, cards, since from waiting_players where at > now() - interval '5 seconds' order by since", r => new Waiting(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetDateTime(4)));
        foreach (var m in Pairs(all, now))
        {
            await c.Run("delete from waiting_players where player_id in ($1, $2)", m.Stays, m.Comes);
            await c.Tell($"meet:{m.Ticket}:{m.Host}:{m.Stays}:{m.Comes}");
        }
        return true;
    });

    /// <summary>Only phones on different servers: each server pairs its own by itself.</summary>
    public static List<Meeting> Pairs(List<Waiting> all, DateTime now)
    {
        var free = new List<Waiting>(all);
        var made = new List<Meeting>();
        foreach (var a in all)
        {
            if (!free.Contains(a)) continue;
            var reach = Lobby.Reach((long)(now - a.Since).TotalMilliseconds);
            var b = free.Where(x => x.Node != a.Node && Math.Abs((long)x.Trophies - a.Trophies) <= reach).OrderBy(x => x.Cards == a.Cards ? 0 : 1).ThenBy(x => Math.Abs(x.Trophies - a.Trophies)).FirstOrDefault();
            if (b is null) continue;
            free.Remove(a); free.Remove(b);
            made.Add(new Meeting(Guid.NewGuid().ToString("N"), a.Node, a.Player, b.Player));
        }
        return made;
    }

    // ---- room codes

    /// <summary>False when another server already uses this code.</summary>
    public async Task<bool> Claim(string code)
    {
        if (Me == "") return true;
        await using var c = await db.OpenConnectionAsync();
        return await c.Run("insert into open_rooms (code, node) values ($1, $2) on conflict (code) do update set node = excluded.node, at = now() where open_rooms.at < now() - interval '1 hour'", code, Me) == 1;
    }
    public async Task<string?> WhereIs(string code)
    {
        if (Alone) return null;
        await using var c = await db.OpenConnectionAsync();
        return await c.One("select node from open_rooms where code = $1 and node <> $2 and at > now() - interval '1 hour'", r => r.GetString(0), code, Me) is { } node && _others.Contains(node) ? node : null;
    }
    public async Task Free(string code)
    {
        if (Me == "") return;
        try { await using var c = await db.OpenConnectionAsync(); await c.Run("delete from open_rooms where code = $1 and node = $2", code, Me); } catch (NpgsqlException e) { log.LogWarning("Room {Code} stays listed for an hour: {Why}", code, e.Message); }
    }
}
