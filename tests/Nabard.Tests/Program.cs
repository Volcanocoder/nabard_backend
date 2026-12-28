using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Nabard.Admin.Host;
using Nabard.Game.Host;
using Nabard.LiveConfig;

// A plain runner with no packages: `dotnet run --project tests/Nabard.Tests`. Exit code 1 when anything fails.
var failed = 0;
void Check(string name, bool ok)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");
    if (!ok) failed++;
}

var now = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
StoreRelease Release(int latest, int minimum, DateTimeOffset? deadline = null) =>
    new() { LatestVersionCode = latest, MinimumVersionCode = minimum, RequiredAfter = deadline };

Check("latest version is current", UpdatePolicy.Decide(10, Release(10, 5), now) == UpdateStatus.Current);
Check("a version newer than the store is current", UpdatePolicy.Decide(11, Release(10, 5), now) == UpdateStatus.Current);
Check("older but allowed is optional", UpdatePolicy.Decide(5, Release(10, 5), now) == UpdateStatus.Optional);
Check("below the minimum is required", UpdatePolicy.Decide(4, Release(10, 5), now) == UpdateStatus.Required);
Check("before the deadline stays optional", UpdatePolicy.Decide(9, Release(10, 5, now.AddSeconds(1)), now) == UpdateStatus.Optional);
Check("at the deadline becomes required", UpdatePolicy.Decide(9, Release(10, 5, now), now) == UpdateStatus.Required);
Check("latest is never blocked by a deadline", UpdatePolicy.Decide(10, Release(10, 5, now.AddDays(-1)), now) == UpdateStatus.Current);
Check("a minimum above the store cannot lock out the latest", UpdatePolicy.Decide(10, Release(10, 12), now) == UpdateStatus.Current);

void Settings(WebApplicationBuilder b, Dictionary<string, string?> extra)
{
    var all = new Dictionary<string, string?>
    {
        ["Urls"] = "http://127.0.0.1:0",
        ["Logging:LogLevel:Default"] = "None",
        ["App:Stores:bazaar:LatestVersionCode"] = "10",
        ["App:Stores:bazaar:MinimumVersionCode"] = "5",
        ["App:Stores:myket:LatestVersionCode"] = "8",
        ["App:Stores:myket:MinimumVersionCode"] = "8"
    };
    foreach (var (k, v) in extra) all[k] = v;
    b.Configuration.AddInMemoryCollection(all);
}

async Task With(WebApplication app, Func<HttpClient, Task> run)
{
    await app.StartAsync();
    using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
    await run(http);
    await app.StopAsync();
}

static async Task<JsonElement> Json(HttpResponseMessage r) =>
    JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;

await With(GameApp.Build([], b => Settings(b, new())), async http =>
{
    var health = await http.GetAsync("/health");
    Check("game health answers", (await Json(health)).GetProperty("service").GetString() == "game");
    Check("nosniff header is set", health.Headers.GetValues("X-Content-Type-Options").Single() == "nosniff");
    Check("server header is hidden", !health.Headers.Contains("Server"));

    async Task<string?> Status(string q) =>
        (await Json(await http.GetAsync($"/v1/app/status?{q}"))).GetProperty("update").GetProperty("status").GetString();
    Check("bazaar 10 is current", await Status("store=bazaar&versionCode=10") == "current");
    Check("bazaar 7 is optional", await Status("store=bazaar&versionCode=7") == "optional");
    Check("bazaar 4 is required", await Status("store=bazaar&versionCode=4") == "required");
    Check("myket is decided separately", await Status("store=myket&versionCode=7") == "required");

    async Task Rejected(string q, string code)
    {
        var r = await http.GetAsync($"/v1/app/status?{q}");
        Check($"'{q}' gives {code}", r.StatusCode == HttpStatusCode.BadRequest &&
            (await Json(r)).GetProperty("error").GetProperty("code").GetString() == code);
    }
    await Rejected("store=other&versionCode=1", "UNKNOWN_STORE");
    await Rejected("versionCode=1", "UNKNOWN_STORE");
    await Rejected("store=bazaar", "INVALID_VERSION");
    await Rejected("store=bazaar&versionCode=0", "INVALID_VERSION");
    await Rejected("store=bazaar&versionCode=abc", "BAD_REQUEST");
    Check("unknown path is 404", (await http.GetAsync("/nope")).StatusCode == HttpStatusCode.NotFound);
});

