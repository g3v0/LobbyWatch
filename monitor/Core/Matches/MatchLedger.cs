using Wc3.SimpleApi;

namespace LobbyWatch;

internal readonly record struct ReplayInterruption(string Reason, bool DurationOnly = false);

/// <summary>Deterministic rebuild: import order, corrections and exclusions never leave stale ELO.</summary>
public sealed partial class MatchLedger
{
    public const string RatingVersion = "local-team-elo-v4-player-results";

    public ResolvedMatch? FindObservedMatch(PostGameSession session)
    {
        var candidates = ObservedMatchCandidates(session).Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    public IEnumerable<ResolvedMatch> ObservedMatchCandidates(PostGameSession session)
    {
        if (matchesBySession.TryGetValue(session.Id, out var bound))
            return bound == null ? [] : [bound];
        // Matches are ordered by save time. A review only inspects its own time window.
        int low = 0,
            high = Matches.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (Matches[middle].Match.SavedUtc < session.StartedUtc)
                low = middle + 1;
            else
                high = middle;
        }
        IEnumerable<ResolvedMatch> Candidates()
        {
            for (int i = low; i < Matches.Count && Matches[i].Match.SavedUtc <= session.EndedUtc.AddMinutes(2); i++)
                if (Matches[i].Match.ReplaySha256.Length > 0)
                    yield return Matches[i];
        }
        return PostGameReviewTracker.Matching(session, Candidates());
    }

    public IReadOnlyList<ResolvedMatch> Matches { get; }

    /// <summary>Local skill per map family: one figure across all versions of a map. Each point's Pool is the family.</summary>
    public IReadOnlyList<LocalRatingPoint> Ratings => localRatings.ByFamily;

    /// <summary>The same games rated one map version at a time. Each point's Pool is the version's pool.</summary>
    public IReadOnlyList<LocalRatingPoint> VersionRatings => localRatings.ByVersion;

    /// <summary>Every scope a record can be asked for: each version's pool, and each family that spans more than one.</summary>
    public IReadOnlyList<string> Families { get; private set; } = [];
    public IReadOnlyList<string> Players { get; }

    public DateTimeOffset? LastSeen(BattleTag tag) => lastSeen.TryGetValue(tag.Key, out var seen) ? seen : null;

    readonly Dictionary<string, (ResolvedMatch Game, MatchPlayer Player)[]> byPlayer;
    readonly Dictionary<string, (DateTimeOffset SavedUtc, int Elo, int Before, string SessionId)[]> observedElo;
    readonly LocalMatchRatings localRatings;
    readonly Dictionary<string, DateTimeOffset> lastSeen;
    readonly Dictionary<string, ResolvedMatch?> matchesBySession = [];
    readonly Dictionary<string, PostGameSession> sessionsByMatch = [];

    internal string? SessionId(string matchId) => sessionsByMatch.GetValueOrDefault(matchId)?.Id;

    public static string Key(string tag) => BattleTag.TryParse(tag, out var parsed) ? parsed!.Key : "";

    public static string? Interruption(RecordedMatch match, string? ownBattleTag = null) =>
        CheckRecording(match, ownBattleTag)?.Reason;

    static ReplayInterruption? CheckRecording(RecordedMatch match, string? ownBattleTag)
    {
        if (match.ReplaySha256.Length == 0)
            return null;
        if (match.ReplayEvidenceVersion < 3)
            return new("The replay ending has not been checked by this version. Rescan its folder before counting it.");
        if (match.InterruptionReason.Length > 0)
            return new(match.InterruptionReason);
        if (
            BattleTag.TryParse(ownBattleTag ?? "", out var me)
            && match.Players.Any(p => Key(p.BattleTag) == me!.Key && (p.LeftEarly || p.DisconnectReported))
        )
            return new(
                "The replay records an early exit or a possible disconnect for your BattleTag. LobbyWatch skips interrupted games."
            );
        if (match.DurationMilliseconds < 120000)
            return new(
                "The recording ended before two minutes. LobbyWatch skips incomplete starts.",
                DurationOnly: true
            );
        return null;
    }

