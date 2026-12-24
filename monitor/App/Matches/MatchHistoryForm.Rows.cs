using LobbyWatch;
using Wc3.SimpleApi;

internal sealed partial class MatchHistoryForm
{
    void RefreshHistoryIndex(MatchLedger snapshot, string query)
    {
        var linked = store
            .ObservedGames.Select(session => (Session: session, Match: snapshot.FindObservedMatch(session)))
            .ToArray();
        withoutReplay = linked.Where(link => link.Match == null).Select(link => link.Session).ToArray();
        observedByReplay = linked
            .Where(link => link.Match != null)
            .GroupBy(link => link.Match!.Match.Id)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Session);
        var tags = snapshot
            .Matches.SelectMany(game => game.Match.Players)
            .Select(p => p.BattleTag)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        player.Items.Clear();
        player.Items.AddRange(tags);
        player.Text = query;
    }

    MatchRow[] ListMatches(
        MatchLedger ledger,
        MapChoice map,
        GamesFilter gamesFilter,
        string query,
        BattleTag? selected,
        BattleTag? subject,
        IReadOnlyDictionary<string, MapVerdict> observedStandings
    )
    {
        var points = ledger.Ratings.ToDictionary(p => (p.MatchId, MatchLedger.Key(p.BattleTag)));
        var rows = new List<MatchRow>();
        foreach (var game in ledger.Matches)
        {
            if (!MatchLedger.InScope(game.Match, map.Pool) || !gamesFilter.Includes(game.Map.Standing))
                continue;
            if (
                query.Length > 0
                && !game.Match.Players.Any(p =>
                    selected != null
                        ? MatchLedger.Key(p.BattleTag) == selected.Key
                        : PlayerName.MatchesSearch(p.BattleTag, query)
                )
            )
                continue;
            var person =
                subject == null
                    ? null
                    : game.Match.Players.FirstOrDefault(p => MatchLedger.Key(p.BattleTag) == subject.Key);
            var point =
                person == null ? null : points.GetValueOrDefault((game.Match.Id, MatchLedger.Key(person.BattleTag)));
            rows.Add(ReplayRow(ledger, game, observedByReplay.GetValueOrDefault(game.Match.Id), person, point));
        }
        if (map == MapChoice.All)
        {
            foreach (var session in withoutReplay)
            {
                var standing = observedStandings[session.Id];
                if (
                    !gamesFilter.Includes(standing.Standing)
                    || (query.Length > 0 && !session.Players.Any(p => PlayerName.MatchesSearch(p.Name, query)))
                )
                    continue;
                var review = MatchReviewView.Waiting(
                    session,
                    store.ObservedCounters(session),
                    standing: standing,
                    ledger: ledger
                );
                var person = subject == null ? null : review.Players.FirstOrDefault(p => p.Identity == subject);
                rows.Add(
                    new(
                        session.Id,
                        session.EndedUtc,
                        session.Title,
                        person?.Result ?? review.Result,
                        review.DiscardedMap ? "Discarded" : review.Source,
                        "-",
                        person?.HasReportedElo == true ? person.GameElo : "-",
                        "-"
                    )
                    {
                        EloHelp = person?.EloHelp ?? "Choose a player to see game ELO.",
                        Standing = standing.Standing,
                        Mismatch = mapMismatch?.Invoke(session.MapSha1, session.MapFile),
                        MapSha1 = session.MapSha1,
                        Host = GameText.Plain(session.Host),
                        MapName = GameText.Plain(session.MapName),
                    }
                );
            }
        }
        return rows.OrderByDescending(row => row.RecordedAt).ToArray();
    }

    MatchRow ReplayRow(
        MatchLedger ledger,
        ResolvedMatch game,
        PostGameSession? observed,
        MatchPlayer? person,
        LocalRatingPoint? point
    )
    {
        var match = game.Match;
        bool scoreOnly =
            observed?.ScoreWinner != null
            && game.Result == MatchResultKind.Unknown
            && game.SourceKind == MatchSourceKind.Unresolved;
        string result;
        if (person != null)
            result = PlayerResult(game, person);
        else if (scoreOnly)
            result = observed!.TeamResult(observed.ScoreWinner!.Value);
        else
            result = game.Result == MatchResultKind.TeamWin ? game.TeamResult : game.Result.ToString();
        string skill =
            point != null ? $"{point.After:0} ({point.After - point.Before:+0;-0;0})" : UnratedSkillText(game.Result);
        var duration = TimeSpan.FromMilliseconds(match.DurationMilliseconds);
        string length = duration.ToString(duration.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss");
        if (match.ReplaySha256.Length == 0 && game.Scoreboard == null)
            length = observed?.MissedStart == true ? "—" : "~" + length;
        string title = observed?.Title ?? GameText.Plain(match.LobbyName.Length > 0 ? match.LobbyName : match.MapName);
        var report = person == null ? null : ledger.GetGameElo(game, person);
        var mismatch = mapMismatch?.Invoke(match.MapSha1, match.MapFile);
        return new(
            match.Id,
            match.SavedUtc,
            title,
            result,
            game.Map.Standing == MapStanding.Cheat ? "Discarded"
                : game.ShortRecording ? (mismatch == null ? "Not counted" : "Under 2 min")
                : scoreOnly ? "Score screen"
                : game.Source,
            skill,
            report?.Formatted ?? "—",
            length
        )
        {
            HistoryKey = observed?.Id ?? match.Id,
            EloHelp = report?.Help ?? "Choose a player to see game ELO.",
            Standing = game.Map.Standing,
            Excluded = game.Result == MatchResultKind.Excluded,
            ShortRecording = game.ShortRecording,
            Mismatch = mismatch,
            MapSha1 = match.MapSha1,
            Host = GameText.Plain(string.IsNullOrEmpty(observed?.Host) ? match.Host : observed.Host),
            MapName = GameText.Plain(match.MapName),
        };
    }
}
