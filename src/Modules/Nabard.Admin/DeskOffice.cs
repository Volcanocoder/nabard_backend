using System.Text.Json;
using Nabard.Data;
using Nabard.Economy;
using Nabard.LiveConfig;
using Nabard.Players;
using Nabard.Services;
using Nabard.Shared;
using Npgsql;

namespace Nabard.Admin;

/// <summary>The part of the desk about money, shop, messages, help and events.</summary>
public sealed partial class Desk
{
    /// <summary>This host does not follow changes by itself, so it reads the numbers before it uses them.</summary>
    private async Task Fresh() { await live.Refresh(db); await economy.Load(db); }

    private static string To(object o) => JsonSerializer.Serialize(o, EconomyConfig.Json);
    private static string? Clean(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim() is var t && t.Length <= max ? t : throw Refused.Bad($"متن بلندتر از {max} حرف است.");

    private static Reward Checked(Reward? r)
    {
        if (r is null || r.Empty) throw Refused.Bad("مقدار هدیه را بنویس.");
        if (r.Gold is < 0 or > 1_000_000 || r.Gems is < 0 or > 20_000 || r.Steel is < 0 or > 100_000 || r.Chest is < 0 or > 4 || r.Cards is { } c && (c.Count > 45 || c.Any(k => !BattleCore.CardIds.Contains(k.Key) || k.Value is < 1 or > 10_000))) throw Refused.Bad("مقدار هدیه بیرون از حد است.");
        return r;
    }

    // ---- gifts

    public sealed record GiftLimit(long Gold, long Gems, long Steel);
    public static readonly Dictionary<string, GiftLimit> UsualLimits = new() { [Roles.Support] = new(5_000, 50, 500), [Roles.Operator] = new(50_000, 500, 5_000) };

    internal static async Task<Dictionary<string, GiftLimit>> Limits(NpgsqlConnection c) =>
        await c.One("select value::text from live_settings where key = 'giftLimits'", r => r.GetString(0)) is { } json ? JsonSerializer.Deserialize<Dictionary<string, GiftLimit>>(json, EconomyConfig.Json)! : UsualLimits;

    /// <summary>Within the day's limit it is given at once; above it, or with a chest or cards from support, it waits for an owner.</summary>
    public async Task<object> Gift(Me me, string id, Reward? gift, string? reason)
    {
        await Fresh();
        if (!live.Current.Features.ServerEconomy) throw new Refused(409, "ECONOMY_OFF", "تا اقتصاد سرور روشن نشود، گوشی هدیه را نمی‌بیند. آن را در تنظیمات زنده روشن کن.");
        var r = Checked(gift);
        return await Act<object>(me, "player.gift", reason, async c =>
        {
            var name = await PlayerName(c, id);
            if (me.Role != Roles.Owner)
            {
                await c.Run("select 1 from admins where id = $1 for update", me.Id);                      // two gifts at once cannot pass the limit together
                var used = (await c.Rows("select currency, sum(delta)::bigint from ledger where admin_id = $1 and delta > 0 and at > now() - interval '1 day' group by 1", x => (x.GetString(0), x.GetInt64(1)), me.Id)).ToDictionary(x => x.Item1, x => x.Item2);
                var max = (await Limits(c)).GetValueOrDefault(me.Role, new(0, 0, 0));
                if (used.GetValueOrDefault("gold") + r.Gold > max.Gold || used.GetValueOrDefault("gems") + r.Gems > max.Gems || used.GetValueOrDefault("steel") + r.Steel > max.Steel || r.Chest is not null || r.Cards?.Count > 0)
                {
                    await c.Run("insert into approvals (admin_id, admin_name, action, target, target_label, reason, body) values ($1, $2, 'gift', $3, $4, $5, $6::jsonb)", me.Id, me.Name, "player:" + id, name, Names.Clean(reason, 300), To(r));
                    return ("player:" + id, name, new { gift = r, waiting = true }, (object)new { status = "waiting" });
                }
            }
            await Pay(c, id, r, "gift:" + Guid.NewGuid(), me.Id);
            return ("player:" + id, name, new { gift = r }, (object)new { status = "done" });
        });
    }

    private Task<bool> Pay(NpgsqlConnection c, string player, Reward r, string key, int admin) => Bank.Once(c, economy.Economy, player, key, p => p.Give(r, "admin", "", admin: admin));

    public async Task<bool> Decide(Me me, long id, bool allow, string? reason)
    {
        await Fresh();
        return await Act(me, allow ? "approval.allow" : "approval.refuse", reason, async c =>
        {
            var a = await c.One("select admin_id, target, target_label, body::text, status from approvals where id = $1 for update", r => new { Admin = r.GetInt32(0), Target = r.GetString(1), Label = r.GetString(2), Gift = JsonSerializer.Deserialize<Reward>(r.GetString(3), EconomyConfig.Json)!, Status = r.GetString(4) }, id) ?? throw Refused.Missing("این درخواست پیدا نشد.");
            if (a.Status != "waiting") throw Refused.Bad("درباره‌ی این درخواست تصمیم گرفته شده است.");
            if (a.Admin == me.Id) throw Refused.Bad("درخواست خودت را کس دیگری باید بررسی کند.");
            if (allow) await Pay(c, a.Target["player:".Length..], a.Gift, "approval:" + id, me.Id);
            await c.Run("update approvals set status = $2, decided_by = $3, decided_at = now() where id = $1", id, allow ? "done" : "refused", me.Name);
            return (a.Target, a.Label, new { gift = a.Gift, request = id }, true);
        });
    }

    /// <summary>A mistake is mended with a new row that takes back, never by editing the old one.</summary>
    public async Task<bool> TakeBack(Me me, string id, string? currency, long amount, string? reason)
    {
        await Fresh();
        if (!Purse.Currencies.Contains(currency) || amount < 1) throw Refused.Bad("ارز و مقدار را بنویس.");
        return await Act(me, "player.take", reason, async c =>
        {
            var name = await PlayerName(c, id);
            await Bank.Once(c, economy.Economy, id, "take:" + Guid.NewGuid(), p => p.Take(currency!, amount, "admin", "", me.Id));
            return ("player:" + id, name, new { currency, amount }, true);
        });
    }

    public Task<bool> Unflag(Me me, string id, string? reason) => Act(me, "player.checked", reason, async c =>
    {
        var name = await PlayerName(c, id);
        await c.Run("update wallets set flagged = null where player_id = $1", id);
        return ("player:" + id, name, new { }, true);
    });

    private static async Task<string> PlayerName(NpgsqlConnection c, string id) => await c.One("select name from players where id = $1 and deleted_at is null", r => r.GetString(0), id) ?? throw NoPlayer();

    // ---- the player's account

    public Task<string> Recovery(Me me, string id, string? reason) => Act(me, "player.recovery", reason, async c =>
    {
        var name = await PlayerName(c, id);
        var code = System.Security.Cryptography.RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 10);
        await c.Run("update players set recovery_hash = $2, recovery_until = now() + interval '24 hours' where id = $1", id, Names.HashToken(code));
        return ("player:" + id, name, new { }, code[..5] + "-" + code[5..]);
    });

