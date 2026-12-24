using System.Text.Json;
using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed record PostGameSession(
    string Id,
    string MapFile,
    DateTimeOffset StartedUtc,
    DateTimeOffset EndedUtc,
    IReadOnlyList<LobbyPlayer> Players
)
{
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
    public IReadOnlyList<OpenPlayerSlot>? OpenSlots { get; init; }
    public string LobbyName { get; init; } = "";
    public string MapName { get; init; } = "";
    public string Host { get; init; } = "";
    public string MapSha1 { get; init; } = "";

    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault
    )]
    public BoardCaptureStatus BoardStatus { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault
    )]
    public bool MissedStart { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault
    )]
    public bool MapSha1FromRecording { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
    public SelectedListingEvidence? BeforeJoin { get; init; }
    public int? ScoreWinner { get; init; }
    public bool ScoreConflict { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
    public LegionScoreboard? Scoreboard { get; init; }

    // Build the ledger entry from the original observation. Never write it to the
    // replay collection or invent a file identity, map result or player rating.
    internal RecordedMatch? AsMatch()
    {
        if (Scoreboard != null)
            return LegionScoreboard.AsMatch(this);
        if (
            Players.Any(p => p.IsObserver || p.Identity == null)
            || Players.DistinctBy(p => p.Identity!.Key).Count() != Players.Count
            || Players.Select(p => p.Team).Distinct().Count() != 2
        )
            return null;

        var map = Replays.LegionReplayMaps.Find(MapSha1);
        bool legion = map != null && Players.Count <= 8 && Players.All(p => p.Team is 0 or 1);
        string name = MapName.Length > 0 ? MapName : MapFileNames.Leaf(MapFile);
        if (name.Length == 0)
            name = "Unknown map";
        string pool =
            legion ? "Legion TD · " + map!.Version
            : MapSha1.Length > 0 ? "Map " + MapSha1
            : name;
        var players = Players
            .Select(p => new MatchPlayer(
                p.Identity!.Display,
                p.PlayerId,
                p.Team,
                p.ColorIndex ?? -1,
                null,
                null,
                null,
                null,
                false
            )
            {
                Slot = p.Slot,
            })
            .ToArray();
        return new(
            Id,
            "",
            "",
            EndedUtc,
            EndedUtc,
            name,
            MapSha1,
            pool,
            legion ? Replays.LegionReplayMaps.ObservedProfile : "",
            MissedStart ? 0 : (long)(EndedUtc - StartedUtc).TotalMilliseconds,
            true,
            MissedStart ? "Teams from the active recording." : "Teams from the observed lobby.",
            Array.AsReadOnly(players),
            null,
            ScoreWinner.HasValue
                ? "Warcraft reported a winner for the complete roster."
                : "No winner was confirmed by the game."
        )
        {
            MapFile = MapFile,
            LobbyName = LobbyName,
            Host = Host,
            OpenSlots = OpenSlots,
        };
    }

    internal PostGameSession WithMissingColorsFrom(IReadOnlyList<LobbyPlayer> roster)
    {
        LobbyPlayer[]? updated = null;
        for (int i = 0; i < Players.Count; i++)
        {
            var player = Players[i];
            if (player.ColorIndex.HasValue || player.Identity == null || player.IsObserver)
                continue;
            if (
                roster.FirstOrDefault(p => p.Identity == player.Identity && p.Team == player.Team)?.ColorIndex
                is int color
            )
            {
                updated ??= Players.ToArray();
                updated[i] = player with { ColorIndex = color };
            }
        }
        return updated == null ? this : this with { Players = updated };
    }

    // Shown text. The stored names keep whatever the game sent, colour markup included.
    [System.Text.Json.Serialization.JsonIgnore]
    public string Title
    {
        get
        {
            if (LobbyName.Length > 0)
                return GameText.Plain(LobbyName);
            if (MapName.Length > 0)
                return GameText.Plain(MapName);
            return GameText.Plain(Path.GetFileName(MapFile.Replace('\\', '/')));
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string MapAndHost =>
        string.Join(
            " · ",
            new[] { GameText.Plain(MapName), Host.Length > 0 ? "Host " + GameText.Plain(Host) : "" }.Where(s =>
                s.Length > 0
            )
        );

    /// <param name="legion">Whether Legion was identified from the matching replay or the user's save.</param>
    public string TeamResult(int winner, bool? legion = null)
    {
        bool namedSides =
            (legion ?? Replays.LegionReplayMaps.Find(MapSha1) != null) && Players.All(p => p.Team is 0 or 1);
        if (namedSides)
            return winner == 0 ? "West won" : "East won";
        return $"Team {winner + 1} won";
    }

    public string ObservedResult(ObservedCounterResult? counters)
    {
        if ((ScoreWinner ?? counters?.Winner) is int side)
            return TeamResult(side, counters != null ? true : null);
        return counters?.EarlyLeaverKey != null ? "Team result unresolved" : "Result pending";
    }
}

// Observe existing menu/roster broadcasts only. No additional game reads.
public sealed class PostGameReviewTracker
{
    PlayerRosterSnapshot? lobby;
    PostGameSession? active;
    long generation = -1;
    bool played;
    MenuSnapshot lobbyMenu = new();
    public PostGameSession? Active => active;

    internal void RecordBoardStatus(BoardCaptureStatus status)
    {
        if (active is { Scoreboard: null } game && game.BoardStatus != status)
            active = game with { BoardStatus = status };
    }

    internal PostGameSession? AttachScoreboard(
        DateTimeOffset capturedUtc,
        IReadOnlyList<LegionScoreboardRow> rows,
        LegionBoardTable? table,
        out int identifiedRows
    )
    {
        identifiedRows = 0;
        if (active == null)
            return null;
        var identified = LegionScoreboard.IdentifiedRows(active, rows);
        identifiedRows = identified.Count;
        if (identified.Count == 0)
        {
            RecordBoardStatus(BoardCaptureStatus.Unidentified);
            return null;
        }
        var updated = LegionScoreboard.Attach(active, capturedUtc, identified, table);
        if (ReferenceEquals(active, updated))
            return null;
        return active = updated with { BoardStatus = BoardCaptureStatus.Captured };
    }

    public PostGameSession? Latest { get; private set; }

    internal void Recover(
        MenuSnapshot menu,
        PlayerRosterSnapshot roster,
        long processGeneration,
        DateTimeOffset now,
        LobbyVisit? visit,
        PostGameSession? earlier
    )
    {
        var members = roster.Players.Where(p => !p.IsObserver).ToArray();
        if (members.Length < 2 || members.Select(p => p.Team).Distinct().Count() != 2)
            return;
        var savedId = visit?.Recovery?.ActiveSessionId;
        generation = processGeneration;
        active =
            earlier != null
                ? earlier.WithMissingColorsFrom(members) with
                {
                    EndedUtc = default,
                }
                : new(
                    Guid.TryParseExact(savedId, "N", out _) ? savedId! : menu.RecordingKey[..32],
                    menu.MapFile,
                    visit?.Recovery?.SessionStartedUtc ?? visit?.ObservedStartUtc ?? now,
                    default,
                    members
                )
                {
                    OpenSlots = roster.OpenSlots,
                    LobbyName = menu.LobbyName,
                    MapName = menu.MapName,
                    Host = menu.Host,
                    MapSha1 = menu.RecordingSha1,
                    BeforeJoin = menu.BeforeJoin,
                    MissedStart = visit?.ObservedStartUtc == null,
                    MapSha1FromRecording = menu.LobbySha1.Length == 0,
                };
        played = menu.Phase == MenuPhase.Playing;
    }

    public PostGameSession? Observe(
        MenuPhase phase,
        PlayerRosterSnapshot roster,
        long processGeneration,
        DateTimeOffset now,
        MenuSnapshot? menu = null
    )
    {
        if (generation != processGeneration)
        {
            generation = processGeneration;
            lobby = null;
            active = null;
            played = false;
        }
        if (phase == MenuPhase.Unknown)
            return menu?.GameExited == true ? FinishGame(now) : null;
        PostGameSession? ended = null;
        if (
            active != null
            && played
            && phase is MenuPhase.Results or MenuPhase.Menus or MenuPhase.Browser or MenuPhase.Lobby
        )
        {
            ended = FinishGame(now);
        }
        if (phase == MenuPhase.Lobby)
        {
            if (
                lobby?.Revision == roster.Revision
                && menu != null
                && lobbyMenu.LobbyName == menu.LobbyName
                && lobbyMenu.Host == menu.Host
                && lobbyMenu.MapName == menu.MapName
                && lobbyMenu.LobbySha1 == menu.LobbySha1
                && lobbyMenu.LobbyStay == menu.LobbyStay
                && lobbyMenu.BeforeJoin == menu.BeforeJoin
            )
                return ended;
            lobbyMenu = menu ?? new();
            lobby =
                !roster.Frozen && roster.ObservedUtc != null
                    ? roster with
                    {
                        Players = Array.AsReadOnly(roster.Players.Where(p => !p.IsObserver).ToArray()),
                    }
                    : null;
            if (!played)
                active = null; // A cancelled loading/countdown is not a completed match.
        }
        else if (phase is MenuPhase.Loading or MenuPhase.Playing)
        {
            if (
                active == null
                && lobby is { Players.Count: >= 2 }
                && lobby.Players.Select(p => p.Team).Distinct().Count() == 2
            )
                active = new(Guid.NewGuid().ToString("N"), lobby.MapFile, now, default, lobby.Players)
                {
                    OpenSlots = lobby.OpenSlots,
                    LobbyName = lobbyMenu.LobbyName,
                    MapName = lobbyMenu.MapName,
                    Host = lobbyMenu.Host,
                    MapSha1 = lobbyMenu.LobbySha1,
                    BeforeJoin = lobbyMenu.BeforeJoin,
                };
            if (active != null && phase == MenuPhase.Playing)
                played = true;
        }
        else if (!played)
        {
            active = null;
            lobby = null;
        }
        return ended;
    }

    public PostGameSession? FinishGame(DateTimeOffset now)
    {
        var ended = active != null && played ? active with { EndedUtc = now } : null;
        if (ended != null)
            Latest = ended;
        active = null;
        lobby = null;
        played = false;
        return ended;
    }

    // The score packet can follow SCORE_SCREEN, after the session was closed.
    public void ApplyScore(string json, DateTimeOffset now)
    {
        if (
            Latest is not { } game
            || game.ScoreConflict
            || now < game.EndedUtc
            || now - game.EndedUtc > TimeSpan.FromMinutes(2)
        )
            return;
        if (!TryReadLiveScore(json, game.Players, out int? winner))
            return;

        if (winner == null || (game.ScoreWinner != null && game.ScoreWinner != winner))
            Latest = game with { ScoreWinner = null, ScoreConflict = true };
        else if (game.ScoreWinner != winner)
            Latest = game with { ScoreWinner = winner };
    }

    // A complete live score report can be valid evidence even when its results conflict and winner is null.
    static bool TryReadLiveScore(string json, IReadOnlyList<LobbyPlayer> players, out int? winner)
    {
        winner = null;
        using var doc = JsonDocument.Parse(json, new() { MaxDepth = 32 });
        var root = doc.RootElement;
        if (
            root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(MenuMessage.TypeProperty, out var type)
            || !type.ValueEquals(MenuMessageTypes.UpdateScoreInfo)
        )
            return false;

        if (!TryReadObject(root, MenuMessage.PayloadProperty, out var payload))
            return false;
        if (!TryReadObject(payload, "scoreInfo", out var score))
            return false;
        if (!TryReadObject(score, "mapInfo", out var map))
            return false;
        if (!map.TryGetProperty("isReplay", out var replay) || replay.ValueKind != JsonValueKind.False)
            return false;
        if (
            !score.TryGetProperty("players", out var rows)
            || rows.ValueKind != JsonValueKind.Array
            || rows.GetArrayLength() > 32
        )
            return false;

        var seen = new HashSet<string>();
        var wins = new HashSet<int>();
        var losses = new HashSet<int>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("isAi", out var ai))
                return false;
            if (ai.ValueKind == JsonValueKind.True)
                continue;
            if (ai.ValueKind != JsonValueKind.False)
                return false;

            if (!row.TryGetProperty("battleTag", out var tag) || tag.ValueKind != JsonValueKind.String)
                return false;
            if (!BattleTag.TryParse(tag.GetString(), out var id) || !seen.Add(id!.Key))
                return false;

            if (
                !row.TryGetProperty("teamIndex", out var team)
                || team.ValueKind != JsonValueKind.Number
                || !team.TryGetInt32(out int side)
            )
                return false;
            if (!players.Any(p => p.Identity == id && p.Team == side))
                return false;

            if (
                !row.TryGetProperty("won", out var won)
                || won.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            )
                return false;
            (won.GetBoolean() ? wins : losses).Add(side);
        }
        if (seen.Count != players.Count)
            return false;

        if (wins.Count == 1 && losses.Count == 1 && !wins.Overlaps(losses))
            winner = wins.Single();
        return true;

        static bool TryReadObject(JsonElement parent, string key, out JsonElement value) =>
            parent.TryGetProperty(key, out value) && value.ValueKind == JsonValueKind.Object;
    }

    public static ResolvedMatch? FindMatch(PostGameSession session, IEnumerable<ResolvedMatch> matches)
    {
        var candidates = Matching(session, matches).Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    internal static IEnumerable<ResolvedMatch> Matching(PostGameSession session, IEnumerable<ResolvedMatch> matches)
    {
        var tags = session
            .Players.Where(p => p.Identity != null)
            .Select(p => p.Identity!.Key)
            .ToHashSet(StringComparer.Ordinal);
        if (tags.Count < 2)
            return [];
        return matches.Where(m =>
            m.Match.SavedUtc >= session.StartedUtc
            && m.Match.SavedUtc <= session.EndedUtc.AddMinutes(2)
            && m.Match.Players.Count == session.Players.Count
            && (
                session.MapSha1.Length == 0
                || m.Match.MapSha1.Equals(session.MapSha1, StringComparison.OrdinalIgnoreCase)
            )
            && tags.IsSubsetOf(m.Match.Players.Select(p => MatchLedger.Key(p.BattleTag)))
        );
    }
}

public readonly record struct WinLoss(int Wins, int Losses)
{
    public WinLoss Add(bool won) => won ? this with { Wins = Wins + 1 } : this with { Losses = Losses + 1 };

    public override string ToString() => $"{Wins}–{Losses}";
}

public sealed record ReviewRecord(WinLoss Overall, WinLoss? WithOwner, WinLoss? AgainstOwner)
{
    public int GamesLeft { get; init; }
}

public sealed record MatchReviewPlayer(
    string Name,
    BattleTag? Identity,
    int Team,
    string Result,
    string Departure,
    string GameElo,
    string LocalSkill,
    bool IsOwner = false
)
{
    public int? Slot { get; init; }
    public int? ColorIndex { get; init; }
    public bool HasReportedElo { get; init; } = true;
    public ReviewRecord? Record { get; init; }
    public DateTimeOffset? LastEloDate { get; init; }
    public string EloEvidence { get; init; } = "";
    public string PriorEloSource { get; init; } = "";
    public LegionScoreboardRow? Scoreboard { get; init; }
    public GameEloReport? Evidence { get; init; }
    public string RosterElo =>
        LastEloDate != null ? GameElo + " (last)" : Evidence?.Compact ?? (HasReportedElo ? GameElo : "—");

    internal MatchReviewPlayer WithElo(GameEloReport report) =>
        this with
        {
            Evidence = report,
            HasReportedElo = report.Elo.HasValue,
            GameElo =
                report.Elo.HasValue ? report.Formatted
                : Result == PlayerMatchResult.Ignored ? "Ignored"
                : "Not reported",
            EloEvidence = report.Help,
        };

    public string EloHelp
    {
        get
        {
            if (LastEloDate is { } date)
                return $"Last known ELO from {date.ToLocalTime():g}. {PriorEloSource}\n{EloEvidence}".TrimEnd();
            return EloEvidence.Length > 0 ? EloEvidence : GameElo;
        }
    }

    public MatchReviewPlayer WithRatingHistory(MatchLedger? ledger, DateTimeOffset? through = null)
    {
        if (HasReportedElo || LastEloDate.HasValue || Result == PlayerMatchResult.Ignored)
            return this;
        if (Identity is not { } tag || ledger == null)
            return this with
            {
                EloEvidence =
                    Identity == null ? "This player has no verified BattleTag." : "Match history is unavailable.",
            };
        var latest = ledger.GetLatestElo(tag, through);
        if (latest.Elo == null)
            return this with { EloEvidence = EloEvidence.Length == 0 ? latest.Details : EloEvidence };
        return this with
        {
            GameElo = latest.Number,
            LastEloDate = latest.SavedUtc,
            PriorEloSource = Evidence == null ? latest.Details : (latest with { FallbackReason = "" }).Details,
        };
    }
}

public sealed record MatchReviewView(
    string Id,
    string Map,
    string Result,
    string Evidence,
    IReadOnlyList<MatchReviewPlayer> Players,
    bool ReplayAvailable
)
{
    // An empty list means the roster was full. Older games may have no seat data.
    public IReadOnlyList<OpenPlayerSlot>? OpenSlots { get; init; }
    public string MapName { get; init; } = "";
    public string HostName { get; init; } = "";
    public DateTimeOffset? Date { get; init; }
    public string ReplaySha256 { get; init; } = "";
    public string Source { get; init; } = "";
    public bool Counted { get; init; }
    public bool NeedsMapReview { get; init; }
    public bool DiscardedMap { get; init; }
    public string? MapMismatch { get; init; }
    public bool ShortRecording { get; init; }
    public int? WinningSide { get; init; }
    public bool Draw { get; init; }

    /// <summary>True when the two sides have names (West/East) the result text also uses.</summary>
    public bool NamedSides { get; init; }

    public string TeamLabel(int team) => TeamLabel(team, NamedSides);

    public static string TeamLabel(int team, bool namedSides) =>
        team switch
        {
            < 0 => "Teams unconfirmed",
            0 when namedSides => "West",
            1 when namedSides => "East",
            _ => $"Team {team + 1}",
        };

    public MatchReviewView WithRatingHistory(MatchLedger? ledger)
    {
        return this with { Players = Players.Select(p => p.WithRatingHistory(ledger, Date)).ToArray() };
    }

    public static MatchReviewView Waiting(
        PostGameSession session,
        ObservedCounterResult? counters = null,
        string? ownBattleTag = null,
        MapVerdict? standing = null,
        MatchLedger? ledger = null
    )
    {
        var owner = PlayerOwner.Resolve(session.Players, ownBattleTag);
        if (standing is { Standing: MapStanding.Cheat })
            return new(
                session.Id,
                session.Title,
                "Result discarded",
                standing.Reason + MapVerdict.Discarded,
                session
                    .Players.Select(p => new MatchReviewPlayer(
                        p.Name,
                        p.Identity,
                        p.Team,
                        PlayerMatchResult.Ignored,
                        "Not recorded",
                        "Ignored",
                        "—",
                        owner.IsOwner(p.Identity, p.IsSelf)
                    )
                    {
                        HasReportedElo = false,
                        ColorIndex = p.ColorIndex,
                        Slot = p.Slot,
                    })
                    .ToArray(),
                false
            )
            {
                OpenSlots = session.OpenSlots,
                MapName = GameText.Plain(session.MapName),
                HostName = GameText.Plain(session.Host),
                Date = session.EndedUtc,
                Source = "Cheat map",
                DiscardedMap = true,
            };
        var board = standing?.Standing is MapStanding.Official or MapStanding.Accepted or MapStanding.Unreviewed
            ? LegionScoreboard.RestoreColumns(session).Scoreboard
            : null;
        var boardOutcome = session.ScoreConflict ? null : board?.TeamOutcome(LegionScoreboard.AsMatch(session));
        int? winner = session.ScoreWinner ?? counters?.Winner ?? boardOutcome?.Winner;
        bool boardDraw = winner == null && boardOutcome?.Kind == MatchResultKind.Draw;
        const string saveSource = "Your save before and after this game";
        bool pinned = Replays.LegionReplayMaps.Find(session.MapSha1) != null;
        string source;
        string sourceLabel;
        // A review can open before the history write or while a link is ambiguous.
        if (board != null)
        {
            source = "The final scoreboard was captured for this visit. Its results have not been counted separately.";
            sourceLabel = LegionScoreboard.Source;
        }
        else
        {
            if (session.ScoreWinner != null)
            {
                source = "Warcraft score screen";
                sourceLabel = "Score screen";
                if (counters?.EarlyLeaverKey != null)
                    source += " · " + saveSource;
            }
            else if (counters != null)
            {
                source = saveSource;
                sourceLabel = "Player save";
            }
            else
            {
                source = "No result recorded yet";
                sourceLabel = "Observed game";
            }
            if (counters != null)
                source += ". This observation has not been counted separately.";
            if (counters?.EarlyLeaverKey != null)
                source += " You left early, so your record shows a loss.";
        }
        return new(
            session.Id,
            session.Title,
            boardDraw ? "Draw / no contest"
                : winner is int side && boardOutcome?.Winner == side ? session.TeamResult(side, true)
                : session.ObservedResult(counters),
            string.Join(" · ", new[] { session.MapAndHost, source }.Where(s => s.Length > 0)),
            session
                .Players.Select(p =>
                {
                    var elo =
                        counters?.PlayerElo is { } reading && reading.PlayerKey == p.Identity?.Key ? reading : null;
                    var report = ledger?.GetGameElo(session, p.Identity)
                        ?? MatchLedger.SessionElo(session, p.Identity, board, elo);
                    bool left = counters?.EarlyLeaverKey is string leaver && p.Identity?.Key == leaver;
                    if (
                        board?.Rows.FirstOrDefault(r =>
                            string.Equals(r.Name, p.Identity?.Display, StringComparison.OrdinalIgnoreCase)
                        ) is
                        { } row
                    )
                        return new MatchReviewPlayer(
                            p.Name,
                            p.Identity,
                            p.Team,
                            left ? PlayerMatchResult.Loss : row.PersonalResult,
                            row.LeftAtSeconds is int at ? $"Left early at {TimeSpan.FromSeconds(at):h\\:mm\\:ss}"
                                : left ? "Left early"
                                : board.FinishStatus(row.Name) ?? "Not recorded",
                            "",
                            "—",
                            owner.IsOwner(p.Identity, p.IsSelf)
                        )
                        {
                            Slot = p.Slot,
                            ColorIndex = p.ColorIndex,
                            Scoreboard = row,
                        }.WithElo(report);
                    string personalResult;
                    if (left)
                        personalResult = PlayerMatchResult.Loss;
                    else if (winner == null)
                        personalResult = PlayerMatchResult.Unresolved;
                    else
                        personalResult = p.Team == winner ? PlayerMatchResult.Win : PlayerMatchResult.Loss;
                    return new MatchReviewPlayer(
                        p.Name,
                        p.Identity,
                        p.Team,
                        personalResult,
                        left ? "Left early" : "Not yet available",
                        "",
                        "—",
                        owner.IsOwner(p.Identity, p.IsSelf)
                    )
                    {
                        Slot = p.Slot,
                        ColorIndex = p.ColorIndex,
                    }.WithElo(report);
                })
                .ToArray(),
            false
        )
        {
            MapName = GameText.Plain(session.MapName),
            HostName = GameText.Plain(session.Host),
            Date = session.EndedUtc,
            WinningSide = winner,
            OpenSlots = session.OpenSlots,
            Source = sourceLabel,
            Draw = boardDraw,
            NamedSides = (pinned || counters != null) && session.Players.All(p => p.Team is 0 or 1),
        };
    }

    public static MatchReviewView From(
        ResolvedMatch game,
        MatchLedger ledger,
        PostGameSession? observed = null,
        string? ownBattleTag = null
    )
    {
        var owner = PlayerOwner.Resolve(observed?.Players, ownBattleTag);
        bool named = Replays.LegionReplayMaps.IsLegion(game.Match);
        bool replayAvailable = game.Match.ReplaySha256.Length > 0;
        bool scoreOnly =
            game.Result == MatchResultKind.Unknown
            && game.SourceKind == MatchSourceKind.Unresolved
            && observed?.ScoreWinner != null;
        int? winner = null;
        if (scoreOnly)
            winner = observed!.ScoreWinner;
        else if (game.Result == MatchResultKind.TeamWin)
            winner = game.WinnerTeam;
        string result = winner is int side
            ? TeamLabel(side, named) + " won"
            : game.Result switch
            {
                MatchResultKind.Draw => "Draw / no contest",
                MatchResultKind.Excluded when game.Map.Standing == MapStanding.Cheat => "Result discarded",
                MatchResultKind.Excluded => "Ignored",
                _ => "Team result unresolved",
            };
        var ratings = ledger
            .Ratings.Where(r => r.MatchId == game.Match.Id)
            .ToDictionary(r => MatchLedger.Key(r.BattleTag));
        // A linked lobby can retain open seats that were closed by the time
        // Warcraft wrote the replay. Use one complete layout or the other.
        bool useLobby =
            game.Match.OpenSlots is not { Count: > 0 }
            && observed?.OpenSlots != null
            && observed.Players.Count == game.Match.Players.Count
            && game.Match.Players.All(p =>
                observed.Players.Any(member =>
                    member.Team == p.Team
                    && member.Identity != null
                    && string.Equals(member.Identity.Display, p.BattleTag, StringComparison.OrdinalIgnoreCase)
                )
            );
        return new(
            game.Match.Id,
            observed?.Title
                ?? GameText.Plain(game.Match.LobbyName.Length > 0 ? game.Match.LobbyName : game.Match.MapName),
            result,
            (
                observed?.MapAndHost
                ?? string.Join(
                    " · ",
                    new[]
                    {
                        GameText.Plain(game.Match.MapName),
                        game.Match.Host.Length > 0 ? "Host " + GameText.Plain(game.Match.Host) : "",
                    }.Where(s => s.Length > 0)
                )
            )
                + " · "
                + game.Match.SavedUtc.ToLocalTime().ToString("g")
                + " · "
                + game.Source
                + " · "
                + game.Detail
                + (game.OwnLeaveOnly ? $" · early leave counts as {game.Match.FinalSave!.BattleTag}'s loss" : ""),
            game.Match.Players.OrderBy(p => p.Team)
                .ThenBy(p => p.Color)
                .Select(p =>
                {
                    BattleTag.TryParse(p.BattleTag, out var tag);
                    string departure;
                    if (game.LeftEarly(p))
                        departure = p.DisconnectReported ? "Left early · DC reported" : "Left early";
                    else if (p.DisconnectReported)
                        departure = "DC / unknown outcome reported";
                    else
                        departure =
                            game.ScoreboardFor(p) is { } observedRow
                            && game.Scoreboard?.FinishStatus(observedRow.Name) is string finish
                                ? finish
                            : replayAvailable ? "No early departure recorded"
                            : "Not recorded";
                    if (game.DepartureMilliseconds(p) is { } at)
                        departure += $" at {TimeSpan.FromMilliseconds(at):h\\:mm\\:ss}";
                    string skill =
                        tag != null && ratings.TryGetValue(tag.Key, out var point)
                            ? $"{point.Before:0} → {point.After:0}"
                            : "—";
                    bool ignored = game.Result == MatchResultKind.Excluded;
                    var report = ledger.GetGameElo(game, p);
                    var member = observed?.Players.FirstOrDefault(player => tag != null && player.Identity == tag);
                    var review = new MatchReviewPlayer(
                        p.BattleTag,
                        tag,
                        game.Match.TeamsReliable ? p.Team : -1,
                        game.ResultFor(p),
                        departure,
                        "",
                        skill,
                        owner.IsOwner(tag)
                    )
                    {
                        Slot = useLobby ? member?.Slot : p.Slot,
                        ColorIndex = p.Color >= 0 ? p.Color : member?.ColorIndex,
                        Scoreboard = ignored ? null : game.ScoreboardFor(p),
                    };
                    return review.WithElo(report);
                })
                .ToArray(),
            replayAvailable
        )
        {
            NamedSides = named,
            ReplaySha256 = game.Match.ReplaySha256,
            MapName = GameText.Plain(string.IsNullOrEmpty(observed?.MapName) ? game.Match.MapName : observed.MapName),
            HostName = GameText.Plain(string.IsNullOrEmpty(observed?.Host) ? game.Match.Host : observed.Host),
            Date = game.Match.SavedUtc,
            OpenSlots = useLobby ? observed?.OpenSlots : game.Match.OpenSlots,
            Draw = game.Result == MatchResultKind.Draw,
            Source = scoreOnly ? "Score screen" : game.Source,
            Counted = game.CountsAnyPersonal,
            NeedsMapReview = game.HeldForMapReview,
            DiscardedMap = game.Map.Standing == MapStanding.Cheat,
            ShortRecording = game.ShortRecording,
            WinningSide = winner,
        };
    }
}
