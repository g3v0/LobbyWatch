using System.Text.Json;
using LobbyWatch;
using LobbyWatch.Replays;
using Wc3.SimpleApi;

static class ScoreboardHistoryTests
{
    public static void Run(
        string root,
        RecordedMatch fixture,
        Action<bool, string> check,
        Action<Action, string> reject
    )
    {
        var map = LegionReplayMaps.Supported.Single(m => m.Version == "11.5-beta2");
        var replay = fixture with
        {
            MapSha1 = map.Sha1,
            MapFile = "Legion_TD_11.5-beta2_Team_OZE.w3x",
            CounterProfile = LegionReplayMaps.CounterProfile,
            Pool = "Legion TD · 11.5-beta2",
            Players =
            [
                fixture.Players[0],
                fixture.Players[1],
                fixture.Players[0] with
                {
                    BattleTag = "Gamma#1234",
                    PlayerId = 3,
                    Color = 1,
                },
            ],
        };
        var players = replay
            .Players.Select(p =>
            {
                BattleTag.TryParse(p.BattleTag, out var tag);
                return new LobbyPlayer(p.Color, p.PlayerId, p.Team, p.BattleTag, tag, false, false, "", "");
            })
            .ToArray();
        var session = new PostGameSession(
            Guid.NewGuid().ToString("N"),
            replay.MapFile,
            replay.SavedUtc.AddMinutes(-30),
            replay.SavedUtc,
            players
        )
        {
            MapName = "Legion TD 11.5-beta2",
            MapSha1 = map.Sha1,
        };
        var captured = replay.SavedUtc.AddSeconds(-10);
        LegionScoreboardRow[] rows =
        [
            new("Alpha", "Win", 1500, -5),
            new("Beta", "Loss", 1340, 12),
            new("Gamma", "Loss", 1000, 0),
        ];
        foreach (
            var (capture, expected) in new[]
            {
                (BoardCaptureStatus.Polled, EloGap.NoBoard),
                (BoardCaptureStatus.UnsupportedBuild, EloGap.UnsupportedBuild),
                (BoardCaptureStatus.ReadFailed, EloGap.ReadFailed),
                (BoardCaptureStatus.Unidentified, EloGap.Identity),
                (BoardCaptureStatus.Unknown, EloGap.Unknown),
            }
        )
        {
            string recording = Path.Combine(root, $"board-status-{capture}.json");
            var archive = new MatchHistoryStore(recording);
            archive.RecordSession(session with { BoardStatus = capture });
            var report = new MatchHistoryStore(recording).Snapshot.GetLatestElo(players[0].Identity!);
            check(
                report.Gap == expected && !report.ReplayLinked && report.Elo == null,
                $"scoreboard capture status {capture} survives restart without an inferred cause"
            );
        }
        var paused = new MatchHistoryStore(Path.Combine(root, "pause.json"));
        paused.RecordMonitoringPause(session, captured);
        paused.Import([replay]);
        check(
            paused.Snapshot.GetLatestElo(players[0].Identity!).Gap == EloGap.MonitoringDisabled
                && paused.ObservedGames.Count == 0,
            "a recorded pause explains the missing reading without creating a finished game"
        );
        foreach (
            var (raw, expected) in new (string?, EloGap)[]
            {
                (null, EloGap.NoEloRow),
                ("", EloGap.EmptyCell),
                ("N/A", EloGap.EmptyCell),
                ("???", EloGap.InvalidCell),
            }
        )
        {
            string[][] fields =
            [
                ["", "Alpha", "Beta", "Gamma"],
                ["Winner/Loser", "Win", "Loss", "Loss"],
                [raw == null ? "Win Streak" : "ELO", raw ?? "1", "N/A", "N/A"],
            ];
            var boardWithGap = LegionScoreboard.Attach(
                session,
                captured,
                [new("Alpha", "Win", null, null)],
                new LegionBoardTable(fields)
            );
            var gaps = new MatchLedger([], [], [], observedGames: [boardWithGap]);
            check(gaps.GetLatestElo(players[0].Identity!).Gap == expected, $"attributable scoreboard gap {expected}");
        }
        CheckStorageVersions(root, replay, session, captured, rows, check);
        CheckFullTable(root, replay, session, captured, check, reject);
        CheckUnicodeNames(root, replay, session, captured, check, reject);
        string path = Path.Combine(root, "scoreboard-history.json");
        var store = new MatchHistoryStore(path);
        store.RecordScoreboard(session with { EndedUtc = default }, captured, [rows[1]]);
        var game = store.Snapshot.Matches.Single();
        check(
            game.Match.ReplaySha256.Length == 0
                && game.Result == MatchResultKind.Unknown
                && game.Scoreboard!.Rows.Count == 1
                && store.Snapshot.PlayerRecord(players[1].Identity!, null).Overall.Losses == 1
                && store.Snapshot.Ratings.Count == 1,
            "a partial final board counts only the named player's explicit result without a replay"
        );
        store.RecordSession(session);
        store.RecordScoreboard(session with { EndedUtc = captured }, captured, rows);
        store = new(path);
        game = store.Snapshot.Matches.Single();
        check(
            store.ObservedGames.Single().EndedUtc == replay.SavedUtc
                && store.ObservedGames.Single().Scoreboard!.Rows.Count == 3
                && game.Source == LegionScoreboard.Source
                && game.WinnerTeam == 0
                && game.ResultFor(game.Match.Players[2]) == "Loss"
                && game.ScoreboardFor(game.Match.Players[1])!.ResultingElo == 1352
                && store.Snapshot.LatestElo(players[0].Identity!)?.Elo == 1495,
            "the final board survives reload, preserves the definitive end, and separates ELO from individual results"
        );
        var existing = store.ObservedGames.Single();
        check(
            ReferenceEquals(existing, LegionScoreboard.Attach(existing, captured.AddSeconds(1), [rows[0]]))
                && File.ReadAllText(path).Contains("\"SchemaVersion\":6"),
            "duplicate or partial repeat is idempotent and older writers cannot drop scoreboard fields"
        );
        reject(
            () => store.RecordScoreboard(session, captured, [rows[1] with { Change = 11 }]),
            "reject conflicting repeat"
        );
        reject(
            () =>
                store.RecordScoreboard(session with { StartedUtc = session.StartedUtc.AddSeconds(1) }, captured, rows),
            "reject reuse of session ID"
        );
        reject(
            () => store.RecordScoreboard(session, captured, [rows[0] with { Name = "Alpha#6789" }]),
            "reject mismatched full tag"
        );
        reject(
            () => store.RecordScoreboard(session, captured, [rows[1], rows[1] with { Name = "Beta#1234" }]),
            "reject duplicate aliases"
        );
        reject(
            () => store.RecordScoreboard(session, captured, [rows[0] with { StartingElo = int.MaxValue, Change = 1 }]),
            "reject arithmetic overflow"
        );
        reject(
            () => LegionScoreboard.Attach(session, captured, [rows[0] with { Result = "win" }]),
            "reject an unrecognized personal result label"
        );
        BattleTag.TryParse("Alpha#6789", out var other);
        var ambiguous = session with
        {
            Players = [players[0], players[1], players[2] with { Name = other!.Display, Identity = other }],
        };
        reject(() => LegionScoreboard.Attach(ambiguous, captured, rows), "never guess a duplicate nickname");
        check(
            LegionScoreboard.IdentifiedRows(ambiguous, rows) is [{ Name: "Beta#1234" }]
                && LegionScoreboard
                    .Attach(ambiguous, captured, [rows[0] with { Name = other.Display }])
                    .Scoreboard!.Rows[0]
                    .Name == other.Display,
            "ambiguous and unknown columns leave unique players available; a full tag can distinguish shared nicknames"
        );
        store.Decide(session.Id, MatchResultKind.Excluded);
        store.Import([replay]);
        store.Import([replay]);
        game = store.Snapshot.Matches.Single();
        check(
            game.Match.Id == replay.Id
                && game.Result == MatchResultKind.Excluded
                && game.Scoreboard!.Rows.Count == 3
                && store.Snapshot.Ratings.Count == 0
                && store.Snapshot.LatestElo(players[0].Identity!) == null,
            "a later replay retains the scoreboard and prior ignore decision without duplicating the match"
        );
        store.Decide(replay.Id, null);
        store.Import([replay with { ExplicitWinnerTeam = 0 }]);
        game = store.Snapshot.FindObservedMatch(session)!;
        check(
            game.Match.Id == replay.Id
                && game.Scoreboard!.Rows.Count == 3
                && store.Snapshot.PlayerRecord(players[0].Identity!, null).Overall.Wins == 1
                && store.Snapshot.Ratings.Count == 3,
            "reparse retains one set of individual records"
        );
        store.Decide(replay.Id, MatchResultKind.TeamWin, 0);
        check(
            store.Snapshot.PlayerRecord(players[2].Identity!, null).Overall.Losses == 1,
            "confirming the team winner preserves a teammate's scoreboard loss"
        );
        store.Decide(replay.Id, MatchResultKind.TeamWin, 1);
        var oppositeReview = store.Snapshot.Matches.Single();
        check(
            oppositeReview.ResultFor(replay.Players[0]) == "Loss"
                && oppositeReview.ResultFor(replay.Players[1]) == "Win"
                && oppositeReview.ReportedEndElo(replay.Players[1]) == 1352,
            "reviewing the opposite team as winner overrides the board's personal results and preserves its ELO"
        );
        var directReview = new ResolvedMatch(replay, MatchResultKind.TeamWin, 1, "Your review", "Fixture review")
        {
            Scoreboard = oppositeReview.Scoreboard,
        };
        var customSource = directReview with { Source = "Fixture observation" };
        var (_, _, _, copiedLabel, _) = customSource;
        check(
            copiedLabel == "Fixture observation"
                && customSource.ResultFor(replay.Players[0]) == "Win"
                && directReview.Source == "Your review"
                && directReview.ResultFor(replay.Players[0]) == "Loss",
            "the string constructor and record copy retain independent source labels and personal-result rules"
        );
        var json = System.Text.Json.JsonSerializer.SerializeToElement(customSource);
        check(
            json.GetProperty("Source").GetString() == copiedLabel && !json.TryGetProperty("SourceKind", out _),
            "the public result JSON keeps the source caption and its existing shape"
        );
        store.ReviewMap(map.Sha1, true);
        check(
            store.Snapshot.Ratings.Count == 0 && store.Snapshot.LatestElo(players[1].Identity!) == null,
            "marked cheat excludes all board ratings"
        );
        var board = LegionScoreboard.Attach(session, captured, rows);
        var partialBoard = LegionScoreboard.Attach(session, captured, [rows[2]]);
        var reviewedPartial = new MatchLedger(
            [replay],
            [new(replay.Id, MatchResultKind.TeamWin, 0, captured)],
            [],
            observedGames: [partialBoard]
        ).Matches.Single();
        check(
            reviewedPartial.ScoreboardFor(replay.Players[2])?.Result == "Loss"
                && reviewedPartial.ResultFor(replay.Players[2]) == "Win",
            "a partial board cannot confirm a reviewed team winner or override that player's reviewed result"
        );
        var unhashed = board with { MapSha1 = "" };
        var unmatched = new MatchLedger([], [], [], observedGames: [unhashed]).FindObservedMatch(unhashed);
        check(
            unmatched is { HeldForMapReview: true, Counted: false } && unmatched.Scoreboard?.Rows.Count == rows.Length,
            "an observed scoreboard without a map hash keeps its results pending map identification"
        );
        var noGenericWinner = board with { ScoreConflict = true, ScoreWinner = null };
        foreach (var recordings in new IReadOnlyList<RecordedMatch>[] { [], [replay with { ExplicitWinnerTeam = 0 }] })
        {
            var knownBoard = new MatchLedger(recordings, [], [], observedGames: [noGenericWinner]);
            check(
                knownBoard.Matches.Single().WinnerTeam == 0
                    && knownBoard.Matches[0].Source == LegionScoreboard.Source
                    && knownBoard.PlayerRecord(players[2].Identity!, null).Overall.Losses == 1
                    && knownBoard.Ratings.Count == 3,
                "a generic score packet without a winner cannot erase the Legion board with or without a replay"
            );
        }
        var oppositeGenericWinner = new MatchLedger([], [], [], observedGames: [board with { ScoreWinner = 1 }]);
        check(
            oppositeGenericWinner.Matches.Single().Source == "Conflicting evidence"
                && oppositeGenericWinner.Ratings.Count == 0,
            "a definite different winner from the score screen holds the result"
        );
        var unreviewed = new MatchLedger([], [], [], observedGames: [board with { MapSha1 = new string('b', 40) }]);
        check(
            unreviewed.Matches.Single().HeldForMapReview
                && unreviewed.Ratings.Count == 0
                && unreviewed.LatestElo(players[0].Identity!) == null,
            "unreviewed maps retain raw board evidence without contributing ratings"
        );
        check(
            unreviewed.Summary(players[0].Identity!, null, null)
                is { Unresolved: 1, AwaitingMapReview: 1, MissingResults: 0 },
            "a known result held for map review is distinct from a missing result"
        );
        var drawn = LegionScoreboard.Attach(session, captured, rows.Select(r => r with { Result = "Draw" }).ToArray());
        var draw = new MatchLedger([], [], [], observedGames: [drawn]);
        check(
            draw.Matches[0].Result == MatchResultKind.Draw
                && draw.Summary(players[0].Identity!, null, null).Draws == 1
                && draw.Ratings.Count == 0,
            "a drawn board does not produce a rated win or loss"
        );
        var heldDraw = new MatchLedger([], [], [], observedGames: [drawn with { MapSha1 = new string('b', 40) }]);
        var partialDraw = LegionScoreboard.Attach(session, captured, [rows[0] with { Result = "Draw" }]);
        var heldPartialDraw = new MatchLedger(
            [],
            [],
            [],
            observedGames: [partialDraw with { MapSha1 = new string('b', 40) }]
        );
        check(
            heldDraw.Summary(players[0].Identity!, null, players[1].Identity) is { Draws: 1, AgainstDraws: 1 }
                && heldPartialDraw.Summary(players[0].Identity!, null, players[1].Identity)
                    is { Draws: 0, Unresolved: 1, Opposed: 1, AgainstDraws: 0 }
                && heldDraw.Ratings.Count == 0
                && heldPartialDraw.Ratings.Count == 0,
            "while a map awaits review, a team draw appears in both summaries while a partial personal draw stays unresolved"
        );
        var drawReplay = replay with
        {
            ExplicitDraw = true,
            Players =
            [
                replay.Players[0],
                replay.Players[1],
                replay.Players[2] with
                {
                    LeftEarly = true,
                    LeftAtMilliseconds = 134754,
                },
            ],
        };
        string drawPath = Path.Combine(root, "drawn-game.json");
        var drawStore = new MatchHistoryStore(drawPath);
        var drawRows = rows.Select(r => r with { Result = "Draw" }).ToArray();
        CheckShortDraw(root, session, captured, drawRows, replay, check, reject);
        CheckBoardDeparture(root, session, captured, drawRows, drawReplay, check, reject);
        drawStore.RecordScoreboard(session, captured, drawRows);
        drawStore.Import([
            drawReplay with
            {
                ReplayEvidenceVersion = 6,
                Players = drawReplay.Players.Select(p => p with { LeftEarly = false }).ToArray(),
            },
        ]);
        check(
            drawStore.Snapshot.Summary(players[2].Identity!, null, null) is { Losses: 0, Draws: 1, EarlyExits: 0 },
            "an older saved draw stays neutral until the replay establishes the missed departure"
        );
        drawStore.Import([drawReplay]);
        drawStore.Import([drawReplay]);
        drawStore = new(drawPath);
        var repaired = drawStore.Snapshot;
        var drawnGame = repaired.Matches.Single();
        var departed = players[2].Identity!;
        var stayed = players[0].Identity!;
        check(
            drawnGame.Result == MatchResultKind.Draw
                && drawnGame.ResultFor(drawReplay.Players[2]) == "Loss"
                && repaired.PlayerRecord(departed, stayed).Overall == new WinLoss(0, 1)
                && repaired.Summary(departed, null, stayed) is { Wins: 0, Losses: 1, Draws: 0, EarlyExits: 1 }
                && repaired.Ratings.Count == 1
                && repaired.Summary(stayed, null, departed) is { Draws: 1, EarlyExits: 0, TogetherLosses: 1 },
            "a replay draw counts only the early leaver's loss across review, records, and local ratings after reimport and reload"
        );
        var review = MatchReviewView.From(drawnGame, repaired);
        check(
            review.Draw
                && review.Counted
                && review.Players.Single(p => p.Identity == departed) is { Result: "Loss", Scoreboard.Change: 0 }
                && drawnGame.ResultFor(drawReplay.Players[0]) == "Draw"
                && drawnGame.ResultFor(drawReplay.Players[1]) == "Draw",
            "a personal draw penalty keeps the actual scoreboard ELO and the other players' draws regardless of ELO sign"
        );
        drawStore.Decide(drawReplay.Id, MatchResultKind.Excluded);
        check(
            drawStore.Snapshot.PlayerRecord(departed, stayed) is { GamesLeft: 0, Overall.Losses: 0 }
                && drawStore.Snapshot.Summary(departed, null, stayed).EarlyExits == 0
                && drawStore.Snapshot.Ratings.Count == 0,
            "excluding the record removes both its personal loss and its departure"
        );
        var mixed = LegionScoreboard.Attach(session, captured, [drawRows[0], drawRows[1], rows[2]]);
        var mixedLedger = new MatchLedger([], [], [], observedGames: [mixed]);
        check(
            mixedLedger.Matches.Single().Result == MatchResultKind.Draw
                && mixedLedger.PlayerRecord(departed, stayed) is { Overall.Losses: 1, GamesLeft: 0 }
                && mixedLedger.PlayerRecord(stayed, departed) is { Overall.Losses: 0, GamesLeft: 0 },
            "a complete scoreboard can document both teams drawing and a personal loss without proving a departure"
        );
        var repeated = new MatchLedger(
            [replay, replay with { Id = new string('d', 64) }],
            [],
            [],
            observedGames: [board]
        );
        check(
            repeated.Matches.Count == 2
                && repeated.Matches.All(m => m.Scoreboard == null)
                && repeated.FindObservedMatch(board) == null,
            "two plausible replays cannot both claim one scoreboard"
        );
        var contradictory = new MatchLedger([replay with { ExplicitWinnerTeam = 1 }], [], [], observedGames: [board]);
        check(
            contradictory.Matches[0].Source == "Conflicting evidence" && contradictory.Ratings.Count == 0,
            "conflicting team evidence stays out of the record pending review"
        );
        var replayDraw = drawReplay with { OutcomeEvidence = "The replay recorded a deciding draw vote." };
        var drawAgainstBoard = new MatchLedger([replayDraw], [], [], observedGames: [board]).Matches.Single();
        check(
            drawAgainstBoard.SourceKind == MatchSourceKind.Conflict
                && drawAgainstBoard.Result == MatchResultKind.Unknown
                && drawAgainstBoard.Scoreboard == board.Scoreboard
                && !drawAgainstBoard.CountsAnyPersonal,
            "an explicit replay draw and a winning scoreboard retain both sources and hold all personal results"
        );
        var reviewedDraw = new MatchLedger(
            [replayDraw],
            [new(replay.Id, MatchResultKind.TeamWin, 0, captured)],
            [],
            observedGames: [board]
        ).Matches.Single();
        check(
            reviewedDraw.Result == MatchResultKind.Draw
                && reviewedDraw.Source == "Replay draw"
                && reviewedDraw.Detail == replayDraw.OutcomeEvidence
                && reviewedDraw.Scoreboard == board.Scoreboard,
            "after a winner review settles the scoreboard conflict, the explicit replay draw remains authoritative"
        );
    }