    public Task<bool> Erase(Me me, string id, string? reason) => Act(me, "player.erase", reason, async c =>
    {
        await PlayerName(c, id);
        await Happenings.Erase(c, id);
        return ("player:" + id, "حساب حذف‌شده", new { }, true);          // the name must not survive in the log
    });

    public async Task<bool> Note(Me me, string id, string? text)
    {
        var clean = Names.Clean(text, 1000);
        if (clean.Length < 2) throw Refused.Bad("یادداشت را بنویس.");
        await using var c = await db.OpenConnectionAsync();
        await PlayerName(c, id);
        await c.Run("insert into player_notes (player_id, admin_name, text) values ($1, $2, $3)", id, me.Name, clean);
        return true;
    }

    // ---- numbers of the economy and the cards

    public Task<int> Draft(Me me, string kind, JsonElement body, string? reason)
    {
        string text;
        try
        {
            if (kind == "economy")
            {
                var e = EconomyState.Parse(body.GetRawText());
                if (e.Problem() is { } wrong) throw Refused.Bad(wrong + ".");
                text = To(e);
            }
            else if (kind == "cards")
            {
                var set = CardSet.Read(-1, body.GetRawText());
                if (set.Problem() is { } wrong) throw Refused.Bad(wrong + ".");
                text = set.Write();
            }
            else throw Refused.Missing("این نوع تنظیم وجود ندارد.");
        }
        catch (Exception e) when (e is JsonException or NullReferenceException or InvalidOperationException) { throw Refused.Bad("ساختار عددها درست نیست: " + e.Message[..Math.Min(e.Message.Length, 200)]); }
        return Act(me, "config.draft", reason, async c =>
        {
            var version = await ConfigStore.Draft(c, kind, text, Names.Clean(reason, 200), me.Name);
            return ("config:" + kind, $"{(kind == "cards" ? "کارت‌ها" : "اقتصاد")}، نسخه‌ی {version}", new { version }, version);
        });
    }

