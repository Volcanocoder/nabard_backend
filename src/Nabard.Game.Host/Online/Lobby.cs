using System.Collections.Concurrent;
using System.Security.Cryptography;
using Nabard.Players;

namespace Nabard.Game.Host.Online;

/// <summary>Who is online, who waits for an opponent, and which rooms are open.</summary>
public sealed class Lobby(MatchStore matches, Neighbours neighbours, Microsoft.Extensions.Options.IOptions<OnlineOptions> options, ILogger<Lobby> log) : IHostedLifecycleService
{
    private sealed record Table(string Mode, int Seats, List<Peer> Peers);

    private readonly ConcurrentDictionary<string, Peer> _online = new();
    private readonly ConcurrentDictionary<Room, byte> _rooms = new();
    private readonly Dictionary<string, Table> _tables = [];
    private readonly Lock _gate = new();
    private readonly List<(Peer Peer, long Since)> _waiting = [];
    private Timer? _timer;
    private readonly Dictionary<string, (Peer Host, string Guest, long Until, long Since)> _tickets = [];
    /// <summary>This server is stopping: open battles end, new ones start elsewhere.</summary>
    public bool Draining { get; private set; }
    /// <summary>Longest delay of a battle clock in the last five minutes, in milliseconds.</summary>
    public int SlowestTick => _late.Max;
    private readonly Recent _late = new(5);
    private void Late(int ms) => _late.Put(ms, add: false);

    public int Online => _online.Count;
    public int Battles => _rooms.Count;

    public Peer? Find(string player) => _online.GetValueOrDefault(player);
    public void Tell(object message) { foreach (var p in _online.Values) p.Send(message); }
    public void Enter(Peer p) => _online[p.Player!.Id] = p;

    public void Leave(Peer p)
    {
        // Only this connection: the player may already be back on a new one.
        if (p.Player is { } me) _online.TryRemove(KeyValuePair.Create(me.Id, p));
        lock (_gate) StopWaiting(p);
        p.Room?.GiveUp(p, "disconnect");
    }

    /// <summary>The nearest opponent by trophies. Every second of waiting makes a wider difference acceptable, so nobody waits for ever.</summary>
    public void FindOpponent(Peer p)
    {
        lock (_gate)
        {
            StopWaiting(p);
            if (SentAway(p)) return;
            _waiting.Add((p, Environment.TickCount64));
            if (!Pair(p, Environment.TickCount64)) p.Send(new { t = "wait" });
        }
    }

    private bool SentAway(Peer p)
    {
        if (!Draining) return false;
        if (p.Moves && neighbours.Other is { } node) p.Send(new { t = "move", node, ticket = "" }); else p.Refuse("سرور در حال به‌روزرسانی است. یک دقیقه‌ی دیگر دوباره تلاش کن");
        return true;
    }

    // ---- phones that wait on another server