    static void CheckShortDraw(
        string root,
        PostGameSession session,
        DateTimeOffset captured,
        LegionScoreboardRow[] rows,
        RecordedMatch replay,
        Action<bool, string> check,
        Action<Action, string> reject
    )
    {
        var quick = replay with { DurationMilliseconds = 74000 };
        session = session with { StartedUtc = session.EndedUtc.AddSeconds(-74) };
        var board = LegionScoreboard.Attach(session, captured, [rows[0], rows[1], rows[2] with { LeftAtSeconds = 24 }]);
        var stayer = session.Players[0].Identity!;
        var leaver = session.Players[2].Identity!;
        string path = Path.Combine(root, "short-draw.json");
        var store = new MatchHistoryStore(path);
        store.RecordSession(board);
        store.Import([quick]);
        string saved = File.ReadAllText(path);
        var ledger = new MatchHistoryStore(path).Snapshot;
        var game = ledger.Matches.Single();
        check(
            game.Match.Id == quick.Id
                && game.Result == MatchResultKind.Draw
                && game.Source == LegionScoreboard.Source
                && !game.IgnoredDraw
                && File.ReadAllText(path) == saved
                && ledger.Summary(stayer, null, null) is { Draws: 1, Losses: 0 }
                && ledger.Summary(leaver, null, null) is { Draws: 0, Losses: 1, EarlyExits: 1 },
            "a short recording preserves a complete Legion draw and one personal leave loss without rewriting history"
        );
        reject(
            () => store.Decide(quick.Id, MatchResultKind.TeamWin, 0),
            "a short game with a final draw cannot be reviewed into a win"
        );
        store.Decide(quick.Id, MatchResultKind.Excluded);
        check(
            store.Snapshot.Matches.Single().Result == MatchResultKind.Excluded && store.Snapshot.Ratings.Count == 0,
            "a user exclusion still overrides a short scoreboard draw"
        );

        ResolvedMatch Resolve(RecordedMatch recording, PostGameSession observed, MapReview? review = null) =>
            new MatchLedger(
                [recording],
                [],
                [],
                stayer.Display,
                mapReviews: review == null ? [] : [review],
                observedGames: [observed]
            ).Matches.Single();
        var explicitDraw = quick with { ExplicitDraw = true };
        check(
            Resolve(explicitDraw, board) is { Result: MatchResultKind.Draw, Source: LegionScoreboard.Source },
            "a matching replay draw still identifies the complete scoreboard as evidence for a short game"
        );
        var partial = LegionScoreboard.Attach(session, captured, [rows[0], rows[1]]);
        var winning = LegionScoreboard.Attach(
            session,
            captured,
            [rows[0] with { Result = "Win" }, rows[1] with { Result = "Loss" }, rows[2] with { Result = "Win" }]
        );
        check(
            Resolve(explicitDraw, partial).Result == MatchResultKind.Excluded
                && Resolve(quick, winning).Result == MatchResultKind.Excluded
                && Resolve(quick, board with { ScoreWinner = 1 }).Result == MatchResultKind.Excluded,
            "a partial board, a team win or a conflicting score-screen winner cannot override the duration cutoff"
        );
        var ambiguous = new MatchLedger(
            [quick, quick with { Id = new string('d', 64) }],
            [],
            [],
            observedGames: [board]
        );
        check(
            ambiguous.Matches.Count == 2 && ambiguous.Matches.All(g => g.Result == MatchResultKind.Excluded),
            "an ambiguous board cannot rescue either of two short recordings"
        );
        foreach (
            var invalid in new[]
            {
                quick with
                {
                    ReplayEvidenceVersion = 2,
                },
                quick with
                {
                    InterruptionReason = "Missing endings",
                },
                quick with
                {
                    ExplicitWinnerTeam = 1,
                },
                quick with
                {
                    ConflictingOutcomeEvidence = true,
                },
                quick with
                {
                    Players = [quick.Players[0] with { DisconnectReported = true }, .. quick.Players.Skip(1)],
                },
                quick with
                {
                    Players = [quick.Players[0] with { LeftEarly = true }, .. quick.Players.Skip(1)],
                },
            }
        )
            check(
                Resolve(invalid, board).Result == MatchResultKind.Excluded,
                "a short draw cannot bypass another recording, conflict or owner departure check"
            );
        string digest = new('b', 40);
        var other = quick with { MapSha1 = digest };
        var unverified = board with { MapSha1 = digest };
        check(
            Resolve(other, unverified).Result == MatchResultKind.Excluded
                && Resolve(other, unverified, new(digest, true, captured)).Result == MatchResultKind.Excluded
                && Resolve(other, unverified, new(digest, false, captured)).Result == MatchResultKind.Draw,
            "a short draw on an unfamiliar map requires approval and stays excluded on a cheat map"
        );
    }