    public Task<bool> Publish(Me me, string kind, int version, string? reason) => Act(me, "config.publish", reason, async c =>
    {
        var before = await ConfigStore.Publish(c, kind, version) ?? throw Refused.Missing("این نسخه پیدا نشد.");
        await c.Tell(Signals.LiveChanged);
        return ("config:" + kind, $"{(kind == "cards" ? "کارت‌ها" : "اقتصاد")}، نسخه‌ی {version}", new { before, after = version }, true);
    });

    // ---- lists that live settings hold

    public Task<bool> SetList(Me me, string key, List<string>? items, string? reason) => Act(me, "list.change", reason, async c =>
    {
        var (max, label) = key switch { "team" => (30, "بازیکن‌های تیم"), "words" => (40, "واژه‌های ممنوع"), "replies" => (1000, "پاسخ‌های آماده"), "closedCards" => (40, "کارت‌های بسته"), _ => throw Refused.Missing("این فهرست وجود ندارد.") };
        var clean = (items ?? []).Select(x => Names.Clean(x, max)).Where(x => x.Length > 1).Distinct().Take(500).ToList();
        if (key == "closedCards" && (clean.Any(id => !BattleCore.CardIds.Contains(id)) || clean.Count > 10)) throw Refused.Bad("شناسه‌ی کارت درست نیست، یا بیشتر از ده کارت بسته شده است.");
        await LiveStore.Write(c, key, clean);
        await c.Tell(Signals.LiveChanged);
        return ("list:" + key, label, new { count = clean.Count }, true);
    });

    public Task<bool> SetLimits(Me me, Dictionary<string, GiftLimit>? limits, string? reason) => Act(me, "limits.change", reason, async c =>
    {
        if (limits is null || limits.Any(l => l.Key is not (Roles.Support or Roles.Operator) || l.Value.Gold < 0 || l.Value.Gems < 0 || l.Value.Steel < 0)) throw Refused.Bad("سقف‌ها درست نیست.");
        await c.Run("insert into live_settings (key, value) values ('giftLimits', $1::jsonb) on conflict (key) do update set value = excluded.value", To(limits));
        return ("list:giftLimits", "سقف هدیه", limits, true);
    });

    // ---- shop

