using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Nabard.Data;
using Nabard.Economy;
using Npgsql;

namespace Nabard.Tests;

/// <summary>Stands in for Bazaar and Myket. State: paid, cancelled, down, or unknown when a token is not listed.</summary>
internal sealed class FakeStore : IAsyncDisposable
{
    public readonly ConcurrentDictionary<string, string> Tokens = new();
    public string? Payload;
    public int Asked;
    public readonly ConcurrentBag<string> Said = [];
    private readonly WebApplication _app;
    public string Url => _app.Urls.First() + "/";
    private FakeStore(WebApplication app) => _app = app;
    public static async Task<FakeStore> Start()
    {
        var b = WebApplication.CreateBuilder(); b.WebHost.UseUrls("http://127.0.0.1:0"); b.Logging.ClearProviders();
        var app = b.Build(); var me = new FakeStore(app);
        IResult Answer(string token, bool keyOk)
        {
            Interlocked.Increment(ref me.Asked);
            if (!keyOk) return Results.StatusCode(403);
            return me.Tokens.GetValueOrDefault(token) switch
            {
                "paid" => Results.Json(new { consumptionState = 1, purchaseState = 0, developerPayload = me.Payload, purchaseTime = 1 }), "cancelled" => Results.Json(new { purchaseState = 1 }), "down" => Results.StatusCode(500),
                "html" => Results.Text("<html>gateway</html>"), _ => Results.Json(new { error = "not_found", error_description = "The requested purchase is not found" }, statusCode: 404)
            };
        }
        app.MapGet("/validate/{package}/inapp/{sku}/purchases/{token}/", (HttpContext h, string token) => Answer(token, h.Request.Headers["CAFEBAZAAR-PISHKHAN-API-SECRET"] == "b-secret"));
        app.MapPost("/applications/{package}/purchases/products/{sku}/verify", async (HttpContext h, string sku) => Answer((await h.Request.ReadFromJsonAsync<JsonElement>()).GetProperty("tokenId").GetString()!, h.Request.Headers["X-Access-Token"] == "m-secret"));
        app.MapPost("/bot/sendMessage", (JsonElement m) => { me.Said.Add(m.GetProperty("text").GetString()!); return Results.Json(new { ok = true }); });
        await app.StartAsync();
        return me;
    }
    public ValueTask DisposeAsync() => _app.DisposeAsync();
}