    static void CheckBoardDeparture(
        string root,
        PostGameSession session,
        DateTimeOffset captured,
        LegionScoreboardRow[] drawRows,
        RecordedMatch replay,
        Action<bool, string> check,
        Action<Action, string> reject
    )
    {
        var leaver = session.Players[2].Identity!;
        var stayer = session.Players[0].Identity!;
        var timed = drawRows[2] with { LeftAtSeconds = 134 };
        string path = Path.Combine(root, "scoreboard-departure.json");
        var store = new MatchHistoryStore(path);
        store.RecordScoreboard(session, captured, [timed]);
        check(
            store.Snapshot.Matches.Single().Result == MatchResultKind.Unknown
                && store.Snapshot.Summary(leaver, null, null) is { Losses: 1, EarlyExits: 1, Draws: 0 },
            "a partial board with a draw and departure in the same column settles only that player's record"
        );
        store.RecordScoreboard(session, captured, drawRows);
        store.RecordScoreboard(session, captured, [timed]);
        reject(
            () => store.RecordScoreboard(session, captured, [timed with { LeftAtSeconds = 135 }]),
            "reject conflicting scoreboard departure times"
        );
        store = new(path);
        var beforeReplay = store.Snapshot;
        var match = beforeReplay.Matches.Single();
        var waiting = MatchReviewView.Waiting(store.ObservedGames.Single(), standing: match.Map);
        check(
            match.Result == MatchResultKind.Draw
                && match.Match.ReplaySha256.Length == 0
                && beforeReplay.PlayerRecord(leaver, stayer) is { Overall.Losses: 1, GamesLeft: 1 }
                && beforeReplay.Summary(stayer, null, null) is { Losses: 0, Draws: 1, EarlyExits: 0 }
                && waiting.Draw
                && waiting.Players.Single(p => p.Identity == leaver)
                    is { Result: "Loss", Departure: "Left early at 0:02:14", Scoreboard.Result: "Draw" }
                && File.ReadAllText(path).Contains("\"SchemaVersion\":7"),
            "the stored board preserves its raw draw while the leaver receives one loss and one leave without a replay"
        );
        store.Import([
            replay with
            {
                ReplayEvidenceVersion = 6,
                Players = replay.Players.Select(p => p with { LeftEarly = false }).ToArray(),
            },
        ]);
        check(
            store.Snapshot.Matches.Single().Match.Id == replay.Id
                && store.Snapshot.Summary(leaver, null, null) is { Losses: 1, Draws: 0, EarlyExits: 1 },
            "the board supplies the departure when a matching replay misses it"
        );
        store.Import([replay]);
        store.Import([replay]);
        var joined = new MatchHistoryStore(path).Snapshot;
        check(
            joined.Matches.Single().Result == MatchResultKind.Draw
                && joined.Summary(leaver, null, null) is { Losses: 1, EarlyExits: 1, Draws: 0 }
                && joined.Summary(stayer, null, null) is { Draws: 1, EarlyExits: 0 },
            "matching replay evidence for the same departure never charges the player twice"
        );
        store.Decide(replay.Id, MatchResultKind.Excluded);
        check(
            store.Snapshot.PlayerRecord(leaver, stayer) is { GamesLeft: 0, Overall.Losses: 0 },
            "excluding the match removes the scoreboard departure and the personal loss"
        );
    }

