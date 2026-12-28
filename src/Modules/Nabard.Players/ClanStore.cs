using Nabard.Data;
using Npgsql;

namespace Nabard.Players;

// Lower-case names on purpose: these go to the phone as they are.
public sealed record ClanMember(string id, string name, int trophies);
public sealed record ClanRequest(string id, string from, string fromName, string card, int need, int got);
public sealed record ClanMessage(string from, string text, long ts, long id = 0, string pid = "");
public sealed record ClanView(string id, string name, string owner, List<ClanMember> members, List<ClanRequest> reqs, List<ClanMessage> chat);
public sealed record ClanRow(string id, string name, int n, int trophies);
public sealed record Gift(string card, string from, int n);
public sealed record Donation(string Card, string ToPlayer);

/// <summary>Clans, their chat, and cards given between members. Every method that can refuse returns the message for the player.</summary>
public sealed class ClanStore(NpgsqlDataSource db)
{
    public const int MaxMembers = 30;
    private const string AlreadyIn = "قبلاً در یک قبیله هستی", NotIn = "در قبیله‌ای نیستی";

    public Task<(string? Error, string? ClanId)> Create(string player, string? name) => db.InTransaction<(string?, string?)>(async c =>
    {
        var clean = Names.Clean(name);
        if (await ClanOf(c, player, lockPlayer: true) is not null) return (AlreadyIn, null);
        if (clean.Length < 2) return ("نام قبیله کوتاه است", null);
        var id = Names.NewId(4);
        if (await c.Run("insert into clans (id, name, owner_id) values ($1, $2, $3) on conflict do nothing", id, clean, player) == 0)
            return ("این نام گرفته شده است", null);
        await c.Run("update players set clan_id = $2, clan_joined_at = now() where id = $1", player, id);
        return (null, id);
    });

    public Task<string?> Join(string player, string? clan) => db.InTransaction<string?>(async c =>
    {
        if (await ClanOf(c, player, lockPlayer: true) is not null) return AlreadyIn;
        // Locking the clan makes two people who want the last seat wait for each other.
        if (clan is null || (await c.Rows("select 1 from clans where id = $1 for update", _ => 1, clan)).Count == 0) return "قبیله پیدا نشد";
        if ((await c.Rows("select count(*)::int from players where clan_id = $1", r => r.GetInt32(0), clan))[0] >= MaxMembers) return "قبیله پر است";
        await c.Run("update players set clan_id = $2, clan_joined_at = now() where id = $1", player, clan);
        return null;
    });

    /// <summary>The oldest member takes over when the owner leaves; an empty clan disappears.</summary>
    public Task<string?> Leave(string player) => db.InTransaction<string?>(async c =>
    {
        if (await ClanOf(c, player, lockPlayer: true) is not { } clan) return NotIn;
        await c.Run("select 1 from clans where id = $1 for update", clan);
        await c.Run("update players set clan_id = null, clan_joined_at = null where id = $1", player);
        await c.Run("delete from card_requests where player_id = $1 and clan_id = $2", player, clan);
        var next = await c.One("select id from players where clan_id = $1 order by clan_joined_at, id limit 1", r => r.GetString(0), clan);
        if (next is null) await c.Run("delete from clans where id = $1", clan);
        else await c.Run("update clans set owner_id = $2 where id = $1 and owner_id = $3", clan, next, player);
        return null;
    });

    public async Task<string?> ClanOf(string player)
    {
        await using var c = await db.OpenConnectionAsync();
        return await ClanOf(c, player, lockPlayer: false);
    }

