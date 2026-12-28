using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using System.Text.Json;
using Nabard.Economy;
using Nabard.LiveConfig;
using Nabard.Services;
using Nabard.Shared;
using Npgsql;

namespace Nabard.Admin;

public static class AdminEndpoints
{
    private sealed record Login(string? Username, string? Password);
    private sealed record NewPassword(string? Current, string? Next);
    private sealed record OneCode(string? Code);
    private sealed record Limit(int? Hours, string? Reason);
    private sealed record Rename(string? Name, bool? Locked, string? Reason);
    private sealed record Why(string? Reason);
    private sealed record Maintenance(bool Active, string? Message, string? Reason);
    private sealed record Features(bool Ranked, bool Friendly, bool Chat, bool Shop, bool Ads, bool ServerEconomy, string? Reason);
    private sealed record Release(int LatestVersionCode, int MinimumVersionCode, DateTimeOffset? RequiredAfter, string? StoreUrl, string? Notes, string? Reason);
    private sealed record NewAdmin(string? Username, string? Name, string? Role, string? Reason);
    private sealed record AdminChange(string? Role, bool Disabled, string? Reason);

    private sealed record GiftBody(Reward? Gift, string? Reason);
    private sealed record TakeBody(string? Currency, long Amount, string? Reason);
    private sealed record Verdict(bool Allow, string? Reason);
    private sealed record Words(string? Text);
    private sealed record DraftBody(JsonElement Body, string? Reason);
    private sealed record Items(List<string>? List, string? Reason);
    private sealed record LimitsBody(Dictionary<string, Desk.GiftLimit>? Limits, string? Reason);
    private sealed record ProductBody(Product? Product, string? Reason);
    private sealed record MessageBody(Desk.NewMessage? Message, bool Test, string? Reason);
    private sealed record AnswerBody(string? Text, bool Note, bool Close);
    private sealed record TicketBody(string? Status, bool? Mine);
    private sealed record JudgeBody(string? Verdict, int Hours, string? Reason);
    private sealed record PlacementBody(Desk.Placement? Placement, string? Reason);
    private sealed record RevenueBody(string? Network, DateOnly Day, long Rial, string? Reason);
    private sealed record EventBody(Desk.Event? Event, string? Reason);
    private sealed record ExperimentBody(Desk.Experiment? Experiment, string? Reason);
    private sealed record NewsBody(Desk.Article? Article, string? Reason);
    private sealed record ExportBody(DateOnly From, DateOnly To, string? Reason);

