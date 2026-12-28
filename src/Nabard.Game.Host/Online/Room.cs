using System.Diagnostics;
using Nabard.Players;

namespace Nabard.Game.Host.Online;

/// <summary>
/// One live battle at 30 ticks a second. Phones run the same battle and only follow this clock.
/// Everything the phones receive about moves is queued inside the same lock that orders the moves,
/// so all of them apply two moves of one tick in the same order.
/// </summary>
public sealed class Room
{
    private const int InputDelay = 3;                      // ticks, about 100 ms

    private readonly Peer[] _seats;
    private readonly string _mode;
    private readonly BattleConfig _config;
    private readonly Battle _battle;
    private readonly CardSet _cards;
    private readonly Func<FinishedMatch, Task> _save;
    private readonly Action<Room> _closed;
    private readonly Action<int> _late;
    private readonly ILogger _log;
    private readonly Lock _gate = new();
    private readonly List<BattleRecord.Play> _waiting = [];
    private readonly List<BattleRecord.Play> _played = [];
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly int?[] _desync;
    private readonly Dictionary<string, int>[] _used;
    private long _tick;
    private string? _endedBecause;

    private bool Coop => _mode == "coop";
    private bool Four => _mode == "four";

    public Room(string mode, Peer[] seats, Func<FinishedMatch, Task> save, Action<Room> closed, Action<int> late, ILogger log)
    {
        (_mode, _seats, _save, _closed, _late, _log) = (mode, seats, save, closed, late, log);
        _desync = new int?[seats.Length];
        _used = [.. seats.Select(_ => new Dictionary<string, int>())];
        for (var i = 0; i < seats.Length; i++)
        {
            (seats[i].Side, seats[i].Slot) = mode switch { "coop" => (0, i), "four" => (i / 2, i % 2), _ => (i, 0) };
            seats[i].Room = this;
        }
        // The published cards only when every phone here has them; otherwise the table inside every APK.
        _cards = seats.All(p => p.LiveCards.Version == seats[0].LiveCards.Version) ? seats[0].LiveCards : CardSet.BuiltIn;
        _config = Setup();
        _battle = new Battle(_cards.Cards, _config);
    }

    private BattleConfig Setup()
    {
        var p = _seats;
        var c = new BattleConfig { deck0 = [.. p[0].Deck], deck1 = [.. p[1].Deck], level0 = p[0].Level, level1 = p[1].Level, seed = Random.Shared.Next(), pvp = true };
        if (Coop)
        {
            var level = Math.Max(p[0].Level, p[1].Level);
            (c.two, c.hmate0, c.ai1) = (true, true, true);
            (c.mate0, c.deck1, c.mate1) = ([.. p[1].Deck], ComputerDeck(), ComputerDeck());
            (c.level0, c.level1) = (level, Math.Max(1, level - 2));     // two computers pressing together are hard enough
        }
        else if (Four)
        {
            (c.two, c.hmate0, c.hmate1) = (true, true, true);
            (c.mate0, c.deck1, c.mate1) = ([.. p[1].Deck], [.. p[2].Deck], [.. p[3].Deck]);
            (c.level0, c.level1) = (Math.Max(p[0].Level, p[1].Level), Math.Max(p[2].Level, p[3].Level));
        }
        return c;
    }

    private static List<string> ComputerDeck()
    {
        var all = BattleCore.Cards.ToArray();
        for (var i = 0; i < 300; i++)
        {
            Random.Shared.Shuffle(all);
            var deck = all[..8];
            if (deck.Average(c => c.cost) is >= 3 and <= 4.4 && deck.Count(c => c.IsTroop) >= 5) return [.. deck.Select(c => c.id)];
        }
        return [.. BattleCore.Cards.Where(c => c.IsTroop).Take(8).Select(c => c.id)];
    }

    public void Start()
    {
        var c = _config;
        foreach (var p in _seats)
        {
            string Name(int i) => _seats[i].Name;
            var foe = (1 - p.Side) * 2;
            p.Send(new
            {
                t = "match", side = p.Side, c.seed, c.deck0, c.deck1, c.level0, c.level1,
                opp = Coop ? "دو حریف هوشمند" : Four ? $"{Name(foe)} و {Name(foe + 1)}" : Name(1 - p.Side),
                delay = InputDelay, two = Coop || Four, slot = p.Slot, ai1 = Coop, hm1 = Four, c.mate0, c.mate1,
                mate = Coop ? Name(1 - p.Slot) : Four ? Name(p.Side * 2 + 1 - p.Slot) : "",
                core = _cards.Core, cards = _cards.Version
            });
        }
        _ = Task.Run(Loop);
    }

