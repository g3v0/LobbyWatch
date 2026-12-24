using LobbyWatch.Replays;

namespace LobbyWatch;

// The change in one player's counters between this game and their next recorded appearance.
internal readonly record struct CounterVote(int Team, int Winner, string BattleTag, string NextMatchId);

internal static class MatchOutcomeResolver
{
    // The ledger has already matched these sources across games. Resolve this game's team
    // outcome, then keep the underlying observations for individual results and ELO.
    internal static ResolvedMatch Resolve(
        RecordedMatch match,
        IReadOnlyList<LegionLiveResult>? captures,
        IReadOnlyList<CounterVote>? votes,
        LegionFinalSave? endingSave,
        PostGameSession? session,
        MatchDecision? review,
        MapVerdict standing,
        ReplayInterruption? interruption,
        int? savedWinner = null
    )
    {
        var live = captures is [var only] ? only : null;
        var ending = endingSave?.Compare(match);
        var result = ReplayAndCounters(match, live, votes, ending);
        if (captures != null && captures.Select(c => c.WinnerTeam).Distinct().Count() > 1)
            result = Conflict(
                match,
                "The saves captured during this game give different results. Review the match before counting it."
            );
        if (match.ConflictingOutcomeEvidence)
            result = Conflict(match, match.OutcomeEvidence);
        bool confirmedShortDraw = false;
        if (session?.Scoreboard is { } board && result.SourceKind != MatchSourceKind.Conflict)
        {
            result = ApplyScoreboard(result, board, session.ScoreWinner);
            // An early Legion draw vote can end a real game before two minutes.
            // Only the complete, uniquely linked board can establish that here.
            // Keep the short recording out of counter inference and winner overrides.
            confirmedShortDraw =
                interruption is { DurationOnly: true }
                && result.Result == MatchResultKind.Draw
                && standing.Standing is MapStanding.Official or MapStanding.Accepted
                && LegionReplayMaps.IsLegion(match)
                && review is null or { Result: MatchResultKind.Draw };
            if (
                result.SourceKind == MatchSourceKind.Unresolved
                && savedWinner is int winner
                && standing.Standing is MapStanding.Official or MapStanding.Accepted
                && board.CorroboratesMissingLoss(match, winner)
            )
                result = new(
                    match,
                    MatchResultKind.TeamWin,
                    winner,
                    "Scoreboard and saved counters",
                    "All four winners and three opponents’ losses agree with the change in saved counters. "
                        + "The remaining loss is inferred from the team result. No personal scoreboard row was recorded for that player."
                );
        }
        else if (
            session is { Scoreboard: null, ScoreConflict: false, ScoreWinner: int scored }
            && match.TeamsReliable
            && result.SourceKind != MatchSourceKind.Conflict
        )
        {
            // UpdateScoreInfo was checked against every human BattleTag and team.
            // A generic score packet with no unanimous winner says nothing about a draw.
            result =
                match.ExplicitDraw || result.WinnerTeam is int other && other != scored
                    ? Conflict(match, "The Warcraft score screen and other evidence disagree about the winner.")
                    : new(
                        match,
                        MatchResultKind.TeamWin,
                        scored,
                        "Score screen",
                        "Warcraft reported the same winning team for the complete observed roster."
                    );
        }
        else if (
            session is { Scoreboard: null }
            && match.ReplaySha256.Length == 0
            && result.SourceKind == MatchSourceKind.Unresolved
            && savedWinner is int saved
        )
        {
            result = new(
                match,
                MatchResultKind.TeamWin,
                saved,
                "Saved counters",
                "The saved counters for this roster and map show one completed game with no new early departure."
            );
        }

        if (review != null)
            result = new(
                match,
                review.Result,
                review.WinnerTeam,
                MatchResultSource.OwnerReview,
                "Result recorded locally on " + review.ChangedUtc.ToString("u") + ". " + match.TeamEvidence
            );
        bool unresolvedConflict = session != null && result.SourceKind == MatchSourceKind.Conflict;
        if (
            match.ExplicitDraw
            && !confirmedShortDraw
            && result.Result != MatchResultKind.Excluded
            && !unresolvedConflict
        )
            result = new(
                match,
                MatchResultKind.Draw,
                null,
                match.OutcomeEvidence.StartsWith("Legion ", StringComparison.Ordinal)
                    ? "Inferred replay draw"
                    : "Replay draw",
                match.OutcomeEvidence == "Native replay draw record; no W/L or local-rating effect."
                    ? ReplayOutcomeEvidence.NativeDrawDetail
                    : match.OutcomeEvidence
            );
        if (standing.Standing == MapStanding.Cheat)
            result = new(match, MatchResultKind.Excluded, null, "Cheat map", standing.Reason + MapVerdict.Discarded);
        else if (interruption is { } stop && !confirmedShortDraw)
            result = new(
                match,
                MatchResultKind.Excluded,
                null,
                "Ignored replay",
                stop.Reason + " This replay does not count toward player records."
            );

        return result with
        {
            Map = standing,
            ShortRecording =
                interruption is { DurationOnly: true } && !confirmedShortDraw && standing.Standing != MapStanding.Cheat,
            LiveResult = live,
            Scoreboard = session?.Scoreboard,
            EndingCounters = ending,
        };
    }

