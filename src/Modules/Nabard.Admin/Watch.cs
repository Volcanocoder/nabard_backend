using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nabard.Data;
using Npgsql;

namespace Nabard.Admin;

/// <summary>
/// Looks once a minute for what a person must hear of. It runs beside the panel, so it also notices when the game server is gone.
/// Alerts:Url and Alerts:Chat send each alert to a Bale or Telegram group; both understand the same request.
/// </summary>
public sealed class Watch(NpgsqlDataSource db, Reports reports, IHttpClientFactory http, IConfiguration config, ILogger<Watch> log) : BackgroundService
{
    public sealed record Alarm(string Key, string Title, string Details);
    private DateTime _balance = DateTime.MinValue;
    private Alarm? _wrongBalance;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(config.GetValue("Alerts:EverySeconds", 60)), stop); } catch (OperationCanceledException) { return; }
            try { await Round(); } catch (Exception e) { log.LogError(e, "The watch failed; it looks again in a minute"); }
        }
    }

    public async Task Round()
    {
        var now = await Look();
        await using var c = await db.OpenConnectionAsync();
        foreach (var a in now)
            await c.Run("""
                insert into alerts (key, title, details) values ($1, $2, $3)
                on conflict (key) do update set title = excluded.title, details = excluded.details, seen_at = now(),
                    since = case when alerts.ended_at is null then alerts.since else now() end, told_at = case when alerts.ended_at is null then alerts.told_at end, ended_at = null
                """, a.Key, a.Title, a.Details);
        var over = await c.Rows("update alerts set ended_at = now() where ended_at is null and not (key = any($1)) returning title, told_at is not null", r => (Title: r.GetString(0), Told: r.GetBoolean(1)), (object)now.Select(a => a.Key).ToArray());
        if (config["Alerts:Url"] is not { Length: > 0 } url || config["Alerts:Chat"] is not { Length: > 0 } chat) return;
        foreach (var (key, text) in await c.Rows("select key, title || E'\\n' || details from alerts where ended_at is null and told_at is null", r => (r.GetString(0), r.GetString(1))))
            if (await Say(url, chat, "⚠️ هفت خوان: " + text)) await c.Run("update alerts set told_at = now() where key = $1", key);
        foreach (var o in over.Where(o => o.Told)) await Say(url, chat, "✅ هفت خوان: برطرف شد، " + o.Title);
    }

    /// <summary>The address holds the bot's key, so it never goes into the log.</summary>
    private async Task<bool> Say(string url, string chat, string text)
    {
        try
        {
            using var client = http.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            using var r = await client.PostAsJsonAsync(url, new { chat_id = chat, text });
            if (r.IsSuccessStatusCode) return true;
            log.LogWarning("The alert was not taken: {Status}", (int)r.StatusCode);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException) { log.LogWarning("The alert was not sent: {Why}", e.GetType().Name); }
        return false;
    }

    private async Task<List<Alarm>> Look()
    {
        var found = new List<Alarm>();
        await using var c = await db.OpenConnectionAsync();
        var s = (await c.Rows("""
            select (select count(*) from server_status where at > now() - interval '1 minute')::int, (select count(*) from server_status where at > now() - interval '1 day')::int,
                   (select coalesce(sum(errors), 0) from server_status where at > now() - interval '1 minute')::int, (select coalesce(max(slow_ms), 0) from server_status where at > now() - interval '1 minute')::int,
                   (select count(*) from purchases where status = 'stuck' or status = 'pending' and attempts >= 4)::int,
                   (select count(*) from match_players s join matches m on m.id = s.match_id where m.ended_at > now() - interval '1 hour' and s.desync_tick is not null)::int,
                   (select count(*) from match_players s join matches m on m.id = s.match_id where m.ended_at > now() - interval '1 hour')::int, pg_database_size(current_database()) / 1048576
            """, r => new { Up = r.GetInt32(0), Known = r.GetInt32(1), Errors = r.GetInt32(2), Slow = r.GetInt32(3), Purchases = r.GetInt32(4), Differ = r.GetInt32(5), Played = r.GetInt32(6), Size = r.GetInt64(7) }))[0];
        if (s is { Up: 0, Known: > 0 }) found.Add(new("server", "سرور بازی پاسخ نمی‌دهد", "بیشتر از یک دقیقه است که خبری از آن نیست."));
        if (s.Errors >= 20) found.Add(new("errors", "خطای سرور زیاد شده است", $"{s.Errors} خطا در یک ساعت گذشته."));
        if (s.Slow >= 500) found.Add(new("slow", "ساعت نبردها عقب می‌افتد", $"تا {s.Slow} میلی‌ثانیه تأخیر. پردازنده‌ی سرور پر است."));
        if (s.Purchases > 0) found.Add(new("purchases", "خرید گیرکرده داریم", $"{s.Purchases} رسید هنوز تحویل نشده است. صفحه‌ی خریدها را ببین."));
        if (s.Played >= 40 && s.Differ * 20 > s.Played) found.Add(new("desync", "نبرد گوشی‌ها با سرور یکی نیست", $"{s.Differ} از {s.Played} در یک ساعت گذشته."));
        foreach (var (name, problem) in await c.Rows("select name, coalesce(problem, '') from jobs where last_failed > coalesce(last_ok, 'epoch') and last_failed > now() - interval '1 day' and (last_ok is null or last_ok < now() - interval '10 minutes')", r => (r.GetString(0), r.GetString(1))))
            found.Add(new("job:" + name, $"کار «{name}» انجام نمی‌شود", problem));
        if ((await c.Rows("select last_ok < now() - interval '26 hours' from jobs where name = 'backup' and last_ok is not null", r => r.GetBoolean(0))).Contains(true)) found.Add(new("backup", "پشتیبان تازه نداریم", "بیشتر از یک روز از آخرین پشتیبان گذشته است."));

        if (_balance < DateTime.UtcNow.AddHours(-1))
        {
            var wrong = await reports.WrongBalances();
            _wrongBalance = wrong > 0 ? new("ledger", "دفتر با کیف پول یکی نیست", $"{wrong} مورد. صفحه‌ی کیف پول را ببین.") : null;
            _balance = DateTime.UtcNow;
        }
        if (_wrongBalance is not null) found.Add(_wrongBalance);
        return found;
    }
}
