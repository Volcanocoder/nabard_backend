using Nabard.Data;
using Nabard.Economy;
using Nabard.Game.Host.Online;
using Nabard.LiveConfig;
using Nabard.Players;
using Nabard.Services;
using Nabard.Shared;
using Npgsql;

namespace Nabard.Game.Host;

public static class GameApp
{
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configure?.Invoke(builder); // before the defaults, which read their settings once
        builder.AddServiceDefaults();
        builder.Services.Configure<AppOptions>(builder.Configuration.GetSection("App")).AddSingleton<LiveState>();

        // Without a database only /health and /v1/app/status work.
        var database = builder.Configuration.GetConnectionString("Game");
        var online = !string.IsNullOrEmpty(database);
        if (online)
        {
            builder.Services.AddSingleton(_ => Db.Open(database!));
            builder.Services.Configure<OnlineOptions>(builder.Configuration.GetSection("Online"));
            builder.Services.AddSingleton<EconomyState>().AddSingleton<Bank>().AddSingleton<IMatchRules>(s => s.GetRequiredService<Bank>()).AddSingleton<Solo>().AddServices(builder.Configuration);
            builder.Services.AddSingleton<PlayerStore>().AddSingleton<ClanStore>().AddSingleton<MatchStore>().AddSingleton<GameSocket>().AddSingleton<Neighbours>().AddSingleton<Lobby>();
            builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30 + builder.Configuration.GetValue("Online:DrainSeconds", 0)));
            builder.Logging.AddProvider(new ErrorCount());
            builder.Services.AddHostedService(s => s.GetRequiredService<Lobby>()).AddHostedService<AdminLink>().AddHostedService<Clockwork>();
        }

        var app = builder.Build();
        app.UseServiceDefaults("game");
        app.MapAppStatus();
        if (online)
        {
            Migrator.Run(app.Services.GetRequiredService<NpgsqlDataSource>()).GetAwaiter().GetResult();
            app.Services.GetRequiredService<LiveState>().Load(app.Services.GetRequiredService<NpgsqlDataSource>()).GetAwaiter().GetResult();
            app.Services.GetRequiredService<EconomyState>().Load(app.Services.GetRequiredService<NpgsqlDataSource>()).GetAwaiter().GetResult();
            app.MapEconomy();
            app.MapServices();
            app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15), KeepAliveTimeout = TimeSpan.FromSeconds(20) });
            app.Map("/ws/{node?}", (HttpContext http, GameSocket socket) => socket.Handle(http));
            // The proxy asks this before it sends anyone here.
            app.MapGet("/ready", (Lobby lobby) => lobby.Draining ? Results.StatusCode(503) : Results.Ok(new { status = "ok" })).DisableRateLimiting();
        }
        return app;
    }
}
