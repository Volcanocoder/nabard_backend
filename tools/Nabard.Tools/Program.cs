using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Nabard;
using Nabard.Admin;
using Nabard.Data;
using Nabard.Shared;
using Nabard.Players;

var json = new JsonSerializerOptions { IncludeFields = true };
int Number(int i, int otherwise) => args.Length > i && int.TryParse(args[i], out var n) ? n : otherwise;

string Connection()
{
    if (Environment.GetEnvironmentVariable("ConnectionStrings__Game") is { Length: > 0 } connection) return connection;
    Console.WriteLine("set ConnectionStrings__Game first");
    Environment.Exit(64);
    return "";
}

async Task<Npgsql.NpgsqlDataSource> Database()
{
    var db = Db.Open(Connection());
    await Migrator.Run(db);
    return db;
}

switch (args.FirstOrDefault())
{
    case "battle-record":   // battle-record <file> [count]
    {
        var list = Enumerable.Range(0, Number(2, 200)).AsParallel().AsOrdered().Select(BattleRecord.Invent).ToList();
        File.WriteAllText(args[1], JsonSerializer.Serialize(new { core = BattleCore.Version, battles = list }, json));
        Console.WriteLine($"{list.Count} battles, rules {BattleCore.Version}, {RuntimeInformation.FrameworkDescription} {RuntimeInformation.ProcessArchitecture}");
        return 0;
    }
    case "battle-verify":   // battle-verify <file>
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(args[1]));
        var core = doc.RootElement.GetProperty("core").GetString();
        if (core != BattleCore.Version) { Console.WriteLine($"file was recorded with rules {core}, this build has {BattleCore.Version}: record it again"); return 2; }
        var list = doc.RootElement.GetProperty("battles").Deserialize<List<BattleRecord>>(json)!;
        var bad = list.AsParallel().Select((b, i) => (i, b, now: b.Replay())).Where(x => !x.now.Hashes.SequenceEqual(x.b.hashes)).OrderBy(x => x.i).ToList();
        foreach (var (i, b, now) in bad.Take(5))
            Console.WriteLine($"battle {i} ({b.mode}) parts ways near tick {b.hashes.Zip(now.Hashes).TakeWhile(p => p.First == p.Second).Count() * BattleRecord.Step}");
        Console.WriteLine($"{list.Count - bad.Count} of {list.Count} battles identical, {list.Sum(b => (long)b.ticks):N0} ticks, {RuntimeInformation.FrameworkDescription} {RuntimeInformation.ProcessArchitecture}");
        return bad.Count == 0 ? 0 : 1;
    }
    case "battle-capacity": // how many live battles one core carries at 30 ticks a second
    {
        var list = Enumerable.Range(0, 60).Select(BattleRecord.Invent).ToList();
        foreach (var mode in new[] { "pvp", "coop", "four" })
        {
            var some = list.Where(b => b.mode == mode).ToList();
            var watch = Stopwatch.StartNew(); long ticks = 0;
            while (watch.ElapsedMilliseconds < 3000) foreach (var b in some) ticks += b.Replay().Ticks;
            Console.WriteLine($"{mode}: {watch.Elapsed.TotalMicroseconds / ticks:F1} us a tick, {ticks / watch.Elapsed.TotalSeconds / 30:F0} battles on a fully used core");
        }
        return 0;
    }
    case "load":            // load <ws://host/ws> [phones] [seconds]   only against a server without real players
        return await Nabard.Tools.Load.Run(args[1], Number(2, 200), Number(3, 120));
    case "import-db":       // import-db <db.json> [--save]   connection in ConnectionStrings__Game
    {
        await using var db = await Database();
        var save = args.Contains("--save");
        var r = await OldDatabase.Import(db, File.ReadAllText(args[1]), save);
        foreach (var note in r.Notes) Console.WriteLine("note: " + note);
        Console.WriteLine($"{r.Players} players, {r.Clans} clans, {r.Messages} chat messages, {r.Gifts} gifts" + (save ? " saved" : " - this was a trial, nothing was saved. Add --save"));
        return 0;
    }
    case "create-database": // makes the database named in the connection, if it is not there yet
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Connection());
        var name = target.Database!;
        target.Database = "postgres";
        await using var server = Db.Open(target.ConnectionString);
        try
        {
            await using var c = await server.OpenConnectionAsync();
            if ((await c.Rows("select 1 from pg_database where datname = $1", _ => 1, name)).Count == 0) await c.Run($"create database \"{name.Replace("\"", "\"\"")}\"");
            return 0;
        }
        catch (Npgsql.NpgsqlException e) { Console.WriteLine(e.Message); return 1; }
    }
    case "has-admin":       // exit code 0 when the panel already has an owner
    {
        await using var db = await Database();
        await using var c = await db.OpenConnectionAsync();
        return (await c.Rows("select 1 from admins where role = 'owner' and not disabled", _ => 1)).Count > 0 ? 0 : 1;
    }
    case "create-admin" when args.Length >= 2:    // create-admin <username> [name]    the first owner of the panel
    case "reset-admin" when args.Length >= 2:     // reset-admin <username>            for an owner who lost the password or the phone
    {
        await using var db = await Database();
        try
        {
            var password = args[0] == "create-admin" ? await AdminSetup.AddOwner(db, args[1], args.ElementAtOrDefault(2) ?? "مدیر اصلی") : await AdminSetup.Reset(db, args[1]);
            Console.WriteLine($"username: {args[1].ToLowerInvariant()}\ntemporary password: {password}\nThe panel asks for a new one at the first sign-in.");
            return 0;
        }
        catch (Refused e) { Console.WriteLine(e.Message); return 1; }
    }
    default:
        Console.WriteLine("battle-record <file> [count] | battle-verify <file> | battle-capacity | import-db <db.json> [--save] | create-database | has-admin | create-admin <username> [name] | reset-admin <username> | load <ws url> <phones> <seconds>");
        return 64;
}