    /// <summary>
    /// Where a game stands because of its map file. The user's review comes
    /// first. Then exact knowledge of the file: a known cheat, a build pinned by
    /// LobbyWatch, a publisher or trusted entry in the catalog. Any other Legion
    /// file is unreviewed. The standing follows the file's identity only: what
    /// was typed or done during a game is not evidence about the map file. A
    /// known cheat applies to any map; "official" and "unreviewed" only to
    /// maps LobbyWatch keeps records for.
    /// </summary>
    public static MapVerdict Standing(RecordedMatch match, MapFacts? facts = null, MapReview? review = null) =>
        Standing(
            match.MapSha1,
            Replays.LegionReplayMaps.IsLegion(match),
            facts,
            review,
            match.ReplaySha256.Length == 0
        );

    internal static MapVerdict Standing(
        string sha1,
        bool legion,
        MapFacts? facts,
        MapReview? review,
        bool observed = false
    )
    {
        if (sha1.Length != 40)
            return observed
                ? new(MapStanding.Unreviewed, "The map hash was not recorded for this game.")
                : MapVerdict.NotTracked;
        if (review != null)
            return review.Cheat
                ? new(MapStanding.Cheat, "You marked this file as a cheat map.")
                : new(MapStanding.Accepted, "You accepted this map file.");
        if (facts?.Knowledge == MapKnowledge.Cheat)
            return new(MapStanding.Cheat, facts.Label + ".");
        if (legion && Replays.LegionReplayMaps.Find(sha1) != null)
            return new(MapStanding.Official, "The hash matches an official build recorded in LobbyWatch.");
        if ((legion || observed) && facts?.Knowledge == MapKnowledge.Trusted)
            return new(MapStanding.Official, facts.Label + ".");
        return legion || observed
            ? new(
                MapStanding.Unreviewed,
                "LobbyWatch does not recognize this file as an official release. You have not accepted it."
            )
            : MapVerdict.NotTracked;
    }

