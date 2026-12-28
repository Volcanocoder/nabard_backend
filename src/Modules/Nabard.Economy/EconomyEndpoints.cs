using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Nabard.Shared;

namespace Nabard.Economy;

public static class EconomyEndpoints
{
    private sealed record Deck(List<string>? Cards, int? Tower);
    private sealed record SoloStart(int Cards, string? Mode);
    private sealed record SoloEnd(List<Solo.Move>? Moves, List<int>? Picks, int? GaveUp, int? Winner);

    /// <summary>Changing calls answer { result, me }: what happened, and everything the player owns now.</summary>
    public static void MapEconomy(this IEndpointRouteBuilder routes)
    {
        // Open to all: the phone fetches these when their version differs from the one it has.
        routes.MapGet("/v1/rules/economy", (EconomyState now) => new { version = now.Version, economy = now.Economy });
        routes.MapGet("/v1/rules/cards", (EconomyState now) => new { version = now.Cards.Version, core = now.Cards.Core, cards = System.Text.Json.JsonDocument.Parse(now.Cards.Write()).RootElement });

        var me = routes.MapGroup("/v1/me").AddEndpointFilter(Refused.Filter).AddEndpointFilter(PlayerAuth.Filter);
        me.MapGet("", (HttpContext http, Bank bank) => bank.Look(http.Player().Id));
        void Do(string path, Func<Purse, HttpContext, object?> work) =>
            me.MapPost(path, (HttpContext http, Bank bank) => bank.Act(http.Player().Id, http.Key(), p => work(p, http)));
        static string Text(HttpContext http, string name) => (string)http.Request.RouteValues[name]!;
        static int Number(HttpContext http, string name) => int.TryParse(http.Request.RouteValues[name] as string, out var n) ? n : -1;

        Do("/cards/{card}/upgrade", (p, http) => Bank.Upgrade(p, Text(http, "card")));
        Do("/cards/{card}/armor", (p, http) => Bank.Strengthen(p, Text(http, "card"), armor: true));
        Do("/cards/{card}/power", (p, http) => Bank.Strengthen(p, Text(http, "card"), armor: false));
        Do("/cards/{card}/evolve", (p, http) => Bank.Evolve(p, Text(http, "card")));
        Do("/cards/{card}/mastery", (p, http) => Bank.Mastery(p, Text(http, "card")));
        Do("/chests/{slot}/start", (p, http) => Bank.StartChest(p, Number(http, "slot")));
        Do("/chests/{slot}/open", (p, http) => Bank.OpenChest(p, Number(http, "slot"), paid: false));
        Do("/chests/{slot}/speed", (p, http) => Bank.OpenChest(p, Number(http, "slot"), paid: true));
        Do("/shop/{kind}/{index}", (p, http) => Bank.Buy(p, Text(http, "kind"), Number(http, "index")));
        Do("/claim/{what}/{index?}", (p, http) => Bank.Claim(p, Text(http, "what"), Number(http, "index")));
        me.MapPut("/decks/{slot:int}", (HttpContext http, Bank bank, int slot, Deck b) => bank.Act(http.Player().Id, http.Key(), p => Bank.SaveDeck(p, slot, b.Cards, b.Tower)));
        me.MapPost("/solo", (HttpContext http, Solo solo, SoloStart b) => solo.Start(http.Player().Id, b.Cards, b.Mode));
        me.MapPost("/solo/{id:guid}", (HttpContext http, Solo solo, Guid id, SoloEnd b) => solo.Finish(http.Player().Id, id, b.Moves, b.Picks, b.GaveUp, b.Winner));
    }
}
