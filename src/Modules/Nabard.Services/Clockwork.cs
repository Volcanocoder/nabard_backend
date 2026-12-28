using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nabard.Data;
using Npgsql;

namespace Nabard.Services;

/// <summary>Work that nobody waits for: messages whose time has come, receipts to ask about again, old rows to drop. Runs in the game host.</summary>
public sealed class Clockwork(NpgsqlDataSource db, Mail mail, Sales sales, ILogger<Clockwork> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var swept = DateTime.MinValue;
        while (!stop.IsCancellationRequested)
        {
            await Try("messages", async () => await mail.SendDue());
            await Try("receipts", sales.Round);
            if (swept < DateTime.UtcNow.AddHours(-6))
            {
                await Try("sweep", Sweep);
                swept = DateTime.UtcNow;
            }
            try { await Task.Delay(TimeSpan.FromSeconds(10), stop); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task Try(string name, Func<Task> work)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string? problem = null;
        try { await work(); } catch (Exception e) { problem = e.GetType().Name + ": " + e.Message; log.LogError(e, "Background work '{Name}' failed; it runs again soon", name); }
        try
        {
            await using var c = await db.OpenConnectionAsync();
            await c.Run("""
                insert into jobs (name, last_ok, last_failed, problem, took_ms) values ($1, case when $2::text is null then now() end, case when $2::text is not null then now() end, $2, $3)
                on conflict (name) do update set last_ok = coalesce(excluded.last_ok, jobs.last_ok), last_failed = coalesce(excluded.last_failed, jobs.last_failed), problem = coalesce(excluded.problem, jobs.problem), took_ms = excluded.took_ms
                """, name, problem is { Length: > 300 } ? problem[..300] : problem, (int)clock.ElapsedMilliseconds);
        }
        catch (NpgsqlException e) { log.LogWarning("State of '{Name}' not written: {Why}", name, e.Message); }
    }

    private async Task Sweep()
    {
        await using var c = await db.OpenConnectionAsync();
        await c.Run("delete from player_requests where key like 'http:%' and at < now() - interval '30 days'");
        await c.Run("delete from solo_battles where created_at < now() - interval '30 days'");
        await c.Run("delete from clan_messages where sent_at < now() - interval '90 days'");
        await c.Run("delete from messages where status = 'sent' and expires_at < now() - interval '180 days'");
        await c.Run("delete from server_status where at < now() - interval '7 days'");
        await c.Run("delete from alerts where ended_at < now() - interval '90 days'");
        await c.Run("delete from open_rooms where at < now() - interval '2 hours'");
    }
}