    public static void MapAdmin(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/v1").AddEndpointFilter(Refused.Filter).AddEndpointFilter(OnlyFromPanel);

        // ---- signing in: these work before the session is complete
        var auth = api.MapGroup("/auth");
        auth.MapPost("/login", (HttpContext http, Login b, Sessions s) => s.SignIn(http, b.Username ?? "", b.Password ?? ""));
        auth.MapGet("/me", async (HttpContext http, Sessions s) => await Signed(http, s));
        auth.MapPost("/password", async (HttpContext http, NewPassword b, Sessions s) =>
        {
            var me = await Signed(http, s);
            if (me.Step == "code") throw Refused.Bad("اول کد دومرحله‌ای را بنویس.");
            return await s.ChangePassword(http, me, b.Current ?? "", b.Next ?? "");
        });
        auth.MapPost("/totp/enroll", async (HttpContext http, Sessions s) => await s.Enroll(await Signed(http, s)));
        auth.MapPost("/totp", async (HttpContext http, OneCode b, Sessions s) => await s.Confirm(http, await Signed(http, s), b.Code ?? ""));
        auth.MapPost("/logout", async (HttpContext http, Sessions s) => { if (await s.Current(http) is { } me) await s.SignOut(http, me); return Done; });

        // ---- looking: every role
        var panel = api.MapGroup("").AddEndpointFilter((ctx, next) => Need(ctx, next, null));
        panel.MapGet("/overview", (Reports r) => r.Overview());
        panel.MapGet("/players", (Reports r, string? q, string? status, int page = 1) => r.Players(q, status, page));
        panel.MapGet("/players/{id}", (HttpContext http, Reports r, string id) => r.Player(id, withLog: Me(http).May.Contains(Roles.Audit) || Me(http).May.Contains(Roles.Moderate)));
        panel.MapGet("/matches", (Reports r, string? mode, string? player, int page = 1) => r.Matches(mode, player, page));
        panel.MapPost("/matches/{id:guid}/check", (Reports r, Guid id) => r.CheckMatch(id));
        panel.MapGet("/clans", (Reports r, string? q, int page = 1) => r.Clans(q, page));
        panel.MapGet("/clans/{id}", (Reports r, string id) => r.Clan(id));
        panel.MapGet("/live", (NpgsqlDataSource db) => LiveStore.Read(db));

        // ---- moderation
        var moderate = api.MapGroup("").AddEndpointFilter((ctx, next) => Need(ctx, next, Roles.Moderate));
        moderate.MapPost("/players/{id}/suspend", (HttpContext http, Desk d, string id, Limit b) => Ok(d.Limit(Me(http), id, true, b.Hours, b.Reason)));
        moderate.MapPost("/players/{id}/mute", (HttpContext http, Desk d, string id, Limit b) => Ok(d.Limit(Me(http), id, false, b.Hours, b.Reason)));
        moderate.MapPost("/players/{id}/rename", (HttpContext http, Desk d, string id, Rename b) => Ok(d.RenamePlayer(Me(http), id, b.Name, b.Locked ?? true, b.Reason)));
        moderate.MapPost("/clans/{id}/rename", (HttpContext http, Desk d, string id, Rename b) => Ok(d.RenameClan(Me(http), id, b.Name, b.Reason)));
        moderate.MapPost("/clans/{id}/disband", (HttpContext http, Desk d, string id, Why b) => Ok(d.Disband(Me(http), id, b.Reason)));
        moderate.MapPost("/clans/{id}/messages/{message:long}/delete", (HttpContext http, Desk d, string id, long message, Why b) => Ok(d.DeleteMessage(Me(http), id, message, b.Reason)));

        // ---- live settings
        var live = api.MapGroup("/live").AddEndpointFilter((ctx, next) => Need(ctx, next, Roles.Live));
        live.MapPut("/maintenance", (HttpContext http, Desk d, Maintenance b) => Ok(d.SetMaintenance(Me(http), b.Active, b.Message, b.Reason)));
        live.MapPut("/features", (HttpContext http, Desk d, Features b) => Ok(d.SetFeatures(Me(http), new FeatureOptions { Ranked = b.Ranked, Friendly = b.Friendly, Chat = b.Chat, Shop = b.Shop, Ads = b.Ads, ServerEconomy = b.ServerEconomy }, b.Reason)));
        live.MapPut("/releases/{store}", (HttpContext http, Desk d, string store, Release b) => Ok(d.SetRelease(Me(http), store,
            new StoreRelease { LatestVersionCode = b.LatestVersionCode, MinimumVersionCode = b.MinimumVersionCode, RequiredAfter = b.RequiredAfter, StoreUrl = b.StoreUrl, Notes = b.Notes }, b.Reason)));

        MapOffice(api);
        api.MapGroup("/audit").AddEndpointFilter((ctx, next) => Need(ctx, next, Roles.Audit)).MapGet("", (Reports r, int page = 1) => r.Log(page));

        var team = api.MapGroup("/admins").AddEndpointFilter((ctx, next) => Need(ctx, next, Roles.Team));
        team.MapGet("", (Reports r) => r.Admins());
        team.MapPost("", async (HttpContext http, Desk d, NewAdmin b) => new { password = await d.AddAdmin(Me(http), b.Username, b.Name, b.Role, b.Reason) });
        team.MapPost("/{id:int}", (HttpContext http, Desk d, int id, AdminChange b) => Ok(d.ChangeAdmin(Me(http), id, b.Role, b.Disabled, b.Reason)));
        team.MapPost("/{id:int}/reset", async (HttpContext http, Desk d, int id, Why b) => new { password = await d.ResetAdmin(Me(http), id, b.Reason) });
    }

