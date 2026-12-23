using LobbyWatch.Replays;
using Wc3.SimpleApi;

namespace LobbyWatch;

// Only the private converter can supply these historical counter observations.
// Keep the original time, identity, team and single-game bounds on every rebuild.
internal static class HistoricalEvidence
{
    public static void Validate(LegionLiveReceipt receipt) => LegionSaves.Validate(receipt);

    public static ObservedCounterResult? Winner(PostGameSession session, LegionLiveReceipt receipt)
    {
        if (
            Math.Abs((session.StartedUtc - receipt.StartedUtc).TotalSeconds) > 30
            || Math.Abs((session.EndedUtc - receipt.EndedUtc).TotalSeconds) > 30
            || session.Players.Count != receipt.Players.Count
            || !session
                .Players.Select(p => p.Identity?.Key)
                .ToHashSet()
                .SetEquals(receipt.Players.Select(MatchLedger.Key))
            || !BattleTag.TryParse(receipt.OwnBattleTag, out var tag)
        )
            return null;
        var player = session.Players.SingleOrDefault(p => p.Identity?.Key == tag!.Key);
        var teams = session.Players.Select(p => p.Team).Distinct().ToArray();
        if (player == null || teams.Length != 2)
            return null;
        if (receipt.Before.Historical is not { } before || receipt.After.Historical is not { } after)
            return null;
        if (after.GamesPlayed != before.GamesPlayed + 1)
            return null;
        var elo = new ObservedPlayerElo(tag!.Key, before.Elo, after.Elo);
        return (after.Wins - before.Wins, after.GamesLeftEarly - before.GamesLeftEarly) switch
        {
            (1, 0) => new(player.Team, null, elo),
            (0, 0) => new(teams.Single(t => t != player.Team), null, elo),
            (0, 1) => new(null, tag.Key, elo),
            _ => null,
        };
    }

    public static LegionLiveResult? Bind(RecordedMatch match, LegionLiveReceipt receipt)
    {
        if (
            MatchLedger.Interruption(match, receipt.OwnBattleTag) != null
            || !match.TeamsReliable
            || match.ExplicitDraw
            || !LegionReplayMaps.IsLegion(match)
            || Math.Abs((match.SavedUtc - receipt.EndedUtc).TotalSeconds) > 120
            || Math.Abs((match.SavedUtc - receipt.SaveObservedUtc).TotalSeconds) > 120
            || match.DurationMilliseconds > (receipt.EndedUtc - receipt.StartedUtc).TotalMilliseconds + 30000
            || (receipt.EndedUtc - receipt.StartedUtc).TotalMilliseconds - match.DurationMilliseconds > 15 * 60 * 1000
            || !match
                .Players.Select(p => MatchLedger.Key(p.BattleTag))
                .ToHashSet()
                .SetEquals(receipt.Players.Select(MatchLedger.Key))
        )
            return null;
        BattleTag.TryParse(receipt.OwnBattleTag, out var me);
        var player = match.Players.Single(p => MatchLedger.Key(p.BattleTag) == me!.Key);
        if (receipt.Before.Historical is not { } before || receipt.After.Historical is not { } after)
            return null;
        if (
            player.ReportedGames != before.GamesPlayed
            || player.ReportedWins != before.Wins
            || player.ReportedLeaves != before.GamesLeftEarly
            || player.ReportedElo != before.Elo
            || after.GamesPlayed != before.GamesPlayed + 1
            || after.GamesLeftEarly != before.GamesLeftEarly
        )
            return null;
        int wins = after.Wins - before.Wins;
        // Exactly one settled non-leaver game determines W/L. Bonuses can give
        // a losing player positive ELO; preserve that observation independently.
        if (wins == 1)
            return new(receipt, player.Team, after);
        if (wins == 0)
            return new(receipt, match.Players.Select(p => p.Team).Distinct().Single(t => t != player.Team), after);
        return null;
    }
}

public sealed partial record LegionFinalSave
{
    /// <summary>
    /// Games +1 with the early-leave counter unchanged gives the owner's side:
    /// wins +1 is a win, wins +0 a loss. Early leaves +1 says only that the
    /// owner left (<c>Left</c>); the team result stays unknown. Anything else,
    /// including a save written outside this game, gives no answer.
    /// </summary>
    internal (LegionSaveStats Stats, int? Winner, bool Left)? CompareHistorical(RecordedMatch match)
    {
        if (
            !match.TeamsReliable
            || !LegionReplayMaps.IsLegion(match)
            || match.DurationMilliseconds < 120000
            || !Wc3.SimpleApi.BattleTag.TryParse(BattleTag, out var tag)
            || Snapshot == null
            || Snapshot.Sha256?.Length != 64
            || !Snapshot.Sha256.All(char.IsAsciiHexDigit)
            || Snapshot.Code == null
            || !WrittenDuring(match)
        )
            return null;
        var player = match.Players.SingleOrDefault(p => MatchLedger.Key(p.BattleTag) == tag!.Key);
        if (player?.ReportedGames == null || player.ReportedWins == null || player.ReportedLeaves == null)
            return null;
        if (Snapshot.Historical is not { } stats || stats.GamesPlayed != player.ReportedGames.Value + 1L)
            return null;
        int wins = stats.Wins - player.ReportedWins.Value,
            leaves = stats.GamesLeftEarly - player.ReportedLeaves.Value;
        if (wins is not (0 or 1) || leaves is not (0 or 1))
            return null;
        if (leaves == 1)
            return wins == 0 ? (stats, null, true) : null;
        int winner =
            wins == 1 ? player.Team : match.Players.Select(p => p.Team).Distinct().Single(side => side != player.Team);
        return (stats, winner, false);
    }

    // The map writes the save when the game is decided, which can be minutes
    // before the player leaves and the replay is saved. Accept a write from two
    // minutes into the game (a start-up write is not a result) until two
    // minutes after the replay. The games counter then ties it to this game:
    // it must be exactly one more than the code this replay started with.
    bool WrittenDuring(RecordedMatch match)
    {
        double before = (match.SavedUtc - Snapshot.WrittenUtc).TotalSeconds;
        return before >= -120 && before <= Math.Max(120, match.DurationMilliseconds / 1000.0 - 120);
    }
}
