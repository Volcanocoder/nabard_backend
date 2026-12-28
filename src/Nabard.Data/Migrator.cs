using System.Reflection;
using Npgsql;

namespace Nabard.Data;

/// <summary>Runs every file in Migrations once, in name order. A file that has run is never edited; a change is a new file.</summary>
public static class Migrator
{
    public static async Task<IReadOnlyList<string>> Run(NpgsqlDataSource db)
    {
        var assembly = Assembly.GetExecutingAssembly();
        await using var c = await db.OpenConnectionAsync();
        await c.Run("select pg_advisory_lock(727001)");       // the game host and the admin host may start together
        try
        {
            await c.Run("create table if not exists schema_migrations (name text primary key, applied_at timestamptz not null default now())");
            var done = (await c.Rows("select name from schema_migrations", r => r.GetString(0))).ToHashSet();
            var applied = new List<string>();
            foreach (var name in assembly.GetManifestResourceNames().Order(StringComparer.Ordinal).Where(n => !done.Contains(n)))
            {
                using var text = new StreamReader(assembly.GetManifestResourceStream(name)!);
                await using var tx = await c.BeginTransactionAsync();
                await c.Run(await text.ReadToEndAsync());
                await c.Run("insert into schema_migrations (name) values ($1)", name);
                await tx.CommitAsync();
                applied.Add(name);
            }
            return applied;
        }
        finally { await c.Run("select pg_advisory_unlock(727001)"); }
    }
}
