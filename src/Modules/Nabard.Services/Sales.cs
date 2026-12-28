using System.Text.Json;
using Nabard.Data;
using Nabard.Economy;
using Nabard.LiveConfig;
using Nabard.Shared;
using Npgsql;

namespace Nabard.Services;

public sealed record Product(string Sku, string Title, string Description, long PriceRial, Reward Grants, bool Active, DateTime? StartsAt, DateTime? EndsAt, int? PerPlayer, int Position);

/// <summary>Purchases with real money. A receipt is written down first, then checked, then paid out exactly once.</summary>
public sealed class Sales(NpgsqlDataSource db, StoreClient stores, EconomyState now, LiveState live)
{
    public const string ProductColumns = "sku, title, description, price_rial, grants::text, active, starts_at, ends_at, per_player, position";
    public static Product ReadProduct(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3), JsonSerializer.Deserialize<Reward>(r.GetString(4), EconomyConfig.Json)!, r.GetBoolean(5), r.Maybe<DateTime?>(6), r.Maybe<DateTime?>(7), r.Maybe<int?>(8), r.GetInt32(9));

    public async Task<List<Product>> ForSale(string player)
    {
        var f = live.Current.Features;
        if (!f.Shop || !f.ServerEconomy) return [];
        await using var c = await db.OpenConnectionAsync();
        return await c.Rows($"""
            select {ProductColumns} from products p where active and (starts_at is null or starts_at <= now()) and (ends_at is null or ends_at > now())
              and (per_player is null or per_player > (select count(*) from purchases b where b.player_id = $1 and b.sku = p.sku and b.status <> 'rejected')) order by position, sku
            """, ReadProduct, player);
    }

    /// <summary>The phone calls this after paying, and again until the status is no longer "pending". Then it tells the store the purchase is used.</summary>
    public async Task<object> Send(string player, string? store, string? sku, string? token)
    {
        if (store is not ("bazaar" or "myket") || sku is not { Length: > 0 and <= 100 } || token is not { Length: > 3 and <= 500 }) throw Refused.Bad("رسید خرید درست نیست.");
        Guid id;
        await using (var c = await db.OpenConnectionAsync())
        {
            var known = await c.One("select id, player_id from purchases where store = $1 and store_token = $2", r => new { Id = r.GetGuid(0), Player = r.GetString(1) }, store, token);
            if (known is null)
            {
                // Not only products still on sale: whoever paid a minute too late gets the goods as well.
                var p = await c.One($"select {ProductColumns} from products where sku = $1", ReadProduct, sku) ?? throw Refused.Missing("این محصول شناخته نشد.");
                if ((await c.Rows("select count(*)::int from purchases where player_id = $1 and status in ('pending', 'rejected') and created_at > now() - interval '1 hour'", r => r.GetInt32(0), player))[0] >= 20) throw new Refused(429, "RATE_LIMITED", "کمی بعد دوباره تلاش کن.");
                await c.Run("""
                    insert into purchases (id, player_id, store, store_token, sku, title, amount_rial, grants) values ($1, $2, $3, $4, $5, $6, $7, $8::jsonb) on conflict (store, store_token) do nothing
                    """, Guid.CreateVersion7(), player, store, token, sku, p.Title, p.PriceRial, JsonSerializer.Serialize(p.Grants, EconomyConfig.Json));
                known = await c.One("select id, player_id from purchases where store = $1 and store_token = $2", r => new { Id = r.GetGuid(0), Player = r.GetString(1) }, store, token);
            }
            if (known!.Player != player) throw new Refused(409, "RECEIPT_USED", "این رسید برای حساب دیگری ثبت شده است.");
            id = known.Id;
        }
        await Check(id);
        await using var again = await db.OpenConnectionAsync();
        return (await again.One("select status, sku, grants::text from purchases where id = $1", r => new { id, status = r.GetString(0) is "stuck" ? "pending" : r.GetString(0), sku = r.GetString(1), grants = JsonSerializer.Deserialize<Reward>(r.GetString(2), EconomyConfig.Json) }, id))!;
    }

    /// <summary>Asks the store about one waiting purchase and pays it out. Safe to call at any time, from several places at once.</summary>
    public async Task Check(Guid id, bool again = false)
    {
        var p = await Load(id);
        if (p is null || !(p.Status is "pending" or "stuck" || again && p.Status == "rejected")) return;
        var answer = await stores.Ask(p.Store, p.Sku, p.Token);
        if (answer is { Receipt: Receipt.Paid, Payload: { Length: > 0 } payload } && payload != p.Player) answer = answer with { Receipt = Receipt.Unknown, Problem = $"رسید برای بازیکن {payload[..Math.Min(20, payload.Length)]} ساخته شده است" };
        if (answer.Receipt == Receipt.Paid && !live.Current.Features.ServerEconomy) answer = answer with { Receipt = Receipt.Unknown, Problem = "پول پرداخت شده، ولی اقتصاد سرور خاموش است" };
        await db.InTransaction(async c =>
        {
            var status = await c.One("select status from purchases where id = $1 for update", r => r.GetString(0), id);
            if (status is "granted" or "refunded") return false;
            if (answer.Receipt == Receipt.Paid)
            {
                await Bank.Once(c, now.Economy, p.Player, "buy:" + id, purse => purse.Give(p.Grants, "purchase", id.ToString()));
                await c.Run("update purchases set status = 'granted', granted_at = now(), checked_at = now(), problem = null, attempts = attempts + 1, store_answer = $2::jsonb where id = $1", id, answer.Raw);
            }
            else if (answer.Receipt == Receipt.NotPaid)
                await c.Run("update purchases set status = 'rejected', problem = $2, attempts = attempts + 1, store_answer = $3::jsonb where id = $1", id, answer.Problem, answer.Raw);
            else        // 1, 2, 4 ... minutes, at most an hour; after about a day a person has to look
                await c.Run("""
                    update purchases set attempts = attempts + 1, problem = $2, store_answer = coalesce($3::jsonb, store_answer), status = case when attempts >= 30 then 'stuck' else 'pending' end,
                           next_try = now() + least(60, power(2, least(attempts, 10))) * interval '1 minute' where id = $1
                    """, id, answer.Problem, answer.Raw);
            return true;
        });
    }

    /// <summary>One round of the background work: waiting receipts, and a daily look whether the store gave money back.</summary>
    public async Task Round()
    {
        List<Guid> waiting, old;
        await using (var c = await db.OpenConnectionAsync())
        {
            waiting = await c.Rows("select id from purchases where status = 'pending' and next_try <= now() and attempts > 0 order by next_try limit 20", r => r.GetGuid(0));
            old = await c.Rows("select id from purchases where status = 'granted' and not store_refund and checked_at < now() - interval '1 day' and created_at > now() - interval '14 days' order by checked_at limit 10", r => r.GetGuid(0));
        }
        foreach (var id in waiting) await Check(id);
        foreach (var id in old)
        {
            var p = (await Load(id))!;
            var answer = await stores.Ask(p.Store, p.Sku, p.Token);
            await using var c = await db.OpenConnectionAsync();
            await c.Run("update purchases set checked_at = now(), store_refund = $2 where id = $1 and status = 'granted'", id, answer.Receipt == Receipt.NotPaid);
        }
    }

    /// <summary>Takes back what is still there. The money itself goes back through the store's own panel.</summary>
    public static async Task<object> Refund(NpgsqlConnection c, EconomyConfig e, Guid id, int admin)
    {
        var p = await c.One("select player_id, status, grants::text from purchases where id = $1 for update", r => new { Player = r.GetString(0), Status = r.GetString(1), Grants = JsonSerializer.Deserialize<Reward>(r.GetString(2), EconomyConfig.Json)! }, id) ?? throw Refused.Missing("این خرید پیدا نشد.");
        if (p.Status != "granted") throw Refused.Bad("فقط خرید تحویل‌شده برمی‌گردد.");
        var missing = new Dictionary<string, long>();
        await Bank.Once(c, e, p.Player, "refund:" + id, purse =>
        {
            foreach (var (currency, amount, have) in new[] { ("gold", p.Grants.Gold, purse.Gold), ("gems", p.Grants.Gems, purse.Gems), ("steel", p.Grants.Steel, purse.Steel) })
            {
                purse.Take(currency, Math.Min(amount, have), "refund", id.ToString(), admin);
                if (amount > have) missing[currency] = amount - have;
            }
            foreach (var (card, n) in p.Grants.Cards ?? [])
            {
                var have = purse.Card(card).Shards;
                purse.TakeShards(card, Math.Min(n, have), "refund", id.ToString(), admin);
                if (n > have) missing[card] = n - have;
            }
            if (p.Grants.Chest is not null) missing["chest"] = 1;
        });
        await c.Run("update purchases set status = 'refunded', store_refund = false, not_returned = $2::jsonb where id = $1", id, missing.Count == 0 ? null : JsonSerializer.Serialize(missing));
        return new { missing };
    }

    private sealed record Waiting(string Player, string Store, string Token, string Sku, Reward Grants, string Status);
    private async Task<Waiting?> Load(Guid id)
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.One("select player_id, store, store_token, sku, grants::text, status from purchases where id = $1", r => new Waiting(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), JsonSerializer.Deserialize<Reward>(r.GetString(4), EconomyConfig.Json)!, r.GetString(5)), id);
    }
}