    public Task<bool> SaveProduct(Me me, Product? p, string? reason) => Act(me, "product.save", reason, async c =>
    {
        if (p is null || p.Sku is not { Length: >= 2 and <= 60 } || !p.Sku.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.')) throw Refused.Bad("شناسه‌ی محصول فقط حرف انگلیسی، رقم، نقطه و زیرخط دارد؛ همان که در فروشگاه ثبت شده.");
        var title = Names.Clean(p.Title, 60);
        if (title.Length < 2 || p.PriceRial is < 1000 or > 10_000_000_000) throw Refused.Bad("نام و قیمت را درست بنویس. قیمت به ریال است.");
        if (p.StartsAt >= p.EndsAt) throw Refused.Bad("پایان فروش باید بعد از شروع باشد.");
        await c.Run("""
            insert into products (sku, title, description, price_rial, grants, active, starts_at, ends_at, per_player, position) values ($1, $2, $3, $4, $5::jsonb, $6, $7, $8, $9, $10)
            on conflict (sku) do update set title = excluded.title, description = excluded.description, price_rial = excluded.price_rial, grants = excluded.grants, active = excluded.active, starts_at = excluded.starts_at, ends_at = excluded.ends_at, per_player = excluded.per_player, position = excluded.position
            """, p.Sku, title, Names.Clean(p.Description, 200), p.PriceRial, To(Checked(p.Grants)), p.Active, p.StartsAt?.ToUniversalTime(), p.EndsAt?.ToUniversalTime(), p.PerPlayer, p.Position);
        return ("product:" + p.Sku, title, p, true);
    });

    public async Task<bool> Recheck(Me me, Guid id)
    {
        await Fresh();
        await sales.Check(id, again: true);
        await using var c = await db.OpenConnectionAsync();
        var now = await c.One("select title, status from purchases where id = $1", r => new { Title = r.GetString(0), Status = r.GetString(1) }, id) ?? throw Refused.Missing("این خرید پیدا نشد.");
        await Log(c, me.Id, me.Name, "purchase.check", "purchase:" + id, now.Title, "استعلام دوباره", new { now.Status }, me.Ip);
        return true;
    }

    /// <summary>For the rare receipt that the store cannot confirm but a person has seen paid.</summary>
    public async Task<bool> GrantPurchase(Me me, Guid id, string? reason)
    {
        await Fresh();
        if (!live.Current.Features.ServerEconomy) throw new Refused(409, "ECONOMY_OFF", "اقتصاد سرور خاموش است.");
        return await Act(me, "purchase.grant", reason, async c =>
        {
            var p = await c.One("select player_id, title, grants::text, status from purchases where id = $1 for update", r => new { Player = r.GetString(0), Title = r.GetString(1), Grants = JsonSerializer.Deserialize<Reward>(r.GetString(2), EconomyConfig.Json)!, Status = r.GetString(3) }, id) ?? throw Refused.Missing("این خرید پیدا نشد.");
            if (p.Status is "granted" or "refunded") throw Refused.Bad("این خرید قبلاً تحویل شده است.");
            await Bank.Once(c, economy.Economy, p.Player, "buy:" + id, purse => purse.Give(p.Grants, "purchase", id.ToString(), admin: me.Id));
            await c.Run("update purchases set status = 'granted', granted_at = now(), checked_at = now(), problem = 'تحویل دستی' where id = $1", id);
            return ("purchase:" + id, p.Title, new { p.Player }, true);
        });
    }

    public async Task<object> Refund(Me me, Guid id, string? reason)
    {
        await Fresh();
        return await Act(me, "purchase.refund", reason, async c =>
        {
            var title = await c.One("select title from purchases where id = $1", r => r.GetString(0), id) ?? throw Refused.Missing("این خرید پیدا نشد.");
            var result = await Sales.Refund(c, economy.Economy, id, me.Id);
            return ("purchase:" + id, title, result, result);
        });
    }

    /// <summary>Taking the list of buyers out of the panel is itself written down.</summary>
    public Task<bool> Exported(Me me, string what, string? reason) => Act(me, "export", reason, _ => Task.FromResult<(string, string, object, bool)>(("export:" + what, what, new { }, true)));

    // ---- messages

    public sealed record Audience(string? Player, string? Store, int? VersionBelow, int? TrophiesFrom, int? TrophiesTo, int? AwayDays, int? ActiveDays, bool? Buyers);
    public sealed record NewMessage(string? Title, string? Body, string? Level, string? Image, string? Button, string? Target, Audience? Audience, Reward? Grants, DateTimeOffset? SendAt, DateTimeOffset? ExpiresAt);

    public async Task<int> CountAudience(Audience? a)
    {
        await using var c = await db.OpenConnectionAsync();
        return (await c.Rows("select count(*)::int from players p where in_audience($1::jsonb, p)", r => r.GetInt32(0), AudienceJson(a)))[0];
    }
    private static string AudienceJson(Audience? a) => JsonSerializer.Serialize(a ?? new(null, null, null, null, null, null, null, null), Sparse);
    private static readonly JsonSerializerOptions Sparse = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Test: only the team's players get it, at once.</summary>
    public async Task<object> Send(Me me, NewMessage? m, bool test, string? reason)
    {
        await Fresh();
        var (title, body) = (Names.Clean(m?.Title, 60), Names.Clean(m?.Body, 500));
        if (m is null || title.Length < 2 || body.Length < 2 || m.Level is not ("normal" or "push" or "important")) throw Refused.Bad("عنوان، متن و سطح پیام را کامل کن.");
        var grants = m.Grants is null || m.Grants.Empty ? null : Checked(m.Grants);
        if (grants is not null && !live.Current.Features.ServerEconomy) throw new Refused(409, "ECONOMY_OFF", "پیام هدیه‌دار به اقتصاد سرور نیاز دارد. آن را در تنظیمات زنده روشن کن.");
        if (grants is not null && !test && !me.May.Contains(Roles.Publish)) throw new Refused(403, "FORBIDDEN", "پیام هدیه‌دار را فقط سوپرادمین می‌فرستد.");
        if (m.ExpiresAt <= DateTimeOffset.UtcNow || m.ExpiresAt <= m.SendAt) throw Refused.Bad("پایان پیام باید بعد از ارسال باشد.");
        var team = live.Current.Team;
        if (test && team.Count == 0) throw Refused.Bad("اول کد بازیکن‌های تیم را در تنظیمات زنده بنویس.");
        return await Act(me, test ? "message.test" : "message.send", reason ?? (test ? "ارسال آزمایشی" : null), async c =>
        {
            var ids = new List<long>();
            foreach (var audience in test ? team.Select(p => AudienceJson(new(p, null, null, null, null, null, null, null))) : [AudienceJson(m.Audience)])
                ids.Add((await c.Rows("""
                    insert into messages (title, body, level, image, button, target, audience, grants, status, send_at, expires_at, created_by) values ($1, $2, $3, $4, $5, $6, $7::jsonb, $8::jsonb, 'scheduled', $9, $10, $11) returning id
                    """, r => r.GetInt64(0), title, body, m.Level, Clean(m.Image, 40), Clean(m.Button, 30), Clean(m.Target, 100), audience, grants is null ? null : To(grants),
                    test || m.SendAt is null ? DateTime.UtcNow : m.SendAt.Value.UtcDateTime, m.ExpiresAt?.UtcDateTime, me.Name))[0]);
            if (test || m.SendAt is null || m.SendAt <= DateTimeOffset.UtcNow) foreach (var id in ids) await Mail.Deliver(c, id);
            return ("message:" + ids[0], title, new { m.Level, m.Audience, grants, m.SendAt }, (object)new { ids });
        });
    }

    public Task<bool> StopMessage(Me me, long id, string? reason) => Act(me, "message.stop", reason, async c =>
    {
        var title = await c.One("update messages set status = 'stopped' where id = $1 and status <> 'stopped' returning title", r => r.GetString(0), id) ?? throw Refused.Missing("این پیام پیدا نشد.");
        await c.Tell(Signals.NewMail);
        return ("message:" + id, title, new { }, true);
    });

    // ---- help and conduct

    public Task<bool> Answer(Me me, long id, string? text, bool note, bool close) => Act(me, note ? "ticket.note" : "ticket.answer", "پاسخ به تیکت", async c =>
    {
        var body = Names.Clean(text, 2000);
        if (body.Length < 2) throw Refused.Bad("متن پاسخ را بنویس.");
        var t = await c.One("select subject, status from tickets where id = $1 for update", r => new { Subject = r.GetString(0), Status = r.GetString(1) }, id) ?? throw Refused.Missing("این تیکت پیدا نشد.");
        await c.Run("insert into ticket_messages (ticket_id, author, name, text) values ($1, $2, $3, $4)", id, note ? "note" : "admin", me.Name, body);
        if (!note) await c.Run("update tickets set status = $2, assignee_id = coalesce(assignee_id, $3), updated_at = now() where id = $1", id, close ? "closed" : "answered", me.Id);
        return ("ticket:" + id, t.Subject, new { close }, true);
    });

    public Task<bool> SetTicket(Me me, long id, string? status, bool? mine) => Act(me, "ticket.change", "تغییر تیکت", async c =>
    {
        if (status is not (null or "open" or "closed")) throw Refused.Bad("وضعیت درست نیست.");
        var subject = await c.One("update tickets set status = coalesce($2, status), assignee_id = case when $3 then $4 when $3 is false then null else assignee_id end, updated_at = now() where id = $1 returning subject",
            r => r.GetString(0), id, status, mine, me.Id) ?? throw Refused.Missing("این تیکت پیدا نشد.");
        return ("ticket:" + id, subject, new { status, mine }, true);
    });

    /// <summary>One decision for the report: silence, suspension or nothing. All open reports of the same kind about that player close with it.</summary>
    public Task<bool> Judge(Me me, long id, string? verdict, int hours, string? reason) => Act(me, "report." + verdict, reason, async c =>
    {
        if (verdict is not ("mute" or "suspend" or "dismiss") || verdict != "dismiss" && hours is < 1 or > 24 * 365) throw Refused.Bad("تصمیم درست نیست.");
        var r = await c.One("select target_id, kind, status from reports where id = $1 for update", x => new { Target = x.GetString(0), Kind = x.GetString(1), Status = x.GetString(2) }, id) ?? throw Refused.Missing("این گزارش پیدا نشد.");
        if (r.Status != "open") throw Refused.Bad("درباره‌ی این گزارش تصمیم گرفته شده است.");
        var name = await c.One("select name from players where id = $1 for update", x => x.GetString(0), r.Target) ?? throw NoPlayer();
        if (verdict == "mute") await c.Run("update players set muted_until = greatest(muted_until, now() + $2 * interval '1 hour') where id = $1", r.Target, hours);
        if (verdict == "suspend")
        {
            await c.Run("update players set suspended_until = greatest(suspended_until, now() + $2 * interval '1 hour'), suspended_reason = $3 where id = $1", r.Target, hours, Names.Clean(reason, 300));
            await c.Tell(Signals.Player(r.Target));
        }
        await c.Run("update reports set status = $3, decided_by = $4, decided_at = now() where status = 'open' and (id = $5 or $3 = 'acted' and target_id = $1 and kind = $2)", r.Target, r.Kind, verdict == "dismiss" ? "dismissed" : "acted", me.Name, id);
        return ("player:" + r.Target, name, new { report = id, r.Kind, hours = verdict == "dismiss" ? 0 : hours }, true);
    });

    // ---- advertising, events, experiments

    public sealed record Placement(string? Network, string? Format, string? UnitId, string? SecondNetwork, string? SecondUnitId, bool Active, int TrophiesFrom, bool HideFromBuyers);
    public Task<bool> SavePlacement(Me me, string place, Placement? a, string? reason) => Act(me, "ad.change", reason, async c =>
    {
        if (a is null || a.Network is not ("adivery" or "tapsell" or "house") || a.SecondNetwork is not (null or "" or "adivery" or "tapsell" or "house") || a.SecondNetwork == a.Network || a.TrophiesFrom < 0) throw Refused.Bad("شبکه‌ی تبلیغ را درست انتخاب کن.");
        if (a.Active && string.IsNullOrWhiteSpace(a.UnitId)) throw Refused.Bad("برای روشن کردن، شناسه‌ی جایگاه را از پنل شبکه بنویس.");
        foreach (var (network, unit) in new[] { (a.Network, a.UnitId), (a.SecondNetwork, a.SecondUnitId) }) if (network == "house" && unit is not ("shop" or "events" or "clan")) throw Refused.Bad("بنر خودمان باید به فروشگاه، رویدادها یا قبیله برود.");
        var title = await c.One("""
            update ad_placements set network = $2, format = $3, unit_id = $4, second_network = $5, second_unit_id = $6, active = $7, trophies_from = $8, hide_from_buyers = $9 where place = $1 returning title
            """, r => r.GetString(0), place, a.Network, Clean(a.Format, 40) ?? "", Clean(a.UnitId, 100) ?? "", Clean(a.SecondNetwork, 20), Clean(a.SecondUnitId, 100), a.Active, a.TrophiesFrom, a.HideFromBuyers) ?? throw Refused.Missing("این جایگاه وجود ندارد.");
        return ("ad:" + place, title, a, true);
    });

    public Task<bool> AdRevenue(Me me, string place, string? network, DateOnly day, long rial, string? reason) => Act(me, "ad.revenue", reason, async c =>
    {
        if (network is not ("adivery" or "tapsell") || rial is < 0 or > 100_000_000_000 || day > Iran.Day(DateTime.UtcNow)) throw Refused.Bad("شبکه، روز یا مبلغ درست نیست.");
        if (await c.Run("insert into ad_days (day, place, network, revenue_rial) select $1, place, $3, $4 from ad_placements where place = $2 on conflict (day, place, network) do update set revenue_rial = excluded.revenue_rial", day, place, network, rial) == 0) throw Refused.Missing("این جایگاه وجود ندارد.");
        return ("ad:" + place, place, new { network, day, rial }, true);
    });

    public sealed record Event(string? Title, string? Text, string? Kind, string? Metric, List<Happenings.Goal>? Goals, string? Image, DateTimeOffset StartsAt, DateTimeOffset EndsAt);
    /// <summary>A running event keeps its goals: players have already played for them.</summary>
    public Task<long> SaveEvent(Me me, long? id, Event? e, string? reason) => Act(me, "event.save", reason, async c =>
    {
        var title = Names.Clean(e?.Title, 60);
        if (e is null || title.Length < 2 || e.Kind is not ("season" or "challenge") || e.Metric is not ("wins" or "crowns" or "battles")) throw Refused.Bad("نام، نوع و معیار رویداد را کامل کن.");
        if (e.Goals is not { Count: >= 1 and <= 20 } || e.Goals.Zip(e.Goals.Skip(1)).Any(p => p.First.Count >= p.Second.Count) || e.Goals[0].Count < 1) throw Refused.Bad("هدف‌ها باید از کم به زیاد باشند.");
        foreach (var g in e.Goals) Checked(g.Reward);
        if (e.EndsAt <= e.StartsAt || e.EndsAt <= DateTimeOffset.UtcNow || e.EndsAt - e.StartsAt > TimeSpan.FromDays(120)) throw Refused.Bad("زمان رویداد درست نیست.");
        object?[] values = [title, Names.Clean(e.Text, 300), e.Kind, e.Metric, To(e.Goals), Clean(e.Image, 40), e.StartsAt.UtcDateTime, e.EndsAt.UtcDateTime];
        if (id is null) id = (await c.Rows("insert into events (title, text, kind, metric, goals, image, starts_at, ends_at) values ($1, $2, $3, $4, $5::jsonb, $6, $7, $8) returning id", r => r.GetInt64(0), values))[0];
        else
        {
            var started = await c.One("select starts_at <= now(), goals = $2::jsonb and metric = $3 from events where id = $1 and not cancelled for update", r => new { Yes = r.GetBoolean(0), Same = r.GetBoolean(1) }, id, To(e.Goals), e.Metric) ?? throw Refused.Missing("این رویداد پیدا نشد.");
            if (started is { Yes: true, Same: false }) throw Refused.Bad("رویداد شروع شده است؛ هدف و جایزه‌اش دیگر عوض نمی‌شود.");
            await c.Run("update events set title = $1, text = $2, kind = $3, metric = $4, goals = $5::jsonb, image = $6, starts_at = $7, ends_at = $8 where id = $9", [.. values, id]);
        }
        return ("event:" + id, title, new { e.Kind, e.Metric, e.Goals, e.StartsAt, e.EndsAt }, id.Value);
    });

    public sealed record Article(string? Title, string? Text, string? Image, bool Published);
    /// <summary>News for the website. Taken back is unpublished, not deleted: the log still points at it.</summary>
    public Task<long> SaveNews(Me me, long? id, Article? a, string? reason) => Act(me, "news.save", reason, async c =>
    {
        var (title, text) = (Names.Clean(a?.Title, 80), Paragraphs(a?.Text, 4000));
        if (a is null || title.Length < 3 || text.Length < 10) throw Refused.Bad("تیتر و متن خبر را کامل بنویس.");
        if (id is null) id = (await c.Rows("insert into news (title, text, image, published_at, created_by) values ($1, $2, $3, case when $4 then now() end, $5) returning id", r => r.GetInt64(0), title, text, Clean(a.Image, 40), a.Published, me.Name))[0];
        else if (await c.Run("update news set title = $1, text = $2, image = $3, published_at = case when $4 then coalesce(published_at, now()) end, updated_at = now() where id = $5", title, text, Clean(a.Image, 40), a.Published, id) == 0) throw Refused.Missing("این خبر پیدا نشد.");
        return ("news:" + id, title, new { a.Published }, id.Value);
    });
    /// <summary>Like Names.Clean, but the lines stay.</summary>
    private static string Paragraphs(string? s, int max) => string.Join("\n", (s ?? "").Replace("\r", "").Split('\n').Select(l => Names.Clean(l, max))).Trim() is var t && t.Length > max ? t[..max] : t;

    public Task<bool> CancelEvent(Me me, long id, string? reason) => Act(me, "event.cancel", reason, async c =>
    {
        var title = await c.One("update events set cancelled = true where id = $1 and not cancelled returning title", r => r.GetString(0), id) ?? throw Refused.Missing("این رویداد پیدا نشد.");
        return ("event:" + id, title, new { }, true);
    });

    public sealed record Experiment(string? Key, string? Title, List<string>? Variants, int Share);
    public Task<bool> StartExperiment(Me me, Experiment? x, string? reason) => Act(me, "experiment.start", reason, async c =>
    {
        var title = Names.Clean(x?.Title, 60);
        if (x?.Key is not { Length: >= 2 and <= 40 } key || !key.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-') || title.Length < 2) throw Refused.Bad("کلید انگلیسی و نام آزمایش را بنویس.");
        if (x.Variants is not { Count: >= 2 and <= 5 } v || v.Distinct().Count() != v.Count || v.Any(n => n.Length is 0 or > 30) || x.Share is < 1 or > 100) throw Refused.Bad("دو تا پنج گروه با نام جدا لازم است.");
        if (await c.Run("insert into experiments (key, title, variants, share) values ($1, $2, $3, $4) on conflict do nothing", key, title, v.ToArray(), x.Share) == 0) throw Refused.Bad("این کلید قبلاً استفاده شده است.");
        return ("experiment:" + key, title, x, true);
    });
    public Task<bool> EndExperiment(Me me, string key, string? reason) => Act(me, "experiment.end", reason, async c =>
    {
        var title = await c.One("update experiments set ends_at = now() where key = $1 and (ends_at is null or ends_at > now()) returning title", r => r.GetString(0), key) ?? throw Refused.Missing("این آزمایش پیدا نشد.");
        return ("experiment:" + key, title, new { }, true);
    });
}
