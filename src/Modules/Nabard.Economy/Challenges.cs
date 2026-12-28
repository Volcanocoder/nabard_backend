namespace Nabard.Economy;

/// <summary>The special battles against the computer, the same list as Meta.CH in the game, and the league.</summary>
public static class Challenges
{
    public sealed record Kind(string Id, float Elixir = 1, float Start = 5, bool Sudden = false, bool Rage = false, bool Mirror = false, bool Draft = false, int Lives = 3, int Goal = 12, int Cap = 0, int Foe = 0);
    public static readonly Kind[] All =
    [
        new("x3", Elixir: 3), new("full", Elixir: 2, Start: 10), new("x2", Elixir: 2), new("sudden", Sudden: true), new("rage", Rage: true), new("mirror", Mirror: true),
        new("draft", Draft: true, Cap: 9), new("cup", Lives: 1, Goal: 3, Cap: 9), new("hard", Foe: 3)
    ];
    private static readonly DateTime First = new(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc);
    public static DateTime WeekEnds(DateTime utc) => First.AddDays(7 * (Week(utc) + 1));
    private static int Week(DateTime utc) => (int)((utc - First).TotalDays / 7);

    /// <summary>The cup is always there; three others change every week. One that is half done stays until its end.</summary>
    public static List<string> Open(PlayerState s, DateTime utc)
    {
        var rest = All.Where(k => k.Id != "cup").Select(k => k.Id).ToList();
        List<string> open = ["cup", .. Enumerable.Range(0, 3).Select(i => rest[(Week(utc) * 3 + i) % rest.Count])];
        if (s.Challenge.Id != "" && !open.Contains(s.Challenge.Id)) open.Add(s.Challenge.Id);
        return open;
    }

    /// <summary>What a finished challenge battle pays. Null won: a draw changes nothing.</summary>
    public static Reward After(EconomyConfig e, PlayerState s, string id, bool? won)
    {
        var kind = All.First(k => k.Id == id);
        if (s.Challenge.Id != id) s.Challenge = new() { Id = id };
        var now = s.Challenge;
        var reward = new Reward();
        if (won == true)
        {
            now.Wins++;
            if (id == "cup") { if (now.Wins >= kind.Goal) reward = e.CupReward; }
            else if (e.ChallengeRewards.FirstOrDefault(g => g.Count == now.Wins) is { } step) reward = step.Reward;
        }
        else if (won == false) now.Losses++;
        if (now.Losses >= kind.Lives || now.Wins >= kind.Goal) s.Challenge = new();
        return reward;
    }

    public static void AfterLeague(EconomyConfig e, LeagueState l, bool? won)
    {
        var steps = e.League.Steps;
        if (won == true)
        {
            l.Step += Math.Max(1, l.Boost);
            while (l.Level < steps.Length - 1 && l.Step >= steps[l.Level]) l.Step -= steps[l.Level++];
            l.Step = Math.Min(l.Step, steps[l.Level]);
            l.Best = Math.Max(l.Best, l.Level);
        }
        else if (won == false && l.Step > 0 && l.Step != steps[l.Level] / 2) l.Step--;      // the golden step in the middle holds
    }
}
