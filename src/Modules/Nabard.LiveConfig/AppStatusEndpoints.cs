using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Nabard.Shared;

namespace Nabard.LiveConfig;

/// <summary>The "App" section of appsettings: the starting values, copied into PostgreSQL on the first start.</summary>
public sealed class AppOptions
{
    public MaintenanceOptions Maintenance { get; set; } = new();
    public FeatureOptions Features { get; set; } = new();
    /// <summary>Codes of the team's own players: they enter during maintenance, see test ads and get test messages.</summary>
    public List<string> Team { get; set; } = [];
    /// <summary>Words that no name and no message may hold.</summary>
    public List<string> Words { get; set; } = [];
    /// <summary>Cards that nobody can bring into a battle for now, because something is wrong with them.</summary>
    public List<string> ClosedCards { get; set; } = [];
    /// <summary>Ready answers for support.</summary>
    public List<string> Replies { get; set; } = [];
    public Dictionary<string, StoreRelease> Stores { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class MaintenanceOptions
{
    public bool Active { get; set; }
    public string? Message { get; set; }
}

public sealed record MaintenanceInfo(bool Active, string? Message);
public sealed record UpdateInfo(UpdateStatus Status, int LatestVersionCode, string? StoreUrl, string? Notes);
public sealed record AppStatus(MaintenanceInfo Maintenance, UpdateInfo Update, DateTimeOffset ServerTime);

public static class AppStatusEndpoints
{
    /// <summary>The first call the game makes when it opens.</summary>
    public static void MapAppStatus(this IEndpointRouteBuilder routes) =>
        routes.MapGet("/v1/app/status", (string? store, int? versionCode, LiveState live, TimeProvider clock) =>
        {
            var app = live.Current;
            if (versionCode is null or < 1)
                return Fail("INVALID_VERSION", "شماره‌ی نسخه درست نیست.");
            if (store is null || !app.Stores.TryGetValue(store, out var release))
                return Fail("UNKNOWN_STORE", "فروشگاه شناخته نشد.");

            var now = clock.GetUtcNow();
            return Results.Ok(new AppStatus(
                new MaintenanceInfo(app.Maintenance.Active, app.Maintenance.Active ? app.Maintenance.Message : null),
                new UpdateInfo(UpdatePolicy.Decide(versionCode.Value, release, now), release.LatestVersionCode, release.StoreUrl, release.Notes),
                now));
        });

    private static IResult Fail(string code, string message) =>
        Results.Json(new ApiErrorResponse(new ApiError(code, message)), statusCode: StatusCodes.Status400BadRequest);
}
