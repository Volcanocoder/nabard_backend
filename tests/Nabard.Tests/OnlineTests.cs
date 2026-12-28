using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Nabard.Data;
using Nabard.Game.Host;
using Nabard.Players;
using Npgsql;

namespace Nabard.Tests;

/// <summary>Against a real PostgreSQL: set NABARD_TEST_DB to an empty database that may be wiped.</summary>
internal static class OnlineTests
{
    private static readonly string[] Deck = [.. BattleCore.Cards.Take(8).Select(c => c.id)];
    private static string Kind(this JsonElement m) => m.GetProperty("t").GetString()!;
    private static string Error(this JsonElement m) => m.Kind() == "error" ? m.GetProperty("msg").GetString()! : "";

    public static async Task Run(string connection, Action<string, bool> check, Action<WebApplicationBuilder, Dictionary<string, string?>> settings)
    {
        await using var db = Db.Open(connection);
        await using (var c = await db.OpenConnectionAsync()) await c.Run("drop schema public cascade; create schema public");
        check("migrations run on an empty database", (await Migrator.Run(db)).Count > 0);
        check("migrations do not run twice", (await Migrator.Run(db)).Count == 0);

        WebApplication Host(Dictionary<string, string?>? extra = null) => GameApp.Build([], b => settings(b, new(extra ?? [])
            { ["ConnectionStrings:Game"] = connection, ["Online:NewPlayersPerMinute"] = "1000", ["RateLimit:PerMinute"] = "10000" }));
        Uri Socket(WebApplication a) => new(a.Urls.First().Replace("http", "ws") + "/ws");
        async Task<T> Ask<T>(string sql, params object?[] v) { await using var c = await db.OpenConnectionAsync(); return (await c.Rows(sql, r => r.GetFieldValue<T>(0), v))[0]; }

        string token, id;
        var app = Host();
        await app.StartAsync();
        var url = Socket(app);

        // ---- accounts
        await using (var a = await Phone.Connect(url, "رستم\u202e\n تهمتن"))
        {
            (token, id) = (a.Token, a.Id);
            check("control and direction characters leave the name", a.Greeting.GetProperty("name").GetString() == "رستم  تهمتن");
            check("the token itself is not in the database", await Ask<bool>("select token_hash = $2 and not exists (select 1 from players p where p::text like '%' || $3 || '%') from players where id = $1", id, Names.HashToken(token), token));
            check("the wrong token makes a new player", (await Phone.Connect(url, "دیگری", "0123456789abcdef")).Id != id);
        }

        // ---- strange input
        await using (var a = await Phone.Connect(url))
        {
            foreach (var junk in new[] { "{", "[]", "5", "null", "{}", "{\"t\":5}", "{\"t\":\"play\",\"idx\":\"x\"}", "{\"t\":\"join\",\"deck\":7}", "{\"t\":\"clan_give\"}", "{\"t\":\"play\",\"idx\":1,\"x\":1e999,\"y\":-1}" })
                await a.Raw(junk);
            await a.Send(new { t = "ping" });
            JsonElement m; do m = await a.Wait("pong"); while (m.Kind() == "error");
            check("junk messages do not break the connection", m.Kind() == "pong");
            check("seven cards are refused", (await a.Ask(new { t = "join", deck = Deck[..7] }, "wait")).Error() != "");
            check("the same card twice is refused", (await a.Ask(new { t = "join", deck = Deck[..7].Append(Deck[0]) }, "wait")).Error() != "");
            check("a card that does not exist is refused", (await a.Ask(new { t = "join", deck = Deck[..7].Append("gold9999") }, "wait")).Error() != "");
        }

        // ---- one player on two connections
        await using (var first = await Phone.Connect(url, "یکی", token))
        await using (var second = await Phone.Connect(url, "یکی", token))
        {
            await first.Ask(new { t = "join", deck = Deck }, "wait");
            check("nobody is matched against themselves", (await second.Ask(new { t = "join", deck = Deck }, "wait")).Kind() == "wait");
        }

        // ---- a ranked battle, saved and played again
        await using (var a = await Phone.Connect(url, "برنده"))
        await using (var b = await Phone.Connect(url, "بازنده"))
        {
            await a.Ask(new { t = "join", deck = Deck, level = 9 }, "wait");
            await b.Send(new { t = "join", deck = Deck, level = 9 });
            var ma = await a.Wait("match"); var mb = await b.Wait("match");
            check("both get the same seed on different sides", ma.GetProperty("seed").GetInt32() == mb.GetProperty("seed").GetInt32() && ma.GetProperty("side").GetInt32() != mb.GetProperty("side").GetInt32());
            var side = ma.GetProperty("side").GetInt32();
            for (var i = 0; i < 12; i++)
            {
                await a.Send(new { t = "play", idx = i % 4, x = 4 + i % 9, y = side == 0 ? 22 : 9 });
                await b.Send(new { t = "play", idx = (i + 1) % 4, x = 12, y = side == 0 ? 9 : 22 });
                await Task.Delay(700);
            }
            await b.Send(new { t = "desync", tick = 90 }); await b.Send(new { t = "desync", tick = 95 }); await a.Send(new { t = "desync", tick = 999999 });
            await b.Send(new { t = "surrender" });
            var end = await a.Wait("end");
            check("a phone that differs is noted once, a tick from the future is not", await Ask<string>("select coalesce(string_agg(player_id || ':' || desync_tick, ','), '') from match_players where desync_tick is not null") == b.Id + ":90");
            check("whoever gives up loses", end.GetProperty("winner").GetInt32() == side);
            check("the winner has 25 trophies at once", await Ask<int>("select trophies from players where id = $1", a.Id) == 25);
            check("the loser stays at zero, not below", await Ask<int>("select trophies from players where id = $1", b.Id) == 0);

            await using var c = await db.OpenConnectionAsync();
            var saved = (await c.Rows("select setup::text, plays::text, seed, ticks, final_hash, id from matches order by ended_at desc limit 1",
                r => (Setup: r.GetString(0), Plays: r.GetString(1), Seed: r.GetInt32(2), Ticks: r.GetInt32(3), Hash: r.GetInt64(4), Id: r.GetGuid(5))))[0];
            var fields = new JsonSerializerOptions { IncludeFields = true };
            var again = JsonSerializer.Deserialize<BattleRecord>(saved.Setup.Replace("null", "[]"), fields)!;
            (again.seed, again.plays) = (saved.Seed, JsonSerializer.Deserialize<List<BattleRecord.Play>>(saved.Plays, fields)!);
            var battle = new Battle(BattleCore.Cards, again.Config());
            for (int t = 0, next = 0; t < saved.Ticks; t++)
            {
                while (next < again.plays.Count && again.plays[next].at <= t) { var p = again.plays[next++]; battle.PlayAs(p.side, p.slot, p.idx, p.x, p.y); }
                battle.Tick(Battle.DT); battle.fx.Clear();
            }
            check($"the saved match replays to the same result ({again.plays.Count} moves, {saved.Ticks} ticks)", again.plays.Count > 3 && BattleCore.Hash(battle) == saved.Hash);
            check("the phone was told the same result", end.GetProperty("hash").GetString() == saved.Hash.ToString());

            var store = new MatchStore(db);
            var match = new FinishedMatch(Guid.NewGuid(), "ranked", 1, new { }, Array.Empty<int>(), 0, [1, 0], 10, "normal", 1, DateTimeOffset.UtcNow, [new(a.Id, 0, 0), new(b.Id, 1, 0)]);
            await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => store.Save(match)));
            check("saving one match 20 times at once counts it once", await Ask<int>("select trophies from players where id = $1", a.Id) == 50);
            await Task.WhenAll(Enumerable.Range(0, 60).Select(i => store.Save(match with { Id = Guid.NewGuid(), Winner = i % 2 })));
            check("60 results at once lose nothing", await Ask<int>("select wins + losses from players where id = $1", a.Id) == 62);

