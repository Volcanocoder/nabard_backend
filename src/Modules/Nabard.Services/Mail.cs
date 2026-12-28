using System.Text.Json;
using Nabard.Data;
using Nabard.Economy;
using Nabard.Players;
using Nabard.Shared;
using Npgsql;

namespace Nabard.Services;

/// <summary>Messages to players, tickets from them, and reports about each other.</summary>
public sealed class Mail(NpgsqlDataSource db, Bank bank)
{
    // ---- the message box in the game

    public async Task<object> Inbox(string player)
    {
        await using var c = await db.OpenConnectionAsync();
        var list = await c.Rows("""
            select m.id, m.title, m.body, m.level, m.image, m.button, m.target, m.grants::text, m.send_at, m.expires_at, x.opened_at is not null, x.claimed_at is not null
            from message_players x join messages m on m.id = x.message_id
            where x.player_id = $1 and m.status = 'sent' and (m.expires_at is null or m.expires_at > now()) order by m.id desc limit 50
            """, r => new
        {
            id = r.GetInt64(0), title = r.GetString(1), body = r.GetString(2), level = r.GetString(3), image = r.Maybe<string>(4), button = r.Maybe<string>(5), target = r.Maybe<string>(6),
            grants = r.IsDBNull(7) ? null : JsonSerializer.Deserialize<Reward>(r.GetString(7), EconomyConfig.Json), at = r.GetDateTime(8), expiresAt = r.Maybe<DateTime?>(9), opened = r.GetBoolean(10), claimed = r.GetBoolean(11)
        }, player);
        // At most one banner at a time, and never one that was already seen, not even on another phone.
        return new { messages = list, unread = list.Count(m => !m.opened), banner = list.FirstOrDefault(m => m.level == "important" && !m.opened)?.id };
    }

    public async Task Opened(string player, long id, bool clicked)
    {
        await using var c = await db.OpenConnectionAsync();
        await c.Run("update message_players set opened_at = coalesce(opened_at, now()), clicked_at = case when $3 then coalesce(clicked_at, now()) else clicked_at end where player_id = $1 and message_id = $2", player, id, clicked);
    }

    public async Task<JsonElement> Claim(string player, long id)
    {
        Reward? gift;
        await using (var c = await db.OpenConnectionAsync())
        {
            var m = await c.One("""
                select m.grants::text, m.status = 'sent' and (m.expires_at is null or m.expires_at > now()) from messages m join message_players x on x.message_id = m.id where m.id = $1 and x.player_id = $2
                """, r => new { Grants = r.Maybe<string>(0), Live = r.GetBoolean(1) }, id, player) ?? throw Refused.Missing("این پیام پیدا نشد.");
            if (m.Grants is null) throw Refused.Bad("این پیام هدیه ندارد.");
            if (!m.Live) throw Refused.Bad("زمان این هدیه گذشته است.");
            gift = JsonSerializer.Deserialize<Reward>(m.Grants, EconomyConfig.Json);
        }
        return await bank.Act(player, "message:" + id, p => p.Give(gift!, "message", id.ToString(), mustFit: true),
            c => c.Run("update message_players set claimed_at = now(), opened_at = coalesce(opened_at, now()) where player_id = $1 and message_id = $2", player, id));
    }

    /// <summary>Hands out the messages whose time has come. All of one message or nothing, so a restart never sends twice.</summary>
    public async Task<int> SendDue()
    {
        var sent = 0;
        while (await db.InTransaction(async c =>
        {
            var id = await c.One("select id from messages where status = 'scheduled' and send_at <= now() order by send_at limit 1 for update skip locked", r => (object)r.GetInt64(0));
            if (id is null) return false;
            await Deliver(c, (long)id);
            return true;
        })) sent++;
        return sent;
    }

    /// <summary>The group is fixed at this moment: who is "away for a week" now still gets it after coming back.</summary>
    public static async Task Deliver(NpgsqlConnection c, long id)
    {
        var n = await c.Run("insert into message_players (message_id, player_id) select m.id, p.id from messages m, players p where m.id = $1 and in_audience(m.audience, p) on conflict do nothing", id);
        await c.Run("update messages set status = 'sent', sent_count = $2 where id = $1", id, n);
        await c.Tell(Signals.NewMail);
    }

    // ---- tickets

    public static readonly string[] Topics = ["خرید", "بازیابی حساب", "خطای بازی", "گزارش بازیکن", "پیشنهاد", "دیگر"];
    private static readonly string[] Quick = ["خرید", "بازیابی حساب"];

