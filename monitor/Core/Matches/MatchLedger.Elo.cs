using LobbyWatch.Replays;
using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed partial class MatchLedger
{
    readonly Dictionary<string, BoardCaptureStatus> captureByMatch = [];
    readonly Dictionary<string, List<GameEloReport>> sessionsWithoutReplay = [];
    readonly Dictionary<(string Session, string Player), ObservedPlayerElo> observedEndings = [];

    void IndexEloSessions(IReadOnlyList<PostGameSession> sessions, IReadOnlyList<MonitoringPause> pauses)
    {
        if (pauses.Count > 0)
        {
            var byMap = Matches.Where(g => g.Match.ReplaySha256.Length != 0).ToLookup(g => g.Match.MapSha1);
            foreach (var pause in pauses)
            {
                var roster = pause.Players.Select(Key).ToHashSet();
                var candidates = byMap[pause.MapSha1]
                    .Where(g =>
                        pause.AtUtc <= g.Match.SavedUtc
                        && (g.Match.SavedUtc - pause.AtUtc).TotalMilliseconds <= g.Match.DurationMilliseconds
                        && roster.SetEquals(g.Match.Players.Select(p => Key(p.BattleTag)))
                    )
                    .Take(2)
                    .ToArray();
                if (candidates is [var only])
                    captureByMatch[only.Match.Id] = BoardCaptureStatus.MonitoringDisabled;
            }
        }
        foreach (var (key, points) in observedElo)
        foreach (var point in points)
            observedEndings[(point.SessionId, key)] = new(key, point.Before, point.Elo);
        var pausedSessions = pauses.Select(p => p.SessionId).ToHashSet();
        foreach (var session in sessions.OrderBy(s => s.EndedUtc))
        {
            if (FindObservedMatch(session) is { } match)
            {
                var status =
                    pausedSessions.Contains(session.Id) && session.BoardStatus == BoardCaptureStatus.Unknown
                        ? BoardCaptureStatus.MonitoringDisabled
                        : session.BoardStatus;
                if (status != BoardCaptureStatus.Unknown || !captureByMatch.ContainsKey(match.Match.Id))
                    captureByMatch[match.Match.Id] = status;
                continue;
            }
            bool ambiguous = matchesBySession.ContainsKey(session.Id) || ObservedMatchCandidates(session).Skip(1).Any();
            foreach (var p in session.Players)
            {
                if (p.IsObserver || p.Identity is not { } tag)
                    continue;
                var observed =
                    pausedSessions.Contains(session.Id) && session.BoardStatus == BoardCaptureStatus.Unknown
                        ? session with
                        {
                            BoardStatus = BoardCaptureStatus.MonitoringDisabled,
                        }
                        : session;
                var rating = ObservedElo(observed, tag, session.Scoreboard, null, ambiguous);
                if (!sessionsWithoutReplay.TryGetValue(tag.Key, out var list))
                    sessionsWithoutReplay[tag.Key] = list = [];
                list.Add(rating);
            }
        }
    }

    // Unlinked sessions can explain missing evidence. Only an agreed historical
    // save can contribute a number when no ledger match could be constructed.
    GameEloReport ObservedElo(
        PostGameSession game,
        BattleTag tag,
        LegionScoreboard? board,
        ObservedPlayerElo? saved,
        bool ambiguous
    )
    {
        if (ambiguous)
            return new(game.Id, tag.Display, game.EndedUtc)
            {
                Gap = EloGap.Ambiguous,
                Replay = ReplayAvailability.Ambiguous,
                Source = "This session could not be uniquely linked to a replay.",
            };
        if (observedEndings.TryGetValue((game.Id, tag.Key), out var receipt))
            saved = receipt;
        return SessionElo(game, tag, board, saved);
    }

    internal static GameEloReport SessionElo(
        PostGameSession game,
        BattleTag? tag,
        LegionScoreboard? board,
        ObservedPlayerElo? saved
    )
    {
        if (tag == null)
            return GameEloReport.Missing("", EloGap.Identity, "This player has no verified BattleTag.");
        var row = board?.Rows.FirstOrDefault(r => Key(r.Name) == tag.Key);
        return GameEloReport.Resolve(
            game.Id,
            tag.Display,
            game.EndedUtc,
            null,
            board,
            row,
            saved?.After,
            game.BoardStatus,
            false,
            false,
            savedStart: saved?.Before
        );
    }

    public GameEloReport GetGameElo(PostGameSession session, BattleTag? tag)
    {
        if (tag == null)
            return GameEloReport.Missing("", EloGap.Identity, "This player has no verified BattleTag.");
        if (
            FindObservedMatch(session) is { } game
            && game.Match.Players.FirstOrDefault(p => Key(p.BattleTag) == tag.Key) is { } player
        )
            return GetGameElo(game, player);
        return sessionsWithoutReplay.GetValueOrDefault(tag.Key)?.FirstOrDefault(r => r.MatchId == session.Id)
            ?? SessionElo(session, tag, session.Scoreboard, null);
    }

    public GameEloReport GetGameElo(ResolvedMatch game, MatchPlayer player)
    {
        var m = game.Match;
        bool excluded = game.Result == MatchResultKind.Excluded;
        var session = sessionsByMatch.GetValueOrDefault(m.Id);
        int? saved = game.SavedEndElo(player),
            before = null;
        if (session != null && observedEndings.TryGetValue((session.Id, Key(player.BattleTag)), out var after))
        {
            saved ??= after.After;
            before = after.Before;
        }
        bool file = m.ReplaySha256.Length > 0;
        var report = GameEloReport.Resolve(
            m.Id,
            player.BattleTag,
            m.SavedUtc,
            player,
            game.Scoreboard,
            game.ScoreboardFor(player),
            saved,
            captureByMatch.GetValueOrDefault(m.Id),
            file,
            file && ReplayHistoryService.IsCandidate(m),
            excluded ? EloGap.Excluded
                : game.HeldForMapReview ? EloGap.Held
                : EloGap.None,
            excluded ? "Ignored. " + game.Detail
                : game.HeldForMapReview ? "Awaiting map review. " + game.Map.Reason
                : "",
            savedStart: before
        );
        if (report.Origin != EloOrigin.OwnerSave)
            return report;
        if (game.LiveResult is { } live && Key(live.Receipt.OwnBattleTag) == Key(player.BattleTag))
            return report with { ObservedUtc = live.Receipt.SaveObservedUtc };
        return m.FinalSave is { } final && Key(final.BattleTag) == Key(player.BattleTag)
            ? report with
            {
                ObservedUtc = final.Snapshot.WrittenUtc,
            }
            : report;
    }

    public IReadOnlyList<GameEloReport> GetEloHistory(BattleTag tag) =>
        (byPlayer.GetValueOrDefault(tag.Key) ?? [])
            .Select(p => GetGameElo(p.Game, p.Player))
            .Concat(sessionsWithoutReplay.GetValueOrDefault(tag.Key) ?? [])
            .OrderBy(r => r.SavedUtc)
            .ThenBy(r => r.MatchId, StringComparer.Ordinal)
            .ToArray();

    // The historical cutoff is inclusive. Keep the hot HUD path independent of
    // the length of a player's history when the newest match has a reading.
    public GameEloReport GetLatestElo(BattleTag tag, DateTimeOffset? through = null)
    {
        GameEloReport? newest = null,
            found = null;
        void Consider(GameEloReport report)
        {
            if (newest == null || newest.SavedUtc < report.SavedUtc)
                newest = report;
            if (
                report.Eligible
                && report.Elo.HasValue
                && (
                    found == null
                    || report.SavedUtc > found.SavedUtc
                    || report.SavedUtc == found.SavedUtc && report.EndingElo.HasValue && !found.EndingElo.HasValue
                )
            )
                found = report;
        }
        if (byPlayer.TryGetValue(tag.Key, out var games))
            for (int i = games.Length - 1; i >= 0 && found == null; i--)
            {
                var (game, player) = games[i];
                if (game.Match.SavedUtc <= through || through == null)
                    Consider(GetGameElo(game, player));
            }
        if (sessionsWithoutReplay.TryGetValue(tag.Key, out var sessions))
            for (int i = sessions.Count - 1; i >= 0; i--)
            {
                if (sessions[i].SavedUtc > through)
                    continue;
                if (found != null && sessions[i].SavedUtc < found.SavedUtc)
                    break;
                Consider(sessions[i]);
            }
        if (newest == null)
            return GameEloReport.Missing(tag.Display, EloGap.NoHistory, "No recorded games for this player.");
        if (found == null)
            return newest with { Elo = null };
        return newest.MatchId == found.MatchId
            ? found
            : found with
            {
                FallbackReason = $"Most recent game, {newest.SavedUtc.ToLocalTime():g}\n{newest.Details}",
            };
    }

    // Compatibility for consumers that historically expected null for no number.
    public GameEloReport? LatestGameReport(BattleTag tag, DateTimeOffset? through = null) =>
        GetLatestElo(tag, through) is { Elo: not null } report ? report : null;

    public (int Elo, DateTimeOffset SavedUtc, string Source)? LatestElo(
        BattleTag tag,
        DateTimeOffset? through = null
    ) => GetLatestElo(tag, through) is { Elo: int value } report ? (value, report.SavedUtc, report.Source) : null;

    public (MatchPlayer? Player, DateTimeOffset? SavedUtc) LatestReported(BattleTag tag, DateTimeOffset? through = null)
    {
        if (byPlayer.TryGetValue(tag.Key, out var history))
            for (int i = history.Length - 1; i >= 0; i--)
            {
                var (game, player) = history[i];
                if (game.Match.SavedUtc > through || game.HeldForMapReview || game.Result == MatchResultKind.Excluded)
                    continue;
                if (
                    player.ReportedElo != null
                    || player.LegacyStartup != null
                    || game.ScoreboardFor(player)?.ResultingElo != null
                )
                    return (player, game.Match.SavedUtc);
            }
        return (null, null);
    }
}