    public MatchLedger(
        IReadOnlyList<RecordedMatch> matches,
        IReadOnlyList<MatchDecision> decisions,
        IReadOnlyList<PlayerSighting> sightings,
        string? ownBattleTag = null,
        IReadOnlyList<LegionLiveReceipt>? liveCaptures = null,
        IReadOnlyDictionary<string, MapFacts>? maps = null,
        IReadOnlyList<MapReview>? mapReviews = null,
        IReadOnlyList<PostGameSession>? observedGames = null,
        IReadOnlyList<MonitoringPause>? pauses = null
    )
    {
        // Earlier private evidence remains intact on disk. Only converted facts and
        // individually verified replies participate in the public ledger.
        var replays = matches
            .Select(m =>
            {
                if (!Replays.LegionReplayMaps.IsLegion(m))
                    return m;
                return m with
                {
                    FinalSave = m.FinalSave?.Snapshot.Historical != null ? m.FinalSave : null,
                    Players = Array.AsReadOnly(
                        m.Players.Select(p =>
                            {
                                if (p.MigratedStartup)
                                    return p;
                                if (
                                    m.RemoteStartupVersion is > 0 and <= LegionReplayRecovery.Version
                                    && p.RemoteStartupVerified
                                )
                                    return p;
                                return p with
                                {
                                    PendingConversion = p.ReportedElo != null || p.LegacyStartup != null,
                                    ReportedElo = null,
                                    ReportedGames = null,
                                    ReportedWins = null,
                                    ReportedLeaves = null,
                                    LegacyStartup = null,
                                };
                            })
                            .ToArray()
                    ),
                };
            })
            .ToArray();
        var projected = LinkSessions(replays, observedGames ?? []);
        var ordered = replays
            .Concat(projected)
            .OrderBy(m => m.SavedUtc)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .ToArray();
        var overrides = decisions.ToDictionary(d => d.MatchId, StringComparer.Ordinal);
        foreach (var (id, session) in sessionsByMatch)
            if (
                id != session.Id
                && overrides.TryGetValue(session.Id, out var review)
                && (!overrides.TryGetValue(id, out var other) || other.ChangedUtc < review.ChangedUtc)
            )
                overrides[id] = review;
        var reviewed = (mapReviews ?? []).ToDictionary(r => r.Sha1, StringComparer.OrdinalIgnoreCase);
        var standings = ordered.ToDictionary(
            m => m.Id,
            m =>
                Standing(
                    m.MapSha1,
                    Replays.LegionReplayMaps.IsLegion(m),
                    maps?.GetValueOrDefault(m.MapSha1),
                    reviewed.GetValueOrDefault(m.MapSha1),
                    sessionsByMatch.ContainsKey(m.Id)
                ),
            StringComparer.Ordinal
        );
        var byCaptureWindow = replays
            .GroupBy(m => m.SavedUtc.ToUnixTimeSeconds() / 120)
            .ToDictionary(g => g.Key, g => g.ToArray());
        var live = new Dictionary<string, List<LegionLiveResult>>(StringComparer.Ordinal);
        foreach (var receipt in liveCaptures ?? [])
        {
            LegionSaves.Validate(receipt);
            // A receipt may support exactly one recording. Duplicate/ambiguous candidates are declined.
            long window = receipt.EndedUtc.ToUnixTimeSeconds() / 120;
            var candidates = new[] { window - 1, window, window + 1 }
                .SelectMany(w => byCaptureWindow.GetValueOrDefault(w) ?? [])
                .Where(m => Math.Abs((m.SavedUtc - receipt.EndedUtc).TotalSeconds) <= 120)
                .Select(m => (Match: m, Result: LegionSaves.Bind(m, receipt)))
                .Where(x => x.Result != null)
                .ToArray();
            if (candidates.Length != 1)
                continue;
            string id = candidates[0].Match.Id;
            if (!live.TryGetValue(id, out var found))
                live[id] = found = [];
            found.Add(candidates[0].Result!);
        }
        var interruptions = ordered.ToDictionary(m => m.Id, m => CheckRecording(m, ownBattleTag));
        var readings =
            liveCaptures is { Count: > 0 } && observedGames is { Count: > 0 }
                ? ObservedReadings(observedGames, liveCaptures)
                : null;
        var inferred = MatchCounterEvidence.Infer(ordered, overrides, standings, interruptions, sessionsByMatch);
        var endingSaves = ordered
            .Where(m => m.FinalSave != null)
            .GroupBy(m => (Key(m.FinalSave!.BattleTag), m.FinalSave.Snapshot.Sha256, m.FinalSave.Snapshot.WrittenUtc))
            .Where(group => group.Count() == 1)
            .Select(group => group.Single().Id)
            .ToHashSet();
        List<ResolvedMatch> resolved = [];
        foreach (var match in ordered)
        {
            var session = sessionsByMatch.GetValueOrDefault(match.Id);
            var result = MatchOutcomeResolver.Resolve(
                match,
                live.GetValueOrDefault(match.Id),
                inferred.GetValueOrDefault(match.Id),
                endingSaves.Contains(match.Id) ? match.FinalSave : null,
                session,
                overrides.GetValueOrDefault(match.Id),
                standings[match.Id],
                interruptions[match.Id],
                readings != null && session != null && match.ReplaySha256.Length == 0
                    ? SavedWinner(session, readings[session.Id])
                    : null
            );
            resolved.Add(result);
            if (session != null)
                matchesBySession[session.Id] = result;
        }
        Matches = resolved.AsReadOnly();
        observedElo = readings == null ? [] : IndexObservedElo(readings, maps, reviewed);
        Families = Array.AsReadOnly(
            resolved
                .GroupBy(m => m.Match.Family)
                .Where(g => g.Select(m => m.Match.Pool).Distinct().Skip(1).Any())
                .Select(g => g.Key)
                .Order(StringComparer.Ordinal)
                .ToArray()
        );
        byPlayer = resolved
            .SelectMany(m => m.Match.Players.Select(p => (Game: m, Player: p)))
            .GroupBy(x => Key(x.Player.BattleTag))
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        var eligible = resolved.Where(m => m.Result != MatchResultKind.Excluded).Select(m => m.Match).ToArray();
        lastSeen = eligible
            .SelectMany(m => m.Players.Select(p => (Key: Key(p.BattleTag), Seen: m.SavedUtc)))
            .Concat(sightings.Select(s => (Key(s.BattleTag), s.SeenUtc)))
            .GroupBy(x => x.Item1)
            .ToDictionary(g => g.Key, g => g.Max(x => x.Item2), StringComparer.Ordinal);
        Players = Array.AsReadOnly(
            eligible
                .SelectMany(m => m.Players.Select(p => p.BattleTag))
                .Concat(sightings.Select(s => s.BattleTag))
                .DistinctBy(Key)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray()
        );
        localRatings = new(resolved);
        IndexEloSessions(observedGames ?? [], pauses ?? []);
    }