await With(GameApp.Build([], b => Settings(b, new() { ["App:Maintenance:Active"] = "true", ["App:Maintenance:Message"] = "تعمیر" })), async http =>
{
    var m = (await Json(await http.GetAsync("/v1/app/status?store=bazaar&versionCode=10"))).GetProperty("maintenance");
    Check("maintenance message reaches the game", m.GetProperty("active").GetBoolean() && m.GetProperty("message").GetString() == "تعمیر");
});

await With(GameApp.Build([], b => Settings(b, new() { ["RateLimit:PerMinute"] = "3" })), async http =>
{
    HttpResponseMessage last = null!;
    for (var i = 0; i < 4; i++) last = await http.GetAsync("/v1/app/status?store=bazaar&versionCode=10");
    Check("the fourth call over a limit of 3 is refused", last.StatusCode == HttpStatusCode.TooManyRequests);
    Check("health is never rate limited", (await http.GetAsync("/health")).IsSuccessStatusCode);
});

async Task<bool> FakeAddressesPass(Dictionary<string, string?> extra)
{
    var allPassed = true;
    extra["RateLimit:PerMinute"] = "2";
    await With(GameApp.Build([], b => Settings(b, extra)), async http =>
    {
        for (var i = 1; i <= 4; i++)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/v1/app/status?store=bazaar&versionCode=10");
            request.Headers.Add("X-Forwarded-For", $"203.0.113.{i}");
            allPassed &= (await http.SendAsync(request)).IsSuccessStatusCode;
        }
    });
    return allPassed;
}
Check("a player cannot dodge the limit with a fake address", !await FakeAddressesPass(new()));
Check("players behind the trusted proxy are counted separately", await FakeAddressesPass(new() { ["TrustedProxyNetwork"] = "127.0.0.0/8" }));

await With(AdminApp.Build([], b => Settings(b, new())), async http =>
{
    Check("admin health answers", (await Json(await http.GetAsync("/health"))).GetProperty("service").GetString() == "admin");
    Check("admin without a database exposes nothing else", (await http.GetAsync("/v1/players")).StatusCode == HttpStatusCode.NotFound);
});

// ---- the battle itself: this machine must agree with the recorded battles
{
    var corpus = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "battles.json"))).RootElement;
    var battles = corpus.GetProperty("battles").Deserialize<List<Nabard.BattleRecord>>(new JsonSerializerOptions { IncludeFields = true })!;
    Check("battles.json was recorded with these rules (else: Nabard.Tools battle-record)", corpus.GetProperty("core").GetString() == Nabard.BattleCore.Version);
    Check($"{battles.Count} recorded battles play the same, bit for bit", battles.AsParallel().All(b => b.Replay().Hashes.SequenceEqual(b.hashes)));

    // The phone's own watch over the battle: silent while both agree, and awake at the first difference.
    int Watch(float nudge)
    {
        var (server, phone, sync) = (new Nabard.Battle(Nabard.BattleCore.Cards, battles[0].Config()), new Nabard.Battle(Nabard.BattleCore.Cards, battles[0].Config()), new Nabard.BattleSync());
        var alarms = 0;
        for (var t = 1; t <= 900; t++)
        {
            server.Tick(Nabard.Battle.DT); phone.Tick(Nabard.Battle.DT);
            if (t == 200) phone.ents[0].hp += nudge;
            if (t % 90 == 0) sync.Expect(t, Nabard.BattleCore.Hash(server).ToString());
            if (sync.Lost(phone, t)) alarms++;
        }
        return alarms == 0 ? sync.LostAt : alarms * 1000 + sync.LostAt;
    }
    Check("the phone's check is silent while both battles agree", Watch(0) == -1);
    Check("the phone's check wakes once, at the first hash after a difference", Watch(.01f) == 1270);
}

Nabard.Tests.ServiceTests.Pure(Check);
if (Environment.GetEnvironmentVariable("NABARD_TEST_DB") is { Length: > 0 } testDb)
    await Nabard.Tests.OnlineTests.Run(testDb, Check, Settings);
else Console.WriteLine("SKIP  online tests: set NABARD_TEST_DB to an empty PostgreSQL database");

Console.WriteLine(failed == 0 ? "\nAll tests passed." : $"\n{failed} test(s) failed.");
return failed == 0 ? 0 : 1;
