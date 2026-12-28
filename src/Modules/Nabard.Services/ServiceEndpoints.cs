using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Nabard.Economy;
using Nabard.Shared;

namespace Nabard.Services;

public static class ServiceEndpoints
{
    private sealed record Buy(string? Store, string? Sku, string? Token);
    private sealed record NewTicket(string? Topic, string? Subject, string? Text, Guid? Purchase);
    private sealed record Text(string? Value);
    private sealed record NewReport(string? Target, string? Kind, string? Text, long? Message, Guid? Match);
    private sealed record Code(string? Value);
    private sealed record Goodbye(string? Confirm);

    public static IServiceCollection AddServices(this IServiceCollection s, Microsoft.Extensions.Configuration.IConfiguration config)
    {
        s.Configure<StoreOptions>(config.GetSection("Stores"));
        s.AddHttpClient<StoreClient>(h => h.Timeout = TimeSpan.FromSeconds(12));
        return s.AddSingleton<Sales>().AddSingleton<Mail>().AddSingleton<Happenings>();
    }

    public static void MapServices(this IEndpointRouteBuilder routes)
    {
        // A code has 50 bits; ten tries a minute from one address make guessing hopeless.
        var tries = PartitionedRateLimiter.Create<HttpContext, string>(h => RateLimitPartition.GetFixedWindowLimiter(h.Connection.RemoteIpAddress?.ToString() ?? "", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
        routes.MapPost("/v1/recover", (HttpContext http, Happenings h, Code b) =>
        {
            using var permit = tries.AttemptAcquire(http);
            if (!permit.IsAcquired) throw new Refused(429, "RATE_LIMITED", "کمی بعد دوباره تلاش کن.");
            return h.Recover(b.Value);
        }).AddEndpointFilter(Refused.Filter);

        routes.MapGet("/v1/news", (HttpContext http, Happenings h) => { http.Response.Headers.CacheControl = "public, max-age=120"; return h.News(); });

        var me = routes.MapGroup("/v1/me").AddEndpointFilter(Refused.Filter).AddEndpointFilter(PlayerAuth.Filter);
        me.MapGet("/start", (HttpContext http, Happenings h, string? store, int? version, string? source, string? device) => h.Start(http.Player(), store, version, source, device));
        me.MapGet("/products", (HttpContext http, Sales s) => s.ForSale(http.Player().Id));
        me.MapPost("/purchases", (HttpContext http, Sales s, Buy b) => s.Send(http.Player().Id, b.Store, b.Sku, b.Token));
        me.MapGet("/inbox", (HttpContext http, Mail m) => m.Inbox(http.Player().Id));
        me.MapPost("/inbox/{id:long}/open", (HttpContext http, Mail m, long id) => Ok(m.Opened(http.Player().Id, id, clicked: false)));
        me.MapPost("/inbox/{id:long}/click", (HttpContext http, Mail m, long id) => Ok(m.Opened(http.Player().Id, id, clicked: true)));
        me.MapPost("/inbox/{id:long}/claim", (HttpContext http, Mail m, long id) => m.Claim(http.Player().Id, id));
        me.MapGet("/tickets", (HttpContext http, Mail m) => m.MyTickets(http.Player().Id));
        me.MapPost("/tickets", (HttpContext http, Mail m, NewTicket b) => m.OpenTicket(http.Player(), b.Topic, b.Subject, b.Text, b.Purchase));
        me.MapPost("/tickets/{id:long}", (HttpContext http, Mail m, long id, Text b) => Ok(m.AddToTicket(http.Player(), id, b.Value)));
        me.MapPost("/reports", (HttpContext http, Mail m, NewReport b) => Ok(m.Report(http.Player().Id, b.Target, b.Kind, b.Text, b.Message, b.Match)));
        me.MapPost("/events/{id:long}/{goal:int}", (HttpContext http, Happenings h, long id, int goal) => h.ClaimEvent(http.Player().Id, id, goal));
        me.MapPost("/ads", (Happenings h, List<Happenings.AdCount> b) => Ok(h.CountAds(b)));
        me.MapPost("/erase", (HttpContext http, Happenings h, Goodbye b) => b.Confirm == http.Player().Id ? Ok(h.EraseMe(http.Player().Id)) : throw Refused.Bad("برای حذف، کد بازیکن را بنویس."));
    }

    private static async Task<object> Ok(Task work) { await work; return new { ok = true }; }
}
