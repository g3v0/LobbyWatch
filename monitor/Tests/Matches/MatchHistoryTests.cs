using LobbyWatch;
using LobbyWatch.Replays;
using Wc3.SimpleApi;

static class MatchHistoryTests
{
    static BattleTag Tag(string value)
    {
        BattleTag.TryParse(value, out var tag);
        return tag!;
    }

    static RecordedMatch Match(char id, int day, int aGames = 10, int aWins = 5, int bGames = 20, int bWins = 8) =>
        new(
            new string(id, 64),
            new string(id, 64),
            "fixture.w3g",
            new DateTimeOffset(2026, 11, day, 12, 0, 0, TimeSpan.Zero),
            DateTimeOffset.UtcNow,
            "Legion fixture",
            new string('a', 40),
            "Pool A",
            "fixture-counters",
            1800000,
            true,
            "Fixture teams",
            [
                new("Alpha#1234", 1, 0, 0, 2600, aGames, aWins, 0, false),
                new("Beta#1234", 2, 1, 4, 1200, bGames, bWins, 0, false),
            ],
            null,
            "No explicit result"
        )
        {
            ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
        };

    static void CheckHistoryReplacement(
        string path,
        RecordedMatch match,
        Action<bool, string> check,
        Action<Action, string> reject
    )
    {
        var reader = new MatchHistoryStore(path);
        reader.Import([match]);
        var writer = new MatchHistoryStore(path);
        writer.Decide(match.Id, MatchResultKind.TeamWin, 0);
        reader.Reload();
        var timestamp = File.GetLastWriteTimeUtc(path);
        // Keep both length and timestamp identical, as with a restored history file.
        var original = File.ReadAllText(path);
        string updated = original.Replace("\"WinnerTeam\":0", "\"WinnerTeam\":1", StringComparison.Ordinal);
        File.WriteAllText(path, updated);
        File.SetLastWriteTimeUtc(path, timestamp);
        long revision = reader.Revision;
        reader.Import([match]);
        check(
            reader.Snapshot.Matches.Single().WinnerTeam == 1 && reader.Revision == revision + 1,
            "a duplicate import picks up another writer's same-length correction with the same timestamp"
        );
        var corrected = reader.Snapshot;
        File.WriteAllText(path, "{");
        reject(reader.Reload, "a malformed replacement is still validated");
        check(
            ReferenceEquals(corrected, reader.Snapshot) && reader.Revision == revision + 1,
            "a failed reload preserves the last valid ledger and revision"
        );
        File.Delete(path);
        reader.Reload();
        check(
            reader.Snapshot.Matches.Count == 0 && reader.Revision == revision + 2,
            "removing the history file clears the previous ledger on reload"
        );
    }

    static void CheckRemoteRecovery(string path, RecordedMatch original, Action<bool, string> check)
    {
        var store = new MatchHistoryStore(path);
        var match = original with { CounterProfile = LegionReplayMaps.CounterProfile };
        var missing = match.Players[1] with
        {
            ReportedGames = null,
            ReportedElo = null,
            ReportedLeaves = null,
            ReportedWins = null,
        };
        store.Import([match with { Players = [match.Players[0], missing] }]);
        store.Decide(match.Id, MatchResultKind.TeamWin, 0);
        var verified = match.Players.Select(p => p with { RemoteStartupVerified = true }).ToArray();
        var recovered = match with
        {
            RemoteStartupVersion = 1,
            FileName = "copy.w3g",
            SavedUtc = match.SavedUtc.AddDays(1),
            Players = verified,
        };
        var conflict = match.Players[0] with { ReportedElo = match.Players[0].ReportedElo + 1 };
        store.Import([recovered with { Players = [conflict, match.Players[1]] }]);
        check(
            store.Snapshot.Matches.Single().Match.RemoteStartupVersion == 0,
            "conflicting decoder response preserves local evidence"
        );
        store.Import([recovered]);
        var saved = new MatchHistoryStore(path).Snapshot.Matches.Single();
        check(
            saved.Match.RemoteStartupVersion == 1
                && saved.Match.Players.SequenceEqual(verified)
                && saved.Match.SavedUtc == original.SavedUtc
                && saved.Match.FileName == original.FileName
                && saved.WinnerTeam == 0,
            "remote startup recovery enriches one entry and preserves its original date, name, and decision"
        );
        long revision = store.Revision;
        store.Import([match with { Players = [match.Players[0], missing] }]);
        check(store.Revision == revision, "ordinary import preserves recovered counters");
        var preserved = new MatchHistoryStore(path + ".stronger");
        preserved.Import([
            match with
            {
                ExplicitWinnerTeam = 1,
                Players = [match.Players[0] with { LeftAtMilliseconds = 9000, LeftEarly = true }, missing],
            },
        ]);
        preserved.Import([recovered]);
        check(
            preserved.Snapshot.Matches.Single().Match
                is {
                    ExplicitWinnerTeam: 1,
                    RemoteStartupVersion: 1,
                    Players: [{ LeftAtMilliseconds: 9000, LeftEarly: true }, { RemoteStartupVerified: true }]
                },
            "adding startup counters leaves established endings and departure evidence intact"
        );
        var partial = recovered with { Players = [verified[0], match.Players[1]] };
        var view = new MatchLedger([partial], [], []).Matches.Single().Match;
        check(
            view.Players[0].ReportedGames == verified[0].ReportedGames && view.Players[1].ReportedGames == null,
            "the public ledger shows only individually verified remote rows"
        );
    }

    static void CheckReportedCounters(Action<bool, string> check)
    {
        static RecordedMatch Recovered(RecordedMatch match, string sha1) =>
            match with
            {
                MapSha1 = sha1,
                CounterProfile = LegionReplayMaps.CounterProfile,
                RemoteStartupVersion = 1,
                Players = match.Players.Select(p => p with { RemoteStartupVerified = true }).ToArray(),
            };
        string sha = LegionReplayMaps.Supported[0].Sha1;
        var first = Recovered(Match('a', 1), sha);
        var next = Recovered(Match('b', 2, 11, 6, 21, 8), sha);
        var tag = Tag(first.Players[0].BattleTag);
        var held = next with { MapSha1 = new string('c', 40) };
        var pending = new MatchLedger([first, held], [], []);
        check(
            pending.Matches[1].HeldForMapReview
                && pending.Matches[0].Result == MatchResultKind.Unknown
                && pending.LatestElo(tag)?.SavedUtc == first.SavedUtc
                && pending.Ratings.Count == 0,
            "pending map files cannot supply a player's latest report or resolve earlier games"
        );
        var accepted = new MatchLedger([first, held], [], [], mapReviews: [new(held.MapSha1, false, next.SavedUtc)]);
        check(
            accepted.Matches[0].WinnerTeam == 0 && accepted.LatestElo(tag)?.SavedUtc == next.SavedUtc,
            "a reviewed map restores eligible reports and counter comparisons"
        );
        var players = first
            .Players.Select(p => new LobbyPlayer(
                p.Color,
                p.PlayerId,
                p.Team,
                p.BattleTag,
                Tag(p.BattleTag),
                false,
                false,
                "",
                ""
            ))
            .ToArray();
        var session = new PostGameSession(
            Guid.NewGuid().ToString("N"),
            first.MapFile,
            first.SavedUtc.AddMinutes(-30),
            first.SavedUtc,
            players
        )
        {
            MapSha1 = sha,
        };
        MatchLedger Board(RecordedMatch later, params LegionScoreboardRow[] rows) =>
            new([first, later], [], [], observedGames: [LegionScoreboard.Attach(session, session.EndedUtc, rows)]);
        var drawn = Board(next, new("Alpha", "Draw", 2600, 0), new("Beta", "Draw", 1200, 0));
        check(
            drawn.Matches[0].Result == MatchResultKind.Draw && drawn.Ratings.Count == 0,
            "a recorded draw cannot be overturned by later startup counters"
        );
        var partial = next with { Players = [next.Players[0], next.Players[1] with { ReportedGames = 22 }] };
        var left = Board(partial, new LegionScoreboardRow("Alpha", "Loss", 2600, 7) { LeftAtSeconds = 500 });
        check(
            left.Matches[0].WinnerTeam == null && left.Summary(tag, null, null) is { Losses: 1, EarlyExits: 1 },
            "a scoreboard-only departure blocks that player's counter vote but keeps the personal result"
        );
        var reading = MatchReviewView.From(left.Matches[0], left).Players[0];
        check(
            reading.GameElo == "2600 → 2607 (+7)"
                && reading.EloHelp.Contains("Games: 10")
                && reading.EloHelp.Contains("Wins: 5")
                && reading.EloHelp.Contains("Leaves: 0")
                && reading.EloHelp.Contains("decoder")
                && reading.EloHelp.Contains(LegionScoreboard.Source),
            "shared help separates this match's decoded starting report from its scoreboard change and resulting ELO"
        );
        check(
            left.LatestGameReport(tag, first.SavedUtc)
                is { Elo: 2607, StartingElo: 2600, EndingElo: 2607, Change: 7, GamesPlayed: 10, Wins: 5, Leaves: 0 }
                && left.LatestGameReport(tag) is { Elo: 2600, EndingElo: null, Change: null, GamesPlayed: 11, Wins: 6 },
            "a historical lookup uses one dated report with no later counters or inherited change"
        );
        var noCodes = first with
        {
            Players = first
                .Players.Select(p =>
                    p with
                    {
                        RemoteStartupVerified = false,
                        ReportedElo = null,
                        ReportedGames = null,
                        ReportedWins = null,
                        ReportedLeaves = null,
                    }
                )
                .ToArray(),
        };
        var onlyBoard = new MatchLedger(
            [noCodes],
            [],
            [],
            observedGames: [LegionScoreboard.Attach(session, session.EndedUtc, [new("Alpha", "Win", 2600, 7)])]
        );
        check(
            onlyBoard.LatestGameReport(tag) is { Elo: 2607, GamesPlayed: null, Wins: null, Leaves: null },
            "the board alone never supplies invented startup counters"
        );

        CheckDisplayedElo(noCodes, session, tag, check);
    }

