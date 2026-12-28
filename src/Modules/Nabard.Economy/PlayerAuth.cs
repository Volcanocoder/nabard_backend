using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Nabard.Players;
using Nabard.Shared;

namespace Nabard.Economy;

/// <summary>HTTP calls of the phone carry "Authorization: Bearer" with the same token as the WebSocket's hello.</summary>
public static class PlayerAuth
{
    public static async ValueTask<object?> Filter(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        var header = http.Request.Headers.Authorization.ToString();
        var player = header.StartsWith("Bearer ", StringComparison.Ordinal) ? await http.RequestServices.GetRequiredService<PlayerStore>().ByToken(header[7..]) : null;
        if (player is null) throw new Refused(StatusCodes.Status401Unauthorized, "SIGNED_OUT", "دوباره وارد بازی شو.");
        if (player.SuspendedUntil > DateTime.UtcNow) throw new Refused(StatusCodes.Status403Forbidden, "SUSPENDED", "حساب تو فعلاً بسته است. با پشتیبانی تماس بگیر");
        http.Items[typeof(Player)] = player;
        return await next(ctx);
    }

    public static Player Player(this HttpContext http) => (Player)http.Items[typeof(Player)]!;
    public static string Key(this HttpContext http) => http.Request.Headers["Idempotency-Key"].ToString() is { Length: > 0 and <= 64 } k ? "http:" + k : throw Refused.Bad("سرآیند Idempotency-Key لازم است.");
}
