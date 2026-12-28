#nullable enable
namespace Nabard;

/// <summary>Everything needed to play one battle again and check every step of it. Fields, not properties: Unity's JsonUtility reads the same file.</summary>
[Serializable]
public sealed class BattleRecord
{
    [Serializable] public sealed class Play { public int at, side, slot, idx; public float x, y; }

    public string mode = "pvp";
    public int seed, level0 = 1, level1 = 1;
    public List<string> deck0 = [], deck1 = [], mate0 = [], mate1 = [];
    public List<Play> plays = [];
    public List<string> hashes = [];   // one every Step ticks, then the last one
    public int ticks, winner;

    public const int Step = 300;

    public BattleConfig Config() => new()
    {
        deck0 = [.. deck0], deck1 = [.. deck1], level0 = level0, level1 = level1, seed = seed, pvp = true,
        two = mode is "coop" or "four", hmate0 = mode is "coop" or "four", hmate1 = mode == "four", ai1 = mode == "coop",
        mate0 = mate0.Count > 0 ? [.. mate0] : null, mate1 = mate1.Count > 0 ? [.. mate1] : null
    };

    /// <summary>Plays the battle from the start. Fills nothing in; returns what this machine computed.</summary>
    public (List<string> Hashes, int Ticks, int Winner) Replay()
    {
        var b = new Battle(BattleCore.Cards, Config());
        var seen = new List<string>();
        var next = 0;
        var t = 0;
        for (; t < 12000 && !b.over; t++)
        {
            while (next < plays.Count && plays[next].at <= t) { var p = plays[next++]; b.PlayAs(p.side, p.slot, p.idx, p.x, p.y); }
            b.Tick(Battle.DT);
            b.fx.Clear();
            if (t % Step == 0) seen.Add(BattleCore.Hash(b).ToString());
        }
        seen.Add(BattleCore.Hash(b).ToString());
        return (seen, t, b.winner);
    }

    /// <summary>The state after exactly this many ticks, for a battle that may have been cut short.</summary>
    public long HashAfter(int count, CardSet? cards = null)
    {
        var b = new Battle((cards ?? CardSet.BuiltIn).Cards, Config());
        for (int t = 0, next = 0; t < count; t++)
        {
            while (next < plays.Count && plays[next].at <= t) { var p = plays[next++]; b.PlayAs(p.side, p.slot, p.idx, p.x, p.y); }
            b.Tick(Battle.DT);
            b.fx.Clear();
        }
        return BattleCore.Hash(b);
    }

    /// <summary>Invents a battle: random decks, a random way to play, and the hashes this machine gets.</summary>
    public static BattleRecord Invent(int number)
    {
        var r = new Random(number * 7919 + 13);
        List<string> Deck() => BattleCore.Cards.Select(c => c.id).OrderBy(_ => r.Next()).Take(8).ToList();
        var mode = (number % 10) switch { < 6 => "pvp", < 8 => "coop", _ => "four" };
        var rec = new BattleRecord { mode = mode, seed = r.Next(), level0 = r.Next(1, 17), level1 = r.Next(1, 17), deck0 = Deck(), deck1 = Deck() };
        if (mode != "pvp") { rec.mate0 = Deck(); rec.mate1 = Deck(); }
        for (var t = 60; t < 9000; t += r.Next(8, 60))
        {
            var side = mode == "coop" ? 0 : r.Next(2);
            rec.plays.Add(new Play
            {
                at = t, side = side, slot = mode == "pvp" ? 0 : r.Next(2), idx = r.Next(25) == 0 ? r.Next(10, 13) : r.Next(4),
                x = (float)(r.NextDouble() * Battle.W), y = (float)((side == 0 ? 16 : 0) + r.NextDouble() * 16)
            });
        }
        (rec.hashes, rec.ticks, rec.winner) = rec.Replay();
        return rec;
    }
}