    static ResolvedMatch ReplayAndCounters(
        RecordedMatch match,
        LegionLiveResult? live,
        IReadOnlyList<CounterVote>? votes,
        (LegionSaveStats Stats, int? Winner, bool Left)? ending
    )
    {
        ResolvedMatch TeamWin(int winner, string source, string detail) =>
            new(match, MatchResultKind.TeamWin, winner, new MatchResultSource(source), detail);

        var result = new ResolvedMatch(
            match,
            MatchResultKind.Unknown,
            null,
            MatchResultSource.Unresolved,
            match.OutcomeEvidence
        );
        if (match.TeamsReliable && match.ExplicitWinnerTeam is { } winner)
            result = TeamWin(
                winner,
                match.OutcomeEvidence.StartsWith("Legion ", StringComparison.Ordinal)
                    ? "Inferred replay win"
                    : "Replay result",
                match.OutcomeEvidence
            );
        if (live != null)
        {
            if (match.ExplicitWinnerTeam != null && match.ExplicitWinnerTeam != live.WinnerTeam)
                result = Conflict(match, "Live saved counters disagree with the replay result.");
            else if (match.ExplicitWinnerTeam == null)
                result = TeamWin(
                    live.WinnerTeam,
                    "Live saved counters",
                    "Inferred from "
                        + live.Receipt.OwnBattleTag
                        + "'s save before and after this game. Games played went up by one. Wins changed by zero or one. Early leaves stayed the same. ELO is recorded separately. "
                        + "The players, starting counters and recording times match. Replacing a save can make this result unreliable. Save record "
                        + live.Receipt.Id
                        + "."
                );
        }
        if (match.TeamsReliable && votes is { Count: > 0 })
        {
            int inferredWinner = votes[0].Winner;
            if (
                votes.Any(v => v.Winner != inferredWinner)
                || (match.ExplicitWinnerTeam != null && match.ExplicitWinnerTeam != inferredWinner)
                || (live != null && live.WinnerTeam != inferredWinner)
            )
                result = Conflict(
                    match,
                    "The players’ counters disagree. Review the result before counting this match."
                );
            else if (match.ExplicitWinnerTeam == null && live == null)
            {
                bool bothTeams = votes.Select(v => v.Team).Distinct().Count() == 2;
                string detail =
                    $"{votes.Count} player(s) from {(bothTeams ? "both teams" : "one team in a two-team match")}: the next recorded appearance advances games by one, wins by zero or one, and early leaves by zero. "
                    + "LobbyWatch used those changes to work out the team result. A missing game or a restored save can change it. Replays: "
                    + string.Join("; ", votes.Select(v => v.BattleTag + " → " + v.NextMatchId[..12]));
                result = TeamWin(inferredWinner, bothTeams ? "Corroborated counters" : "Inferred counters", detail);
            }
        }
        if (ending is { } delta && match.FinalSave is { } final)
        {
            if (delta.Winner is int savedWinner && result.SourceKind != MatchSourceKind.Conflict)
            {
                if (result.WinnerTeam != null && result.WinnerTeam != savedWinner)
                    result = Conflict(match, "The final saved counters and replay evidence disagree.");
                else if (result.Result == MatchResultKind.Unknown)
                {
                    var owner = match.Players.Single(p =>
                        MatchLedger.Key(p.BattleTag) == MatchLedger.Key(final.BattleTag)
                    );
                    result = TeamWin(
                        savedWinner,
                        "Final saved counters",
                        $"{final.BattleTag}'s save file after the game against the code the game started with: games +1, wins +{(owner.Team == savedWinner ? 1 : 0)}, early leaves unchanged."
                            + (
                                LegionReplayMaps.IsPinned(match)
                                    ? ""
                                    : " This Legion version is not pinned by this build; the replay's own ending was not read."
                            )
                    );
                }
            }
            else if (
                delta.Left
                && result.Result == MatchResultKind.Unknown
                && result.SourceKind == MatchSourceKind.Unresolved
            )
                result = result with
                {
                    Detail =
                        $"{final.BattleTag}'s early-leave counter went up, so this is recorded as a loss for {final.BattleTag} only. The team result is unresolved; nobody else's result changes.",
                };
        }
        return result;
    }

    static ResolvedMatch ApplyScoreboard(ResolvedMatch result, LegionScoreboard board, int? scoreWinner)
    {
        var match = result.Match;
        if (board.TeamOutcome(match) is not { } team)
            return result;
        // Only a definite winner from Warcraft's generic score screen can contradict the board.
        if (
            result.WinnerTeam.HasValue && result.WinnerTeam != team.Winner
            || scoreWinner.HasValue && scoreWinner != team.Winner
            || match.ExplicitDraw && team.Kind != MatchResultKind.Draw
        )
            return Conflict(match, "The final scoreboard and other observations disagree about the team result.");
        return new(
            match,
            team.Kind,
            team.Winner,
            LegionScoreboard.Source,
            "The final Legion scoreboard recorded the players’ individual results and ELO changes."
        );
    }

    static ResolvedMatch Conflict(RecordedMatch match, string detail) =>
        new(match, MatchResultKind.Unknown, null, MatchResultSource.Conflict, detail);
}