    /// <summary>Once a second. One slow answer of the database only makes the shared queue slower, never the battles.</summary>
    private async Task ShareQueue(CancellationToken stop)
    {
        var shared = false;
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(1000, stop); } catch (OperationCanceledException) { return; }
            if (neighbours.Alone && !shared) continue;
            List<Neighbours.Waiting> mine;
            var now = Environment.TickCount64;
            lock (_gate)
            {
                foreach (var (ticket, t) in _tickets.Where(t => t.Value.Until < now).ToArray())       // the guest never came
                {
                    _tickets.Remove(ticket);
                    if (t.Host.Open && t.Host.Room is null) _waiting.Add((t.Host, t.Since));
                }
                mine = [.. _waiting.Where(w => w.Peer.Open && w.Peer.Moves).Select(w => new Neighbours.Waiting(w.Peer.Player!.Id, neighbours.Me, w.Peer.Player.Trophies, w.Peer.LiveCards.Version, DateTime.UtcNow.AddMilliseconds(w.Since - now)))];
            }
            try { await neighbours.Share(mine); shared = !neighbours.Alone; } catch (Exception e) { log.LogWarning("Queue not shared: {Why}", e.Message); }
        }
    }

    /// <summary>Two phones on different servers were chosen for each other.</summary>
    public void Meet(string ticket, string host, string stays, string comes)
    {
        lock (_gate)
        {
            var i = _waiting.FindIndex(w => w.Peer.Player!.Id == (host == neighbours.Me ? stays : comes));
            if (i < 0) return;                                  // gone or already in a battle: the other one waits again after its time
            var (peer, since) = _waiting[i];
            if (host == neighbours.Me) _tickets[ticket] = (peer, comes, Environment.TickCount64 + 8000, since);
            else if (peer.Moves) peer.Send(new { t = "move", node = host, ticket });
            else return;
            _waiting.RemoveAt(i);
        }
    }

    /// <summary>The phone came from another server. False: its opponent is gone, so it waits here like anyone.</summary>
    public bool Arrive(Peer p, string ticket)
    {
        lock (_gate)
        {
            if (!_tickets.TryGetValue(ticket, out var t) || t.Guest != p.Player!.Id) return false;
            _tickets.Remove(ticket);
            if (!t.Host.Open || t.Host.Room is not null) return false;
            StopWaiting(p);
            Open("ranked", t.Host, p);
            return true;
        }
    }

    public static int Reach(long waitedMs) => waitedMs > 20_000 ? int.MaxValue : (int)(200 + waitedMs / 1000 * 60);

    private bool Pair(Peer p, long time)
    {
        var mine = _waiting.Find(w => w.Peer == p);
        var best = _waiting.Where(w => w.Peer.Open && w.Peer.Player!.Id != p.Player!.Id)
            .Select(w => (w.Peer, Far: Math.Abs(w.Peer.Player!.Trophies - p.Player!.Trophies), May: Reach(time - Math.Min(w.Since, mine.Since)), Since: w.Since))
            .Where(w => w.Far <= w.May).OrderBy(w => w.Peer.LiveCards.Version == p.LiveCards.Version ? 0 : 1).ThenBy(w => w.Far).ThenBy(w => w.Since).FirstOrDefault().Peer;
        if (best is null) return false;
        _waiting.RemoveAll(w => w.Peer == p || w.Peer == best);
        Open("ranked", best, p);
        return true;
    }

    private void PairAll()
    {
        lock (_gate)
        {
            _waiting.RemoveAll(w => !w.Peer.Open);
            foreach (var w in _waiting.ToArray()) if (_waiting.Any(x => x.Peer == w.Peer)) Pair(w.Peer, Environment.TickCount64);
        }
    }

    public async Task CreateTable(Peer p, string mode)
    {
        lock (_gate) if (SentAway(p)) return;
        string code;
        while (true)
        {
            code = RandomNumberGenerator.GetInt32(1000, 10000).ToString();
            lock (_gate) if (_tables.ContainsKey(code)) continue;
            if (await neighbours.Claim(code)) break;
        }
        lock (_gate)
        {
            StopWaiting(p);
            var table = _tables[code] = new Table(mode, mode == "four" ? 4 : 2, [p]);
            p.Send(new { t = "room", code, need = table.Seats - 1 });
        }
    }

    public async Task JoinTable(Peer p, string code)
    {
        code = code.Trim();
        bool here;
        lock (_gate) here = _tables.ContainsKey(code);
        if (!here && p.Moves && await neighbours.WhereIs(code) is { } node) { p.Send(new { t = "move", node, ticket = "" }); return; }
        lock (_gate)
        {
            _tables.TryGetValue(code, out var table);
            table?.Peers.RemoveAll(x => !x.Open);
            if (table is null || table.Peers.Count == 0 || table.Peers.Any(x => x.Player!.Id == p.Player!.Id))
            {
                p.Refuse("اتاقی با این کد پیدا نشد");
                return;
            }
            StopWaiting(p);
            table.Peers.Add(p);
            if (table.Peers.Count < table.Seats)
            {
                foreach (var x in table.Peers) x.Send(new { t = "room", code, need = table.Seats - table.Peers.Count });
                return;
            }
            _tables.Remove(code);
            _ = neighbours.Free(code);
            Open(table.Mode, [.. table.Peers]);
        }
    }

    private void Open(string mode, params Peer[] seats)
    {
        var room = new Room(mode, seats, Save, r => _rooms.TryRemove(r, out _), Late, log);
        _rooms[room] = 0;
        room.Start();
    }

    /// <summary>When the database is away for a moment the result is kept here and tried again; saving twice is harmless.</summary>
    private async Task Save(FinishedMatch m)
    {
        try { await matches.Save(m); }
        catch (Exception e)
        {
            log.LogWarning(e, "Match {Id} will be saved later", m.Id);
            _ = Task.Run(async () =>
            {
                for (var wait = 1; wait <= 256; wait *= 2)
                {
                    await Task.Delay(TimeSpan.FromSeconds(wait));
                    try { await matches.Save(m); return; }
                    catch (Exception again) { log.LogWarning("Match {Id} still not saved: {Why}", m.Id, again.Message); }
                }
                log.LogError("Match {Id} is lost: {Match}", m.Id, System.Text.Json.JsonSerializer.Serialize(m));
            });
        }
    }

    private void StopWaiting(Peer p)
    {
        _waiting.RemoveAll(w => w.Peer == p);
        foreach (var (ticket, t) in _tickets.ToArray()) if (t.Host == p) _tickets.Remove(ticket);
        foreach (var (code, table) in _tables.ToArray())
        {
            table.Peers.Remove(p);
            if (table.Peers.Count == 0) { _tables.Remove(code); _ = neighbours.Free(code); }
        }
    }

    private readonly CancellationTokenSource _closing = new();
    /// <summary>Connections end when this fires: after the last battle has been closed properly.</summary>
    public CancellationToken Closing => _closing.Token;

    /// <summary>
    /// A restart is not the players' fault: open battles end without a winner and are saved.
    /// This runs before the web server stops, while the phones can still be told.
    /// </summary>
    public async Task StoppingAsync(CancellationToken stop)
    {
        lock (_gate)
        {
            Draining = true;
            foreach (var w in _waiting.ToArray()) SentAway(w.Peer);
            _waiting.Clear();
        }
        for (var i = 0; i < options.Value.DrainSeconds && !_rooms.IsEmpty && !stop.IsCancellationRequested; i++)
        {
            if (i % 15 == 0) log.LogInformation("Stopping: {Count} battles still run", _rooms.Count);
            await Task.Delay(1000, CancellationToken.None);
        }
        if (_timer is not null) await _timer.DisposeAsync();
        foreach (var room in _rooms.Keys) room.Cancel();
        for (var i = 0; i < 50 && !_rooms.IsEmpty && !stop.IsCancellationRequested; i++) await Task.Delay(100, CancellationToken.None);
        await Task.Delay(300, CancellationToken.None);        // the last messages leave the queues
        await _closing.CancelAsync();
    }

    public Task StartingAsync(CancellationToken stop) => Task.CompletedTask;
    public Task StartAsync(CancellationToken stop) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken stop) { _timer = new Timer(_ => PairAll(), null, 1000, 1000); _ = ShareQueue(_closing.Token); return Task.CompletedTask; }
    public Task StopAsync(CancellationToken stop) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken stop) => Task.CompletedTask;
}
