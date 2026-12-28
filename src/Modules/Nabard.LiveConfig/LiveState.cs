using System.Text.Json;
using Microsoft.Extensions.Options;
using Nabard.Data;
using Npgsql;

namespace Nabard.LiveConfig;

/// <summary>What can be switched off without a new version of the game.</summary>
public sealed class FeatureOptions
{
    public bool Ranked { get; set; } = true;
    public bool Friendly { get; set; } = true;
    public bool Chat { get; set; } = true;
    public bool Shop { get; set; } = true;
    public bool Ads { get; set; } = true;
    /// <summary>On: card levels, chests and money are the server's. Turn on only when every allowed version of the game uses the server's economy.</summary>
    public bool ServerEconomy { get; set; }
}

/// <summary>The settings in force now: from PostgreSQL once Load has run, otherwise from appsettings.</summary>
public sealed class LiveState(IOptionsMonitor<AppOptions> file)
{
    private volatile AppOptions? _stored;
    public AppOptions Current => _stored ?? file.CurrentValue;

    /// <summary>True when the text holds a forbidden word, however it is spaced or with which keyboard it was typed.</summary>
    public bool Rude(string? text)
    {
        var plain = Plain(text);
        return plain.Length > 0 && Current.Words.Any(w => Plain(w) is { Length: > 1 } word && plain.Contains(word));
    }
    private static string Plain(string? s) => string.Concat((s ?? "").ToLowerInvariant().Replace('ي', 'ی').Replace('ك', 'ک').Where(char.IsLetterOrDigit));

    /// <summary>The game host's start: its settings file fills what the database does not have yet.</summary>
    public async Task Load(NpgsqlDataSource db)
    {
        await LiveStore.Seed(db, file.CurrentValue);
        await Refresh(db);
    }
    public async Task Refresh(NpgsqlDataSource db) => _stored = await LiveStore.Read(db);
}

public static class LiveStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The first start copies appsettings into the database; after that the database decides.</summary>
    internal static async Task Seed(NpgsqlDataSource db, AppOptions file)
    {
        await using var c = await db.OpenConnectionAsync();
        foreach (var (store, r) in file.Stores)
            await c.Run("""
                insert into store_releases (store, latest_version, minimum_version, required_after, store_url, notes) values ($1, $2, $3, $4, $5, $6) on conflict do nothing
                """, store.ToLowerInvariant(), r.LatestVersionCode, Math.Min(r.MinimumVersionCode, r.LatestVersionCode), r.RequiredAfter?.ToUniversalTime(), r.StoreUrl, r.Notes);
        await c.Run("insert into live_settings (key, value) values ('maintenance', $1::jsonb), ('features', $2::jsonb) on conflict do nothing",
            JsonSerializer.Serialize(file.Maintenance, Json), JsonSerializer.Serialize(file.Features, Json));
    }

    public static async Task<AppOptions> Read(NpgsqlDataSource db)
    {
        await using var c = await db.OpenConnectionAsync();
        var app = new AppOptions();
        foreach (var (store, release) in await c.Rows("select store, latest_version, minimum_version, required_after, store_url, notes from store_releases order by store", r => (r.GetString(0), new StoreRelease
                 {
                     LatestVersionCode = r.GetInt32(1), MinimumVersionCode = r.GetInt32(2), RequiredAfter = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3),
                     StoreUrl = r.Maybe<string>(4), Notes = r.Maybe<string>(5)
                 }))) app.Stores[store] = release;
        foreach (var (key, value) in await c.Rows("select key, value::text from live_settings", r => (r.GetString(0), r.GetString(1))))
            if (key == "maintenance") app.Maintenance = JsonSerializer.Deserialize<MaintenanceOptions>(value, Json)!;
            else if (key == "features") app.Features = JsonSerializer.Deserialize<FeatureOptions>(value, Json)!;
            else if (key == "team") app.Team = JsonSerializer.Deserialize<List<string>>(value, Json)!;
            else if (key == "words") app.Words = JsonSerializer.Deserialize<List<string>>(value, Json)!;
            else if (key == "closedCards") app.ClosedCards = JsonSerializer.Deserialize<List<string>>(value, Json)!;
            else if (key == "replies") app.Replies = JsonSerializer.Deserialize<List<string>>(value, Json)!;
        return app;
    }

    public static Task Write(NpgsqlConnection c, string key, object value) =>
        c.Run("insert into live_settings (key, value) values ($1, $2::jsonb) on conflict (key) do update set value = excluded.value", key, JsonSerializer.Serialize(value, Json));
}
