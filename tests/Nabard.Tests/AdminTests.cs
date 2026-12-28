using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Nabard.Admin;
using Nabard.Admin.Host;
using Nabard.Data;
using Npgsql;

namespace Nabard.Tests;

/// <summary>The panel's server, next to a running game server on the same database.</summary>
internal static class AdminTests
{
    /// <summary>A browser: keeps the cookie the way browsers do. HttpClient would hold a Secure cookie back on plain http.</summary>
    internal sealed class Browser(string url, string ip = "198.51.100.7")
    {
        private readonly HttpClient _http = new(new HttpClientHandler { UseCookies = false }) { BaseAddress = new Uri(url) };
        public string? Cookie { get; set; }
        public string CookieRules { get; private set; } = "";

        public async Task<(int Status, JsonElement Body)> Call(HttpMethod method, string path, object? body = null, bool fromPanel = true)
        {
            var q = new HttpRequestMessage(method, path);
            if (body is not null) q.Content = JsonContent.Create(body);
            else if (method != HttpMethod.Get) q.Content = JsonContent.Create(new { });
            if (fromPanel) q.Headers.Add("X-Panel", "1");
            q.Headers.Add("X-Forwarded-For", ip);
            if (Cookie is not null) q.Headers.Add("Cookie", $"{Sessions.Cookie}={Cookie}");
            using var r = await _http.SendAsync(q);
            if (r.Headers.TryGetValues("Set-Cookie", out var set)) { CookieRules = set.Last(); Cookie = CookieRules.Split(';')[0].Split('=')[1]; }
            var text = await r.Content.ReadAsStringAsync();
            return ((int)r.StatusCode, text == "" ? default : JsonDocument.Parse(text).RootElement);
        }
        public Task<(int Status, JsonElement Body)> Get(string path) => Call(HttpMethod.Get, path);
        public Task<(int Status, JsonElement Body)> Post(string path, object? body = null) => Call(HttpMethod.Post, path, body);
        public Task<(int Status, JsonElement Body)> Put(string path, object? body = null) => Call(HttpMethod.Put, path, body);
    }

    private static string Step(this (int, JsonElement Body) r) => r.Body.GetProperty("step").GetString()!;

