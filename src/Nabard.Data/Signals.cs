using Npgsql;

namespace Nabard.Data;

/// <summary>Short notes from the admin host to the game host, carried by PostgreSQL itself. Sent only if the transaction is kept.</summary>
public static class Signals
{
    public const string LiveChanged = "live";
    public const string NewMail = "mail";
    public static string SignedOut(string player) => "out:" + player;
    public static string Player(string id) => "player:" + id;
    public static string OutOfClan(string player) => "alone:" + player;
    public static string Clan(string id) => "clan:" + id;

    public static Task Tell(this NpgsqlConnection c, string note) => c.Run("select pg_notify('game', $1)", note);

    /// <summary>Calls back for every note until stopped, and with null after each (re)connection, because notes may have been missed.</summary>
    public static async Task Listen(NpgsqlDataSource db, Func<string?, Task> heard, Action<Exception> lost, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var c = await db.OpenConnectionAsync(stop);
                var notes = new Queue<string>();
                c.Notification += (_, e) => notes.Enqueue(e.Payload);
                await c.Run("listen game");
                await heard(null);
                while (true)
                {
                    await c.WaitAsync(stop);
                    while (notes.TryDequeue(out var note)) await heard(note);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                lost(e);
                try { await Task.Delay(3000, stop); } catch (OperationCanceledException) { return; }
            }
        }
    }
}
