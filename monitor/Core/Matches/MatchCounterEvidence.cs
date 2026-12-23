namespace LobbyWatch;

internal static class MatchCounterEvidence
{
    readonly record struct Appearance(RecordedMatch Match, MatchPlayer Player);

    public static Dictionary<string, List<CounterVote>> Infer(
        IReadOnlyList<RecordedMatch> chronological,
        IReadOnlyDictionary<string, MatchDecision> decisions,
        IReadOnlyDictionary<string, MapVerdict> standings,
        IReadOnlyDictionary<string, ReplayInterruption?> interruptions,
        IReadOnlyDictionary<string, PostGameSession> scoreboards
    )
    {
        var ignored = new HashSet<string>(StringComparer.Ordinal);
        var drawn = new HashSet<string>(StringComparer.Ordinal);
        foreach (var match in chronological)
        {
            var review = decisions.GetValueOrDefault(match.Id);
            if (
                !match.TeamsReliable
                || match.CounterProfile.Length == 0
                || interruptions[match.Id] != null
                || standings[match.Id].Standing is MapStanding.Cheat or MapStanding.Unreviewed
                || review?.Result == MatchResultKind.Excluded
            )
                ignored.Add(match.Id);
            if (
                match.ExplicitDraw
                || review?.Result == MatchResultKind.Draw
                || scoreboards
                    .GetValueOrDefault(match.Id)
                    ?.Scoreboard?.Rows.Any(r => r.Result == PlayerMatchResult.Draw) == true
            )
                drawn.Add(match.Id);
        }

        var votes = new Dictionary<string, List<CounterVote>>(StringComparer.Ordinal);
        var appearances = chronological.SelectMany(match =>
            match.Players.Select(player => new Appearance(match, player))
        );
        foreach (var history in appearances.GroupBy(a => MatchLedger.Key(a.Player.BattleTag)))
        {
            var entries = history.ToArray();
            Appearance? previous = null;
            for (int i = 0; i < entries.Length; i++)
            {
                var current = entries[i];
                var time = current.Match.SavedUtc;
                bool tied =
                    (i > 0 && entries[i - 1].Match.SavedUtc == time)
                    || (i + 1 < entries.Length && entries[i + 1].Match.SavedUtc == time);
                // A tied timestamp cannot identify the next appearance or the previous one.
                // Ignored games also break the chain. Never infer across either gap.
                if (tied || ignored.Contains(current.Match.Id))
                {
                    previous = null;
                    continue;
                }
                // A draw's starting counters can support its predecessor only.
                if (
                    previous is { } prior
                    && !drawn.Contains(prior.Match.Id)
                    && scoreboards.GetValueOrDefault(prior.Match.Id)?.Scoreboard?.For(prior.Player)?.LeftAtSeconds
                        == null
                    && Vote(prior, current) is { } vote
                )
                {
                    if (!votes.TryGetValue(prior.Match.Id, out var forMatch))
                        votes[prior.Match.Id] = forMatch = [];
                    forMatch.Add(vote);
                }
                previous = current;
            }
        }
        return votes;
    }

    static CounterVote? Vote(Appearance prior, Appearance next)
    {
        var player = prior.Player;
        if (
            prior.Match.CounterProfile != next.Match.CounterProfile
            || player.LeftEarly
            || player.DisconnectReported
            || player.ReportedGames == null
            || player.ReportedWins == null
            || player.ReportedLeaves == null
            || next.Player.ReportedGames != (long)player.ReportedGames + 1
            || next.Player.ReportedWins == null
            || next.Player.ReportedLeaves != player.ReportedLeaves
        )
            return null;

        int wins = next.Player.ReportedWins.Value - player.ReportedWins.Value;
        if (wins is not (0 or 1))
            return null;
        // Reliable teams always contain exactly two sides.
        int winner = wins == 1 ? player.Team : prior.Match.Players.First(p => p.Team != player.Team).Team;
        return new(player.Team, winner, player.BattleTag, next.Match.Id);
    }
}