    // Replays and observed sessions have independent stable IDs. Join on the complete roster,
    // the map and the ending time in both directions. Ambiguity leaves the evidence on its session.
    List<RecordedMatch> LinkSessions(RecordedMatch[] replays, IReadOnlyList<PostGameSession> sessions)
    {
        List<RecordedMatch> projected = [];
        if (sessions.Count == 0)
            return projected;
        var windows = replays.ToLookup(m => m.SavedUtc.ToUnixTimeSeconds() / 120);
        var candidates = new Dictionary<string, RecordedMatch[]>();
        foreach (var session in sessions)
        {
            var players = session.Players;
            var ends =
                session.Scoreboard == null
                    ? new[] { session.EndedUtc }
                    : new[] { session.EndedUtc, session.Scoreboard.CapturedUtc };
            var buckets = ends.Select(e => e.ToUnixTimeSeconds() / 120)
                .SelectMany(w => new[] { w - 1, w, w + 1 })
                .Distinct();
            candidates[session.Id] = buckets
                .SelectMany(w => windows[w])
                .Where(m =>
                    m.SavedUtc >= session.StartedUtc
                    && ends.Any(e => Math.Abs((e - m.SavedUtc).TotalSeconds) <= 120)
                    && SameMap(m, session)
                    && m.Players.Count == players.Count
                    && players
                        .Where(p => p.Identity != null)
                        .All(p => m.Players.Any(r => Key(r.BattleTag) == p.Identity!.Key))
                )
                .ToArray();
        }
        var claims = candidates.Values.SelectMany(g => g).ToLookup(m => m.Id);
        var index = replays.Select((m, i) => (m.Id, i)).ToDictionary(x => x.Id, x => x.i);
        foreach (var session in sessions)
        {
            if (session.AsMatch() is not { } observed)
                continue;
            var possible = candidates[session.Id];
            matchesBySession[session.Id] = null;
            if (possible.Length == 0)
            {
                projected.Add(observed);
                sessionsByMatch[session.Id] = LegionScoreboard.RestoreColumns(session);
            }
            else if (
                possible is [var replay]
                && claims[replay.Id].Count() == 1
                && session.Players.All(p =>
                    p.Identity != null
                    && replay.Players.Any(r =>
                        Key(r.BattleTag) == p.Identity.Key && (!replay.TeamsReliable || p.Team == r.Team)
                    )
                )
            )
            {
                sessionsByMatch[replay.Id] = LegionScoreboard.RestoreColumns(session, replay);
                if (replay.MapSha1.Length == 0)
                    replays[index[replay.Id]] = replay = replay with { MapSha1 = session.MapSha1 };
                if (!replay.TeamsReliable || session.Scoreboard != null && !Replays.LegionReplayMaps.IsLegion(replay))
                {
                    bool keepProfile = session.Scoreboard == null && Replays.LegionReplayMaps.IsLegion(replay);
                    replays[index[replay.Id]] = replay with
                    {
                        CounterProfile = keepProfile ? replay.CounterProfile : observed.CounterProfile,
                        Pool = keepProfile ? replay.Pool : observed.Pool,
                        TeamEvidence = observed.TeamEvidence,
                        TeamsReliable = observed.TeamsReliable,
                        Players = Array.AsReadOnly(
                            replay
                                .Players.Select(p =>
                                    p with
                                    {
                                        Team = observed
                                            .Players.Single(o =>
                                                string.Equals(
                                                    o.BattleTag,
                                                    p.BattleTag,
                                                    StringComparison.OrdinalIgnoreCase
                                                )
                                            )
                                            .Team,
                                    }
                                )
                                .ToArray()
                        ),
                    };
                }
            }
        }
        return projected;
    }