    /// <summary>Money, shop, messages, help and events. Each line says who may use it.</summary>
    private static void MapOffice(RouteGroupBuilder api)
    {
        RouteGroupBuilder For(string? permission) => api.MapGroup("").AddEndpointFilter((ctx, next) => Need(ctx, next, permission));

        var all = For(null);
        all.MapGet("/waiting", (Reports r) => r.Waiting());
        all.MapGet("/ledger", (Reports r, string? player, string? currency, string? reason, int page = 1) => r.Ledger(player, currency, reason, page));
        all.MapGet("/economy", (Reports r) => r.EconomySummary());
        all.MapGet("/economy/balance", (Reports r) => r.Balance());
        all.MapGet("/approvals", (Reports r) => r.Approvals());
        all.MapGet("/config/{kind}", (Reports r, string kind) => r.Configs(kind));
        all.MapGet("/config/{kind}/{version:int}", (Reports r, string kind, int version) => r.ConfigBody(kind, version));
        all.MapGet("/cards/stats", (Reports r, int? arena, string? core, int days = 30) => r.CardStats(days, arena, core));
        all.MapGet("/products", (Reports r) => r.Products());
        all.MapGet("/purchases", (Reports r, string? q, string? status, int page = 1) => r.Purchases(q, status, page));
        all.MapGet("/money", (Reports r) => r.Money());
        all.MapGet("/messages", (Reports r, int page = 1) => r.Messages(page));
        all.MapGet("/tickets", (Reports r, string? q, string? status, int page = 1) => r.Tickets(q, status, page));
        all.MapGet("/tickets/{id:long}", (Reports r, long id) => r.Ticket(id));
        all.MapGet("/reports", (Reports r, string? status, int page = 1) => r.PlayerReports(status, page));
        all.MapGet("/ads", (Reports r) => r.Ads());
        all.MapGet("/events", (Reports r) => r.Events());
        all.MapGet("/experiments", (Reports r) => r.Experiments());
        all.MapGet("/growth", (Reports r) => r.Growth());
        all.MapGet("/suspicious", (Reports r) => r.Suspicious());
        all.MapGet("/health", (Reports r) => r.Health());
        all.MapGet("/differing", (Reports r, int days = 7) => r.Differing(days));
        all.MapGet("/ads/effect", (Reports r) => r.AdEffect());
        all.MapGet("/news", (Reports r) => r.News());
        all.MapGet("/players/{id}/timeline", (Reports r, string id, DateTimeOffset? before) => r.Timeline(id, before));
        all.MapGet("/players/{id}/notes", (Reports r, string id) => r.Notes(id));

        var moderate = For(Roles.Moderate);
        moderate.MapPost("/players/{id}/notes", (HttpContext http, Desk d, string id, Words b) => Ok(d.Note(Me(http), id, b.Text)));
        moderate.MapPost("/players/{id}/recovery", async (HttpContext http, Desk d, string id, Why b) => new { code = await d.Recovery(Me(http), id, b.Reason) });
        moderate.MapPost("/players/{id}/checked", (HttpContext http, Desk d, string id, Why b) => Ok(d.Unflag(Me(http), id, b.Reason)));
        moderate.MapPost("/tickets/{id:long}/answer", (HttpContext http, Desk d, long id, AnswerBody b) => Ok(d.Answer(Me(http), id, b.Text, b.Note, b.Close)));
        moderate.MapPost("/tickets/{id:long}", (HttpContext http, Desk d, long id, TicketBody b) => Ok(d.SetTicket(Me(http), id, b.Status, b.Mine)));
        moderate.MapPost("/reports/{id:long}", (HttpContext http, Desk d, long id, JudgeBody b) => Ok(d.Judge(Me(http), id, b.Verdict, b.Hours, b.Reason)));

        For(Roles.Gift).MapPost("/players/{id}/gift", (HttpContext http, Desk d, string id, GiftBody b) => d.Gift(Me(http), id, b.Gift, b.Reason));

        var publish = For(Roles.Publish);
        publish.MapPost("/players/{id}/take", (HttpContext http, Desk d, string id, TakeBody b) => Ok(d.TakeBack(Me(http), id, b.Currency, b.Amount, b.Reason)));
        publish.MapPost("/players/{id}/erase", (HttpContext http, Desk d, string id, Why b) => Ok(d.Erase(Me(http), id, b.Reason)));
        publish.MapPost("/approvals/{id:long}", (HttpContext http, Desk d, long id, Verdict b) => Ok(d.Decide(Me(http), id, b.Allow, b.Reason)));
        publish.MapPost("/config/{kind}/{version:int}/publish", (HttpContext http, Desk d, string kind, int version, Why b) => Ok(d.Publish(Me(http), kind, version, b.Reason)));
        publish.MapPut("/limits", (HttpContext http, Desk d, LimitsBody b) => Ok(d.SetLimits(Me(http), b.Limits, b.Reason)));

        var content = For(Roles.Content);
        content.MapPost("/config/{kind}", async (HttpContext http, Desk d, string kind, DraftBody b) => new { version = await d.Draft(Me(http), kind, b.Body, b.Reason) });
        content.MapPost("/config/economy/simulate", (DraftBody b) => Reports.Simulate(b.Body));
        content.MapPut("/lists/{key}", (HttpContext http, Desk d, string key, Items b) => Ok(d.SetList(Me(http), key, b.List, b.Reason)));
        content.MapPost("/messages", (HttpContext http, Desk d, MessageBody b) => d.Send(Me(http), b.Message, b.Test, b.Reason));
        content.MapPost("/messages/count", async (Desk d, Desk.Audience b) => new { count = await d.CountAudience(b) });
        content.MapPost("/messages/{id:long}/stop", (HttpContext http, Desk d, long id, Why b) => Ok(d.StopMessage(Me(http), id, b.Reason)));
        content.MapPut("/ads/{place}", (HttpContext http, Desk d, string place, PlacementBody b) => Ok(d.SavePlacement(Me(http), place, b.Placement, b.Reason)));
        content.MapPost("/ads/{place}/revenue", (HttpContext http, Desk d, string place, RevenueBody b) => Ok(d.AdRevenue(Me(http), place, b.Network, b.Day, b.Rial, b.Reason)));
        content.MapPost("/events", async (HttpContext http, Desk d, EventBody b) => new { id = await d.SaveEvent(Me(http), null, b.Event, b.Reason) });
        content.MapPut("/events/{id:long}", async (HttpContext http, Desk d, long id, EventBody b) => new { id = await d.SaveEvent(Me(http), id, b.Event, b.Reason) });
        content.MapPost("/events/{id:long}/cancel", (HttpContext http, Desk d, long id, Why b) => Ok(d.CancelEvent(Me(http), id, b.Reason)));
        content.MapPost("/news", async (HttpContext http, Desk d, NewsBody b) => new { id = await d.SaveNews(Me(http), null, b.Article, b.Reason) });
        content.MapPut("/news/{id:long}", async (HttpContext http, Desk d, long id, NewsBody b) => new { id = await d.SaveNews(Me(http), id, b.Article, b.Reason) });
        content.MapPost("/experiments", (HttpContext http, Desk d, ExperimentBody b) => Ok(d.StartExperiment(Me(http), b.Experiment, b.Reason)));
        content.MapPost("/experiments/{key}/end", (HttpContext http, Desk d, string key, Why b) => Ok(d.EndExperiment(Me(http), key, b.Reason)));

        var sales = For(Roles.Sales);
        sales.MapPost("/products", (HttpContext http, Desk d, ProductBody b) => Ok(d.SaveProduct(Me(http), b.Product, b.Reason)));
        sales.MapPost("/purchases/{id:guid}/check", (HttpContext http, Desk d, Guid id) => Ok(d.Recheck(Me(http), id)));
        sales.MapPost("/purchases/{id:guid}/grant", (HttpContext http, Desk d, Guid id, Why b) => Ok(d.GrantPurchase(Me(http), id, b.Reason)));
        sales.MapPost("/purchases/{id:guid}/refund", (HttpContext http, Desk d, Guid id, Why b) => d.Refund(Me(http), id, b.Reason));
        sales.MapPost("/purchases/csv", async (HttpContext http, Desk d, Reports r, ExportBody b) =>
        {
            await d.Exported(Me(http), $"خریدهای {b.From:yyyy-MM-dd} تا {b.To:yyyy-MM-dd}", b.Reason);
            return new { csv = await r.PurchaseCsv(b.From, b.To) };
        });
    }

