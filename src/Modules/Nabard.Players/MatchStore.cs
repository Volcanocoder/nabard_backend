using System.Text.Json;
using Nabard.Data;
using Npgsql;

namespace Nabard.Players;

public sealed record MatchSeat(string PlayerId, int Side, int Slot, int? DesyncTick = null, IReadOnlyDictionary<string, int>? Used = null, string? Device = null, int Version = 0);

/// <summary>How many trophies a ranked battle moves, and what else it brings. The economy module supplies it.</summary>
public interface IMatchRules
{
    int TrophyChange(int trophies, bool won, int crowns);
    /// <summary>Runs in the same transaction as the match, after the trophies.</summary>
    Task Settle(NpgsqlConnection c, FinishedMatch m);
}

public sealed record FinishedMatch(Guid Id, string Mode, int Seed, object Setup, object Plays, int Winner, int[] Crowns,
    int Ticks, string Reason, long FinalHash, DateTimeOffset StartedAt, IReadOnlyList<MatchSeat> Seats, string? Core = null);

public sealed class MatchStore(NpgsqlDataSource db, IMatchRules? rules = null)
{
    public const int WinTrophies = 25, LossTrophies = 20;
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    /// <summary>Writes the match and its trophies together. Saving the same match twice changes nothing the second time.</summary>
    public Task<bool> Save(FinishedMatch m) => db.InTransaction(async c =>
    {
        var added = await c.Run("""
            insert into matches (id, mode, core, seed, setup, plays, winner, crowns, ticks, reason, final_hash, started_at)
            values ($1, $2, $3, $4, $5::jsonb, $6::jsonb, $7, $8, $9, $10, $11, $12) on conflict (id) do nothing
            """, m.Id, m.Mode, m.Core ?? BattleCore.Version, m.Seed, JsonSerializer.Serialize(m.Setup, Json), JsonSerializer.Serialize(m.Plays, Json),
            (short)m.Winner, m.Crowns.Select(x => (short)x).ToArray(), m.Ticks, m.Reason, m.FinalHash, m.StartedAt.ToUniversalTime());
        if (added == 0) return false;

        var counts = m.Mode == "ranked" && m.Winner >= 0;
        foreach (var seat in m.Seats.OrderBy(s => s.PlayerId, StringComparer.Ordinal))   // same order everywhere: no deadlock
        {
            var change = 0;
            int? was = null;
            if (counts)
            {
                var won = seat.Side == m.Winner;
                var row = await c.One("""
                    select trophies from players where id = $1 for update
                    """, r => (object)r.GetInt32(0), seat.PlayerId);
                var before = (int)(row ?? 0);
                var after = Math.Max(0, before + (rules?.TrophyChange(before, won, m.Crowns[seat.Side]) ?? (won ? WinTrophies : -LossTrophies)));
                await c.Run("update players set trophies = $2, wins = wins + $3, losses = losses + $4 where id = $1", seat.PlayerId, after, won ? 1 : 0, won ? 0 : 1);
                (change, was) = (after - before, before);
            }
            await c.Run("insert into match_players (match_id, player_id, side, slot, trophies, desync_tick, used, device, app_version, before) values ($1, $2, $3, $4, $5, $6, $7::jsonb, nullif($8, ''), nullif($9, 0), $10)",
                m.Id, seat.PlayerId, (short)seat.Side, (short)seat.Slot, change, seat.DesyncTick, JsonSerializer.Serialize(seat.Used ?? new Dictionary<string, int>()), seat.Device ?? "", seat.Version, was);
        }
        if (rules is not null) await rules.Settle(c, m);
        return true;
    });
}