    public Task<object> OpenTicket(Player me, string? topic, string? subject, string? text, Guid? purchase) => db.InTransaction<object>(async c =>
    {
        var (title, body) = (Names.Clean(subject, 80), Names.Clean(text, 2000));
        if (!Topics.Contains(topic) || title.Length < 3 || body.Length < 5) throw Refused.Bad("دسته، موضوع و متن را کامل بنویس.");
        await c.Run("select 1 from players where id = $1 for update", me.Id);
        if ((await c.Rows("select count(*)::int from tickets where player_id = $1 and status <> 'closed'", r => r.GetInt32(0), me.Id))[0] >= 3) throw Refused.Bad("سه پیام باز داری. اول منتظر پاسخ آن‌ها بمان.");
        if (purchase is not null && (await c.Rows("select 1 from purchases where id = $1 and player_id = $2", _ => 1, purchase, me.Id)).Count == 0) throw Refused.Missing("این خرید پیدا نشد.");
        var id = (await c.Rows("insert into tickets (player_id, topic, subject, purchase_id, urgent) values ($1, $2, $3, $4, $5) returning id", r => r.GetInt64(0), me.Id, topic, title, purchase, Quick.Contains(topic)))[0];
        await c.Run("insert into ticket_messages (ticket_id, author, name, text) values ($1, 'player', $2, $3)", id, me.Name, body);
        return new { id };
    });

    public Task<bool> AddToTicket(Player me, long id, string? text) => db.InTransaction(async c =>
    {
        var body = Names.Clean(text, 2000);
        if (body.Length < 1) throw Refused.Bad("متن را بنویس.");
        var status = await c.One("select status from tickets where id = $1 and player_id = $2 for update", r => r.GetString(0), id, me.Id) ?? throw Refused.Missing("این پیام پیدا نشد.");
        if (status == "closed") throw Refused.Bad("این گفتگو بسته شده است. پیام تازه بفرست.");
        if ((await c.Rows("select count(*)::int from ticket_messages where ticket_id = $1", r => r.GetInt32(0), id))[0] >= 100) throw Refused.Bad("این گفتگو خیلی طولانی شده است.");
        await c.Run("insert into ticket_messages (ticket_id, author, name, text) values ($1, 'player', $2, $3)", id, me.Name, body);
        await c.Run("update tickets set status = 'open', updated_at = now() where id = $1", id);
        return true;
    });

    public async Task<object> MyTickets(string player)
    {
        await using var c = await db.OpenConnectionAsync();
        var lines = await c.Rows("select ticket_id, author, text, at from ticket_messages m where author <> 'note' and ticket_id in (select id from tickets where player_id = $1 order by id desc limit 20) order by m.id",
            r => new { ticket = r.GetInt64(0), author = r.GetString(1), text = r.GetString(2), at = r.GetDateTime(3) }, player);      // an admin's own name is not shown
        var tickets = await c.Rows("select id, topic, subject, status, updated_at from tickets where player_id = $1 order by id desc limit 20",
            r => new { id = r.GetInt64(0), topic = r.GetString(1), subject = r.GetString(2), status = r.GetString(3), at = r.GetDateTime(4) }, player);
        return new { topics = Topics, tickets = tickets.Select(t => new { t.id, t.topic, t.subject, t.status, t.at, messages = lines.Where(l => l.ticket == t.id).Select(l => new { l.author, l.text, l.at }) }) };
    }

    // ---- reports

    public Task<bool> Report(string me, string? target, string? kind, string? text, long? message, Guid? match) => db.InTransaction(async c =>
    {
        if (target is null || target == me || kind is not ("chat" or "name" or "cheat" or "other")) throw Refused.Bad("گزارش کامل نیست.");
        var name = await c.One("select name from players where id = $1", r => r.GetString(0), target) ?? throw Refused.Missing("این بازیکن پیدا نشد.");
        if ((await c.Rows("select count(*)::int from reports where reporter_id = $1 and created_at > now() - interval '1 day'", r => r.GetInt32(0), me))[0] >= 10) throw new Refused(429, "RATE_LIMITED", "امروز به اندازه‌ی کافی گزارش داده‌ای.");
        if ((await c.Rows("select 1 from reports where reporter_id = $1 and target_id = $2 and kind = $3 and status = 'open'", _ => 1, me, target, kind)).Count > 0) return true;       // already waiting
        // The words are taken from the database, not from the phone, together with a few lines before and after.
        var said = kind == "chat" && message is not null ? await c.Rows("""
            select x.from_name, x.text, x.id = $1, x.sent_at from clan_messages x join clan_messages m on m.id = $1 and m.clan_id = x.clan_id and m.player_id = $2
            where x.id in (select id from clan_messages where clan_id = m.clan_id and id <= $1 order by id desc limit 4) or x.id in (select id from clan_messages where clan_id = m.clan_id and id > $1 order by id limit 3) order by x.id
            """, r => new { from = r.GetString(0), text = r.GetString(1), it = r.GetBoolean(2), at = r.GetDateTime(3) }, message, target) : [];
        await c.Run("insert into reports (reporter_id, target_id, kind, text, context) values ($1, $2, $3, $4, $5::jsonb)", me, target, kind, Names.Clean(text, 300), JsonSerializer.Serialize(new { name, said, match }, EconomyConfig.Json));
        return true;
    });
}