    public async Task<ClanView?> View(string clan)
    {
        await using var c = await db.OpenConnectionAsync();
        var head = await c.One("select name, owner_id from clans where id = $1", r => new { Name = r.GetString(0), Owner = r.GetString(1) }, clan);
        if (head is null) return null;
        var members = await c.Rows("select id, name, trophies from players where clan_id = $1 order by trophies desc, name",
            r => new ClanMember(r.GetString(0), r.GetString(1), r.GetInt32(2)), clan);
        var requests = await c.Rows("""
            select q.id, q.player_id, p.name, q.card, q.need::int, q.got::int from card_requests q join players p on p.id = q.player_id
            where q.clan_id = $1 and q.got < q.need and q.created_at > now() - interval '24 hours' order by q.created_at desc limit 15
            """, r => new ClanRequest(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5)), clan);
        var chat = await c.Rows("select from_name, text, sent_at, id, coalesce(player_id, '') from clan_messages where clan_id = $1 order by id desc limit 30",
            r => new ClanMessage(r.GetString(0), r.GetString(1), Seconds(r.GetDateTime(2)), r.GetInt64(3), r.GetString(4)), clan);
        chat.Reverse();
        return new ClanView(clan, head.Name, head.Owner, members, requests, chat);
    }

    public async Task<List<ClanRow>> List()
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.Rows("""
            select k.id, k.name, count(p.id)::int, coalesce(sum(p.trophies), 0)::int from clans k join players p on p.clan_id = k.id
            group by k.id order by 4 desc, k.name limit 20
            """, r => new ClanRow(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3)));
    }

    public async Task<(string? Error, string? ClanId, ClanMessage? Message)> Say(string player, string? text)
    {
        var clean = Names.Clean(text, 200);
        await using var c = await db.OpenConnectionAsync();
        var me = await c.One("select clan_id, name, muted_until > now() from players where id = $1",
            r => new { Clan = r.Maybe<string>(0), Name = r.GetString(1), Muted = r.Maybe<bool>(2) }, player);
        if (me?.Clan is null) return (NotIn, null, null);
        if (me.Muted) return ("فعلاً اجازه‌ی گفتگو نداری", null, null);
        if (clean.Length == 0) return (null, null, null);
        var at = (await c.Rows("insert into clan_messages (clan_id, player_id, from_name, text) values ($1, $2, $3, $4) returning sent_at, id",
            r => (At: r.GetDateTime(0), Id: r.GetInt64(1)), me.Clan, player, me.Name, clean))[0];
        return (null, me.Clan, new ClanMessage(me.Name, clean, Seconds(at.At), at.Id, player));
    }

    public Task<(string? Error, string? ClanId)> Ask(string player, string? card, int need) => db.InTransaction<(string?, string?)>(async c =>
    {
        if (await ClanOf(c, player, lockPlayer: true) is not { } clan) return (NotIn, null);
        if (card is null || !BattleCore.CardIds.Contains(card)) return ("کارت نامعتبر است", null);
        if ((await c.Rows("select 1 from card_requests where player_id = $1 and got < need and created_at > now() - interval '4 hours'", _ => 1, player)).Count > 0)
            return ("درخواست قبلی هنوز باز است؛ هر ۴ ساعت یک درخواست", null);
        await c.Run("delete from card_requests where player_id = $1", player);
        await c.Run("insert into card_requests (id, clan_id, player_id, card, need) values ($1, $2, $3, $4, $5)", Names.NewId(4), clan, player, card, (short)Math.Clamp(need, 1, 10));
        return (null, clan);
    });

    public Task<(string? Error, string? ClanId, Donation? Given)> Give(string player, string? request) => db.InTransaction<(string?, string?, Donation?)>(async c =>
    {
        if (await ClanOf(c, player, lockPlayer: false) is not { } clan) return (NotIn, null, null);
        var q = await c.One("select player_id, card, need::int, got::int from card_requests where id = $1 and clan_id = $2 for update",
            r => new { Player = r.GetString(0), Card = r.GetString(1), Need = r.GetInt32(2), Got = r.GetInt32(3) }, request ?? "", clan);
        if (q is null || q.Got >= q.Need) return ("این درخواست دیگر باز نیست", null, null);
        if (q.Player == player) return ("به خودت نمی‌توانی اهدا کنی", null, null);
        if ((await c.Rows("select count(*)::int from card_donations where request_id = $1 and donor_id = $2", r => r.GetInt32(0), request, player))[0] >= 2)
            return ("به هر درخواست حداکثر ۲ کارت می‌توانی بدهی", null, null);
        await c.Run("update card_requests set got = got + 1 where id = $1", request);
        await c.Run("insert into card_donations (request_id, donor_id) values ($1, $2)", request, player);
        await c.Run("""
            insert into gifts (player_id, card, n, from_name) select $1, $2, 1, name from players where id = $3
            on conflict (player_id, card) do update set n = gifts.n + 1, from_name = excluded.from_name
            """, q.Player, q.Card, player);
        return (null, clan, new Donation(q.Card, q.Player));
    });

    /// <summary>Hands over the waiting gifts and forgets them.</summary>
    public async Task<List<Gift>> TakeGifts(string player)
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.Rows("delete from gifts where player_id = $1 returning card, from_name, n", r => new Gift(r.GetString(0), r.GetString(1), r.GetInt32(2)), player);
    }

    public async Task<List<string>> MemberIds(string clan)
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.Rows("select id from players where clan_id = $1", r => r.GetString(0), clan);
    }

    private static async Task<string?> ClanOf(NpgsqlConnection c, string player, bool lockPlayer)
    {
        var id = await c.One("select coalesce(clan_id, '') from players where id = $1" + (lockPlayer ? " for update" : ""), r => r.GetString(0), player);
        return string.IsNullOrEmpty(id) ? null : id;
    }

    private static long Seconds(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();
}