    static void CheckUnicodeNames(
        string root,
        RecordedMatch replay,
        PostGameSession session,
        DateTimeOffset captured,
        Action<bool, string> check,
        Action<Action, string> reject
    )
    {
        LobbyPlayer Player(int i, string name, int? color)
        {
            BattleTag.TryParse(name, out var tag);
            return session.Players[i] with { Name = name, Identity = tag, ColorIndex = color };
        }
        var west = Player(0, "별구름#1234", 2);
        var east = Player(1, "Север#5678", 5);
        var other = Player(2, "Café#7890", 0);
        var room = session with { Players = [west, east, other] };
        LegionScoreboardRow[] raw =
        [
            new("( Teal )", "Win", 1500, 10),
            new("сЕВЕР", "Loss", 1340, -10),
            new("Cafe\u0301", "Win", 1000, 0),
        ];
        var rows = LegionScoreboard.IdentifiedRows(room, raw);
        check(
            rows.Count == 3 && rows[0].Name == west.Name && rows[1].Name == east.Name && rows[2].Name == other.Name,
            "bind a Legion color label by assigned color, Cyrillic case and canonical nickname to original full tags"
        );
        var table = new LegionBoardTable([
            ["", "сЕВЕР", "( Teal )", "Cafe\u0301"],
            ["Winner/Loser", "Loser", "Winner", "Winner"],
            ["ELO", "1340 (-10)", "1500 (+10)", "1000 (+0)"],
            ["Left At", "02:45", "Here", "End"],
        ]);
        var board = LegionScoreboard.Attach(room, captured, rows, table);
        check(
            board.Scoreboard!.PlayerField(west.Name, "ELO") == "1500 (+10)"
                && board.Scoreboard.FinishStatus(other.Name) == "Left after game end"
                && ReferenceEquals(board, LegionScoreboard.Attach(board, captured, rows, table)),
            "rebinding a raw scoreboard preserves the column and is idempotent"
        );
        var path = Path.Combine(root, "unicode-board.json");
        var store = new MatchHistoryStore(path);
        store.RecordSession(board);
        var saved = new MatchHistoryStore(path).Snapshot.Matches.Single();
        check(
            saved.WinnerTeam == 0
                && saved.Scoreboard!.PlayerField(west.Name, "ELO") == "1500 (+10)"
                && saved.Scoreboard.FinishStatus(other.Name) == "Left after game end",
            "Unicode columns survive a fresh history read"
        );
        var similar = Player(1, "Cafe\u0301#1122", 5);
        var twins = room with { Players = [west, similar, other] };
        check(
            LegionScoreboard.IdentifiedRows(twins, [raw[2]]).Count == 0
                && LegionScoreboard.IdentifiedRows(twins, [raw[2] with { Name = other.Name }]).Single().Name
                    == other.Name,
            "canonically equivalent nicknames remain ambiguous unless the full tag is present"
        );
        var prior = LegionScoreboard.Attach(
            twins,
            captured,
            [raw[2] with { Name = similar.Name, BoardName = raw[2].Name }],
            table
        );
        check(
            prior.Scoreboard!.FinishStatus(similar.Name) == "Left after game end",
            "normalization cannot invalidate a previously saved unique literal header and full BattleTag"
        );
        var missing = west with { ColorIndex = null, Slot = 2 };
        foreach (
            var unsafeRoom in new[]
            {
                room with
                {
                    Players = [missing, east, other],
                },
                room with
                {
                    Players = [west, east, other with { ColorIndex = 2 }],
                },
                room with
                {
                    Players = [west with { IsObserver = true }, east, other],
                },
                room with
                {
                    Players = [west with { Identity = null }, east, other],
                },
            }
        )
            check(
                LegionScoreboard.IdentifiedRows(unsafeRoom, [raw[0]]).Count == 0,
                "unknown, duplicate, observer and unbound colors cannot assign another player's result"
            );
        check(
            LegionScoreboard.IdentifiedRows(room, [raw[0], raw[0] with { Name = west.Name }]).Count == 0
                && LegionScoreboard.IdentifiedRows(room, [raw[0] with { Name = "Teal" }]).Count == 0,
            "a duplicate identity or a bare color name is not a color binding"
        );
        reject(
            () =>
                LegionScoreboard.Attach(
                    room,
                    captured,
                    [raw[0] with { Name = east.Name, BoardName = "( Teal )" }],
                    table
                ),
            "reject an explicit tag that contradicts its assigned color"
        );
        var old = new MatchHistoryStore(Path.Combine(root, "old-unicode-board.json"));
        old.RecordSession(LegionScoreboard.Attach(room, captured, [rows[1], rows[2]], table));
        var reopened = new MatchHistoryStore(Path.Combine(root, "old-unicode-board.json"));
        var restored = reopened.Snapshot.Matches.Single();
        check(
            restored.Scoreboard?.Rows.Count == 3
                && restored.WinnerTeam == 0
                && restored.Scoreboard.PlayerField(west.Name, "ELO") == "1500 (+10)",
            "old color columns are recovered from saved table cells without another game"
        );
        var colorless = room with { Players = [missing, east, other] };
        var partial = LegionScoreboard.Attach(colorless, captured, [rows[1], rows[2]], table);
        check(
            new MatchLedger([], [], [], observedGames: [partial]).Matches.Single().Scoreboard?.Rows.Count == 2,
            "never infer a color from slot order in an old table"
        );
        var matching = replay with
        {
            Players = replay
                .Players.Select(
                    (p, i) => p with { BattleTag = room.Players[i].Name, Color = room.Players[i].ColorIndex!.Value }
                )
                .ToArray(),
        };
        var joined = new MatchLedger([matching], [], [], observedGames: [partial]);
        check(
            joined.Matches.Single().Scoreboard?.For(matching.Players[0])?.Result == "Win",
            "a uniquely joined replay supplies an older scoreboard's missing color"
        );
        var conflicting = matching with
        {
            Players = [matching.Players[0], matching.Players[1] with { Color = 3 }, matching.Players[2]],
        };
        check(
            new MatchLedger([conflicting], [], [], observedGames: [partial]).Matches.Single().Scoreboard?.Rows.Count
                == 2,
            "a replay that disagrees on a recorded color cannot fill the missing color"
        );
    }

