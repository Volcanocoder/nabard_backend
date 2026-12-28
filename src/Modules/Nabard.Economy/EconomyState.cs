using System.Text.Json;
using Nabard.LiveConfig;
using Npgsql;

namespace Nabard.Economy;

/// <summary>The published numbers, kept ready in memory. Load runs at the start and whenever the panel publishes.</summary>
public sealed class EconomyState
{
    private sealed record Now(EconomyConfig Economy, int Version, CardSet Cards);
    private volatile Now _now = new(new EconomyConfig(), 0, CardSet.BuiltIn);

    public EconomyConfig Economy => _now.Economy;
    public int Version => _now.Version;
    public CardSet Cards => _now.Cards;

    public async Task Load(NpgsqlDataSource db)
    {
        var economy = await ConfigStore.Published(db, "economy");
        var cards = await ConfigStore.Published(db, "cards");
        _now = new Now(economy is { } e ? Parse(e.Body) : new EconomyConfig(), economy?.Version ?? 0, cards is { } c ? CardSet.Read(c.Version, c.Body) : CardSet.BuiltIn);
    }

    public static EconomyConfig Parse(string json) => JsonSerializer.Deserialize<EconomyConfig>(json, EconomyConfig.Json) ?? new EconomyConfig();
}