    static void CheckDisplayedElo(
        RecordedMatch noCodes,
        PostGameSession session,
        BattleTag tag,
        Action<bool, string> check
    )
    {
        // A catalog release can have a final board but no decoded starting ELO in the replay.
        string sha = new('d', 40);
        var trusted = new Dictionary<string, MapFacts> { [sha] = new(MapKnowledge.Trusted, "Fixture release") };
        PostGameSession Board(int day, int shown, int change)
        {
            var game = session with
            {
                Id = Guid.NewGuid().ToString("N"),
                MapSha1 = sha,
                MapFile = "Legion_TD_11.5-beta5_Team_OZE.w3x",
                StartedUtc = session.StartedUtc.AddDays(day),
                EndedUtc = session.EndedUtc.AddDays(day),
            };
            return LegionScoreboard.Attach(
                game,
                game.EndedUtc,
                [new("Alpha", "Win", null, change) { DisplayedElo = shown }]
            );
        }
        var prior = Board(0, 1972, 0);
        var recent = Board(1, 2024, 2);
        var replay = noCodes with
        {
            MapSha1 = sha,
            MapFile = recent.MapFile,
            SavedUtc = recent.EndedUtc,
            CounterProfile = "",
            RemoteStartupVersion = 0,
        };
        var current = new MatchReviewPlayer(tag.Display, tag, 0, "", "", "Not reported", "", true)
        {
            HasReportedElo = false,
        };
        foreach (bool linked in new[] { true, false })
        {
            var history = new MatchLedger(
                linked ? [replay] : [],
                [],
                [],
                tag.Display,
                maps: trusted,
                observedGames: [recent, prior]
            );
            var last = MatchReviewView.From(history.FindObservedMatch(recent)!, history, recent, tag.Display).Players[
                0
            ];
            var latest = current.WithRatingHistory(history);
            check(
                last.RosterElo == "2024 (+2)" && latest.GameElo == "2024" && latest.LastEloDate == recent.EndedUtc,
                $"Last game shows {last.RosterElo}, but This game shows {latest.GameElo} (linked replay: {linked})"
            );
            check(
                history.LatestGameReport(tag)
                    is { Elo: 2024, StartingElo: null, EndingElo: null, Change: 2, GamesPlayed: null }
                    && latest.EloHelp.Contains("Displayed ELO 2024")
                    && !latest.EloHelp.Contains("Games:"),
                "a displayed rating is dated scoreboard evidence without a guessed ending or older replay counters"
            );
            check(
                current.WithRatingHistory(history, recent.EndedUtc.AddTicks(-1)).GameElo == "1972",
                "an earlier review cannot see a later scoreboard"
            );
        }
        var excluded = new MatchLedger(
            [replay],
            [new(replay.Id, MatchResultKind.Excluded, null, recent.EndedUtc)],
            [],
            maps: trusted,
            observedGames: [prior, recent]
        );
        check(
            excluded.LatestElo(tag)?.Elo == 1972
                && new MatchLedger([replay], [], [], observedGames: [recent]).LatestElo(tag) == null,
            "an ignored game or a map awaiting review cannot supply the last displayed ELO"
        );
        var interrupted = Board(2, 2026, 0);
        var cutShort = replay with { SavedUtc = interrupted.EndedUtc, InterruptionReason = "Interrupted fixture" };
        check(
            new MatchLedger([cutShort], [], [], maps: trusted, observedGames: [recent, interrupted]).LatestElo(tag)?.Elo
                == 2024,
            "an interrupted replay with a zero change cannot replace the last eligible scoreboard reading"
        );
        var recovered = replay with
        {
            CounterProfile = LegionReplayMaps.CounterProfile,
            RemoteStartupVersion = 1,
            Players =
            [
                replay.Players[0] with
                {
                    ReportedElo = 2024,
                    ReportedGames = 11,
                    ReportedWins = 6,
                    ReportedLeaves = 0,
                    RemoteStartupVerified = true,
                },
                replay.Players[1],
            ],
        };
        check(
            new MatchLedger([recovered], [], [], maps: trusted, observedGames: [recent]).LatestGameReport(tag)
                is { Elo: 2026, StartingElo: 2024, EndingElo: 2026, Change: 2 },
            "a matching replay opening resolves the ending once, even after a displayed reading"
        );
        foreach (
            var (opening, expected, conflict) in new[] { (2022, 2024, false), (2024, 2026, false), (1972, 2024, true) }
        )
        {
            var withOpening = recovered with
            {
                Players = [recovered.Players[0] with { ReportedElo = opening }, recovered.Players[1]],
            };
            var ledger = new MatchLedger([withOpening], [], [], maps: trusted, observedGames: [prior, recent]);
            var game = ledger.FindObservedMatch(recent)!;
            var report = ledger.GetGameElo(game, game.Match.Players[0]);
            var view = MatchReviewView.From(game, ledger, recent).Players[0];
            check(
                report.Elo == expected
                    && report.Conflict == conflict
                    && report.DisplayedElo == 2024
                    && ledger.GetLatestElo(tag).Elo == expected
                    && ledger.GetEloHistory(tag).Last().Elo == expected
                    && view.RosterElo == $"{expected} (+2)"
                    && view.GameElo == report.Formatted,
                $"All ELO readers agree for opening {opening} and preserve the original board"
            );
        }
        var missing = new MatchLedger([replay], [], [], maps: trusted, observedGames: [prior]);
        check(
            missing.GetLatestElo(tag) is { Elo: 1972, FallbackReason.Length: > 0 }
                && missing.GetEloHistory(tag).Last() is { Elo: null, RecoveryAvailable: true },
            "Missing new readings explain the dated prior value and recovery option"
        );
    }

