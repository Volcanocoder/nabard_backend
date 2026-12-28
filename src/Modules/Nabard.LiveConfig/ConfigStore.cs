using Nabard.Data;
using Npgsql;

namespace Nabard.LiveConfig;

/// <summary>Numbered sets of numbers (economy, cards). A draft changes nothing; publishing makes it the one in force; publishing an old one goes back.</summary>
public static class ConfigStore
{
    public sealed record Row(int Id, string Kind, int Version, string Status, string Note, string CreatedBy, DateTime CreatedAt, DateTime? PublishedAt);

    public static async Task<(int Version, string Body)?> Published(NpgsqlDataSource db, string kind)
    {
        await using var c = await db.OpenConnectionAsync();
        var row = await c.One("select version, body::text from config_versions where kind = $1 and status = 'published'", r => Tuple.Create(r.GetInt32(0), r.GetString(1)), kind);
        return row is null ? null : (row.Item1, row.Item2);
    }

    public static async Task<List<Row>> List(NpgsqlDataSource db, string kind)
    {
        await using var c = await db.OpenConnectionAsync();
        return await c.Rows("select id, kind, version, status, note, created_by, created_at, published_at from config_versions where kind = $1 order by version desc limit 50",
            r => new Row(r.GetInt32(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetDateTime(6), r.Maybe<DateTime?>(7)), kind);
    }

    public static async Task<string?> Body(NpgsqlConnection c, string kind, int version) =>
        await c.One("select body::text from config_versions where kind = $1 and version = $2", r => r.GetString(0), kind, version);

    public static async Task<int> Draft(NpgsqlConnection c, string kind, string body, string note, string by)
    {
        await c.Run("select pg_advisory_xact_lock(hashtext($1))", "config " + kind);
        return (await c.Rows("""
            insert into config_versions (kind, version, body, status, note, created_by)
            select $1, coalesce(max(version), 0) + 1, $2::jsonb, 'draft', $3, $4 from config_versions where kind = $1 returning version
            """, r => r.GetInt32(0), kind, body, note, by))[0];
    }

    /// <summary>Version 0 means the numbers built into the server.</summary>
    public static async Task<int?> Publish(NpgsqlConnection c, string kind, int version)
    {
        await c.Run("select pg_advisory_xact_lock(hashtext($1))", "config " + kind);
        var before = (await c.Rows("update config_versions set status = 'old' where kind = $1 and status = 'published' returning version", r => (int?)r.GetInt32(0), kind)).FirstOrDefault() ?? 0;
        if (version != 0 && await c.Run("update config_versions set status = 'published', published_at = now() where kind = $1 and version = $2", kind, version) == 0) return null;
        return before;
    }
}