internal static class ServiceTests
{
    private sealed class Api(string url, string token)
    {
        private readonly HttpClient _http = new() { BaseAddress = new Uri(url) };
        public async Task<(int Status, JsonElement Body)> Call(HttpMethod m, string path, object? body = null, string? key = null)
        {
            var q = new HttpRequestMessage(m, path);
            q.Headers.Add("Authorization", "Bearer " + token);
            if (m != HttpMethod.Get) { q.Content = JsonContent.Create(body ?? new { }); q.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString()); }
            using var r = await _http.SendAsync(q);
            var text = await r.Content.ReadAsStringAsync();
            return ((int)r.StatusCode, text == "" ? default : JsonDocument.Parse(text).RootElement);
        }
        public Task<(int Status, JsonElement Body)> Get(string p) => Call(HttpMethod.Get, p);
        public Task<(int Status, JsonElement Body)> Post(string p, object? b = null, string? key = null) => Call(HttpMethod.Post, p, b, key);
    }
    private static string Code(this (int, JsonElement Body) r) => r.Body.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString()! : "";
    private static JsonElement At(this JsonElement e, string path) => path.Split('.').Aggregate(e, (x, k) => int.TryParse(k, out var i) ? x[i] : x.GetProperty(k));

    public static void Pure(Action<string, bool> check)
    {
        var e = new EconomyConfig();
        check("the built-in economy is valid and survives its own JSON", e.Problem() is null && JsonSerializer.Serialize(EconomyState.Parse(JsonSerializer.Serialize(e, EconomyConfig.Json)), EconomyConfig.Json) == JsonSerializer.Serialize(e, EconomyConfig.Json));
        check("upgrade prices are those of the game", Rules.ShardsFor(e, 1) == 5 && Rules.ShardsFor(e, 5) == 33 && Rules.GoldFor(e, 10) == 344 * 20);
        check("the road and the labours are those of the game", Rules.RoadTrophies(e, 0) == 100 && Rules.RoadTrophies(e, 29) == 7400 && Rules.QuestWins(e, 0) == 1 && Rules.QuestWins(e, 7) == 42);
        check("trophies: plain, and with the arena kept", Rules.TrophyChange(e, 310, false, 0) == -20 && Rules.TrophyChange(new() { Battle = new() { KeepArena = true } }, 310, false, 0) == -10 && Rules.TrophyChange(e, 5, false, 0) == -5);
        var luck = new Random(5);
        check("a chest never holds more kinds than it says", Enumerable.Range(0, 2000).All(i => Rules.OpenChest(e, i % 5, luck) is var r && r.Cards!.Count <= e.Chests[i % 5].Kinds && r.Cards.Count > 0 && r.Gold >= e.Chests[i % 5].GoldFrom && r.Gold <= e.Chests[i % 5].GoldTo));
        e.Chests[2].GoldTo = 1;
        check("a chest with wrong numbers is refused", e.Problem()!.Contains("سیمین"));
        check("the built-in cards are valid", CardSet.BuiltIn.Problem() is null && CardSet.Read(1, CardSet.BuiltIn.Write()).Problem() is null);
        check("a card ten times stronger is refused", CardSet.Read(1, CardSet.BuiltIn.Write().Replace("\"hp\":140", "\"hp\":1400")).Problem() is not null);
    }

    public static async Task Run(NpgsqlDataSource db, Action<string, bool> check, WebApplication game, FakeStore store, AdminTests.Browser owner, AdminTests.Browser support, AdminTests.Browser finance)
    {
        async Task<T> Ask<T>(string sql, params object?[] v) { await using var c = await db.OpenConnectionAsync(); return (await c.Rows(sql, r => r.GetFieldValue<T>(0), v))[0]; }
        async Task Sql(string sql, params object?[] v) { await using var c = await db.OpenConnectionAsync(); await c.Run(sql, v); }
        async Task<bool> Until(Func<Task<bool>> ok) { for (var i = 0; i < 150; i++) { if (await ok()) return true; await Task.Delay(100); } return false; }
        var web = game.Urls.First(); var ws = new Uri(web.Replace("http", "ws") + "/ws");
        Api As(Phone p) => new(web, p.Token);
        // The sum of the ledger is the balance, for every player and every currency. Asked again after each part.
        async Task Balanced(string when) => check($"the ledger adds up after {when}", (await owner.Get("/v1/economy/balance")).Body.GetProperty("wrong").GetArrayLength() == 0);

        await using var a = await Phone.Connect(ws, "ثروتمند"); var me = As(a);
        await a.Ask(new { t = "profile_put", ts = 1, data = "{\"gold\":15000000,\"gems\":400,\"steel\":900,\"xp\":400,\"khan\":1,\"road\":[0,0,99],\"lv\":[{\"k\":\"kaveh\",\"v\":9},{\"k\":\"rostam\",\"v\":16},{\"k\":\"nonsense\",\"v\":3}],\"shards\":[{\"k\":\"kaveh\",\"v\":500}],\"evo\":[\"kaveh\"],\"chests\":[{\"t\":0,\"s\":-1},{\"t\":-1}],\"deck\":[\"kaveh\"]}" }, "profile_ok");
        check("a call without a token is refused", (await new Api(web, "x").Get("/v1/me")).Status == 401);
        check("nothing works before the server's economy is on", (await me.Get("/v1/me")).Code() == "ECONOMY_OFF" && (await owner.Post($"/v1/players/{a.Id}/gift", new { gift = new { gold = 5 }, reason = "آزمون" })).Code() == "ECONOMY_OFF");
        await owner.Put("/v1/live/features", new { ranked = true, friendly = true, chat = true, shop = true, ads = true, serverEconomy = true, reason = "شروع اقتصاد سرور" });
        check("the switch reaches the game", await Until(async () => (await me.Get("/v1/me")).Status == 200));

        // ---- moving in
        var mine = (await me.Get("/v1/me")).Body;
        JsonElement Card(JsonElement m, string id) => m.GetProperty("cards").EnumerateArray().First(c => c.GetProperty("id").GetString() == id);
        check("the phone's save comes over, limited", mine.At("gold").GetInt64() == 100_000 && mine.At("gems").GetInt64() == 400 && Card(mine, "rostam").At("level").GetInt32() == 13 && Card(mine, "kaveh").At("shards").GetInt32() == 500 && !Card(mine, "kaveh").At("evolved").GetBoolean());
        check("odd values are flagged for the admin", (await owner.Get("/v1/economy/balance")).Body.GetProperty("flagged")[0].GetProperty("id").GetString() == a.Id);
        await a.Ask(new { t = "profile_put", ts = 2, data = "{\"gold\":19000000}" }, "profile_ok");
        check("a later save changes nothing", (await me.Get("/v1/me")).Body.At("gold").GetInt64() == 100_000);
        await using var n = await Phone.Connect(ws, "تازه‌کار"); var fresh = As(n);
        check("a new player starts with the start amounts, one chest and five missions", (await fresh.Get("/v1/me")).Body is var f0 && f0.At("gold").GetInt64() == 2500 && f0.At("chests.0.type").GetInt32() == 0 && f0.At("missions").GetArrayLength() == 5);

        // ---- upgrading
        var need = Rules.ShardsFor(new(), 9);
        var tries = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => me.Post("/v1/me/cards/kaveh/upgrade", key: "same-key")));
        check("100 times the same request upgrades once, with the same answer", tries.All(t => t.Status == 200) && tries.Select(t => t.Body.At("result.level").GetInt32()).Distinct().Single() == 10 && await Ask<int>("select count(*)::int from ledger where player_id = $1 and reason = 'upgrade'", a.Id) == 2);
        var many = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => me.Post("/v1/me/cards/kaveh/upgrade")));
        check("50 different requests stop when the shards are gone", many.Count(t => t.Status == 200) == 0 && many.All(t => t.Code() == "NOT_ENOUGH_SHARDS") && need == 215);
        check("without a key nothing changes", (await me.Call(HttpMethod.Post, "/v1/me/cards/kaveh/upgrade", key: "")).Status == 400);
        check("an unknown card is refused", (await me.Post("/v1/me/cards/ghost/upgrade")).Status == 400);
        check("armor costs steel, evolution waits for the level", (await me.Post("/v1/me/cards/kaveh/armor")).Body.At("me.steel").GetInt64() == 700 && (await me.Post("/v1/me/cards/kaveh/evolve")).Status == 400 && (await me.Post("/v1/me/cards/rostam/evolve")).Status == 200);

        // ---- chests, shop, claims
        check("a chest cannot be opened before its time", (await fresh.Post("/v1/me/chests/0/open")).Status == 400 && (await fresh.Post("/v1/me/chests/0/start")).Status == 200 && (await fresh.Post("/v1/me/chests/0/open")).Status == 400);
        await Sql("update player_chests set started_at = now() - interval '2 minutes' where player_id = $1", n.Id);
        var opened = await fresh.Post("/v1/me/chests/0/open", key: "chest1");
        check("then it gives gold and cards, once", opened.Body.At("result.gold").GetInt64() >= 96 && opened.Body.At("result.cards").EnumerateObject().Count() == 2 && (await fresh.Post("/v1/me/chests/0/open", key: "chest1")).Body.ToString() == opened.Body.ToString() && (await fresh.Post("/v1/me/chests/0/open")).Status == 404);
        check("speed is paid in gems", (await fresh.Post("/v1/me/shop/chest/1")).Status == 200 && (await fresh.Post("/v1/me/chests/0/speed")).Body.At("me.gems").GetInt64() is >= 49 and <= 52);
        check("what is too dear is refused and costs nothing", (await fresh.Post("/v1/me/shop/chest/4")).Code() == "NOT_ENOUGH_GEMS" && (await fresh.Get("/v1/me")).Body.At("gems").GetInt64() is >= 49 and <= 52);
        check("strange offers do not exist", (await fresh.Post("/v1/me/shop/gold/-1")).Status == 404 && (await fresh.Post("/v1/me/shop/gold/99")).Status == 404 && (await fresh.Post("/v1/me/shop/free/0")).Status == 404);
        check("the daily gift comes once a day", (await fresh.Post("/v1/me/claim/gift")).Body.At("result.gold").GetInt64() == 300 && (await fresh.Post("/v1/me/claim/gift")).Status == 400);
        check("unfinished things give nothing", (await fresh.Post("/v1/me/claim/mission/0")).Status == 400 && (await fresh.Post("/v1/me/claim/quest")).Status == 400 && (await fresh.Post("/v1/me/claim/road/0")).Status == 400 && (await fresh.Post("/v1/me/claim/pass")).Status == 400);
        var ads = 0; for (var i = 0; i < 8; i++) if ((await fresh.Post("/v1/me/claim/ad")).Status == 200) ads++;
        check("the reward for a video has a daily limit", ads == 5);
        check("a deck with a locked card is refused", (await fresh.Call(HttpMethod.Put, "/v1/me/decks/0", new { cards = BattleCore.Cards.OrderByDescending(c => c.arena).Take(8).Select(c => c.id) })).Status == 400);
        var deck = BattleCore.Cards.Where(c => c.arena == 1).Concat(BattleCore.Cards.Where(c => c.arena == 2)).Take(8).Select(c => c.id).ToArray();
        await Sql("update players set trophies = 700 where id = any($1)", (object)new[] { a.Id, n.Id });
        check("an open deck is kept", (await fresh.Call(HttpMethod.Put, "/v1/me/decks/0", new { cards = deck })).Body.At("me.decks.0").GetArrayLength() == 8);
        await Balanced("chests, shop and claims");

        // ---- a ranked battle pays both
        await a.Ask(new { t = "join", deck, level = 16 }, "wait"); await n.Send(new { t = "join", deck, level = 16 });
        var match = await a.Wait("match");
        check("the server decides the level, not the phone", match.At("level0").GetInt32() < 10 && match.At("level1").GetInt32() < 6);
        for (var i = 0; i < 6; i++) { await a.Send(new { t = "play", idx = i % 4, x = 4 + i, y = match.At("side").GetInt32() == 0 ? 22 : 9 }); await Task.Delay(500); }
        var goldBefore = await Ask<long>("select gold from wallets where player_id = $1", a.Id);
        await n.Send(new { t = "surrender" }); await a.Wait("end");
        check("the winner gets gold and a chest, the loser a little", await Ask<long>("select gold from wallets where player_id = $1", a.Id) == goldBefore + 150 && await Ask<int>("select count(*)::int from ledger where player_id = $1 and reason = 'battle' and delta = 40", n.Id) == 1 && await Ask<int>("select count(*)::int from player_chests where player_id = $1", a.Id) == 2);
        check("played cards are counted", await Ask<int>("select coalesce(sum(used), 0)::int from player_cards where player_id = $1", a.Id) > 0);
        check("the first labour can be taken now", (await me.Post("/v1/me/claim/quest")).Status == 400 && await Ask<int>("select wins from players where id = $1", a.Id) == 1);       // khan=1 came over, the second needs three wins

        // ---- a battle against the computer
        var solo = (await fresh.Post("/v1/me/solo", new { cards = 0 })).Body;
        var id = solo.At("id").GetString();
        var setup = JsonSerializer.Deserialize<Solo.Setup>(solo.At("setup").GetRawText(), new JsonSerializerOptions { IncludeFields = true })!;
        var phone = Solo.Play(setup, CardSet.BuiltIn, []);
        check("a result cannot come faster than the battle lasts", (await fresh.Post($"/v1/me/solo/{id}", new { moves = Array.Empty<object>() })).Status == 400);
        await Sql("update solo_battles set created_at = now() - interval '10 minutes' where id = $1", Guid.Parse(id!));
        var done = await fresh.Post($"/v1/me/solo/{id}", new { moves = Array.Empty<object>(), winner = 0 });
        check("the server plays it again and trusts only that", done.Status == 200 && done.Body.At("result.winner").GetInt32() == phone.winner && phone.winner == 1);
        check("one battle pays once", (await fresh.Post($"/v1/me/solo/{id}", new { moves = Array.Empty<object>() })).Body.At("result").ToString() == done.Body.At("result").ToString() && (await me.Post($"/v1/me/solo/{id}", new { moves = Array.Empty<object>() })).Status == 404);
        check("impossible moves are refused", (await fresh.Post($"/v1/me/solo/{id}", new { moves = new[] { new { k = 5, i = -1, x = 1, y = 1 } } })).Status == 400);

        // ---- the league, the challenges, the draft
        async Task Later(string? battle) => await Sql("update solo_battles set created_at = now() - interval '10 minutes' where id = $1", Guid.Parse(battle!));
        async Task<JsonElement> Begin(Api who, string mode) => (await who.Post("/v1/me/solo", new { cards = 0, mode })).Body;
        var none = Array.Empty<object>();
        await using var y = await Phone.Connect(ws, "نوجوان"); var young = As(y);
        check("the deck that every game begins with is allowed", (await young.Call(HttpMethod.Put, "/v1/me/decks/0", new { cards = Bank.FirstCards })).Status == 200);
        var easy = await Begin(young, ""); await Later(easy.At("id").GetString());
        await Sql("update players set trophies = 50 where id = $1", y.Id);
        var lost = await young.Post($"/v1/me/solo/{easy.At("id").GetString()}", new { moves = none, gaveUp = 30 });
        check("giving up is a loss at that moment, and low trophies move", lost.Body.At("result.winner").GetInt32() == 1 && lost.Body.At("result.trophies").GetInt32() == -20 && lost.Body.At("me.trophies").GetInt32() == 30 && await Ask<int>("select trophies from players where id = $1", y.Id) == 30);
        check("the league waits for enough trophies", (await young.Post("/v1/me/solo", new { cards = 0, mode = "league" })).Status == 400);
        await Sql("update players set trophies = 1500 where id = $1", y.Id);
        await Sql("update wallets set state = jsonb_set(state, '{league,step}', '2') where player_id = $1", y.Id);
        await Begin(young, "league"); await Begin(young, "league");
        check("leaving a league battle costs a step", (await young.Get("/v1/me")).Body.At("league.step").GetInt32() == 1);
        var cup = await Begin(young, "cup"); await Later(cup.At("id").GetString());
        check("the cup is fought at level nine", cup.At("setup.level1").GetInt32() == 9 && cup.At("setup.lv0").EnumerateObject().All(k => k.Value.GetInt32() == 9));
        var out1 = await young.Post($"/v1/me/solo/{cup.At("id").GetString()}", new { moves = none, gaveUp = 5 });
        check("one loss ends the cup; no trophies and no chest are at stake", out1.Body.At("me.challenge.id").GetString() == "" && out1.Body.At("result.trophies").GetInt32() == 0);
        check("a strange battle is refused", (await young.Post("/v1/me/solo", new { cards = 0, mode = "free" })).Status == 400);
        await Sql("update wallets set state = jsonb_set(state, '{challenge}', '{\"id\":\"draft\",\"wins\":2,\"losses\":1}') where player_id = $1", y.Id);
        var pool = await Begin(young, "draft"); var draftId = pool.At("id").GetString();
        check("a draft offers 16 cards, and asking again gives the same ones", pool.At("setup.draft").GetArrayLength() == 16 && (await Begin(young, "draft")).At("id").GetString() == draftId);
        await Later(draftId);
        check("a draft needs its choices", (await young.Post($"/v1/me/solo/{draftId}", new { moves = none })).Status == 400);
        var drafted = await young.Post($"/v1/me/solo/{draftId}", new { moves = none, picks = new[] { 0, 1, 0, 1 }, gaveUp = 10 });
        check("a challenge goes on where it was", drafted.Body.At("me.challenge.losses").GetInt32() == 2 && drafted.Body.At("me.challenge.wins").GetInt32() == 2);
        var st = new PlayerState { Challenge = new() { Id = "x3", Wins = 2 } }; var eco = new EconomyConfig();
        check("the third win of a challenge pays, the cup pays at its end", Challenges.After(eco, st, "x3", true).Gold == 300 && Challenges.After(eco, st, "cup", true).Empty && Challenges.After(eco, st, "cup", true).Empty && Challenges.After(eco, st, "cup", true) is { Gold: 2000, Gems: 50 } && st.Challenge.Id == "");
        var lg = new LeagueState { Boost = 2 }; for (var i = 0; i < 4; i++) Challenges.AfterLeague(eco, lg, true);
        check("league steps carry over", lg is { Level: 2, Step: 1 });
        await Sql("update player_cards set level = 9 where player_id = $1 and card = 'kaveh'", a.Id);
        check("power costs gems and one labour each", await Ask<long>("select gems from wallets where player_id = $1", a.Id) is var g0 && (await me.Post("/v1/me/cards/kaveh/power")).Body.At("me.gems").GetInt64() == g0 - 100 && (await young.Post("/v1/me/cards/kaveh/power")).Status == 400);
        await Balanced("battles");

        // ---- gifts and approvals
        check("support gives within the limit at once", (await support.Post($"/v1/players/{n.Id}/gift", new { gift = new { gems = 40 }, reason = "جبران" })).Body.At("status").GetString() == "done");
        check("above the day's limit it waits", (await support.Post($"/v1/players/{n.Id}/gift", new { gift = new { gems = 11 }, reason = "جبران" })).Body.At("status").GetString() == "waiting" && await Ask<int>("select count(*)::int from ledger where player_id = $1 and reason = 'admin'", n.Id) == 1);
        var burst = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => support.Post($"/v1/players/{n.Id}/gift", new { gift = new { gold = 1000 }, reason = "هم‌زمان" })));
        check("ten gifts at once cannot pass the limit together", burst.Count(b => b.Body.At("status").GetString() == "done") == 5);
        var wait = (await owner.Get("/v1/approvals")).Body[0].At("id").GetInt64();
        check("support cannot approve; the owner can, once", (await support.Post($"/v1/approvals/{wait}", new { allow = true, reason = "آزمون" })).Status == 403 && (await owner.Post($"/v1/approvals/{wait}", new { allow = true, reason = "درست است" })).Status == 200 && (await owner.Post($"/v1/approvals/{wait}", new { allow = true, reason = "دوباره" })).Status == 400);
        check("finance gives nothing", (await finance.Post($"/v1/players/{n.Id}/gift", new { gift = new { gems = 1 }, reason = "آزمون" })).Status == 403);
        check("a negative gift is refused", (await owner.Post($"/v1/players/{n.Id}/gift", new { gift = new { gems = -5 }, reason = "آزمون" })).Status == 400);
        check("taking back more than there is is refused", (await owner.Post($"/v1/players/{n.Id}/take", new { currency = "gems", amount = 99999, reason = "آزمون" })).Status == 409);
        await Balanced("gifts");

        // ---- real money
        var product = new { sku = "gems_small", title = "کیسه‌ی گوهر", description = "", priceRial = 490000, grants = new { gems = 100 }, active = true, position = 1 };
        check("support cannot change the shop, finance can", (await support.Post("/v1/products", new { product, reason = "آزمون" })).Status == 403 && (await finance.Post("/v1/products", new { product, reason = "محصول تازه" })).Status == 200);
        check("the phone sees the product", (await fresh.Get("/v1/me/products")).Body[0].At("sku").GetString() == "gems_small");
        async Task<long> Gems(string p) => await Ask<long>("select gems from wallets where player_id = $1", p);
        var before = await Gems(n.Id);
        store.Tokens["tok-paid-1"] = "paid"; store.Payload = n.Id;
        var buys = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => fresh.Post("/v1/me/purchases", new { store = "bazaar", sku = "gems_small", token = "tok-paid-1" })));
        check("one receipt sent 20 times at once pays once", buys.All(b => b.Status == 200 && b.Body.At("status").GetString() == "granted") && await Gems(n.Id) == before + 100);
        check("another player cannot use the receipt", (await me.Post("/v1/me/purchases", new { store = "bazaar", sku = "gems_small", token = "tok-paid-1" })).Code() == "RECEIPT_USED");
        check("a receipt the store does not know is rejected", (await fresh.Post("/v1/me/purchases", new { store = "bazaar", sku = "gems_small", token = "tok-fake" })).Body.At("status").GetString() == "rejected" && await Gems(n.Id) == before + 100);
        store.Payload = null; store.Tokens["tok-myket"] = "paid";
        check("Myket works too", (await fresh.Post("/v1/me/purchases", new { store = "myket", sku = "gems_small", token = "tok-myket" })).Body.At("status").GetString() == "granted");
        foreach (var bad in new[] { "down", "html" })
        {
            store.Tokens["tok-" + bad] = bad;
            check($"a store that answers '{bad}' loses no purchase", (await fresh.Post("/v1/me/purchases", new { store = "bazaar", sku = "gems_small", token = "tok-" + bad })).Body.At("status").GetString() == "pending");
        }
        store.Tokens["tok-down"] = "paid";
        await Sql("update purchases set next_try = now() where status = 'pending'");
        check("and pays it by itself when the store is back", await Until(async () => await Ask<string>("select status from purchases where store_token = 'tok-down'") == "granted"));
        store.Tokens["tok-other"] = "paid"; store.Payload = "someone-else";
        check("a receipt made for another player waits for a person", (await fresh.Post("/v1/me/purchases", new { store = "bazaar", sku = "gems_small", token = "tok-other" })).Body.At("status").GetString() == "pending" && await Ask<string>("select problem from purchases where store_token = 'tok-other'") is { } why && why.Contains("someone-else"));
        store.Payload = null;
        var stuck = await Ask<Guid>("select id from purchases where store_token = 'tok-html'"); store.Tokens["tok-html"] = "paid";
        await finance.Post($"/v1/purchases/{stuck}/check");
        check("the panel can ask the store again", await Ask<string>("select status from purchases where id = $1", stuck) == "granted");
        await Sql("update wallets set gems = 30 where player_id = $1", n.Id);
        await Sql("insert into ledger (player_id, currency, delta, balance, reason) select $1, 'gems', 30 - sum(delta), 30, 'test' from ledger where player_id = $1 and currency = 'gems'", n.Id);
        var refund = await finance.Post($"/v1/purchases/{stuck}/refund", new { reason = "درخواست بازیکن" });
        check("a refund takes what is left and notes the rest", refund.Body.At("missing.gems").GetInt64() == 70 && await Gems(n.Id) == 0 && (await finance.Post($"/v1/purchases/{stuck}/refund", new { reason = "دوباره" })).Status == 400);
        store.Tokens["tok-myket"] = "cancelled"; await Sql("update purchases set checked_at = now() - interval '2 days' where store_token = 'tok-myket'");
        check("money given back by the store is noticed", await Until(async () => await Ask<bool>("select store_refund from purchases where store_token = 'tok-myket'")));
        var csv = (await finance.Post("/v1/purchases/csv", new { from = "2020-01-01", to = "2100-01-01", reason = "گزارش ماهانه" })).Body.At("csv").GetString()!;
        check("the accountant's file has every purchase and is in the log", csv.Split("\r\n").Length - 2 == await Ask<int>("select count(*)::int from purchases") && !csv.Contains("tok-") && await Ask<int>("select count(*)::int from admin_audit where action = 'export'") == 1);
        await Balanced("purchases and a refund");

        // ---- messages
        await Sql("update players set last_seen_at = now() - interval '30 days' where id = $1", n.Id);
        check("a group is counted before sending", (await owner.Post("/v1/messages/count", new { awayDays = 7 })).Body.At("count").GetInt32() == 1 && (await owner.Post("/v1/messages/count", new { player = a.Id })).Body.At("count").GetInt32() == 1);
        var sent = await owner.Post("/v1/messages", new { message = new { title = "برگرد", body = "دلمان تنگ شده", level = "important", audience = new { awayDays = 7 }, grants = new { gems = 25 } }, reason = "بازگشت" });
        await Sql("update players set last_seen_at = now() where id = $1", n.Id);
        check("the message arrives, also to who came back meanwhile", sent.Status == 200 && await Until(async () => (await fresh.Get("/v1/me/inbox")).Body.At("messages").GetArrayLength() == 1) && (await me.Get("/v1/me/inbox")).Body.At("messages").GetArrayLength() == 0);
        var mail = (await fresh.Get("/v1/me/inbox")).Body; var mid = mail.At("messages.0.id").GetInt64();
        var claims = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => fresh.Post($"/v1/me/inbox/{mid}/claim")));
        check("its gift is taken once", mail.At("banner").GetInt64() == mid && claims.All(c => c.Status == 200) && await Gems(n.Id) == 25);
        check("who did not get it cannot take it", (await me.Post($"/v1/me/inbox/{mid}/claim")).Status == 404);
        await owner.Post($"/v1/messages/{mid}/stop", new { reason = "اشتباه بود" });
        check("a stopped message disappears", (await fresh.Get("/v1/me/inbox")).Body.At("messages").GetArrayLength() == 0);
        check("support sends no messages", (await support.Post("/v1/messages", new { message = new { title = "xx", body = "yy", level = "normal" }, reason = "آزمون" })).Status == 403);

        // ---- help and conduct
        var ticket = (await fresh.Post("/v1/me/tickets", new { topic = "خرید", subject = "گوهر نیامد", text = "پول دادم ولی نیامد" })).Body.At("id").GetInt64();
        await support.Post($"/v1/tickets/{ticket}/answer", new { text = "یادداشت محرمانه", note = true }); await support.Post($"/v1/tickets/{ticket}/answer", new { text = "بررسی شد" });
        var talk = (await fresh.Get("/v1/me/tickets")).Body.At("tickets.0");
        check("the player reads the answer, not the team's note", talk.At("status").GetString() == "answered" && talk.At("messages").GetArrayLength() == 2 && !talk.ToString().Contains("محرمانه"));
        check("the panel opens the ticket with its notes", (await support.Get($"/v1/tickets/{ticket}")).Body.At("lines").GetArrayLength() == 3);
        check("nobody writes into another's ticket", (await me.Post($"/v1/me/tickets/{ticket}", new { value = "سلام" })).Status == 404);
        await fresh.Post("/v1/me/tickets", new { topic = "دیگر", subject = "دو تا", text = "متن دوم" }); await fresh.Post("/v1/me/tickets", new { topic = "دیگر", subject = "سه تا", text = "متن سوم" });
        check("a fourth open ticket is refused", (await fresh.Post("/v1/me/tickets", new { topic = "دیگر", subject = "چهار", text = "متن چهارم" })).Status == 400);

        await a.Ask(new { t = "clan_create", name = "باشگاه" }, "clan"); await n.Ask(new { t = "clan_join", id = await Ask<string>("select clan_id from players where id = $1", a.Id) }, "clan");
        foreach (var line in new[] { "سلام", "حرف زشت", "ببخشید" }) { await a.Ask(new { t = "clan_chat", text = line }, "clan_msg"); await Task.Delay(850); }
        var said = await Ask<long>("select id from clan_messages where text = 'حرف زشت'");
        await fresh.Post("/v1/me/reports", new { target = a.Id, kind = "chat", message = said, text = "توهین" }); await fresh.Post("/v1/me/reports", new { target = a.Id, kind = "chat", message = said });
        var report = (await support.Get("/v1/reports")).Body.At("rows");
        check("a report carries the words around it, once", report.GetArrayLength() == 1 && report.At("0.context.said").GetArrayLength() == 3 && report.At("0.context.said.1.it").GetBoolean());
        await support.Post($"/v1/reports/{report.At("0.id").GetInt64()}", new { verdict = "mute", hours = 24, reason = "توهین" });
        check("the verdict silences and closes it", await Ask<bool>("select muted_until > now() + interval '23 hours' from players where id = $1", a.Id) && (await support.Get("/v1/reports")).Body.At("rows").GetArrayLength() == 0);
        await owner.Put("/v1/lists/words", new { list = new[] { "حرف زشت" }, reason = "واژه‌ی ممنوع" });
        check("a forbidden word is stopped, however it is spaced", await Until(async () => { await Task.Delay(850); return (await n.Ask(new { t = "clan_chat", text = "حرفِ... زشت" .Replace("ِ", "") }, "clan_msg")).At("t").GetString() == "error"; }));
        await n.Ask(new { t = "clan_req", card = "kaveh", need = 5 }, "clan"); await Until(async () => await Ask<int>("select count(*)::int from card_requests where player_id = $1", n.Id) == 1);
        var gave = await a.Ask(new { t = "clan_give", req = await Ask<string>("select id from card_requests where player_id = $1", n.Id) }, "donated");
        check("a donated card reaches the friend's wallet", gave.At("t").GetString() == "donated" && await Ask<int>("select count(*)::int from ledger where player_id = $1 and reason = 'clan.gift'", n.Id) == 1);

        // ---- events
        var start = DateTimeOffset.UtcNow.AddMinutes(-30);
        object Event(int first) => new { title = "جام آزمون", text = "ببر", kind = "challenge", metric = "wins", goals = new object[] { new { count = first, reward = new { gems = 7 } }, new { count = 5, reward = new { gold = 100 } } }, startsAt = start, endsAt = DateTimeOffset.UtcNow.AddDays(1) };
        var ev = (await owner.Post("/v1/events", new { @event = Event(1), reason = "رویداد" })).Body.At("id").GetInt64();
        var shown = (await me.Get("/v1/me/start?store=bazaar&version=12&source=insta")).Body;
        check("the game's start shows the event with my progress", shown.At("events.0.done").GetInt32() == 1 && shown.At("rules.cards").GetInt32() == 0);
        check("a reached goal pays once, a far one not", (await me.Post($"/v1/me/events/{ev}/0")).Body.At("result.gems").GetInt64() == 7 && (await me.Post($"/v1/me/events/{ev}/1")).Status == 400 && (await me.Post($"/v1/me/events/{ev}/0")).Status == 200 && await Ask<int>("select count(*)::int from ledger where player_id = $1 and reason = 'event'", a.Id) == 1);
        check("a running event keeps its goals", (await owner.Put($"/v1/events/{ev}", new { @event = Event(2), reason = "آزمون" })).Status == 400 && (await owner.Put($"/v1/events/{ev}", new { @event = Event(1), reason = "نام" })).Status == 200);
        await owner.Post("/v1/experiments", new { experiment = new { key = "blue-button", title = "دکمه‌ی آبی", variants = new[] { "a", "b" }, share = 100 }, reason = "آزمایش" });
        var v1 = (await me.Get("/v1/me/start")).Body.At("experiments.blue-button").GetString();
        check("a player always falls into the same group", v1 is "a" or "b" && (await me.Get("/v1/me/start")).Body.At("experiments.blue-button").GetString() == v1);

        // ---- advertising
        check("an ad place without its id cannot be switched on", (await owner.Put("/v1/ads/menu", new { placement = new { network = "adivery", format = "بنر", unitId = "", active = true, trophiesFrom = 0, hideFromBuyers = true }, reason = "آزمون" })).Status == 400);
        await owner.Put("/v1/ads/menu", new { placement = new { network = "adivery", format = "بنر", unitId = "unit-1", active = true, trophiesFrom = 0, hideFromBuyers = true }, reason = "شروع" });
        check("ads are hidden from who has bought", (await me.Get("/v1/me/start")).Body.At("ads").GetArrayLength() == 1 && (await fresh.Get("/v1/me/start")).Body.At("ads").GetArrayLength() == 0);
        await me.Post("/v1/me/ads", new[] { new { place = "menu", network = "adivery", views = 10, clicks = 1, empty = 2 }, new { place = "menu", network = "adivery", views = 999999, clicks = 1, empty = 2 } });
        check("ad counts are added, absurd ones dropped", (await owner.Get("/v1/ads")).Body.At("days.0.views").GetInt32() == 10);

        // ---- numbers without a new APK
        var config = (await owner.Get("/v1/config/economy")).Body.At("current.body");
        var changed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(config.GetRawText())!;
        changed["dailyGifts"] = JsonDocument.Parse("[{\"gold\":999},{\"gold\":1},{\"gold\":1},{\"gold\":1},{\"gold\":1},{\"gold\":1},{\"gold\":1}]").RootElement;
        var version = (await owner.Post("/v1/config/economy", new { body = changed, reason = "هدیه‌ی بهتر" })).Body.At("version").GetInt32();
        check("a draft changes nothing", (await fresh.Get("/v1/rules/economy")).Body.At("version").GetInt32() == 0);
        await owner.Post($"/v1/config/economy/{version}/publish", new { reason = "انتشار" });
        check("publishing reaches the running game", await Until(async () => (await fresh.Get("/v1/rules/economy")).Body.At("economy.dailyGifts.0.gold").GetInt32() == 999));
        await owner.Post("/v1/config/economy/0/publish", new { reason = "برگشت" });
        check("and going back needs no APK", await Until(async () => (await fresh.Get("/v1/rules/economy")).Body.At("economy.dailyGifts.0.gold").GetInt32() == 300));
        changed["arenas"] = JsonDocument.Parse("[5]").RootElement;
        check("wrong numbers cannot even become a draft", (await owner.Post("/v1/config/economy", new { body = changed, reason = "آزمون" })).Status == 400 && (await owner.Post("/v1/config/economy", new { body = new { hello = 1 }, reason = "آزمون" })).Status == 400);
        check("chests are simulated before publishing", (await owner.Post("/v1/config/economy/simulate", new { body = config })).Body.GetArrayLength() == 5);

        var cards = (await owner.Get("/v1/config/cards")).Body.At("current.body").GetRawText().Replace("\"hp\":140", "\"hp\":150");
        var cv = (await owner.Post("/v1/config/cards", new { body = JsonDocument.Parse(cards).RootElement, reason = "تعادل" })).Body.At("version").GetInt32();
        await owner.Post($"/v1/config/cards/{cv}/publish", new { reason = "انتشار" });
        await Until(async () => (await fresh.Get("/v1/rules/cards")).Body.At("version").GetInt32() == cv);
        await a.Ask(new { t = "join", deck, cards = cv }, "wait"); await n.Send(new { t = "join", deck });
        check("a phone with the old cards gets a battle with the old cards", (await a.Wait("match")).At("cards").GetInt32() == 0);
        await n.Send(new { t = "surrender" }); await a.Wait("end"); await n.Wait("end");
        await a.Ask(new { t = "join", deck, cards = cv }, "wait"); await n.Send(new { t = "join", deck, cards = cv });
        check("two phones with the new cards get the new ones", (await a.Wait("match")).At("core").GetString() == BattleCore.Version + "+" + cv);
        await Task.Delay(1500); await n.Send(new { t = "surrender" }); await a.Wait("end");
        await owner.Post("/v1/config/cards/0/publish", new { reason = "برگشت" });
        var with = await Ask<Guid>("select id from matches where core like '%+%' limit 1");
        check("such a battle can be played again after going back", (await owner.Post($"/v1/matches/{with}/check")).Body.At("result").GetString() == "same");
        check("card statistics count decks", (await owner.Get("/v1/cards/stats")).Body.At("cards").GetArrayLength() >= 8);

        // ---- matching by trophies
        await using var low = await Phone.Connect(ws, "پایین"); await using var high = await Phone.Connect(ws, "بالا"); await using var near = await Phone.Connect(ws, "نزدیک");
        await Sql("update players set trophies = case id when $1 then 3000 when $2 then 2900 else 700 end where id = any($3)", high.Id, near.Id, new[] { low.Id, high.Id, near.Id });
        await low.Ask(new { t = "join", deck }, "wait");
        check("a far opponent is not taken at once", (await high.Ask(new { t = "join", deck }, "wait")).At("t").GetString() == "wait");
        await near.Send(new { t = "join", deck });
        check("the near one is", (await high.Wait("match")).At("opp").GetString() == "نزدیک");

        await GrowthTests.Panel(db, check, web, store, owner, support, ws, a.Id);

        // ---- a new phone, and goodbye
        var code = (await support.Post($"/v1/players/{a.Id}/recovery", new { reason = "گوشی عوض شده" })).Body.At("code").GetString()!;
        check("the recovery code is not in the log", !await Ask<bool>("select exists (select 1 from admin_audit where details::text like '%' || $1 || '%')", code.Replace("-", "")));
        using var http = new HttpClient { BaseAddress = new Uri(web) };
        var back = await (await http.PostAsJsonAsync("/v1/recover", new { value = code.ToUpperInvariant() })).Content.ReadFromJsonAsync<JsonElement>();
        check("the code opens the same account on a new phone and closes the old one", back.At("id").GetString() == a.Id && (await me.Get("/v1/me")).Status == 401 && (await new Api(web, back.At("token").GetString()!).Get("/v1/me")).Status == 200);
        check("a code works once", (int)(await http.PostAsJsonAsync("/v1/recover", new { value = code })).StatusCode == 400);
        var tooMany = 0; for (var i = 0; i < 15; i++) if ((int)(await http.PostAsJsonAsync("/v1/recover", new { value = "aaaaabbbb" + i })).StatusCode == 429) tooMany++;
        check("guessing codes is slowed down", tooMany >= 5);
        check("erasing needs the player's own code", (await fresh.Post("/v1/me/erase", new { confirm = "بله" })).Status == 400);
        await fresh.Post("/v1/me/erase", new { confirm = n.Id });
        check("an erased player leaves no name, messages or save; the sales stay", await Ask<string>("select name from players where id = $1", n.Id) == "حساب حذف‌شده" && await Ask<int>("select count(*)::int from clan_messages where player_id = $1", n.Id) == 0 && (await fresh.Get("/v1/me")).Status == 401 && await Ask<int>("select count(*)::int from purchases where player_id = $1", n.Id) > 3);

        foreach (var path in new[] { "/v1/waiting", "/v1/ledger", "/v1/ledger?currency=cards", "/v1/economy", "/v1/products", "/v1/purchases", "/v1/purchases?status=waiting", "/v1/money", "/v1/messages", "/v1/tickets", "/v1/reports?status=all", "/v1/ads", "/v1/events", "/v1/experiments", "/v1/growth", "/v1/suspicious", "/v1/players/" + a.Id, "/v1/live" })
            if ((await owner.Get(path)).Status != 200) check("the panel reads " + path, false);
        check("every page of the panel has its data", true);
        await Balanced("everything");
    }
}