    static void CheckObservedMatches(
        string root,
        RecordedMatch sample,
        Action<bool, string> check,
        Action<Action, string> reject
    )
    {
        var map = LegionReplayMaps.Supported.Single(m => m.Version == "11.5-beta3");
        var roster = sample
            .Players.Select(p => new LobbyPlayer(
                p.Color,
                p.PlayerId,
                p.Team,
                p.BattleTag,
                Tag(p.BattleTag),
                p.Team == 0,
                false,
                "",
                ""
            )
            {
                ColorIndex = p.Color,
            })
            .ToArray();
        var session = new PostGameSession(
            Guid.NewGuid().ToString("N"),
            "Legion_TD_11.5-beta3_Team_OZE.w3x",
            sample.SavedUtc.AddMinutes(-30),
            sample.SavedUtc,
            roster
        )
        {
            MapSha1 = map.Sha1,
            LobbyName = "Observed match",
            BoardStatus = BoardCaptureStatus.Polled,
        };
        var me = roster[0].Identity!;
        var other = roster[1].Identity!;
        string path = Path.Combine(root, "observed.json");
        var store = new MatchHistoryStore(path);
        store.RecordSession(session);
        var pending = store.Snapshot.Matches.Single();
        check(
            pending
                is {
                    Result: MatchResultKind.Unknown,
                    Scoreboard: null,
                    Match.TeamsReliable: true,
                    Match.ReplaySha256: "",
                    Match.FileName: ""
                }
                && pending.Match.Id == session.Id
                && store.Snapshot.Summary(me, null, null) is { Seen: 1, Unresolved: 1, RatedGames: 0 }
                && !ReplayHistoryService.IsCandidate(pending.Match),
            "a roster alone is reviewable without a replay, result or recovery request"
        );
        reject(() => store.Decide(session.Id, MatchResultKind.TeamWin, 2), "a review cannot name a missing team");
        store.Decide(session.Id, MatchResultKind.TeamWin, 0);
        store = new(path);
        var review = MatchReviewView.From(store.Snapshot.Matches.Single(), store.Snapshot, session);
        check(
            store.Document is { SchemaVersion: 12, Matches.Count: 0 }
                && review is { Counted: true, ReplayAvailable: false, Source: "Your review", WinningSide: 0 }
                && review.Players is [{ Result: "Win", ColorIndex: 0 }, { Result: "Loss", ColorIndex: 4 }]
                && store.Snapshot.GetLatestElo(me) is { Elo: null, Gap: EloGap.NoBoard }
                && store.Snapshot.PlayerRecord(me, null).Overall == new WinLoss(1, 0)
                && store.Snapshot.Summary(other, null, me) is { Losses: 1, AgainstWins: 1 },
            "a reviewed win survives restart with both personal records and no invented scoreboard or ELO"
        );
        store.Decide(session.Id, MatchResultKind.Draw);
        check(
            store.Snapshot.Summary(me, null, null) is { Draws: 1, RatedGames: 0 } && store.Snapshot.Ratings.Count == 0,
            "replacing a reviewed win with a draw removes its W/L and local skill"
        );
        store.Decide(session.Id, MatchResultKind.Excluded);
        check(store.Snapshot.Summary(me, null, null).Seen == 0, "an ignored observation contributes no record");
        store.Decide(session.Id, null);
        check(store.Snapshot.Matches.Single().Result == MatchResultKind.Unknown, "Automatic clears a manual result");
        store.RecordSession(session with { ScoreWinner = 1 });
        check(
            store.Snapshot.Matches.Single() is { Source: "Score screen", WinnerTeam: 1, Counted: true },
            "a complete unanimous Warcraft score resolves the observed game without a replay"
        );
        store.RecordSession(session with { ScoreConflict = true });
        check(
            store.Snapshot.Matches.Single().Result == MatchResultKind.Unknown && store.Snapshot.Ratings.Count == 0,
            "no unanimous winner is not a draw"
        );
        store.Decide(session.Id, MatchResultKind.TeamWin, 0);
        var replay = sample with
        {
            MapSha1 = map.Sha1,
            MapFile = session.MapFile,
            CounterProfile = LegionReplayMaps.CounterProfile,
            Pool = pending.Match.Pool,
            ExplicitWinnerTeam = 1,
        };
        store.Import([replay]);
        store = new(path);
        check(
            store.Snapshot.Matches.Count == 1
                && store.Snapshot.FindObservedMatch(session)
                    is { Source: "Your review", WinnerTeam: 0, Match.ReplaySha256.Length: 64 }
                && store.Snapshot.Summary(me, null, null) is { Seen: 1, Wins: 1 }
                && store.Snapshot.Ratings.Count == 2,
            "a later replay enriches the original review without replacing it or counting twice"
        );
        store.Decide(session.Id, null);
        check(
            store.Snapshot.Matches.Single().WinnerTeam == 1,
            "a decision made during replay import follows the unique link"
        );
        store.RecordSession(session with { ScoreWinner = 0 });
        check(
            store.Snapshot.Matches.Single().SourceKind == MatchSourceKind.Conflict && store.Snapshot.Ratings.Count == 0,
            "a replay contradicting a definite live score requires review"
        );
        var weak = replay with
        {
            TeamsReliable = false,
            ExplicitWinnerTeam = null,
            Players = replay.Players.Select(p => p with { Team = -1 }).ToArray(),
        };
        var supplemented = new MatchLedger(
            [weak],
            [new(session.Id, MatchResultKind.TeamWin, 0, session.EndedUtc)],
            [],
            observedGames: [session]
        );
        check(
            supplemented.Matches.Single() is { Counted: true, WinnerTeam: 0 }
                && supplemented.PlayerRecord(other, me).Overall.Losses == 1,
            "a replay without reliable teams cannot erase an identified lobby and its review"
        );
        var held = new MatchHistoryStore(Path.Combine(root, "observed-map.json"));
        var unrecognized = session with { MapSha1 = new string('b', 40) };
        held.RecordSession(unrecognized);
        held.Decide(session.Id, MatchResultKind.TeamWin, 0);
        check(
            held.Snapshot.Matches.Single().HeldForMapReview && held.Snapshot.Ratings.Count == 0,
            "an observed result alone cannot authenticate its map"
        );
        held.ReviewMap(unrecognized.MapSha1, false);
        check(
            held.Snapshot.PlayerRecord(me, null).Overall.Wins == 1,
            "a map can be accepted without a replay or scoreboard"
        );
        held.ReviewMap(unrecognized.MapSha1, true);
        check(
            held.Snapshot.Matches.Single().Result == MatchResultKind.Excluded && held.Snapshot.Ratings.Count == 0,
            "a discarded map cannot contribute a reviewed result"
        );
        var incomplete = session with { Players = [roster[0], roster[1] with { Identity = null }] };
        check(
            new MatchLedger([], [], [], observedGames: [incomplete]).Matches.Count == 0,
            "a missing account cannot become a competitive record"
        );
        var ambiguous = new MatchLedger(
            [replay, replay with { Id = new string('c', 64) }],
            [new(session.Id, MatchResultKind.TeamWin, 0, session.EndedUtc)],
            [],
            observedGames: [session]
        );
        check(
            ambiguous.FindObservedMatch(session) == null
                && ambiguous.Matches.Count == 2
                && ambiguous.Matches.All(m => m.SourceKind != MatchSourceKind.OwnerReview),
            "two possible recordings cannot borrow the same observation or create a third counted result"
        );
    }