    static bool SameMap(RecordedMatch replay, PostGameSession session)
    {
        if (session.MapSha1.Length > 0 && replay.MapSha1.Length > 0)
            return session.MapSha1 == replay.MapSha1;
        if (session.Scoreboard == null)
            return session.MapFile.Length == 0
                || replay.MapFile.Length == 0
                || MapFileNames.SameRelease(session.MapFile, replay.MapFile);
        var version = Replays.LegionReplayMaps.VersionFor(session.MapSha1, session.MapFile);
        if (version == null)
            return false;
        var replayVersion = Replays.LegionReplayMaps.VersionFor(replay.MapSha1, replay.MapFile);
        return string.Equals(version, replayVersion, StringComparison.OrdinalIgnoreCase);
    }

    sealed record ObservedReading(PostGameSession Session, LegionLiveReceipt Receipt, ObservedCounterResult Result);

    static ILookup<string, ObservedReading> ObservedReadings(
        IReadOnlyList<PostGameSession> sessions,
        IReadOnlyList<LegionLiveReceipt> receipts
    )
    {
        var byMinute = sessions.ToLookup(s => s.EndedUtc.ToUnixTimeSeconds() / 60);
        var readings = new List<ObservedReading>();
        foreach (var receipt in receipts)
        {
            long minute = receipt.EndedUtc.ToUnixTimeSeconds() / 60;
            var candidates = byMinute[minute - 1]
                .Concat(byMinute[minute])
                .Concat(byMinute[minute + 1])
                .Select(s => (Session: s, Result: LegionSaves.Winner(s, receipt)))
                .Where(x => x.Result != null)
                .Take(2)
                .ToArray();
            if (candidates is [var only])
                readings.Add(new(only.Session, receipt, only.Result!));
        }
        return readings.ToLookup(r => r.Session.Id);
    }

    static int? SavedWinner(PostGameSession session, IEnumerable<ObservedReading> readings)
    {
        // A receipt carries SHA-256 and the session carries SHA-1. Require a known
        // pair for this inference, in addition to the roster and both timestamps.
        if (
            session.ScoreConflict
            || readings.Take(2).ToArray() is not [var only]
            || only.Result.Winner is not int winner
            || session.ScoreWinner is int scored && scored != winner
            || Replays.LegionReplayMaps.Find(session.MapSha1)?.Sha256 != only.Receipt.MapSha256
            || session.Players.Any(p => p.IsSelf && p.Identity?.Key != Key(only.Receipt.OwnBattleTag))
        )
            return null;
        return winner;
    }

