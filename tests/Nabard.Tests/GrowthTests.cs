using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Nabard.Data;
using Nabard.Game.Host.Online;
using Npgsql;

namespace Nabard.Tests;

/// <summary>Several game servers at once, and what the panel shows about their health.</summary>
internal static class GrowthTests
{
    private static string T(this JsonElement m) => m.GetProperty("t").GetString()!;
    private static string S(this JsonElement m, string k) => m.GetProperty(k).GetString()!;

    public static async Task Nodes(NpgsqlDataSource db, Action<string, bool> check, Func<Dictionary<string, string?>, WebApplication> host)
    {
        var now = DateTime.UtcNow;
        Neighbours.Waiting W(string p, string n, int t, int ago, int cards = 0) => new(p, n, t, cards, now.AddSeconds(-ago));
        var pairs = Neighbours.Pairs([W("a", "n1", 1000, 9), W("b", "n1", 1000, 8), W("c", "n2", 1100, 7), W("d", "n2", 5000, 6), W("e", "n1", 90, 30)], now);
        check("phones of different servers are paired by trophies, and everyone after long enough", pairs.Count == 2 && pairs[0] is { Host: "n1", Stays: "a", Comes: "c" } && pairs[1] is { Stays: "d", Comes: "b" } or { Stays: "d", Comes: "e" } || pairs is [{ Stays: "a", Comes: "c" }, { Stays: "e", Comes: "d" }] or [{ Stays: "a", Comes: "c" }, { Stays: "d" }]);

        async Task<T1> Ask<T1>(string sql, params object?[] v) { await using var c = await db.OpenConnectionAsync(); return (await c.Rows(sql, r => r.GetFieldValue<T1>(0), v))[0]; }
        async Task<bool> Until(Func<Task<bool>> ok, int seconds = 30) { for (var i = 0; i < seconds * 10; i++) { if (await ok()) return true; await Task.Delay(100); } return false; }
        await using (var c = await db.OpenConnectionAsync()) { await c.Run("delete from server_status"); await c.Run("update live_settings set value = value || '{\"serverEconomy\": false}' where key = 'features'"); }
        var one = host(new() { ["Online:Node"] = "n1", ["Online:DrainSeconds"] = "60" });
        var two = host(new() { ["Online:Node"] = "n2", ["Online:DrainSeconds"] = "1" });
        await one.StartAsync(); await two.StartAsync();
        Uri At(string node) => new((node == "n1" ? one : two).Urls.First().Replace("http", "ws") + "/ws/" + node);
        var n1 = (Neighbours)one.Services.GetService(typeof(Neighbours))!; var n2 = (Neighbours)two.Services.GetService(typeof(Neighbours))!;
        check("two servers find each other", await Until(() => Task.FromResult(!n1.Alone && !n2.Alone)));
        string[] deck = [.. BattleCore.Cards.Take(8).Select(c => c.id)];

        // ---- a queue shared by both
        await using var a = await Phone.Connect(At("n1"), "یکم"); await using var b = await Phone.Connect(At("n2"), "دوم");
        await using (var c = await db.OpenConnectionAsync()) await c.Run("update players set trophies = 9000 where id = any($1)", (object)new[] { a.Id, b.Id });
        await a.Ask(new { t = "join", deck, moves = 1 }, "wait"); await b.Ask(new { t = "join", deck, moves = 1 }, "wait");
        var wa = a.Next(12); var wb = b.Next(12);
        var first = await Task.WhenAny(wa, wb);
        var move = await first;
        check("one of two phones on different servers is asked to move", move.T() == "move" && move.S("ticket").Length == 32 && move.S("node") == (first == wa ? "n2" : "n1"));
        var (goes, stays, waits) = first == wa ? (a, b, wb) : (b, a, wa);
        await using var moved = await Phone.Connect(At(move.S("node")), "", goes.Token);
        await moved.Send(new { t = "join", deck, moves = 1, ticket = move.S("ticket") });
        var match = await moved.Wait("match"); var other = await waits;
        check("and meets the one that stayed", other.T() == "match" && match.GetProperty("seed").GetInt32() == other.GetProperty("seed").GetInt32() && match.GetProperty("side").GetInt32() != other.GetProperty("side").GetInt32());
        await moved.Send(new { t = "surrender" });
        await using var old = await Phone.Connect(At("n1"), "نسخه‌ی قدیمی");
        await old.Ask(new { t = "join", deck }, "wait");
        await Task.Delay(1500);
        check("a phone that cannot move stays out of the shared queue", await Ask<int>("select count(*)::int from waiting_players") == 0);
        await old.DisposeAsync();
        check("the battle counts as usual", (await stays.Wait("end")).GetProperty("winner").GetInt32() == other.GetProperty("side").GetInt32() && await Ask<int>("select losses from players where id = $1", moved.Id) == 1);
        await using var lost = await Phone.Connect(At("n1"), "بلیت کهنه");
        check("a ticket nobody waits for leads to the queue", (await lost.Ask(new { t = "join", deck, moves = 1, ticket = "gone" }, "wait")).T() is "wait" or "match");
        await lost.DisposeAsync();

        // ---- a room code
        var code = (await a.Ask(new { t = "join", deck, moves = 1, mode = "friend_create" }, "room")).S("code");
        await using var guest = await Phone.Connect(At("n2"), "مهمان");
        check("a room code of the other server sends the phone there", (await guest.Ask(new { t = "join", deck, moves = 1, mode = "friend_join", code }, "move")).S("node") == "n1");
        await using var there = await Phone.Connect(At("n1"), "", guest.Token);
        check("where the room opens", (await there.Ask(new { t = "join", deck, moves = 1, mode = "friend_join", code }, "match")).T() == "match" && (await a.Wait("match")).T() == "match" && await Until(async () => await Ask<int>("select count(*)::int from open_rooms") == 0));

        // ---- clan chat
        await using var chief = await Phone.Connect(At("n1"), "رهبر"); await using var member = await Phone.Connect(At("n2"), "عضو");
        var clan = (await chief.Ask(new { t = "clan_create", name = "دژ دور" }, "clan")).GetProperty("clan").S("id");
        await member.Ask(new { t = "clan_join", id = clan }, "clan");
        check("a new member is seen on the other server", (await chief.Wait("clan")).GetProperty("clan").GetProperty("members").GetArrayLength() == 2);
        await chief.Send(new { t = "clan_chat", text = "درود از آن سو" });
        check("clan chat crosses servers, once", (await member.Wait("clan_msg")).S("text") == "درود از آن سو" && (await chief.Wait("clan_msg")).S("text") == "درود از آن سو");
        await member.Send(new { t = "clan_chat", text = "دومی" });
        check("in both directions", (await chief.Wait("clan_msg")).S("text") == "دومی" && (await member.Wait("clan_msg")).S("text") == "دومی");

        // ---- one server stops while both have battles
        await using var p = await Phone.Connect(At("n2"), "آن سو ۱"); await using var q = await Phone.Connect(At("n2"), "آن سو ۲");
        await p.Ask(new { t = "join", deck }, "wait"); await q.Send(new { t = "join", deck }); await p.Wait("match");
        using var http = new HttpClient();
        check("a server in service is ready", (int)(await http.GetAsync(one.Urls.First() + "/ready")).StatusCode == 200);
        var stopping = one.StopAsync();
        await Task.Delay(500);
        check("a stopping server says so to the proxy", (int)(await http.GetAsync(one.Urls.First() + "/ready")).StatusCode == 503);
        check("and sends new players to the other one", (await chief.Ask(new { t = "join", deck, moves = 1 }, "move")).S("node") == "n2");
        await there.Send(new { t = "play", idx = 0, x = 4, y = 9 });
        await Task.Delay(1500);
        long tick = 0; for (var i = 0; i < 40; i++) tick = (await there.Wait("tk")).GetProperty("n").GetInt64();
        check("its open battle goes on", !stopping.IsCompleted && tick > 30);
        await there.Send(new { t = "surrender" });
        check("until it has an end", (await a.Wait("end")).S("reason") == "surrender");
        await stopping; await one.DisposeAsync();
        await p.Send(new { t = "surrender" });
        check("the battles of the other server were not touched", (await q.Wait("end")).S("reason") == "surrender");
        await two.StopAsync(); await two.DisposeAsync();
        await using (var c = await db.OpenConnectionAsync()) { await c.Run("delete from server_status"); await c.Run("delete from waiting_players"); }
    }