    static void CheckFullTable(
        string root,
        RecordedMatch replay,
        PostGameSession session,
        DateTimeOffset captured,
        Action<bool, string> check,
        Action<Action, string> reject
    )
    {
        const string digest = "b34450dcfad00db14a220601b52333c3e3679603";
        check(
            LegionReplayMaps.Find(digest) is { Version: "11.5-beta3", ReplayEndingVerified: false }
                && LegionReplayMaps.Supported.Count(m => m.Version == "11.4c-hf9") == 2
                && LegionReplayMaps.Supported.Count(m => m.Version.EndsWith("_W3C") && !m.ReplayEndingVerified) == 2
                && LegionReplayMaps.VersionFromFileName("Legion_TD_11.4-hf9_prccxmix3_W3C_Team_OZE.w3x")
                    == "11.4-hf9_prccxmix3_W3C"
                && LegionReplayMaps.VersionFromFileName("Legion_TD_11.6-beta4_Team_OZE.w3x") == "11.6-beta4",
            "beta3 and both hf9 releases are pinned, and future release names remain eligible for board capture"
        );
        session = session with { MapSha1 = digest, MapFile = "Legion_TD_11.5-beta3_Team_OZE.w3x" };
        string[][] cells =
        [
            ["", "Gamma", "Alpha", "Beta"],
            ["Winner/Loser", "Draw", "Draw", "Draw"],
            ["Win Streak", "2", "4", "3"],
            ["Future Counter", "7", "", "9"],
            ["Left At", "02:14", "Here", "End"],
            ["Game Length", "00:29:59 (Level 19)", "Most Wood", "Gamma"],
        ];
        var table = new LegionBoardTable(cells);
        cells[3][2] = "8";
        var enriched = new LegionBoardTable(cells, "Game    ELO: (1400 vs 1550)");
        var stayer = new LegionScoreboardPlayer("Alpha", "Win", 1526, 25);
        check(
            LegionScoreboardRow.Observed(LegionReplayMaps.OriginalHf9, stayer, table)
                is { StartingElo: 1501, ResultingElo: 1526 }
                && LegionScoreboardRow.Observed(digest, stayer, table).ResultingElo == null
                && LegionScoreboardRow
                    .Observed(LegionReplayMaps.OriginalHf9, stayer with { Name = "Gamma" }, table)
                    .ResultingElo == null,
            "only a retained non-draw player in the verified original hf9 writer supplies an ending convention"
        );
        check(table.PlayerField("Alpha", "Future Counter") == null, "the table takes an immutable copy of its cells");
        reject(
            () =>
                new LegionBoardTable([
                    ["", "Alpha"],
                    ["Winner/Loser"],
                    ["Wins", "1"],
                ]),
            "reject ragged history tables"
        );
        LegionScoreboardRow[] rows =
        [
            new("Alpha", "Draw", null, null),
            new("Beta", "Draw", null, null),
            new("Gamma", "Draw", null, null) { LeftAtSeconds = 134 },
        ];
        string path = Path.Combine(root, "all-scoreboard-fields.json");
        var store = new MatchHistoryStore(path);
        store.RecordSession(LegionScoreboard.Attach(session, captured, rows, table));
        store.RecordScoreboard(LegionScoreboard.Attach(session, captured, rows, enriched), captured, rows);
        store.RecordSession(session);
        var reopened = new MatchHistoryStore(path);
        var saved = reopened.ObservedGames.Single();
        var game = reopened.Snapshot.Matches.Single();
        check(
            File.ReadAllText(path).Contains("\"SchemaVersion\":8")
                && saved.Scoreboard!.Table!.PlayerCount("Alpha", "Future Counter") == 8
                && saved.Scoreboard.Table.TeamElo() == (1400, 1550)
                && saved.Scoreboard.Table.SummaryField("Most Wood") == "Gamma"
                && game.Match.DurationMilliseconds == 1799000
                && game.Result == MatchResultKind.Draw
                && reopened.Snapshot.Summary(session.Players[2].Identity!, null, null)
                    is { Losses: 1, EarlyExits: 1, Draws: 0 }
                && saved.Scoreboard.FinishStatus(session.Players[0].Name) == "Present at end"
                && saved.Scoreboard.FinishStatus(session.Players[1].Name) == "Left after game end"
                && game.ReportedEndElo(game.Match.Players[0]) == null
                && ReferenceEquals(saved, LegionScoreboard.Attach(saved, captured, rows, table)),
            "a streak board and future fields survive repeat capture, finalization and reload; its clock and personal loss count without ratings"
        );

        var player = replay.Players[0] with { ReportedElo = 1500 };
        int? End(int displayed, int delta, int? opening)
        {
            var row = new LegionScoreboardRow(player.BattleTag, "Loss", null, delta) { DisplayedElo = displayed };
            return (game with { Scoreboard = new(captured, [row]) }).ReportedEndElo(
                player with
                {
                    ReportedElo = opening,
                }
            );
        }
        check(
            End(1500, 25, 1500) == 1525
                && End(1525, 25, 1500) == 1525
                && End(1500, 0, null) == 1500
                && End(1525, 25, null) == null
                && End(1490, 25, 1500) == null
                && End(int.MaxValue, 1, int.MaxValue) == null,
            "resolve displayed opening and ending ratings only with consistent evidence and bounded arithmetic"
        );
    }

