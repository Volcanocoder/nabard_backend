using Nabard.Data;
using Nabard.Economy;
using Nabard.LiveConfig;
using Nabard.Players;
using Npgsql;

namespace Nabard.Game.Host.Online;

/// <summary>Carries out what admins decide while players are online, and tells the panel how busy this host is.</summary>
public sealed class AdminLink(NpgsqlDataSource db, LiveState live, EconomyState economy, Lobby lobby, Neighbours neighbours, PlayerStore players, GameSocket socket, ILogger<AdminLink> log) : BackgroundService
{
    private readonly string _host = neighbours.Me == "" ? Environment.MachineName : neighbours.Me;

    protected override Task ExecuteAsync(CancellationToken stop) => Task.WhenAll(
        Signals.Listen(db, Hear, e => log.LogWarning("Lost the line to PostgreSQL: {Why}", e.Message), stop), Report(stop));

    private async Task Hear(string? note)
    {
        try
        {
            if (note?.StartsWith("from:") == true)
            {
                var cut = note.IndexOf('|');
                if (note[5..cut] == neighbours.Me) return;
                note = note[(cut + 1)..];
                if (note.StartsWith("gift:")) { if (lobby.Find(note[5..]) is { } friend) await socket.HandOverGifts(friend); return; }
                if (note.StartsWith("say:"))
                {
                    var at = note.IndexOf(':', 4);
                    using var said = System.Text.Json.JsonDocument.Parse(note[(at + 1)..]);
                    await socket.ToClanHere(note[4..at], said.RootElement);
                    return;
                }
            }
            if (note is null or Signals.LiveChanged) { await live.Load(db); await economy.Load(db); }
            else if (note == Signals.NewMail) lobby.Tell(new { t = "inbox" });
            else if (note.StartsWith("meet:")) { var p = note.Split(':'); lobby.Meet(p[1], p[2], p[3], p[4]); }
            else if (note.StartsWith("out:")) lobby.Find(note[4..])?.HangUp();
            else if (note.StartsWith("clan:")) await socket.ShowClanHere(note[5..]);
            else if (note.StartsWith("alone:")) lobby.Find(note[6..])?.Send(new { t = "clan", clan = (object?)null });
            else if (note.StartsWith("player:") && lobby.Find(note[7..]) is { } peer && await players.Find(note[7..]) is { } now && now.SuspendedUntil > DateTime.UtcNow)
            {
                peer.Refuse("حساب تو فعلاً بسته است. با پشتیبانی تماس بگیر");
                peer.HangUp();
            }
        }
        catch (Exception e) { log.LogError(e, "Could not carry out '{Note}'", note); }
    }

    private async Task Report(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        do
        {
            try
            {
                await using var c = await db.OpenConnectionAsync(stop);
                await c.Run("""
                    insert into server_status (host, online, battles, core, node, slow_ms, errors) values ($1, $2, $3, $4, $5, $6, $7)
                    on conflict (host) do update set online = excluded.online, battles = excluded.battles, core = excluded.core, node = excluded.node, slow_ms = excluded.slow_ms, errors = excluded.errors, at = now()
                    """, _host, lobby.Online, lobby.Battles, BattleCore.Version, lobby.Draining ? "" : neighbours.Me, lobby.SlowestTick, ErrorCount.LastHour.Sum);
                await neighbours.Look(c);
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Status not written: {Why}", e.Message); }
            catch (OperationCanceledException) { return; }
        } while (await Next(timer, stop));
    }

    private static async Task<bool> Next(PeriodicTimer timer, CancellationToken stop)
    {
        try { return await timer.WaitForNextTickAsync(stop); } catch (OperationCanceledException) { return false; }
    }
}