    public static async Task Run(NpgsqlDataSource db, string connection, Action<string, bool> check, Action<WebApplicationBuilder, Dictionary<string, string?>> settings, WebApplication game, Phone phone, string clan, FakeStore store)
    {
        async Task<T> Ask<T>(string sql, params object?[] v) { await using var c = await db.OpenConnectionAsync(); return (await c.Rows(sql, r => r.GetFieldValue<T>(0), v))[0]; }

        check("TOTP agrees with RFC 6238", Totp.Code("12345678901234567890"u8.ToArray(), 1111111109 / 30) == "081804" && Totp.Code("12345678901234567890"u8.ToArray(), 20000000000 / 30) == "353130");
        check("Base32 agrees with RFC 4648", Totp.Base32("foobar"u8.ToArray()) == "MZXW6YTBOI" && Totp.Base32("foob"u8.ToArray()) == "MZXW6YQ");

        var keys = Directory.CreateTempSubdirectory("nabard-keys");
        var app = AdminApp.Build([], b => settings(b, new() { ["ConnectionStrings:Game"] = connection, ["RateLimit:PerMinute"] = "100000", ["KeyFolder"] = keys.FullName, ["TrustedProxyNetwork"] = "127.0.0.0/8", ["Stores:BazaarUrl"] = store.Url, ["Stores:MyketUrl"] = store.Url, ["Stores:BazaarSecret"] = "b-secret", ["Stores:MyketToken"] = "m-secret", ["Alerts:Url"] = store.Url + "bot/sendMessage", ["Alerts:Chat"] = "1", ["Alerts:EverySeconds"] = "1" }));
        await app.StartAsync();
        var url = app.Urls.First();
        Browser New(string ip = "198.51.100.7") => new(url, ip);

        // ---- the closed door
        var stranger = New();
        string[] reads = ["/v1/overview", "/v1/players", "/v1/players/" + phone.Id, "/v1/matches", "/v1/clans", "/v1/clans/" + clan, "/v1/live", "/v1/audit", "/v1/admins", "/v1/auth/me"];
        var closed = true;
        foreach (var path in reads) closed &= (await stranger.Get(path)).Status == 401;
        check("nothing opens without signing in", closed);

        // ---- first sign-in: password, new password, code app
        var temporary = await AdminSetup.AddOwner(db, "Faraj", "فرج");
        var owner = New();
        check("a wrong password is refused", (await owner.Post("/v1/auth/login", new { username = "faraj", password = "wrong" })).Status == 401);
        check("an unknown name gets the same answer", (await owner.Post("/v1/auth/login", new { username = "nobody", password = "wrong" })).Body.GetProperty("error").GetProperty("code").GetString() == "WRONG_LOGIN");
        check("a request from another site is refused", (await owner.Call(HttpMethod.Post, "/v1/auth/login", new { username = "faraj", password = temporary }, fromPanel: false)).Status == 403);
        check("the first sign-in asks for a new password", (await owner.Post("/v1/auth/login", new { username = " FARAJ ", password = temporary })).Step() == "password");
        check("the cookie is closed to scripts and other sites", owner.CookieRules.ToLowerInvariant() is var rules && rules.Contains("httponly") && rules.Contains("secure") && rules.Contains("samesite=strict") && !rules.Contains("domain"));
        check("half a sign-in opens nothing", (await owner.Get("/v1/players")).Status == 401);
        check("the code step cannot be skipped to", (await owner.Post("/v1/auth/totp", new { code = "000000" })).Status == 400);
        check("a short password is refused", (await owner.Post("/v1/auth/password", new { current = temporary, next = "short" })).Status == 400);
        const string password = "کوه دماوند ۵۶۱۰";
        check("then the code app", (await owner.Post("/v1/auth/password", new { current = temporary, next = password })).Step() == "enroll");
        var enroll = (await owner.Post("/v1/auth/totp/enroll")).Body;
        check("the QR picture and key arrive", enroll.GetProperty("svg").GetString()!.StartsWith("<svg") && enroll.GetProperty("key").GetString()!.Length == 32);
        var key = enroll.GetProperty("key").GetString()!;
        check("the code app's secret is not readable in the database", !await Ask<bool>("select encode(totp_secret, 'escape') like '%' || $1 || '%' or position($2 in totp_secret) > 0 from admins", key, Base32(key)));
        string Code(string k, int shift = 0)
        {
            while (DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 30 > 26) Thread.Sleep(200);    // not at the edge between two codes
            return Totp.Code(Base32(k), Totp.StepAt(DateTimeOffset.UtcNow) + shift);
        }
        var half = owner.Cookie;
        var code = Code(key, -1);
        check("the right code opens the panel", (await owner.Post("/v1/auth/totp", new { code })).Step() == "done");
        check("the token changes with the last step", owner.Cookie != half && (await new Browser(url) { Cookie = half }.Get("/v1/auth/me")).Status == 401);
        check("the open token is not in the database", await Ask<int>("select count(*)::int from admin_sessions s where s::text like '%' || $1 || '%'", owner.Cookie!) == 0);

        var second = New();
        check("next time only the code is asked", (await second.Post("/v1/auth/login", new { username = "faraj", password })).Step() == "code");
        check("a used code does not work again", (await second.Post("/v1/auth/totp", new { code })).Status == 400);
        check("a second code app cannot be added from half a sign-in", (await second.Post("/v1/auth/totp/enroll")).Status == 400);
        var persian = string.Concat(Code(key).Select(c => (char)('۰' + (c - '0'))));
        check("a code in Persian digits works", (await second.Post("/v1/auth/totp", new { code = persian })).Step() == "done");
        await second.Post("/v1/auth/logout");
        check("signing out closes the session", (await second.Get("/v1/players")).Status == 401);

        var guesser = New("203.0.113.66");
        var answers = new List<int>();
        for (var i = 0; i < 7; i++) answers.Add((await guesser.Post("/v1/auth/login", new { username = "faraj", password = "guess" + i })).Status);
        check("guessing stops after five tries", answers.Take(5).All(s => s == 401) && answers.Skip(5).All(s => s == 429));
        check("even the right password waits then", (await guesser.Post("/v1/auth/login", new { username = "faraj", password })).Status == 429);
        check("the owner elsewhere is not locked out", (await New("198.51.100.9").Post("/v1/auth/login", new { username = "faraj", password })).Status == 200);

        // ---- roles
        async Task<(Browser, string Key)> Join(string username, string role, string ip)
        {
            var made = await owner.Post("/v1/admins", new { username, name = "همکار " + username, role, reason = "همکار تازه" });
            var b = New(ip);
            var given = made.Body.GetProperty("password").GetString()!;
            await b.Post("/v1/auth/login", new { username, password = given });
            await b.Post("/v1/auth/password", new { current = given, next = "یک رمز بلند برای " + role });
            var k = (await b.Post("/v1/auth/totp/enroll")).Body.GetProperty("key").GetString()!;
            await b.Post("/v1/auth/totp", new { code = Code(k) });
            return (b, k);
        }
        var (support, _) = await Join("poshtiban", "support", "198.51.100.20");
        var (finance, _) = await Join("hesabdar", "finance", "198.51.100.21");
        var suspend = $"/v1/players/{phone.Id}/suspend";
        check("support reads players", (await support.Get("/v1/players")).Status == 200);
        check("support cannot touch live settings, admins or the log", (await support.Put("/v1/live/maintenance", new { active = true, message = "تعمیر است", reason = "آزمون" })).Status == 403
            && (await support.Get("/v1/admins")).Status == 403 && (await support.Post("/v1/admins", new { username = "x12", name = "xx", role = "owner", reason = "آزمون" })).Status == 403 && (await support.Get("/v1/audit")).Status == 403);
        check("finance only looks", (await finance.Get("/v1/players")).Status == 200 && (await finance.Post(suspend, new { hours = 1, reason = "آزمون" })).Status == 403
            && (await finance.Post($"/v1/clans/{clan}/disband", new { reason = "آزمون" })).Status == 403);
        check("a taken username is refused", (await owner.Post("/v1/admins", new { username = "faraj", name = "دیگری", role = "support", reason = "آزمون" })).Status == 400);
        var ownerId = await Ask<int>("select id from admins where username = 'faraj'");
        check("an owner cannot lower or close themselves", (await owner.Post($"/v1/admins/{ownerId}", new { role = "support", disabled = false, reason = "آزمون" })).Status == 400);

        // ---- reading
        var found = (await owner.Get("/v1/players?q=" + phone.Id)).Body.GetProperty("rows");
        check("a player is found by code", found.GetArrayLength() == 1 && found[0].GetProperty("id").GetString() == phone.Id);
        check("% in a search is a plain letter", (await owner.Get("/v1/players?q=%25")).Body.GetProperty("rows").GetArrayLength() == 0);
        check("a quote in a search is harmless", (await owner.Get("/v1/players?q=' or 1=1 --")).Body.GetProperty("rows").GetArrayLength() == 0);
        var pageOne = (await owner.Get("/v1/matches")).Body;
        var pageTwo = (await owner.Get("/v1/matches?page=2")).Body;
        check("lists come in pages", pageOne.GetProperty("rows").GetArrayLength() == 50 && pageOne.GetProperty("more").GetBoolean() && pageTwo.GetProperty("rows")[0].GetProperty("id").GetString() != pageOne.GetProperty("rows")[0].GetProperty("id").GetString());
        var played = await Ask<Guid>("select id from matches where reason = 'surrender' and jsonb_array_length(plays) > 3 limit 1");
        check("a saved match can be played again from the panel", (await owner.Post($"/v1/matches/{played}/check")).Body.GetProperty("result").GetString() == "same");
        await using (var c = await db.OpenConnectionAsync()) await c.Run("update matches set final_hash = final_hash + 1 where id = $1", played);
        check("matches where a phone differed are listed", (await owner.Get("/v1/matches?mode=desync")).Body.GetProperty("rows") is var odd && odd.GetArrayLength() == 1 && odd[0].GetProperty("desyncTick").GetInt32() == 90);
        check("a changed match is noticed", (await owner.Post($"/v1/matches/{played}/check")).Body.GetProperty("result").GetString() == "different");
        var overview = (await owner.Get("/v1/overview")).Body;
        check("the dashboard counts what is there", overview.GetProperty("live").GetProperty("servers").GetInt32() == 1 && overview.GetProperty("days").GetArrayLength() == 14
            && overview.GetProperty("days")[13].GetProperty("value").GetInt32() > 3 && overview.GetProperty("players").GetProperty("total").GetInt32() == await Ask<int>("select count(*)::int from players"));
        check("a player's page opens", (await owner.Get("/v1/players/" + phone.Id)).Body.GetProperty("player").GetProperty("name").GetString() == "یکی");
        check("an unknown player is 404", (await owner.Get("/v1/players/nope")).Status == 404);

        // ---- acting, while the phone is connected
        check("no action without a reason", (await support.Post(suspend, new { hours = 1, reason = " " })).Status == 400 && await Ask<bool>("select suspended_until is null from players where id = $1", phone.Id));
        await owner.Post($"/v1/players/{phone.Id}/rename", new { name = "نام پاک", reason = "نام نامناسب" });
        await phone.Ask(new { t = "profile_put", ts = 5, data = "{\"name\":\"نام بد\"}" }, "profile_ok");
        check("a name set by an admin stays", await Ask<string>("select name from players where id = $1", phone.Id) == "نام پاک");

        await support.Post($"/v1/players/{phone.Id}/mute", new { hours = 24, reason = "توهین" });
        check("mute is stored", await Ask<bool>("select muted_until between now() + interval '23 hours' and now() + interval '25 hours' from players where id = $1", phone.Id));
        await support.Post($"/v1/players/{phone.Id}/mute", new { hours = 0, reason = "بخشیده شد" });
        check("and lifted", await Ask<bool>("select muted_until is null from players where id = $1", phone.Id));

        var deck = BattleCore.Cards.Take(8).Select(c => c.id).ToArray();
        await owner.Put("/v1/live/maintenance", new { active = true, message = "تعمیر کوتاه", reason = "نسخه‌ی تازه" });
        check("maintenance from the panel reaches a running game", await Until(async () => (await phone.Ask(new { t = "join", deck }, "wait")) is var m && m.GetProperty("t").GetString() == "error" && m.GetProperty("msg").GetString() == "تعمیر کوتاه"));
        using var http = new HttpClient { BaseAddress = new Uri(game.Urls.First()) };
        check("and the phone's first call", (await http.GetStringAsync("/v1/app/status?store=bazaar&versionCode=10")).Contains("تعمیر کوتاه"));
        await owner.Put("/v1/live/maintenance", new { active = false, message = "تعمیر کوتاه", reason = "تمام شد" });
        await owner.Put("/v1/live/features", new { ranked = false, friendly = true, chat = false, shop = true, ads = true, reason = "خطای نبرد" });
        check("ranked battles can be switched off alone", await Until(async () => (await phone.Ask(new { t = "join", deck }, "wait")) is var m && m.GetProperty("t").GetString() == "error" && m.GetProperty("msg").GetString()!.Contains("بسته")));
        await owner.Put("/v1/live/features", new { ranked = true, friendly = true, chat = true, shop = true, ads = true, reason = "درست شد" });
        await owner.Put("/v1/live/releases/bazaar", new { latestVersionCode = 12, minimumVersionCode = 11, reason = "نسخه‌ی ۱۲" });
        check("a release from the panel decides the update", await Until(async () => (await http.GetStringAsync("/v1/app/status?store=bazaar&versionCode=10")).Contains("\"required\"")));
        check("a minimum above the latest is refused", (await owner.Put("/v1/live/releases/bazaar", new { latestVersionCode = 12, minimumVersionCode = 13, reason = "آزمون" })).Status == 400);
        check("a store link that is a script is refused", (await owner.Put("/v1/live/releases/bazaar", new { latestVersionCode = 12, minimumVersionCode = 1, storeUrl = "javascript:alert(1)", reason = "آزمون" })).Status == 400);

        await phone.Ask(new { t = "clan_create", name = "نام زشت" }, "clan");
        var mine = await Ask<string>("select clan_id from players where id = $1", phone.Id);
        await phone.Ask(new { t = "clan_chat", text = "پیام بد" }, "clan_msg");
        var message = await Ask<long>("select id from clan_messages where clan_id = $1", mine);
        await support.Post($"/v1/clans/{mine}/messages/{message}/delete", new { reason = "توهین" });
        check("a deleted message leaves the phone too", (await phone.Wait("clan")).GetProperty("clan").GetProperty("chat").GetArrayLength() == 0);
        check("a clan name in use is refused", (await support.Post($"/v1/clans/{mine}/rename", new { name = "دژ آزمون", reason = "نام نامناسب" })).Status == 400);
        await support.Post($"/v1/clans/{mine}/disband", new { reason = "نام نامناسب" });
        check("a disbanded clan leaves the phone", (await phone.Wait("clan")).GetProperty("clan").ValueKind == JsonValueKind.Null && await Ask<int>("select count(*)::int from clans where id = $1", mine) == 0);

        await support.Post(suspend, new { hours = (int?)null, reason = "تقلب" });
        check("suspending tells the phone and hangs up", (await phone.Wait("error")).GetProperty("msg").GetString()!.Contains("بسته") && await Until(async () => { try { await phone.Wait("pong", 3); return false; } catch (Exception) { await Task.CompletedTask; return !phone.Open; } }));

        // ---- the log
        var log = (await owner.Get("/v1/audit")).Body.GetProperty("rows");
        check("every action is in the log with its reason", log[0].GetProperty("action").GetString() == "player.suspend" && log[0].GetProperty("reason").GetString() == "تقلب" && log[0].GetProperty("admin").GetString()!.Contains("poshtiban"));
        check("a refused action is not", !log.EnumerateArray().Any(r => r.GetProperty("reason").GetString() == "آزمون"));
        check("passwords never reach the log", await Ask<int>("select count(*)::int from admin_audit where details::text like '%password%'") == 0);
        var kept = 0;
        foreach (var sql in new[] { "delete from admin_audit", "update admin_audit set reason = 'x'", "truncate admin_audit" })
            try { await using var c = await db.OpenConnectionAsync(); await c.Run(sql); } catch (PostgresException) { kept++; }
        check("the log cannot be changed or emptied", kept == 3);

        await ServiceTests.Run(db, check, game, store, owner, support, finance);

        // ---- taking access away
        var supportId = await Ask<int>("select id from admins where username = 'poshtiban'");
        await owner.Post($"/v1/admins/{supportId}", new { role = "support", disabled = true, reason = "پایان همکاری" });
        check("a closed admin is out at once", (await support.Get("/v1/players")).Status == 401);
        var financeId = await Ask<int>("select id from admins where username = 'hesabdar'");
        await owner.Post($"/v1/admins/{financeId}/reset", new { reason = "گوشی گم شد" });
        check("a reset admin is out and starts over", (await finance.Get("/v1/players")).Status == 401 && await Ask<bool>("select must_change and not totp_confirmed from admins where id = $1", financeId));
        await using (var c = await db.OpenConnectionAsync()) await c.Run("update admin_sessions set last_seen_at = now() - interval '3 hours'");
        check("an idle session ends", (await owner.Get("/v1/players")).Status == 401);

        await app.StopAsync();
        keys.Delete(recursive: true);
    }

    private static async Task<bool> Until(Func<Task<bool>> ok)
    {
        for (var i = 0; i < 40; i++) { if (await ok()) return true; await Task.Delay(100); }
        return false;
    }

    private static byte[] Base32(string text)
    {
        var bytes = new List<byte>(); int buffer = 0, bits = 0;
        foreach (var ch in text)
        {
            buffer = (buffer << 5) | "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(ch); bits += 5;
            if (bits >= 8) { bytes.Add((byte)(buffer >> (bits - 8))); bits -= 8; buffer &= (1 << bits) - 1; }
        }
        return [.. bytes];
    }
}