    public static async Task Panel(NpgsqlDataSource db, Action<string, bool> check, string web, FakeStore store, AdminTests.Browser owner, AdminTests.Browser support, Uri ws, string player)
    {
        async Task Sql(string sql, params object?[] v) { await using var c = await db.OpenConnectionAsync(); await c.Run(sql, v); }
        async Task<bool> Until(Func<bool> ok) { for (var i = 0; i < 200; i++) { if (ok()) return true; await Task.Delay(100); } return false; }

        var story = (await support.Get($"/v1/players/{player}/timeline")).Body;
        var kinds = story.GetProperty("rows").EnumerateArray().Select(r => r.S("kind")).ToHashSet();
        check("a player's story has battles, money and what admins did", kinds.Contains("battle") && kinds.Contains("money") && kinds.Contains("admin"));
        var last = story.GetProperty("rows").EnumerateArray().Last().S("at");
        check("and goes on where the page ended", (await support.Get($"/v1/players/{player}/timeline?before={Uri.EscapeDataString(last)}")).Body.GetProperty("rows").EnumerateArray().All(r => r.GetProperty("at").GetDateTime() < DateTime.Parse(last).ToUniversalTime()));

        // ---- closing a card
        string[] deck = [.. BattleCore.Cards.Where(c => c.arena == 1).Concat(BattleCore.Cards.Where(c => c.arena == 2)).Take(8).Select(c => c.id)];
        check("only real cards can be closed", (await owner.Put("/v1/lists/closedCards", new { list = new[] { "ghost" }, reason = "آزمون" })).Status == 400);
        await owner.Put("/v1/lists/closedCards", new { list = new[] { deck[0] }, reason = "کارت ایراد دارد" });
        await using var x = await Phone.Connect(ws, "بسته");
        await Sql("update players set trophies = 700 where id = $1", x.Id);
        JsonElement no = default;
        for (var i = 0; i < 50; i++) { no = await x.Ask(new { t = "join", deck, mode = "friend_create" }, "room"); if (no.T() == "error") break; await Task.Delay(100); }
        check("a closed card cannot be brought into a battle", no.T() == "error" && no.S("msg").Contains("بسته"));
        await owner.Put("/v1/lists/closedCards", new { list = Array.Empty<string>(), reason = "درست شد" });
        for (var i = 0; i < 50; i++) { no = await x.Ask(new { t = "join", deck, mode = "friend_create" }, "room"); if (no.T() != "error") break; await Task.Delay(100); }
        check("and opens again", no.T() == "room");

        // ---- news
        check("support writes no news", (await support.Post("/v1/news", new { article = new { title = "خبر تازه", text = "متن خبر تازه است", published = true }, reason = "آزمون" })).Status == 403);
        var id = (await owner.Post("/v1/news", new { article = new { title = "فصل تازه", text = "خط یکم\nخط دوم <b>", published = false }, reason = "پیش‌نویس" })).Body.GetProperty("id").GetInt64();
        using var http = new HttpClient { BaseAddress = new Uri(web) };
        async Task<JsonElement> News() => JsonDocument.Parse(await http.GetStringAsync("/v1/news")).RootElement.GetProperty("news");
        check("a draft is not on the website", (await News()).GetArrayLength() == 0);
        await owner.Put($"/v1/news/{id}", new { article = new { title = "فصل تازه", text = "خط یکم\nخط دوم <b>", published = true }, reason = "انتشار" });
        check("published news is, with its lines", (await News())[0].S("text") == "خط یکم\nخط دوم <b>");

        check("our own banner leads only into the game", (await owner.Put("/v1/ads/menu", new { placement = new { network = "house", format = "بنر", unitId = "http://x", active = true, trophiesFrom = 0 }, reason = "آزمون" })).Status == 400
            && (await owner.Put("/v1/ads/menu", new { placement = new { network = "house", format = "بنر", unitId = "shop", active = true, trophiesFrom = 0, hideFromBuyers = false }, reason = "آزمون" })).Status == 200);

        foreach (var path in new[] { "/v1/health", "/v1/differing", "/v1/ads/effect", "/v1/news", "/v1/cards/stats?arena=3", "/v1/cards/stats?core=" + BattleCore.Version }) check("the panel reads " + path, (await owner.Get(path)).Status == 200);
        check("card numbers can be asked for one arena", (await owner.Get("/v1/cards/stats?arena=15")).Body.GetProperty("decks").GetInt32() == 0 && (await owner.Get("/v1/cards/stats")).Body.GetProperty("decks").GetInt32() > 0);

        // ---- alerts
        store.Said.Clear();
        await Sql("update wallets set gold = gold + 1 where player_id = $1", player);
        await Sql("insert into jobs (name, last_ok, last_failed, problem) values ('backup', now() - interval '2 days', null, null)");
        check("the team hears that the backup is old, once", await Until(() => store.Said.Any(s => s.Contains("پشتیبان"))));
        await Sql("update wallets set gold = gold - 1 where player_id = $1", player);
        await Task.Delay(2500);
        check("not every minute again", store.Said.Count(s => s.Contains("⚠️") && s.Contains("پشتیبان")) == 1);
        check("the panel counts it", (await owner.Get("/v1/waiting")).Body.GetProperty("alerts").GetInt32() >= 1);
        await Sql("update jobs set last_ok = now() where name = 'backup'");
        check("and hears when it is over", await Until(() => store.Said.Any(s => s.Contains("✅") && s.Contains("پشتیبان"))));
        check("background work leaves its mark", (await owner.Get("/v1/health")).Body.GetProperty("jobs").EnumerateArray().Any(j => j.S("name") == "messages"));
    }
}
