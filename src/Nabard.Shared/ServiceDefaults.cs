using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nabard.Shared;

/// <summary>What the game host and the admin host share: JSON, errors, rate limit, headers, health.</summary>
public static class ServiceDefaults
{
    public static WebApplicationBuilder AddServiceDefaults(this WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrelLimits();
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.Arabic, UnicodeRanges.GeneralPunctuation);
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase));
        });

        // Without this, a malformed query answers with an empty 400 instead of our error shape.
        builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);

        // Behind Caddy every request comes from the proxy's address. The real one is taken from
        // X-Forwarded-For only when the proxy is inside this trusted network, so players cannot fake it.
        var trusted = builder.Configuration["TrustedProxyNetwork"];
        builder.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = string.IsNullOrEmpty(trusted)
                ? ForwardedHeaders.None
                : ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.KnownProxies.Clear();
            o.KnownIPNetworks.Clear();
            if (!string.IsNullOrEmpty(trusted)) o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(trusted));
        });

        var perMinute = builder.Configuration.GetValue("RateLimit:PerMinute", 120);
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (ctx, ct) => await ctx.HttpContext.Response.WriteAsJsonAsync(
                new ApiErrorResponse(new ApiError("RATE_LIMITED", "درخواست‌ها زیاد است. کمی بعد دوباره تلاش کن.")), ct);
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1) }));
        });
        builder.Services.AddSingleton(TimeProvider.System);
        return builder;
    }

    public static WebApplication UseServiceDefaults(this WebApplication app, string service)
    {
        app.UseForwardedHeaders();
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            SuppressDiagnosticsCallback = c => c.Exception is BadHttpRequestException,
            ExceptionHandler = async ctx =>
            {
                var error = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
                // A malformed query or body is the caller's mistake, not a server fault.
                if (error is BadHttpRequestException bad)
                {
                    ctx.Response.StatusCode = bad.StatusCode;
                    await ctx.Response.WriteAsJsonAsync(new ApiErrorResponse(new ApiError("BAD_REQUEST", "ورودی درخواست درست نیست.")));
                    return;
                }
                ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await ctx.Response.WriteAsJsonAsync(new ApiErrorResponse(new ApiError("SERVER_ERROR", "خطای سرور. دوباره تلاش کن.")));
            }
        });
        app.Use(async (ctx, next) =>
        {
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.Headers.XFrameOptions = "DENY";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            await next();
        });
        app.UseRateLimiter();

        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";
        app.MapGet("/health", (TimeProvider clock) => new { status = "ok", service, version, time = clock.GetUtcNow() })
            .DisableRateLimiting();
        app.MapFallback(() => Results.Json(
            new ApiErrorResponse(new ApiError("NOT_FOUND", "این مسیر وجود ندارد.")), statusCode: StatusCodes.Status404NotFound));
        return app;
    }

    private static void ConfigureKestrelLimits(this ConfigureWebHostBuilder web) =>
        web.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 256 * 1024;
        });
}