    public static async Task Run()
    {
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok)
                throw new Exception(message);
            checks++;
        }
        void Reject(Action callback, string message)
        {
            try
            {
                callback();
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                checks++;
                return;
            }
            throw new Exception(message);
        }
        CheckReportedCounters(Check);
        var a = Match('a', 1);
        var player = a.Players[0];
        foreach (
            var incomplete in new[]
            {
                player with
                {
                    ReportedElo = null,
                },
                player with
                {
                    ReportedGames = null,
                },
                player with
                {
                    ReportedWins = null,
                },
                player with
                {
                    ReportedLeaves = null,
                },
            }
        )
            Reject(
                () => MatchHistoryStore.Validate(a with { Players = [incomplete, a.Players[1]] }),
                "each reported startup counter is required when the others are present"
            );
        var b = Match('b', 2, 11, 6, 21, 8);
        var ledger = new MatchLedger([b, a], [], []);
        var tied = b with
        {
            Id = new string('c', 64),
            Players = b
                .Players.Select(p => p with { ReportedWins = p.ReportedWins + (p.Team == 0 ? -1 : 1) })
                .ToArray(),
        };
        var afterTie = Match('d', 3, 12, 6, 22, 10);
        var tiedHistory = new MatchLedger([a, b, tied, afterTie], [], []);
        Check(
            tiedHistory.Matches.All(game => game.Result == MatchResultKind.Unknown),
            "replays tied at the same save time cannot be ordered by their ids to infer adjacent results"
        );
        var onlyAlphaTied = tied with
        {
            Players = [tied.Players[0], tied.Players[1] with { BattleTag = "Gamma#1234" }],
        };
        Check(
            new MatchLedger([a, b, onlyAlphaTied], [], []).Matches[0] is { WinnerTeam: 0, Source: "Inferred counters" },
            "a player with a unique next appearance can still supply evidence when another player's times are tied"
        );
        Check(
            ledger.Matches[0].Result == MatchResultKind.TeamWin && ledger.Matches[0].WinnerTeam == 0,
            "two opposing reported counters corroborate the prior result"
        );
        Check(
            ledger.Matches[1].Result == MatchResultKind.Unknown && ledger.Ratings.Count == 2,
            "latest unresolved match never affects ratings"
        );
        Check(
            ledger.Ratings.Single(p => p.BattleTag == "Alpha#1234").After == 1516,
            "local ELO starts at 1500, independent of reported 2600"
        );
        Check(ledger.Ratings.Sum(p => p.After - p.Before) == 0, "balanced update is zero sum");
        Check(
            new MatchLedger([a, b], [], []).Ratings.SequenceEqual(ledger.Ratings),
            "import order does not change history"
        );
        foreach (
            var modified in new[]
            {
                b with
                {
                    Players = [b.Players[0], b.Players[1] with { ReportedWins = 9 }],
                },
                b with
                {
                    Players = b.Players.Select(p => p with { ReportedGames = p.ReportedGames + 2 }).ToArray(),
                },
                b with
                {
                    Players = b.Players.Select(p => p with { ReportedLeaves = 1 }).ToArray(),
                },
                b with
                {
                    Players = b
                        .Players.Select(p =>
                            p with
                            {
                                ReportedGames = null,
                                ReportedWins = null,
                                ReportedElo = null,
                                ReportedLeaves = null,
                            }
                        )
                        .ToArray(),
                },
                b with
                {
                    SavedUtc = a.SavedUtc,
                },
                b with
                {
                    CounterProfile = "different",
                },
            }
        )
            Check(
                new MatchLedger([a, modified], [], []).Matches.First(m => m.Match.Id == a.Id).Result
                    == MatchResultKind.Unknown,
                "conflicts, gaps, early leaves, missing values, equal time and unlike counters remain unresolved"
            );
        Check(
            new MatchLedger(
                [a with { Players = a.Players.Select(p => p with { LeftEarly = true }).ToArray() }, b],
                [],
                []
            )
                .Ratings
                .Count == 0,
            "early departures cannot supply outcome evidence"
        );
        Check(
            new MatchLedger([a with { DurationMilliseconds = 60000 }, b], [], []).Ratings.Count == 0,
            "short aborted match is not inferred from counters"
        );
        var oneSide = b with { Players = [b.Players[0], b.Players[1] with { ReportedGames = 23 }] };
        var inferred = new MatchLedger([a, oneSide], [], []);
        Check(
            inferred.Matches[0].Source == "Inferred counters"
                && inferred.Matches[0].Counted
                && inferred.Matches[0].WinnerTeam == 0,
            "one eligible counter can resolve a real two-team match and is labeled inferred"
        );
        Check(
            inferred.Ratings.Count == 2 && inferred.Summary(Tag("Alpha#1234"), null, null).RatedGames == 1,
            "resolved two-team result updates both teams' local ratings and W/L"
        );
        Check(
            new MatchLedger([a with { ExplicitWinnerTeam = 1 }, oneSide], [], []).Matches[0].Result
                == MatchResultKind.Unknown,
            "counter disagreement with an explicit replay result remains unresolved"
        );
        foreach (
            var unavailable in new[]
            {
                b.Players[1] with
                {
                    ReportedLeaves = 1,
                },
                b.Players[1] with
                {
                    ReportedGames = null,
                    ReportedWins = null,
                    ReportedElo = null,
                    ReportedLeaves = null,
                },
            }
        )
            Check(
                new MatchLedger([a, b with { Players = [b.Players[0], unavailable] }], [], []).Matches[0].WinnerTeam
                    == 0,
                "an unavailable opposing counter does not invalidate a usable non-leaver counter"
            );
        var practice = a with { TeamsReliable = false, Players = [a.Players[0]] };
        Check(
            new MatchLedger([practice, b], [], []).Ratings.Count == 0,
            "actual single-team game cannot be inferred from later counters"
        );
        Check(
            new MatchLedger([a, b with { TeamsReliable = false, Players = [b.Players[0]] }], [], []).Ratings.Count == 0,
            "practice-game counters cannot resolve a competitive game"
        );
        Check(
            new MatchLedger([a with { ConflictingOutcomeEvidence = true }, b], [], []).Ratings.Count == 0,
            "native result conflicts cannot be resolved by weaker counter evidence"
        );
        var reviewed = new MatchLedger([a, b], [new(a.Id, MatchResultKind.TeamWin, 1, DateTimeOffset.UtcNow)], []);
        Check(
            reviewed.Ratings.Single(p => p.BattleTag == "Alpha#1234").After == 1484
                && reviewed.Matches[0].Source == "Your review",
            "review overrides inference and rebuilds local rating"
        );
        Check(
            new MatchLedger([a, b], [new(a.Id, MatchResultKind.Excluded, null, DateTimeOffset.UtcNow)], [])
                .Ratings
                .Count == 0,
            "exclusion removes rating impact without deleting evidence"
        );
        Check(
            new MatchLedger([a], [new(a.Id, MatchResultKind.Draw, null, DateTimeOffset.UtcNow)], []).Ratings.Count == 0,
            "draw-only history never creates a local rating"
        );
        var otherPool = b with { Pool = "Pool B", ExplicitWinnerTeam = 0 };
        var separate = new MatchLedger([a with { ExplicitWinnerTeam = 1 }, otherPool], [], []);
        Check(
            separate.Ratings.Where(r => r.MatchId == b.Id).All(r => r.Before == 1500),
            "different map pools never share a rating"
        );
        var unequal = a with
        {
            ExplicitWinnerTeam = 0,
            Players = [.. a.Players, new("Gamma#1234", 3, 0, 1, 1500, 10, 5, 0, false)],
        };
        Check(
            Math.Abs(new MatchLedger([unequal], [], []).Ratings.Sum(r => r.After - r.Before)) < 0.000001,
            "uneven-team updates remain zero sum"
        );
        var alpha = Tag("Alpha#1234");
        var beta = Tag("Beta#1234");
        var summary = ledger.Summary(beta, "Pool A", alpha);
        Check(
            summary.Wins == 0
                && summary.Losses == 1
                && summary.Opposed == 2
                && summary.AgainstWins == 1
                && summary.Unresolved == 1,
            "opponent stats count encounters and use my perspective for win rate"
        );
        var singlePool = new MatchLedger([a with { ExplicitWinnerTeam = 0 }], [], []);
        Check(
            singlePool.VersionRatings.SequenceEqual(singlePool.Ratings)
                && singlePool.Summary(beta, a.Pool, alpha) is { MyOtherWins: 1, MyOtherLosses: 0 }
                && singlePool.Summary(beta, null, alpha) is { MyOtherWins: 1, MyOtherLosses: 0 },
            "a map whose family is its only pool has matching rating tracks and counts its result once per scope"
        );
        var twoFamilies = new MatchLedger([a with { ExplicitWinnerTeam = 0 }, otherPool], [], []);
        Check(
            twoFamilies.Summary(alpha, null, beta) is { Wins: 2, Rating: null }
                && twoFamilies.Summary(alpha, a.Pool, beta).Rating == 1516
                && twoFamilies.Summary(alpha, otherPool.Pool, beta).Rating == 1516,
            "wins span unrelated maps while each family retains its own local rating"
        );
        Check(ledger.Summary(Tag("Alpha#9999"), null, alpha).Seen == 0, "discriminator separates player histories");
        Check(ledger.Summary(alpha, null, alpha).Together == 0, "self is not counted as a teammate");
        var teammates = a with
        {
            ExplicitWinnerTeam = 0,
            Players = [.. a.Players, new("Gamma#1234", 3, 0, 1, 1500, 10, 5, 0, false)],
        };
        var teamSummary = new MatchLedger([teammates], [], []).Summary(Tag("Gamma#1234"), null, alpha);
        Check(
            teamSummary.Together == 1 && teamSummary.TogetherWins == 1 && teamSummary.Opposed == 0,
            "teammate record uses my team result"
        );

        var won = a with { ExplicitWinnerTeam = 0 };
        var conflict = Match('c', 3) with { ConflictingOutcomeEvidence = true };
        var unknownTeams = Match('d', 4) with { TeamsReliable = false };
        var gaps = new MatchLedger([won, b, conflict, unknownTeams], [], []).Summary(alpha, null, beta);
        Check(
            gaps
                is {
                    Seen: 4,
                    Wins: 1,
                    Losses: 0,
                    Draws: 0,
                    WinRate: 100,
                    Unresolved: 3,
                    MissingResults: 1,
                    ConflictingResults: 1,
                    UnconfirmedTeams: 1,
                    AwaitingMapReview: 0
                },
            "each unresolved appearance has one reason and stays out of the win rate"
        );
        Check(
            new MatchLedger([a, b], [new(b.Id, MatchResultKind.Draw, null, DateTimeOffset.UtcNow)], [])
                .Summary(alpha, null, beta)
                .Rating == 1516,
            "a later no-contest does not erase the prior completed result documented by its starting counters"
        );
        var drawn = new MatchLedger([won, b], [new(b.Id, MatchResultKind.Draw, null, DateTimeOffset.UtcNow)], []);
        Check(
            drawn.Ratings.Count == 2
                && drawn.Summary(alpha, null, beta).Rating == 1516
                && drawn.Summary(beta, null, alpha).Rating == 1484,
            "unequal-strength draw changes neither player's Elo and creates no rating step"
        );
        var drawSummary = drawn.Summary(alpha, null, beta);
        Check(
            drawSummary.WinRate == 100
                && drawSummary.RatedGames == 1
                && drawSummary.Draws == 1
                && drawSummary.Unresolved == 0,
            "draw does not affect win rate or provisional-game count and is not unresolved"
        );
        Check(
            drawSummary.AgainstDraws == 1 && drawSummary.AgainstLosses == 1 && drawSummary.AgainstWins == 0,
            "opponent draw is kept separate from my wins and losses"
        );
        var later = Match('c', 3) with { ExplicitWinnerTeam = 1 };
        Check(
            new MatchLedger(
                [won, b, later],
                [new(b.Id, MatchResultKind.Draw, null, DateTimeOffset.UtcNow)],
                []
            ).Ratings.SequenceEqual(new MatchLedger([won, later], [], []).Ratings),
            "draw cannot change the rating or expected score of a later match"
        );
        foreach (
            var interrupted in new[]
            {
                won with
                {
                    DurationMilliseconds = 60000,
                },
                won with
                {
                    Players = [won.Players[0] with { LeftEarly = true }, won.Players[1]],
                },
                won with
                {
                    InterruptionReason = "Disconnected recording",
                },
                won with
                {
                    ReplayEvidenceVersion = 0,
                },
            }
        )
        {
            var ignored = new MatchLedger(
                [interrupted],
                [new(interrupted.Id, MatchResultKind.TeamWin, 0, DateTimeOffset.UtcNow)],
                [],
                alpha.Display
            );
            var s = ignored.Summary(alpha, null, beta);
            Check(
                ignored.Matches[0].Result == MatchResultKind.Excluded
                    && ignored.Ratings.Count == 0
                    && s.Seen == 0
                    && s.Opposed == 0
                    && s.LastSeenUtc == null
                    && ignored.LatestReported(alpha).Player == null,
                "interrupted or unchecked replay contributes no player stats even with a prior win review"
            );
        }
        var barrier = b with { SavedUtc = a.SavedUtc.AddHours(1), InterruptionReason = "Cut short" };
        Check(
            new MatchLedger([a, barrier, b with { Id = new string('d', 64) }], [], []).Ratings.Count == 0,
            "ignored replay remains a chronology barrier and cannot corroborate an earlier result"
        );
        Check(
            new MatchLedger([won with { ExplicitDraw = true }], [], []).Matches[0].Result == MatchResultKind.Draw,
            "explicit draw takes precedence over a conflicting victory marker"
        );
        var shortDraw = new MatchLedger([won with { ExplicitDraw = true, DurationMilliseconds = 54000 }], [], []);
        Check(
            MatchReviewView.From(shortDraw.Matches.Single(), shortDraw)
                is {
                    Result: "Ignored",
                    Draw: false,
                    Source: "Ignored replay",
                    ShortRecording: true,
                    DiscardedMap: false
                }
                && shortDraw.Matches.Single().IgnoredDraw
                && !shortDraw.Matches.Single().Counted,
            "an excluded short replay keeps its draw evidence without presenting a counted draw in review"
        );
        var shortCheat = new MatchLedger(
            [won with { DurationMilliseconds = 54000 }],
            [],
            [],
            maps: new Dictionary<string, MapFacts> { [won.MapSha1] = new(MapKnowledge.Cheat, "Known cheat") }
        );
        Check(
            MatchReviewView.From(shortCheat.Matches.Single(), shortCheat)
                is { Source: "Cheat map", DiscardedMap: true, Counted: false, ShortRecording: false },
            "a short replay cannot hide a map-based exclusion"
        );

        var leaverGame = won with
        {
            Players =
            [
                won.Players[0],
                won.Players[1],
                new("Gamma#1234", 3, 0, 1, 1700, 10, 5, 0, true) { LeftAtMilliseconds = 900000 },
                new("Delta#1234", 4, 1, 5, 1700, 10, 5, 0, false),
            ],
        };
        var leavers = new MatchLedger([leaverGame], [], [], alpha.Display);
        var gamma = Tag("Gamma#1234");
        Check(
            leavers.PlayerRecord(gamma, alpha) == new ReviewRecord(new(0, 1), new(1, 0), new(0, 0)) { GamesLeft = 1 }
                && leavers.PlayerRecord(beta, alpha) == new ReviewRecord(new(0, 1), new(0, 0), new(1, 0))
                && leavers.PlayerRecord(alpha, beta).AgainstOwner == new WinLoss(0, 1)
                && leavers.PlayerRecord(beta, gamma).AgainstOwner == new WinLoss(0, 1)
                && leavers.PlayerRecord(alpha, alpha) == new ReviewRecord(new(1, 0), null, null)
                && leavers.PlayerRecord(gamma, null) == new ReviewRecord(new(0, 1), null, null) { GamesLeft = 1 },
            "Post-game overall is theirs, both shared records are mine, even when both opponents lost"
        );
        Check(
            leavers.Matches[0].Counted && leavers.Matches[0].WinnerTeam == 0 && leavers.Ratings.Count == 4,
            "another player's early departure preserves the match and team result"
        );
        Check(
            leavers.Summary(gamma, null, alpha) is { Wins: 0, Losses: 1, Rating: 1484, EarlyExits: 1 }
                && leavers.Matches[0].ResultFor(leaverGame.Players[2]) == "Loss",
            "winning-team early leaver gets a personal loss and ordinary loss update"
        );
        Check(
            leavers.Summary(alpha, null, gamma) is { Wins: 1, Losses: 0, Rating: 1516 }
                && leavers.Summary(beta, null, alpha).Rating == 1484,
            "leaver does not remove teammates' wins or amplify opponents' rewards"
        );
        Check(
            leavers.Summary(gamma, null, alpha) is { Together: 1, TogetherWins: 1, TogetherLosses: 0 }
                && leavers.Summary(alpha, null, gamma) is { TogetherWins: 0, TogetherLosses: 1 },
            "relationship records use my personal result, separately from the selected leaver's loss"
        );
        var losingLeaver = new MatchLedger([leaverGame with { ExplicitWinnerTeam = 1 }], [], [], alpha.Display);
        Check(
            losingLeaver.Summary(gamma, null, alpha).Rating == 1484
                && losingLeaver.Summary(alpha, null, gamma).Rating == 1484,
            "losing-team leaver gets no invented extra penalty"
        );
        var noContestLeaver = new MatchLedger(
            [leaverGame],
            [new(leaverGame.Id, MatchResultKind.Draw, null, DateTimeOffset.UtcNow)],
            [],
            alpha.Display
        );
        Check(
            noContestLeaver.Ratings.Count == 1
                && noContestLeaver.Summary(gamma, null, alpha) is { Losses: 1, Draws: 0, EarlyExits: 1 }
                && noContestLeaver.Summary(alpha, null, gamma) is { Losses: 0, Draws: 1 },
            "a reviewed team draw counts the documented early leaver's personal loss"
        );
        var unresolvedLeaver = new MatchLedger([leaverGame with { ExplicitWinnerTeam = null }], [], [], alpha.Display);
        Check(
            noContestLeaver.PlayerRecord(gamma, alpha) is { Overall.Losses: 1, GamesLeft: 1 }
                && unresolvedLeaver.PlayerRecord(gamma, alpha) is { Overall.Losses: 0, GamesLeft: 1 },
            "both games retain the departure, and only the settled draw enters review W/L"
        );
        Check(
            unresolvedLeaver.Matches[0].Result == MatchResultKind.Unknown
                && unresolvedLeaver.Ratings.Count == 0
                && unresolvedLeaver.Summary(gamma, null, alpha) is { Losses: 0, EarlyExits: 1, Seen: 1 },
            "departure is visible without inventing a result for an unresolved match"
        );
        var remoteDc = won with
        {
            Players = [won.Players[0], won.Players[1] with { DisconnectReported = true, LeftAtMilliseconds = 1800000 }],
        };
        Check(
            new MatchLedger([remoteDc], [], [], alpha.Display).Matches[0].Counted,
            "another participant's DC/unknown record does not invalidate the whole game"
        );
        Check(
            new MatchLedger([remoteDc], [], [], beta.Display).Matches[0].Result == MatchResultKind.Excluded,
            "a disconnect recorded for the configured player excludes the match"
        );
        var laterWithLeaverLoss = b with
        {
            Players =
            [
                b.Players[0],
                b.Players[1],
                leaverGame.Players[2] with
                {
                    LeftEarly = false,
                    LeftAtMilliseconds = null,
                    ReportedGames = 11,
                    ReportedWins = 5,
                    ReportedLeaves = 1,
                },
                leaverGame.Players[3] with
                {
                    ReportedGames = 11,
                },
            ],
        };
        Check(
            new MatchLedger([leaverGame with { ExplicitWinnerTeam = null }, laterWithLeaverLoss], [], [], alpha.Display)
                .Matches[0]
                .WinnerTeam == 0,
            "leaver's personal loss is not mistaken for team defeat when both teams' eligible counters agree"
        );

        string root = Path.Combine(Path.GetTempPath(), "WC3MatchFixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            CheckObservedMatches(root, a, Check, Reject);
            ScoreboardHistoryTests.Run(root, a, Check, Reject);
            string legacyPath = Path.Combine(root, "legacy-policy.json");
            var legacy = new MatchHistoryStore(legacyPath);
            legacy.Import([a, oneSide]);
            File.WriteAllText(
                legacyPath,
                File.ReadAllText(legacyPath)
                    .Replace("\"CountInferredResults\":false", "\"CountInferredResults\":true")
                    .Replace("\"SchemaVersion\":3", "\"SchemaVersion\":1")
            );
            legacy = new MatchHistoryStore(legacyPath);
            Check(
                !legacy.Preferences.CountInferredResults && legacy.Snapshot.Ratings.Count == 2,
                "retired opt-in does not control valid two-team counter inference"
            );
            legacy.SavePreferences(legacy.Preferences);
            Check(
                File.ReadAllText(legacyPath).Contains("\"CountInferredResults\":false")
                    && legacy.Snapshot.Matches.Count == 2,
                "migration preserves matches and persists false for older readers"
            );
            Check(
                File.ReadAllText(legacyPath).Contains("\"SchemaVersion\":3"),
                "migrated history prevents older apps from dropping ending evidence"
            );
            string path = Path.Combine(root, "history.json");
            var store = new MatchHistoryStore(path);
            var concurrent = new MatchHistoryStore(path);
            string upgradePath = Path.Combine(root, "ending-upgrade.json");
            var upgrade = new MatchHistoryStore(upgradePath);
            var oldEvidence = a with { ReplayEvidenceVersion = 0 };
            upgrade.Import([oldEvidence]);
            Check(
                upgrade.Snapshot.Matches[0].Result == MatchResultKind.Excluded,
                "legacy uninspected endings stay out of statistics pending rescan"
            );
            Check(
                upgrade.Import([
                    a with
                    {
                        SavedUtc = a.SavedUtc.AddDays(4),
                        ImportedUtc = a.ImportedUtc.AddDays(4),
                        InterruptionReason = "Disconnected",
                    },
                ]) == 0
                    && upgrade.Snapshot.Matches[0].Match.SavedUtc == a.SavedUtc
                    && upgrade.Snapshot.Matches[0].Match.ImportedUtc == a.ImportedUtc
                    && upgrade.Snapshot.Matches[0].Match.InterruptionReason == "Disconnected",
                "same-content rescan enriches ending evidence without duplicating or redating a record"
            );
            Reject(
                () => upgrade.Decide(a.Id, MatchResultKind.TeamWin, 0),
                "interrupted replay cannot be reviewed into a rated win"
            );
            var scoped = new MatchHistoryStore(Path.Combine(root, "scoped-departure.json"));
            scoped.Import([
                a with
                {
                    ReplayEvidenceVersion = 1,
                    InterruptionReason = "A participant has a disconnect/unknown-outcome leave record (result 1).",
                },
            ]);
            scoped.SavePreferences(new() { OwnBattleTag = alpha.Display });
            var withDetails = a with
            {
                Players = [a.Players[0], a.Players[1] with { DisconnectReported = true, LeftAtMilliseconds = 1800000 }],
            };
            scoped.Import([withDetails]);
            var enriched = scoped.Snapshot.Matches[0];
            Check(
                enriched.Result == MatchResultKind.Unknown
                    && enriched.Match.InterruptionReason == ""
                    && enriched.Match.Players[1].DisconnectReported
                    && enriched.Match.Players[1].LeftAtMilliseconds == 1800000
                    && enriched.Match.Players[1].ReportedElo == a.Players[1].ReportedElo,
                "rescan replaces overbroad exclusion with participant evidence while preserving reported ratings"
            );
            var mismatch = new MatchHistoryStore(Path.Combine(root, "ambiguous-upgrade.json"));
            mismatch.Import([a with { ReplayEvidenceVersion = 1 }]);
            mismatch.Import([
                a with
                {
                    Players =
                    [
                        a.Players[0],
                        a.Players[1] with
                        {
                            BattleTag = "Different#1234",
                            DisconnectReported = true,
                        },
                    ],
                },
            ]);
            Check(
                mismatch.Snapshot.Matches[0].Match.ReplayEvidenceVersion == 1
                    && !mismatch.Snapshot.Matches[0].Match.Players[1].DisconnectReported,
                "ending-evidence upgrade cannot transfer a departure between mismatched identities"
            );
            Check(
                store.Import([b, a]) == 2 && store.Snapshot.Ratings.Count == 2,
                "batch import persists and resolves history"
            );
            byte[] original = File.ReadAllBytes(path);
            var beforeReread = store.Snapshot;
            long beforeRevision = store.Revision;
            store.Reload();
            store.Import([a, b]);
            Check(
                store.Revision == beforeRevision && ReferenceEquals(store.Snapshot, beforeReread),
                "reloading the same file and reimporting known games keep the current ledger and revision"
            );
            CheckHistoryReplacement(Path.Combine(root, "replacement.json"), a, Check, Reject);
            CheckRemoteRecovery(Path.Combine(root, "recovery.json"), a, Check);
            await LegionDecoderTests.Run(Check, root);
            await ReplayRecoveryWorkflowTests.Run(Check, root);
            Check(
                store.Import([a with { ReplaySha256 = new string('c', 64), SavedUtc = a.SavedUtc.AddDays(5) }]) == 0
                    && original.SequenceEqual(File.ReadAllBytes(path)),
                "same replay content deduplicates recompression and keeps its original date"
            );
            Check(
                store.Import([a with { ReplayEvidenceVersion = a.ReplayEvidenceVersion - 1, ExplicitWinnerTeam = 1 }])
                    == 0
                    && original.SequenceEqual(File.ReadAllBytes(path)),
                "an older decoder's explicit winner cannot replace newer replay evidence"
            );
            concurrent.SavePreferences(
                new()
                {
                    OwnBattleTag = alpha.Display,
                    Folder = root,
                    AutoImport = true,
                }
            );
            store.Decide(a.Id, MatchResultKind.TeamWin, 1);
            Check(
                store.Preferences.OwnBattleTag == alpha.Display && store.Snapshot.Ratings[0].After == 1484,
                "concurrent writer merges preferences and correction"
            );
            var settings = store.Preferences;
            settings.OwnBattleTag = beta.Display;
            Check(
                store.Preferences.OwnBattleTag == alpha.Display,
                "preferences cannot mutate loaded state by reference"
            );
            Check(
                store.Snapshot.Matches[0].Match.Players
                    is System.Collections.ObjectModel.ReadOnlyCollection<MatchPlayer>,
                "published player collections are immutable"
            );
            store.Decide(a.Id, null);
            Check(store.Snapshot.Ratings[0].After == 1516, "reset review recomputes inferred result");
            Check(File.Exists(path + ".bak"), "history writes retain a backup");
            Reject(() => store.Decide(a.Id, MatchResultKind.TeamWin, 22), "unrecorded winner rejected");
            Reject(
                () => store.Import([a with { Id = new string('d', 64), Players = [a.Players[0], a.Players[0]] }]),
                "duplicate player rejected before mutation"
            );
            Reject(
                () =>
                    store.Import([
                        a with
                        {
                            Id = new string('d', 64),
                            Players = [a.Players[0] with { ReportedWins = 99 }, a.Players[1]],
                        },
                    ]),
                "impossible counters rejected"
            );
            using (var writer = new FileStream(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Reject(
                    () => concurrent.Decide(a.Id, MatchResultKind.Excluded),
                    "writer contention fails without overwriting"
                );
            var seen = new PlayerRosterSnapshot(
                1,
                1,
                1,
                "Map",
                DateTimeOffset.UtcNow,
                false,
                [new(0, 1, 0, alpha.Display, alpha, true, false, "", "")]
            );
            store.Observe(seen);
            Check(
                store.Snapshot.Summary(alpha, null, null).LastSeenUtc == seen.ObservedUtc,
                "live lobby sightings update last seen"
            );
            long revision = store.Revision;
            store.Observe(seen);
            Check(store.Revision == revision, "unchanged roster does not write repeatedly");
            store.Observe(seen with { Frozen = true, ObservedUtc = seen.ObservedUtc!.Value.AddDays(1) });
            Check(
                store.Snapshot.Summary(alpha, null, null).LastSeenUtc == seen.ObservedUtc,
                "frozen gameplay snapshot cannot invent a new sighting"
            );
            File.WriteAllText(path, "{broken");
            Reject(store.Reload, "malformed history rejected");
            Reject(() => store.Import([a]), "corruption cannot be overwritten by import");
            Check(
                File.ReadAllText(path) == "{broken" && store.Snapshot.Matches.Count == 2,
                "corrupt file and previous in-memory history preserved"
            );

            string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "synthetic-match.w3g");
            var observed = ReplayInspector.Read(fixture) with { DurationMilliseconds = 1800000 };
            var unsupported = observed with { AdvertisedMapDigest = new string('d', 40), MapPath = "" };
            var importer = new ReplayMatchImporter();
            var twoTeams = observed with
            {
                Players = [observed.Players[0], new(2, beta)],
                Slots = [new(1, 0, 0, true, false), new(2, 1, 4, true, false)],
                Leaves = [new(1, 1, 9, 0, 1800000), new(2, 1, 13, 0, 1800000)],
            };
            var pinned = importer.Prepare(twoTeams, "pinned.w3g", a.SavedUtc);
            Check(
                LegionReplayMaps.IsPinned(pinned)
                    && pinned is { TeamsReliable: true, ExplicitWinnerTeam: 0 }
                    && pinned.Players.Select(p => p.Team).SequenceEqual(new[] { 0, 1 }),
                "pinned Legion sides and native victory are independent of save codes"
            );
            Check(
                pinned.Players.All(p =>
                    p is { ReportedGames: null, ReportedElo: null, ReportedWins: null, ReportedLeaves: null }
                ),
                "public import has no decoded counters"
            );
            var unpinned = importer.Prepare(
                twoTeams with
                {
                    AdvertisedMapDigest = new string('e', 40),
                    MapPath = "Maps/Legion_TD_11.6_Team_OZE.w3x",
                },
                "unpinned.w3g",
                a.SavedUtc
            );
            Check(
                !LegionReplayMaps.IsLegion(unpinned) && !unpinned.TeamsReliable,
                "an unpinned file name cannot establish Legion without the decoder"
            );
            string ownerPath = Path.Combine(root, "prior-history.json");
            var ownerHistory = new MatchHistoryStore(ownerPath);
            var ownerRecord = pinned with
            {
                ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion - 1,
                ExplicitWinnerTeam = null,
                Players =
                [
                    pinned.Players[0] with
                    {
                        ReportedElo = 1500,
                        ReportedGames = 11,
                        ReportedWins = 6,
                        ReportedLeaves = 1,
                    },
                    pinned.Players[1],
                ],
                FinalSave = new(
                    pinned.Players[0].BattleTag,
                    new("opaque fixture evidence", new string('f', 64), pinned.SavedUtc)
                ),
            };
            ownerHistory.Import([ownerRecord]);
            Check(
                ownerHistory.Snapshot.Matches.Single() is { WinnerTeam: null, EndingCounters: null }
                    && ownerHistory.Snapshot.LatestReported(twoTeams.Players[0].Identity).Player == null,
                "public ledger ignores historical save evidence"
            );
            byte[] ownerEvidence = File.ReadAllBytes(ownerPath);
            foreach (
                var (candidate, changed) in new[]
                {
                    (pinned with { DurationMilliseconds = pinned.DurationMilliseconds + 1 }, "duration"),
                    (
                        pinned with
                        {
                            Players =
                            [
                                pinned.Players[0] with
                                {
                                    Team = 1,
                                    Color = 4,
                                },
                                pinned.Players[1] with
                                {
                                    Team = 0,
                                    Color = 0,
                                },
                            ],
                        },
                        "teams"
                    ),
                }
            )
                Check(
                    MatchHistoryStore.ReadsMore(ownerRecord, candidate)
                        && ownerHistory.Import([candidate]) == 0
                        && ownerEvidence.SequenceEqual(File.ReadAllBytes(ownerPath)),
                    $"a newer public reread preserves the stored file when the final save's match {changed} would change"
                );
            ownerHistory.Import([pinned]);
            Check(
                new MatchHistoryStore(ownerPath).Snapshot.Matches.Single() is { WinnerTeam: 0, EndingCounters: null }
                    && File.ReadAllText(ownerPath).Contains("\"ReportedGames\":11")
                    && File.ReadAllText(ownerPath).Contains("\"FinalSave\":{"),
                "a public reread keeps stored evidence on disk and resolves the native result"
            );
            ReplayOutcomeEvidence Outcome(params ReplayLeave[] leaves) =>
                ReplayOutcomeEvidence.Read(observed with { Leaves = leaves }, a.Players, true);
            Check(
                Outcome(new ReplayLeave(1, 1, 9, 0, 1800000)).WinnerTeam == 0,
                "remote native victory belongs to its named participant"
            );
            Check(
                Outcome(new ReplayLeave(1, 12, 9, 0, 1800000), new(2, 12, 9, 0, 1800000)).WinnerTeam == 1,
                "local native result belongs to the replay saver even when records name both teams"
            );
            Check(
                Outcome(new ReplayLeave(1, 12, 9, 0, 1800000), new(2, 1, 13, 0, 1800000)).WinnerTeam == null,
                "local victory without an identifiable saver cannot attach to the wrong team"
            );
            Check(
                Outcome(new ReplayLeave(1, 14, 9, 0, 1800000)).WinnerTeam == null,
                "unknown connection reason cannot establish a native winner"
            );
            Check(
                Outcome(new ReplayLeave(1, 1, 9, 0, 1800000), new(2, 1, 9, 0, 1800000)).Conflicting,
                "opposing native victories are retained as conflicting evidence"
            );
            Check(
                Outcome(new ReplayLeave(1, 1, 9, 0, 1800000), new(2, 12, 10, 0, 1800000))
                    is { WinnerTeam: null, Draw: true },
                "native draw remains neutral even when another record reports victory"
            );
            var genericEnd = Outcome(new ReplayLeave(1, 1, 13, 4, 1799000), new(2, 12, 7, 4, 1800000));
            Check(
                genericEnd is { WinnerTeam: null, Draw: false }
                    && genericEnd.Detail.Contains("Final 30 seconds checked: 2"),
                "observed Legion 13/7 ending reports inspected evidence without inventing a win or draw"
            );
            Check(
                ReplayOutcomeEvidence
                    .Read(observed with { Leaves = [new(1, 1, 9, 0, 1800000)] }, a.Players, false)
                    .WinnerTeam == null,
                "native victory cannot rate an unsupported team layout"
            );
            var migration = new MatchHistoryStore(Path.Combine(root, "result-upgrade.json"));
            migration.Import([a with { ReplayEvidenceVersion = 2 }]);
            migration.Import([a with { ExplicitWinnerTeam = 1, OutcomeEvidence = "Corrected native saver result" }]);
            Check(
                migration.Snapshot.Matches[0].WinnerTeam == 1
                    && migration.Snapshot.Matches[0].Match.SavedUtc == a.SavedUtc
                    && migration.Snapshot.Matches[0].Detail == "Corrected native saver result",
                "rescan upgrades result interpretation without redating history"
            );
            var actions = new byte[16];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(actions, 42);
            var kingEnding = new LegionReplayEnding(actions);
            kingEnding.Unit(0x6830354b, 42);
            kingEnding.Select(1000, 1, 0x16, 1, 0, 1);
            kingEnding.Select(290000, 1, 0x16, 2, 0, 1);
            ReplaySlot[] sides = [new(1, 0, 0, true, false), new(2, 1, 4, true, false)];
            Check(
                kingEnding.Resolve(300000, sides, [])?.WinnerTeam == 0,
                "West wins on a terminal bare removal of the East king"
            );
            kingEnding.Select(291000, 1, 0x16, 1, 0, 1);
            Check(kingEnding.Resolve(300000, sides, []) == null, "reselecting the king invalidates a death inference");
            var drawEnding = new LegionReplayEnding([]);
            drawEnding.Command(110000, 1, "-draw");
            drawEnding.Resume(110100, 23, 1);
            drawEnding.Resume(111200, 23, 2);
            Check(
                drawEnding.Resolve(114800, sides, [])?.Draw == true,
                "closing draw vote and trigger timing recognize a draw"
            );
            var survivor = new LegionReplayEnding(actions);
            survivor.Unit(0x6830354b, 42);
            survivor.Select(1000, 1, 0x16, 1, 0, 1);
            survivor.Resume(285000, 23, 1);
            survivor.Resume(285500, 23, 2);
            survivor.Resume(287500, 23, 3);
            survivor.Resume(289500, 23, 4);
            Check(
                survivor.Resolve(300000, sides, [])?.WinnerTeam == 1,
                "East king survives when held across the terminal routine"
            );
            var forfeit = new LegionReplayEnding([]);
            forfeit.Command(299000, 2, "-ff");
            Check(
                forfeit.Resolve(300000, sides, [])?.WinnerTeam == 0 && forfeit.Resolve(400000, sides, []) == null,
                "forfeit depends on side, presence and closing time"
            );
            int participant = observed.Players[0].PlayerId;
            var closed = observed with { Leaves = [new(participant, 1, 13, 0, 1800000)] };
            Check(
                importer
                    .Prepare(closed, "closed.w3g", DateTimeOffset.UtcNow)
                    .InterruptionReason.Contains("one human team"),
                "actual single-team practice is explicitly ignored"
            );
            Check(
                importer
                    .Prepare(observed with { Leaves = [], AdvertisedMapDigest = "" }, "cut.w3g", DateTimeOffset.UtcNow)
                    .InterruptionReason.Contains("missing ending"),
                "recording missing participant endings is ignored"
            );
            var dcRecord = importer.Prepare(
                closed with
                {
                    Leaves = [new(participant, 1, 1, 0, 1800000)],
                },
                "disconnected.w3g",
                DateTimeOffset.UtcNow
            );
            Check(
                !dcRecord.InterruptionReason.Contains("disconnect")
                    && dcRecord.Players[0].DisconnectReported
                    && dcRecord.Players[0].LeftAtMilliseconds == 1800000,
                "disconnect/unknown-outcome evidence belongs to the participant, not the entire recording"
            );
            Check(
                importer
                    .Prepare(
                        closed with
                        {
                            Leaves = [new(participant, 12, 10, 0, 1800000)],
                        },
                        "draw.w3g",
                        DateTimeOffset.UtcNow
                    )
                    .ExplicitDraw,
                "explicit draw code is retained as a no-contest"
            );
            Check(
                importer.Prepare(unsupported, "unknown.w3g", DateTimeOffset.UtcNow).MapName == "Unknown map",
                "missing custom-map label preserves unrated identity history"
            );
            Reject(
                () =>
                    importer.Prepare(
                        unsupported with
                        {
                            MapPath = "bad\nmap.w3x",
                        },
                        "invalid.w3g",
                        DateTimeOffset.UtcNow
                    ),
                "invalid metadata rejected before batch commit"
            );
            string folder = Path.Combine(root, "replays");
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, "saved.w3g");
            File.Copy(fixture, file);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            File.Copy(fixture, Path.Combine(folder, "TempReplay.w3g"));
            File.WriteAllText(Path.Combine(folder, "broken.w3g"), "not a replay");
            File.SetLastWriteTimeUtc(Path.Combine(folder, "broken.w3g"), DateTime.UtcNow.AddMinutes(-2));
            string pollFolder = Directory.CreateDirectory(Path.Combine(root, "poll")).FullName;
            string pollPath = Path.Combine(root, "poll.json");
            var pollStore = new MatchHistoryStore(pollPath);
            var beforePoll = pollStore.Revision;
            File.Copy(fixture, Path.Combine(pollFolder, "old.w3g"));
            File.SetLastWriteTimeUtc(Path.Combine(pollFolder, "old.w3g"), DateTime.UtcNow.AddDays(-1));
            pollStore.SavePreferences(new() { AutoImport = true, Folder = pollFolder });
            Check(
                !pollStore.TrySetMapFacts(beforePoll, new Dictionary<string, MapFacts>(), out _),
                "stale map facts cannot advance the cache past a concurrent history change"
            );
            var poller = new ReplayHistoryService(pollStore);
            Check((await poller.PollNewAsync())?.Candidates == 0, "enabling polling does not import old saves");
            File.WriteAllBytes(Path.Combine(pollFolder, "new.w3g"), File.ReadAllBytes(fixture));
            Check(
                (await poller.PollNewAsync()) is { Added: 1, Candidates: 1 }
                    && (await new ReplayHistoryService(new MatchHistoryStore(pollPath)).PollNewAsync())?.Candidates
                        == 0,
                "new saves are imported once across restarts"
            );
            string batchPath = Path.Combine(root, "batch.json");
            var batchStore = new MatchHistoryStore(batchPath);
            var service = new ReplayHistoryService(batchStore);
            using (
                var writer = new FileStream(
                    batchPath + ".lock",
                    FileMode.OpenOrCreate,
                    FileAccess.Write,
                    FileShare.None
                )
            )
            {
                try
                {
                    await service.ScanAsync(new() { Folder = folder });
                    throw new Exception("import succeeded while another writer held the history lock");
                }
                catch (IOException)
                {
                    checks++;
                }
            }
            var result = await service.ScanAsync(new() { Folder = folder });
            Check(
                result is { Added: 1, Candidates: 2 } && result.Problems.Count == 1,
                "retry after a blocked import still reads the replay, skips TempReplay and reports the malformed file"
            );
            Check(
                (await service.ScanAsync(new() { Folder = folder })) is { Added: 0, AlreadyKnown: 1 },
                "unchanged files are not reparsed or duplicated"
            );
            Check(batchStore.Snapshot.Ratings.Count == 0, "single-player fixture never becomes a rated match");
            File.Copy(fixture, Path.Combine(folder, "broken.w3g"), overwrite: true);
            File.Copy(fixture, Path.Combine(folder, "copy.w3g"));
            var repaired = await service.ScanAsync(new() { Folder = folder });
            Check(
                repaired is { Candidates: 3, Added: 0, AlreadyKnown: 3, Problems.Count: 0 },
                "a cached replay, a repaired file and another copy all count as known after a rescan"
            );
            var savedTime = File.GetLastWriteTimeUtc(file);
            var damaged = File.ReadAllBytes(file);
            damaged[0] = 0;
            File.WriteAllBytes(file, damaged);
            File.SetLastWriteTimeUtc(file, savedTime);
            var overwritten = await service.ScanAsync(new() { Folder = folder });
            Check(
                overwritten is { AlreadyKnown: 2, Problems: [{ FileName: "saved.w3g" }] }
                    && batchStore.Snapshot.Matches.Count == 1,
                "a same-length rewrite with the original timestamp is rechecked and preserves the imported game"
            );
            // A game an older reader stored is read again wherever it sits in the
            // folder, not only when it is among the newest files.
            string older = Path.Combine(root, "older");
            Directory.CreateDirectory(older);
            File.Copy(fixture, Path.Combine(older, "old-game.w3g"));
            File.SetLastWriteTimeUtc(Path.Combine(older, "old-game.w3g"), DateTime.UtcNow.AddDays(-3));
            File.WriteAllText(Path.Combine(older, "newest.w3g"), "not a replay");
            var rereadStore = new MatchHistoryStore(Path.Combine(root, "reread.json"));
            rereadStore.Import([
                importer.Prepare(Path.Combine(older, "old-game.w3g")) with
                {
                    ReplayEvidenceVersion = 5,
                },
            ]);
            var rereadService = new ReplayHistoryService(rereadStore);
            var afterGame = await rereadService.ScanAsync(
                new() { Folder = older, RecentCount = 1 },
                writtenSince: DateTimeOffset.UtcNow.AddDays(-1)
            );
            Check(
                afterGame is { Candidates: 1, Problems.Count: 1 }
                    && rereadStore.Snapshot.Matches.Single().Match.ReplayEvidenceVersion == 5,
                "a post-game scan leaves older games for the next full history scan"
            );
            var reread = await rereadService.ScanAsync(new() { Folder = older, RecentCount = 1 });
            Check(
                reread is { Candidates: 2, Added: 0 }
                    && rereadStore.Snapshot.Matches.Single().Match.ReplayEvidenceVersion
                        == ReplayMatchImporter.EvidenceVersion,
                "an outdated stored game outside the newest files is read again"
            );
            Check(
                (await rereadService.ScanAsync(new() { Folder = older, RecentCount = 1 })) is { Candidates: 1 },
                "once current, it is not read again"
            );
            var reusedNameStore = new MatchHistoryStore(Path.Combine(root, "reused-name.json"));
            var missingRecording = Match('e', 3) with { FileName = "old-game.w3g", ReplayEvidenceVersion = 5 };
            reusedNameStore.Import([missingRecording]);
            var reusedNameService = new ReplayHistoryService(reusedNameStore);
            var outsideWindow = await reusedNameService.ScanAsync(new() { Folder = older, RecentCount = 1 });
            Check(
                outsideWindow is { Added: 0, AlreadyKnown: 0, Candidates: 2, Problems.Count: 2 }
                    && reusedNameStore.Snapshot.Matches.Single().Match.Id == missingRecording.Id,
                "an evidence reread cannot import an unrelated older recording that reused the stored filename"
            );
            var insideWindow = await reusedNameService.ScanAsync(new() { Folder = older, RecentCount = 2 });
            Check(
                insideWindow is { Added: 1, Problems.Count: 1 } && reusedNameStore.Snapshot.Matches.Count == 2,
                "widening the recent window imports the recording previously skipped for a mismatched identity"
            );
            var cachedOutsideWindow = await reusedNameService.ScanAsync(new() { Folder = older, RecentCount = 1 });
            Check(
                cachedOutsideWindow is { AlreadyKnown: 0, Problems.Count: 2 },
                "a cached recording still has to match the older history entry selected for rereading"
            );
            Check(
                rereadStore
                    .Snapshot.Matches.Single()
                    .Match.Players.All(p => p.ReportedElo == null && p.Recovery == RecoveryStatus.None),
                "ordinary evidence upgrades do not extract startup readings or assume a missing startup pair"
            );
            var cancelled = new CancellationToken(true);
            try
            {
                await service.ScanAsync(new() { Folder = folder }, token: cancelled);
                throw new Exception("cancellation ignored");
            }
            catch (OperationCanceledException)
            {
                checks++;
            }
            using (var writer = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                Reject(() => new ReplayMatchImporter().Prepare(file), "active writer cannot be imported");
            Reject(
                () => new ReplayMatchImporter().Prepare(Path.Combine(folder, "TempReplay.w3g")),
                "direct TempReplay import is rejected"
            );
        }
        finally
        {
            Directory.Delete(root, true);
        }
        Console.WriteLine($"{checks} match-history checks passed.");
    }
}