    public void Play(Peer p, int idx, float x, float y)
    {
        if (idx is not (>= 0 and <= 3 or >= 10 and <= 12) || !(x is >= 0 and <= Battle.W) || !(y is >= 0 and <= Battle.H)) return;
        lock (_gate)
        {
            if (_endedBecause is not null || _waiting.Count >= 64) return;
            var move = new BattleRecord.Play { at = (int)_tick + InputDelay, side = p.Side, slot = p.Slot, idx = idx, x = x, y = y };
            _waiting.Add(move);
            Broadcast(new { t = "play", move.at, move.side, move.slot, move.idx, move.x, move.y });
        }
    }

    public void Emote(Peer from, int i)
    {
        if (i is < 0 or > 40) return;
        foreach (var p in _seats) if (p != from) p.Send(new { t = "emote", idx = i });
    }

    /// <summary>A phone says its battlefield differs from ours. The result stays ours; the panel shows the match.</summary>
    public void Differs(Peer p, int tick)
    {
        var seat = Array.IndexOf(_seats, p);
        lock (_gate)
        {
            if (seat < 0 || tick < 1 || tick > _tick || _desync[seat] is not null) return;
            _desync[seat] = tick;
        }
        _log.LogWarning("Player {Player} parted ways at tick {Tick}, seed {Seed}, mode {Mode}", p.Player?.Id, tick, _config.seed, _mode);
    }

    /// <summary>The other side wins at once: a player gave up or the connection was lost.</summary>
    public void GiveUp(Peer p, string reason) => End(reason, 1 - p.Side);

    /// <summary>Nobody wins or loses: the server is going down.</summary>
    public void Cancel() => End("shutdown", -1);

    private void End(string reason, int winner)
    {
        lock (_gate)
        {
            if (_endedBecause is not null || _battle.over) return;
            _battle.over = true;
            _battle.winner = winner;
            _endedBecause = reason;
        }
    }

    private void Broadcast(object message) { foreach (var p in _seats) p.Send(message); }

    private async Task Loop()
    {
        var clock = Stopwatch.StartNew();
        var sent = -1L;
        try
        {
            while (true)
            {
                var target = clock.ElapsedMilliseconds * 30 / 1000;
                if (target - _tick > 2) _late((int)((target - _tick) * 1000 / 30));
                lock (_gate)
                {
                    for (var n = 0; n < 10 && _tick < target && !_battle.over; n++) Step();
                    if (_tick != sent) Broadcast(new { t = "tk", n = sent = _tick });
                    if (_battle.over) break;
                }
                await Task.Delay(8);
            }
        }
        catch (Exception e)
        {
            _log.LogError(e, "Battle stopped by an error, seed {Seed}, tick {Tick}", _config.seed, _tick);
            lock (_gate) { _battle.over = true; _battle.winner = -1; _endedBecause = "error"; }     // our fault: nobody loses trophies
        }
        await Finish();
    }

    private void Step()
    {
        for (var i = 0; i < _waiting.Count;)
        {
            if (_waiting[i].at > _tick) { i++; continue; }
            var m = _waiting[i];
            _waiting.RemoveAt(i);
            var hand = m.slot == 1 && _battle.mates[m.side] is { } mate ? mate.hand : _battle.teams[m.side].hand;
            var card = m.idx < 4 ? hand[m.idx] : null;
            if (!_battle.PlayAs(m.side, m.slot, m.idx, m.x, m.y)) continue;
            m.at = (int)_tick;
            _played.Add(m);
            var seat = Array.FindIndex(_seats, p => p.Side == m.side && p.Slot == m.slot);
            if (card is not null && seat >= 0) _used[seat][card] = _used[seat].GetValueOrDefault(card) + 1;
        }
        _battle.Tick(Battle.DT);
        _battle.fx.Clear();
        _tick++;
        if (!_battle.over && _tick % 90 == 0) Broadcast(new { t = "hash", tick = _tick, h = BattleCore.Hash(_battle).ToString() });
    }

    private async Task Finish()
    {
        var reason = _endedBecause ??= "normal";
        var hash = BattleCore.Hash(_battle);
        var winner = _battle.winner is 0 or 1 ? _battle.winner : -1;
        var match = new FinishedMatch(Guid.CreateVersion7(), _mode, _config.seed,
            new { _config.deck0, _config.deck1, _config.mate0, _config.mate1, _config.level0, _config.level1 }, _played,
            winner, _battle.crowns, (int)_tick, reason, hash, _startedAt,
            [.. _seats.Select((p, i) => (p, i)).Where(s => s.p.Player is not null).Select(s => new MatchSeat(s.p.Player!.Id, s.p.Side, s.p.Slot, _desync[s.i], _used[s.i], s.p.Device, s.p.Version))], _cards.Core);
        // Saved before the phones hear of it: whoever asks for their trophies next sees the new number.
        try { await _save(match); }
        catch (Exception e) { _log.LogError(e, "Match {Id} was not saved", match.Id); }

        Broadcast(new { t = "end", winner, crowns = _battle.crowns, time = _battle.time, reason, hash = hash.ToString() });
        foreach (var p in _seats) if (p.Room == this) p.Room = null;
        _closed(this);
    }
}