    static void CheckStorageVersions(
        string root,
        RecordedMatch replay,
        PostGameSession session,
        DateTimeOffset captured,
        IReadOnlyList<LegionScoreboardRow> rows,
        Action<bool, string> check
    )
    {
        string path = Path.Combine(root, "history-schema.json");
        MatchHistoryStore Reopen(int expected, string evidence)
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            int version = json.RootElement.GetProperty("SchemaVersion").GetInt32();
            check(version == expected, $"history with {evidence} writes version {expected} (found {version})");
            return new(path);
        }

        var store = new MatchHistoryStore(path);
        store.Import([replay]);
        store = Reopen(3, "replay evidence only");
        store.ReviewMap(replay.MapSha1, true);
        store = Reopen(5, "a map review without an observed game");
        store.RecordSession(session);
        store = Reopen(5, "both an observed game and a map review");
        store.ReviewMap(replay.MapSha1, null);
        store = Reopen(4, "an observed game after the last map review is removed");
        store.RecordScoreboard(session, captured, rows);
        store = Reopen(6, "a final scoreboard without a map review");
        store.ReviewMap(replay.MapSha1, true);
        store = Reopen(6, "an observed game with a final scoreboard and a map review");
        store.SavePreferences(new() { RecentCount = 37 });
        store = Reopen(6, "all three evidence types after a preference change");
        check(
            store.Preferences.RecentCount == 37
                && store.MapReviews is [{ Cheat: true }]
                && store.ObservedGames.Single().Scoreboard?.Rows.Count == rows.Count,
            "changing preferences after reopen retains both the map review and the final scoreboard"
        );
        check(
            LegionScoreboard.AsMatch(store.ObservedGames.Single()).Players.All(p => p.Color == -1),
            "a legacy scoreboard does not turn a slot number into a player color"
        );
        var colored = session with
        {
            Players = session.Players.Select(p => p with { ColorIndex = 23 - p.Slot }).ToArray(),
        };
        store.RecordScoreboard(colored, captured, rows);
        store.RecordSession(session);
        store = Reopen(9, "player colors attached to the observed roster");
        check(
            LegionScoreboard
                .AsMatch(store.ObservedGames.Single())
                .Players.Select(p => p.Color)
                .SequenceEqual(colored.Players.Select(p => p.ColorIndex!.Value)),
            "a scoreboard without a replay keeps the colors that were observed in that game"
        );
    }
}
