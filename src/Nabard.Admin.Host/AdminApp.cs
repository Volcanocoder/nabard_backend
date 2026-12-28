using Microsoft.AspNetCore.DataProtection;
using Nabard.Data;
using Nabard.Economy;
using Nabard.LiveConfig;
using Nabard.Services;
using Nabard.Shared;
using Npgsql;

namespace Nabard.Admin.Host;

public static class AdminApp
{
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configure?.Invoke(builder); // before the defaults, which read their settings once
        builder.AddServiceDefaults();

        // Without a database only /health works.
        var database = builder.Configuration.GetConnectionString("Game");
        var ready = !string.IsNullOrEmpty(database);
        if (ready)
        {
            builder.Services.AddSingleton(_ => Db.Open(database!));
            builder.Services.AddSingleton<Sessions>().AddSingleton<Desk>().AddSingleton<Reports>().AddSingleton<LiveState>().AddSingleton<EconomyState>().AddSingleton<Bank>().AddServices(builder.Configuration);
            builder.Services.AddHostedService<Watch>();
            // Encrypts the secrets of the code apps. Losing these keys only means setting up the code apps again.
            var keys = builder.Services.AddDataProtection().SetApplicationName("nabard-admin");
            if (builder.Configuration["KeyFolder"] is { Length: > 0 } folder) keys.PersistKeysToFileSystem(new DirectoryInfo(folder));
        }

        var app = builder.Build();
        app.UseServiceDefaults("admin");
        if (ready)
        {
            Migrator.Run(app.Services.GetRequiredService<NpgsqlDataSource>()).GetAwaiter().GetResult();
            app.MapAdmin();
        }
        return app;
    }
}
