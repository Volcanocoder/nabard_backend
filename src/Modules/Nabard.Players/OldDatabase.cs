using System.Text.Json;
using Nabard.Data;
using Npgsql;

namespace Nabard.Players;

/// <summary>Moves the first server's db.json into PostgreSQL. Login tokens keep working; only their hashes are stored.</summary>
public static class OldDatabase
{
#pragma warning disable CS0649 // the JSON reader fills these fields
    private sealed class File { public List<Account> accounts = []; public List<Clan> clans = []; }
    private sealed class Account { public string id = "", token = ""; public string? name, clan, profile; public int trophies, wins, losses, ptro; public long profTs; public List<OldGift> gifts = []; }
    private sealed class OldGift { public string card = ""; public string? from; public int n; }
    private sealed class Message { public string? from, text; public long ts; }
    private sealed class Clan { public string id = "", name = "", owner = ""; public List<string> members = []; public List<Message> chat = []; }

#pragma warning restore CS0649
    public sealed record Report(int Players, int Clans, int Messages, int Gifts, List<string> Notes);

    /// <summary>With save = false everything is tried inside a transaction and then undone.</summary>
    public static async Task<Report> Import(NpgsqlDataSource db, string json, bool save)
    {
        var old = JsonSerializer.Deserialize<File>(json, new JsonSerializerOptions { IncludeFields = true, PropertyNameCaseInsensitive = true })!;
        var notes = new List<string>();
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();

        var known = new HashSet<string>();
        foreach (var a in old.accounts)
        {
            if (a.id == "" || a.token == "") { notes.Add($"account '{a.id}' has no id or token: skipped"); continue; }
            var profile = a.profile;
            if (profile is not null && PlayerStore.CheckProfile(profile).Error is { } why) notes.Add($"account {a.id}: save looks wrong ({why}): kept as it is, look at it");
            var name = Names.Clean(a.name);
            if (await c.Run("""
                insert into players (id, token_hash, name, trophies, wins, losses, profile, profile_ts, profile_trophies, imported)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, true) on conflict do nothing
                """, a.id, Names.HashToken(a.token), name.Length >= 2 ? name : "پهلوان", Math.Max(0, a.trophies), a.wins, a.losses, profile, a.profTs, a.ptro) == 0)
            { notes.Add($"account {a.id} is already there: skipped"); continue; }
            known.Add(a.id);
        }

        int clans = 0, messages = 0, gifts = 0;
        var placed = new HashSet<string>();
        foreach (var k in old.clans)
        {
            var members = k.members.Where(m => known.Contains(m) && placed.Add(m)).ToList();
            if (members.Count == 0) { notes.Add($"clan '{k.name}' has no known member: skipped"); continue; }
            var owner = members.Contains(k.owner) ? k.owner : members[0];
            if (owner != k.owner) notes.Add($"clan '{k.name}': owner is gone, {owner} takes over");
            var name = Names.Clean(k.name);
            while ((await c.Rows("select 1 from clans where name = $1", _ => 1, name)).Count > 0) { name = Names.Clean(k.name, 18) + " " + Random.Shared.Next(100, 1000); notes.Add($"clan name '{k.name}' is taken: now '{name}'"); }
            if (await c.Run("insert into clans (id, name, owner_id) values ($1, $2, $3) on conflict (id) do nothing", k.id, name, owner) == 0) { notes.Add($"clan {k.id} is already there: skipped"); continue; }
            clans++;
            for (var i = 0; i < members.Count; i++)       // the order of joining decides who inherits the clan
                await c.Run("update players set clan_id = $2, clan_joined_at = now() - make_interval(secs => $3) where id = $1", members[i], k.id, (double)(members.Count - i));
            foreach (var m in k.chat.Where(m => !string.IsNullOrWhiteSpace(m.text)))
            {
                await c.Run("insert into clan_messages (clan_id, from_name, text, sent_at) values ($1, $2, $3, to_timestamp($4))", k.id, Names.Clean(m.from), Names.Clean(m.text, 200), (double)m.ts);
                messages++;
            }
        }
        foreach (var a in old.accounts.Where(a => known.Contains(a.id)))
            foreach (var g in a.gifts.Where(g => g.n > 0).GroupBy(g => g.card))
            {
                await c.Run("insert into gifts (player_id, card, n, from_name) values ($1, $2, $3, $4)", a.id, g.Key, g.Sum(x => x.n), Names.Clean(g.Last().from));
                gifts++;
            }

        var there = (await c.Rows("select count(*)::int from players where id = any($1)", r => r.GetInt32(0), (object)known.ToArray()))[0];
        if (there != known.Count) throw new InvalidOperationException($"counted {there} players, expected {known.Count}: nothing was saved");
        if (save) await tx.CommitAsync(); else await tx.RollbackAsync();
        return new Report(known.Count, clans, messages, gifts, notes);
    }
}