    Dictionary<string, (DateTimeOffset SavedUtc, int Elo, int Before, string SessionId)[]> IndexObservedElo(
        ILookup<string, ObservedReading> readings,
        IReadOnlyDictionary<string, MapFacts>? maps,
        IReadOnlyDictionary<string, MapReview> reviews
    )
    {
        var points = new List<(string Key, DateTimeOffset SavedUtc, int Elo, int Before, string SessionId)>();
        foreach (var group in readings)
        {
            var session = group.First().Session;
            // A linked replay uses its own evidence and exclusions. A receipt
            // that could describe several replays cannot bypass their review.
            if (
                matchesBySession.TryGetValue(session.Id, out var game)
                    ? game == null || game.Match.ReplaySha256.Length > 0 || game.Result == MatchResultKind.Excluded
                    : ObservedMatchCandidates(session).Any()
            )
                continue;
            if (
                Standing(
                    session.MapSha1,
                    true,
                    maps?.GetValueOrDefault(session.MapSha1),
                    reviews.GetValueOrDefault(session.MapSha1),
                    session.Scoreboard != null
                ).Standing
                is MapStanding.Cheat
                    or MapStanding.Unreviewed
            )
                continue;
            if (LegionSaves.AgreedCounters(session, group.Select(r => r.Result))?.PlayerElo is { } elo)
                points.Add((elo.PlayerKey, session.EndedUtc, elo.After, elo.Before, session.Id));
        }
        return points
            .GroupBy(p => p.Key)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(p => p.SavedUtc).Select(p => (p.SavedUtc, p.Elo, p.Before, p.SessionId)).ToArray()
            );
    }

    public static bool InScope(RecordedMatch match, string? scope) =>
        scope == null || match.Pool == scope || match.Family == scope;

    public ReviewRecord PlayerRecord(BattleTag player, BattleTag? owner)
    {
        WinLoss overall = default,
            together = default,
            against = default;
        int gamesLeft = 0;
        bool split = owner != null && player.Key != owner.Key;
        foreach (var (game, participant) in byPlayer.GetValueOrDefault(player.Key) ?? [])
        {
            if (game.Result != MatchResultKind.Excluded && game.LeftEarly(participant))
                gamesLeft++;
            string? result = game.RecordResultFor(participant);
            if (!PlayerMatchResult.IsWinOrLoss(result))
                continue;
            bool won = result == PlayerMatchResult.Win;
            overall = overall.Add(won);
            if (!split)
                continue;
            var me = game.Match.Players.FirstOrDefault(p => Key(p.BattleTag) == owner!.Key);
            if (me == null)
                continue;
            if (me.Team == participant.Team)
                together = together.Add(won);
            else
                against = against.Add(won);
        }
        return new(overall, split ? together : null, split ? against : null) { GamesLeft = gamesLeft };
    }

    struct ResultTotals
    {
        public int Seen,
            Wins,
            Losses,
            Draws;
        public readonly int Unresolved => Seen - Wins - Losses - Draws;

        public void Add(string? result)
        {
            Seen++;
            switch (result)
            {
                case PlayerMatchResult.Win:
                    Wins++;
                    break;
                case PlayerMatchResult.Loss:
                    Losses++;
                    break;
                case PlayerMatchResult.Draw:
                    Draws++;
                    break;
            }
        }
    }

    public PlayerMatchSummary Summary(BattleTag tag, string? pool, BattleTag? self)
    {
        // "pool" is a version's pool or a family name; a family covers all its versions.
        bool family = pool != null && Families.Contains(pool);
        bool compare = self != null && self.Key != tag.Key;
        ResultTotals personal = default,
            together = default,
            against = default;
        int earlyExits = 0,
            disconnects = 0;
        int conflicts = 0,
            teams = 0,
            held = 0;
        foreach (var (game, player) in byPlayer.GetValueOrDefault(tag.Key) ?? [])
        {
            if (game.Result == MatchResultKind.Excluded || !InScope(game.Match, pool))
                continue;
            var result = game.RecordResultFor(player);
            personal.Add(result);
            // Explain each gap once. Only attribute it to map review if
            // there is a personal outcome to count when the map is accepted.
            if (result == null)
            {
                if (game.SourceKind == MatchSourceKind.Conflict)
                    conflicts++;
                else if (!game.Match.TeamsReliable)
                    teams++;
                else if (game.HeldForMapReview && PlayerMatchResult.IsKnown(game.ResultFor(player)))
                    held++;
            }
            if (game.LeftEarly(player))
                earlyExits++;
            if (player.DisconnectReported)
                disconnects++;

            // Together and against describe the user's record in these encounters.
            if (!compare || !game.Match.TeamsReliable)
                continue;
            var me = game.Match.Players.FirstOrDefault(p => Key(p.BattleTag) == self!.Key);
            if (me == null)
                continue;
            string? mine = game.RecordResultFor(me);
            if (player.Team == me.Team)
                together.Add(mine);
            else
                against.Add(mine);
        }
        var myTotals = compare ? localRatings.Record(self!.Key, pool) : default;
        double? rating = localRatings.Latest(tag.Key, pool, family);
        DateTimeOffset? seen = LastSeen(tag);
        return new(
            tag.Display,
            pool ?? "All maps",
            personal.Seen,
            personal.Wins,
            personal.Losses,
            personal.Draws,
            personal.Unresolved,
            rating,
            seen,
            together.Seen,
            together.Wins,
            together.Losses,
            together.Draws,
            against.Seen,
            against.Wins,
            against.Losses,
            against.Draws,
            myTotals.Wins - together.Wins,
            myTotals.Losses - together.Losses
        )
        {
            EarlyExits = earlyExits,
            DisconnectRecords = disconnects,
            ConflictingResults = conflicts,
            UnconfirmedTeams = teams,
            AwaitingMapReview = held,
        };
    }
}