            var (top, rank, _, mine) = await new PlayerStore(db).Top(a.Id);
            check("the leaderboard agrees with the player's own rank", top[rank - 1].me && top[rank - 1].tro == mine);
            await a.Ask(new { t = "profile_put", ts = 1, data = "{\"tro\":19999,\"gold\":5}" }, "profile_ok");
            check("trophies claimed by the phone do not count", (await a.Ask(new { t = "top" }, "top")).GetProperty("mytro").GetInt32() == mine);
        }

        // ---- a lost connection
        await using (var a = await Phone.Connect(url, "می‌ماند"))
        {
            var b = await Phone.Connect(url, "می‌رود");
            await a.Ask(new { t = "join", deck = Deck }, "wait"); await b.Send(new { t = "join", deck = Deck });
            var side = (await a.Wait("match")).GetProperty("side").GetInt32();
            await b.DisposeAsync();
            check("who stays wins when the other disconnects", (await a.Wait("end")).GetProperty("winner").GetInt32() == side);
        }

        // ---- friendly
        await using (var a = await Phone.Connect(url, "میزبان"))
        await using (var b = await Phone.Connect(url, "مهمان"))
        {
            check("a wrong code is refused", (await b.Ask(new { t = "join", deck = Deck, mode = "friend_join", code = "0000" }, "match")).Error() != "");
            var code = (await a.Ask(new { t = "join", deck = Deck, mode = "friend_create" }, "room")).GetProperty("code").GetString();
            await b.Ask(new { t = "join", deck = Deck, mode = "friend_join", code }, "match");
            await b.Send(new { t = "surrender" }); await a.Wait("end");
            check("a friendly battle gives no trophies", await Ask<int>("select trophies + wins from players where id = $1", a.Id) == 0);
        }

        // ---- clans
        var clans = new ClanStore(db); var players = new PlayerStore(db);
        async Task<string> New(string n) => (await players.Create(n)).Player.Id;
        var chief = await New("رئیس"); var (_, clan) = await clans.Create(chief, "دژ آزمون");
        for (var i = 0; i < 28; i++) await clans.Join(await New("عضو " + i), clan);
        var last = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => New("داوطلب " + i)));
        var answers = await Task.WhenAll(last.Select(p => clans.Join(p, clan)));
        check("ten people, one free seat: one gets in", answers.Count(x => x is null) == 1 && await Ask<int>("select count(*)::int from players where clan_id = $1", clan) == 30);
        var twins = await Task.WhenAll(last.Where((_, i) => answers[i] is not null).Take(2).Select(p => clans.Create(p, "نام یکسان")));
        check("two clans cannot take one name", twins.Count(x => x.Error is null) == 1);
        check("asking for a card works", (await clans.Ask(chief, Deck[0], 10)).Error is null);
        check("asking again within 4 hours is refused", (await clans.Ask(chief, Deck[1], 5)).Error is not null);
        var request = (await clans.View(clan!))!.reqs[0].id;
        check("nobody gives to themselves", (await clans.Give(chief, request)).Error is not null);
        var givers = (await clans.MemberIds(clan!)).Where(m => m != chief).ToList();
        var gave = await Task.WhenAll(givers.SelectMany(g => new[] { g, g, g }).Select(g => clans.Give(g, request)));
        check("87 gifts at once for a request of 10: exactly 10 count", gave.Count(x => x.Error is null) == 10);
        check("the gifts wait for the player", (await clans.TakeGifts(chief)).Sum(g => g.n) == 10 && (await clans.TakeGifts(chief)).Count == 0);
        await clans.Leave(chief);
        check("the oldest member inherits the clan", (await clans.View(clan!))!.owner == givers.First(g => g == (AskSync(db, "select id from players where name = 'عضو 0'"))));
        await using (var c = await db.OpenConnectionAsync()) await c.Run("update players set muted_until = now() + interval '1 hour' where id = $1", givers[0]);
        check("a muted player cannot chat", (await clans.Say(givers[0], "سلام")).Error is not null);

        // ---- suspended, then restart
        await using (var c = await db.OpenConnectionAsync()) await c.Run("update players set suspended_until = now() + interval '1 hour' where id = $1", givers[1]);
        await using (var c = await db.OpenConnectionAsync()) await c.Run("update players set token_hash = $2 where id = $1", givers[1], Names.HashToken("known"));
        var refused = false;
        try { await Phone.Connect(url, "بسته", "known"); } catch (KeyNotFoundException) { refused = true; }
        check("a suspended player cannot enter", refused);

        await using var x = await Phone.Connect(url, "نیمه‌کاره ۱"); await using var y = await Phone.Connect(url, "نیمه‌کاره ۲");
        await x.Ask(new { t = "join", deck = Deck }, "wait"); await y.Send(new { t = "join", deck = Deck }); await x.Wait("match");
        var ending = x.Wait("end");
        await app.StopAsync();
        check("a restart ends open battles without a loser", (await ending).GetProperty("winner").GetInt32() == -1 && await Ask<int>("select losses from players where id = $1", x.Id) + await Ask<int>("select losses from players where id = $1", y.Id) == 0);
        await app.DisposeAsync();

        await using var shops = await FakeStore.Start();
        app = Host(new() { ["Stores:BazaarUrl"] = shops.Url, ["Stores:MyketUrl"] = shops.Url, ["Stores:BazaarSecret"] = "b-secret", ["Stores:MyketToken"] = "m-secret" });
        await app.StartAsync();
        await using (var a = await Phone.Connect(Socket(app), "", token))
        {
            check("the account survives a restart", a.Id == id);
            await AdminTests.Run(db, connection, check, settings, app, a, clan!, shops);
        }
        await app.StopAsync();

        await GrowthTests.Nodes(db, check, Host);

        // ---- moving the old file
        var old = """
            {"accounts":[{"id":"old1","token":"tok-old-1","name":"کهنه","clan":"c1","trophies":75,"wins":3,"losses":0,"profile":"{\"gold\":7}","profTs":9,"ptro":900,"gifts":[{"card":"rostam","from":"الف","n":2}]},
                         {"id":"old2","token":"tok-old-2","name":"x","clan":"c1","trophies":-5,"wins":0,"losses":2,"gifts":[]}],
             "clans":[{"id":"c1","name":"دژ آزمون","owner":"gone","members":["old2","old1","gone"],"chat":[{"from":"کهنه","text":"درود","ts":1700000000}],"reqs":[]},{"id":"c2","name":"خالی","owner":"gone","members":["gone"],"chat":[]}]}
            """;
        var before = await Ask<int>("select count(*)::int from players");
        await OldDatabase.Import(db, old, save: false);
        check("a trial import keeps nothing", await Ask<int>("select count(*)::int from players") == before);
        var report = await OldDatabase.Import(db, old, save: true);
        check("import brings players, the clan, chat and gifts", report is { Players: 2, Clans: 1, Messages: 1, Gifts: 1 });
        check("import reports what was odd", report.Notes.Count == 3);
        var back = await players.Enter("tok-old-1", null);
        check("an old login still works after the import", back is { Id: "old1", Trophies: 75 } && (await players.GetProfile("old1")).Data == "{\"gold\":7}");
        check("importing again changes nothing", (await OldDatabase.Import(db, old, save: true)).Players == 0);
    }

    private static string AskSync(NpgsqlDataSource db, string sql) { using var c = db.OpenConnection(); using var cmd = new NpgsqlCommand(sql, c); return (string)cmd.ExecuteScalar()!; }
}