    private static readonly object Done = new { ok = true };
    private static async Task<object> Ok(Task work) { await work; return Done; }
    private static Me Me(HttpContext http) => (Me)http.Items[typeof(Me)]!;
    private static async Task<Me> Signed(HttpContext http, Sessions s) => await s.Current(http) ?? throw new Refused(StatusCodes.Status401Unauthorized, "SIGNED_OUT", "دوباره وارد شو.");

    /// <summary>Another website cannot add this header, so it cannot act with an admin's cookie. The answers are never kept by a cache.</summary>
    private static ValueTask<object?> OnlyFromPanel(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        if (!HttpMethods.IsGet(http.Request.Method) && http.Request.Headers["X-Panel"] != "1") throw new Refused(StatusCodes.Status403Forbidden, "NOT_FROM_PANEL", "این درخواست از پنل نیامده است.");
        return next(ctx);
    }

    private static async ValueTask<object?> Need(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next, string? permission)
    {
        var http = ctx.HttpContext;
        var me = await Signed(http, (Sessions)http.RequestServices.GetService(typeof(Sessions))!);
        if (me.Step != "done") throw new Refused(StatusCodes.Status401Unauthorized, "SIGN_IN_UNFINISHED", "ورود هنوز کامل نشده است.");
        if (permission is not null && !me.May.Contains(permission)) throw new Refused(StatusCodes.Status403Forbidden, "FORBIDDEN", "این کار در نقش تو نیست.");
        http.Items[typeof(Me)] = me;
        return await next(ctx);
    }
}
