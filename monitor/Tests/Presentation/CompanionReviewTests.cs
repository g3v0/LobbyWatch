using LobbyWatch;
using Wc3.SimpleApi;

internal static class CompanionReviewTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok)
                throw new Exception(why);
            checks++;
            Console.WriteLine("PASS " + why);
        }
        var settings = new Settings();
        settings.Presentation.PostGameReview = false;
        Check(!settings.DeepClone().Presentation.PostGameReview, "review preference survives settings cloning");
        Check(
            !Json.Read<Settings>(Json.Write(settings)).Presentation.PostGameReview,
            "review preference survives storage"
        );

        BattleTag.TryParse("Alpha#1234", out var a);
        BattleTag.TryParse("Beta#1234", out var b);
        var now = new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);
        LobbyPlayer[] players =
        [
            new(0, 1, 0, a!.Display, a, true, false, "", "1") { ColorIndex = 23 },
            new(4, 2, 1, b!.Display, b, false, false, "", "1"),
        ];
        var roster = new PlayerRosterSnapshot(1, 1, 1, "Maps/Download/Legion.w3x", now, false, players);
        var tracker = new PostGameReviewTracker();
        Check(
            tracker.Observe(MenuPhase.Results, roster, 1, now) == null,
            "starting the app on results cannot invent a completed session"
        );
        tracker.Observe(MenuPhase.Lobby, roster, 1, now);
        tracker.Observe(MenuPhase.Loading, roster with { Frozen = true }, 1, now.AddSeconds(2));
        tracker.Observe(MenuPhase.Playing, roster with { Frozen = true }, 1, now.AddSeconds(5));
        Check(
            tracker.Observe(MenuPhase.Unknown, PlayerRosterSnapshot.Empty, 1, now.AddMinutes(5)) == null,
            "connection uncertainty is not a game end"
        );
        var session = tracker.Observe(MenuPhase.Menus, PlayerRosterSnapshot.Empty, 1, now.AddMinutes(30));
        Check(
            session?.Players.Count == 2 && session.Players[0].Identity == a,
            "game end preserves both teams after live roster clearing"
        );
        Check(
            tracker.Observe(MenuPhase.Results, PlayerRosterSnapshot.Empty, 1, now.AddMinutes(30)) == null,
            "repeated end updates do not create duplicate review sessions"
        );
        tracker.Observe(MenuPhase.Lobby, roster, 1, now.AddMinutes(31));
        tracker.Observe(MenuPhase.Loading, roster, 1, now.AddMinutes(32));
        Check(
            tracker.Observe(MenuPhase.Lobby, roster, 1, now.AddMinutes(32)) == null,
            "cancelled loading does not trigger match review"
        );
        tracker.Observe(MenuPhase.Playing, roster, 1, now.AddMinutes(33));
        Check(
            tracker.Observe(MenuPhase.Menus, PlayerRosterSnapshot.Empty, 2, now.AddMinutes(34)) == null,
            "a replacement game process cannot finish the previous session"
        );
        var single = new PostGameReviewTracker();
        single.Observe(MenuPhase.Lobby, roster with { Players = [players[0]] }, 1, now);
        single.Observe(MenuPhase.Playing, roster, 1, now);
        Check(
            single.Observe(MenuPhase.Menus, roster, 1, now.AddMinutes(30)) == null,
            "actual one-team practice games do not trigger review"
        );
        var missing = new PostGameReviewTracker();
        missing.Observe(MenuPhase.Lobby, roster, 1, now);
        missing.Observe(MenuPhase.Lobby, PlayerRosterSnapshot.Empty, 1, now.AddSeconds(1));
        missing.Observe(MenuPhase.Playing, PlayerRosterSnapshot.Empty, 1, now.AddSeconds(2));
        Check(
            missing.Observe(MenuPhase.Menus, PlayerRosterSnapshot.Empty, 1, now.AddMinutes(30)) == null,
            "missing lobby identities cannot inherit an earlier roster"
        );
        var exit = new PostGameReviewTracker();
        var lobbyMenu = new MenuSnapshot(MenuPhase.Lobby) { LobbyName = "Friday Legion", Host = a!.Display };
        exit.Observe(MenuPhase.Lobby, roster, 7, now, lobbyMenu);
        var selected = new SelectedListingEvidence(lobbyMenu.LobbyName, roster.MapFile, new string('b', 40), now);
        exit.Observe(MenuPhase.Lobby, roster, 7, now, lobbyMenu with { BeforeJoin = selected });
        exit.Observe(MenuPhase.Playing, roster, 7, now.AddSeconds(1));
        var closed = exit.FinishGame(now.AddMinutes(30));
        Check(
            closed?.Title == "Friday Legion"
                && closed.Host == a.Display
                && closed.ScoreWinner == null
                && exit.FinishGame(now) == null,
            "a process exit saves one observed session with lobby, host and roster before the observer resets"
        );
        Check(
            closed?.BeforeJoin == selected && closed.MapSha1 == "",
            "an observed game keeps the selected listing hash separately when its roster is unchanged"
        );
        string Score(string secondTag, bool replay = false, bool aWon = true, bool bWon = false) =>
            System.Text.Json.JsonSerializer.Serialize(
                new
                {
                    messageType = "UpdateScoreInfo",
                    payload = new
                    {
                        scoreInfo = new
                        {
                            mapInfo = new { isReplay = replay },
                            players = new[]
                            {
                                new
                                {
                                    battleTag = a.Display,
                                    teamIndex = 0,
                                    won = aWon,
                                    isAi = false,
                                },
                                new
                                {
                                    battleTag = secondTag,
                                    teamIndex = 1,
                                    won = bWon,
                                    isAi = false,
                                },
                            },
                        },
                    },
                }
            );
        exit.ApplyScore(Score(b!.Display, replay: true), closed!.EndedUtc);
        exit.ApplyScore(Score("Other#1234"), closed.EndedUtc);
        Check(exit.Latest!.ScoreWinner == null, "playback and a different roster cannot supply this game's result");
        exit.ApplyScore(Score(b.Display), closed.EndedUtc);
        Check(
            MatchReviewView.Waiting(exit.Latest!).Result == "Team 1 won",
            "unanimous live scores resolve the result before a replay exists"
        );
        var acceptedScore = exit.Latest;
        exit.ApplyScore(Score(b.Display), closed.EndedUtc.AddSeconds(1));
        Check(
            ReferenceEquals(exit.Latest, acceptedScore),
            "a repeated score winner keeps the existing session snapshot"
        );
        exit.ApplyScore(Score("Other#1234", aWon: false, bWon: true), closed.EndedUtc.AddSeconds(2));
        Check(
            ReferenceEquals(exit.Latest, acceptedScore),
            "a score from a different roster cannot revoke the accepted winner"
        );
        string folder = Path.Combine(Path.GetTempPath(), "LobbyWatch-ended-" + Guid.NewGuid().ToString("N"));
        try
        {
            var file = Path.Combine(folder, "matches.json");
            var store = new MatchHistoryStore(file);
            store.RecordSession(closed);
            store.RecordSession(exit.Latest!);
            var reopened = new MatchHistoryStore(file);
            Check(
                reopened.ObservedGames.Single().Players[1].Identity == b
                    && reopened.ObservedGames.Single().ScoreWinner == 0
                    && reopened.Snapshot.Ratings.Count == 0,
                "observed games survive restart and later scores update one unrated record"
            );
            var rematch = closed with
            {
                Id = Guid.NewGuid().ToString("N"),
                Players = [players[0] with { ColorIndex = 0 }, players[1]],
            };
            store.RecordSession(rematch);
            reopened.Reload();
            Check(
                File.ReadAllText(file).Contains("\"SchemaVersion\":9")
                    && MatchReviewView.Waiting(reopened.ObservedGames.Single(g => g.Id == closed.Id)).Players
                        is [{ ColorIndex: 23 }, { ColorIndex: null }]
                    && MatchReviewView
                        .Waiting(reopened.ObservedGames.Single(g => g.Id == rematch.Id))
                        .Players[0]
                        .ColorIndex == 0,
                "the same player can switch colors across saved games and an older colorless row stays unknown"
            );
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
        exit.ApplyScore(Score(b.Display, bWon: true), closed.EndedUtc);
        Check(
            exit.Latest!.ScoreWinner == null && exit.Latest.ScoreConflict,
            "contradictory personal victories withhold a team verdict"
        );

        var disputed = new PostGameReviewTracker();
        disputed.Observe(MenuPhase.Lobby, roster, 1, now);
        disputed.Observe(MenuPhase.Playing, roster, 1, now.AddSeconds(1));
        disputed.FinishGame(closed.EndedUtc);
        disputed.ApplyScore(Score(b.Display), closed.EndedUtc);
        string oppositeScore = Score(b.Display, aWon: false, bWon: true);
        disputed.ApplyScore(oppositeScore, closed.EndedUtc.AddMinutes(2).AddTicks(1));
        Check(
            disputed.Latest is { ScoreWinner: 0, ScoreConflict: false },
            "a score outside the session window leaves the accepted winner in place"
        );
        disputed.ApplyScore(oppositeScore, closed.EndedUtc.AddMinutes(2));
        Check(
            disputed.Latest is { ScoreWinner: null, ScoreConflict: true },
            "a complete score naming the opposite winner revokes the result at the end of the session window"
        );
        var conflicted = disputed.Latest;
        disputed.ApplyScore(oppositeScore, closed.EndedUtc.AddMinutes(2));
        Check(ReferenceEquals(disputed.Latest, conflicted), "a later score preserves an established session conflict");

        var waiting = MatchReviewView.Waiting(session!);
        Check(
            !waiting.ReplayAvailable && waiting.Players.All(p => p.Result == "Unresolved"),
            "a captured roster cannot fabricate winner or leaver evidence"
        );

        var match = new RecordedMatch(
            new('a', 64),
            new('a', 64),
            "fixture.w3g",
            now.AddMinutes(30),
            now.AddMinutes(30),
            "Legion fixture",
            new('a', 40),
            "fixture",
            "fixture",
            1800000,
            true,
            "Fixture teams",
            [
                new(a!.Display, 1, 0, 0, 2500, 10, 5, 0, false),
                new(b!.Display, 2, 1, 4, 1600, 10, 5, 0, true) { LeftAtMilliseconds = 1500000 },
            ],
            0,
            "Fixture winner"
        )
        {
            ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
        };
        var ledger = new MatchLedger([match], [], []);
        Check(
            PostGameReviewTracker.FindMatch(session!, ledger.Matches)?.Match.Id == match.Id,
            "recent matching roster binds the saved replay"
        );
        var duplicate = new MatchLedger([match, match with { Id = new('b', 64) }], [], []);
        Check(
            PostGameReviewTracker.FindMatch(session!, duplicate.Matches) == null,
            "ambiguous replay candidates stay unbound"
        );
        var older = new MatchLedger([match with { SavedUtc = now.AddMinutes(-1) }], [], []);
        Check(
            PostGameReviewTracker.FindMatch(session!, older.Matches) == null,
            "an older game with the same players is not the post-game review"
        );
        var later = new MatchLedger([match with { SavedUtc = session!.EndedUtc.AddMinutes(3) }], [], []);
        Check(
            PostGameReviewTracker.FindMatch(session!, later.Matches) == null,
            "a later game with the same roster cannot attach outside the save window"
        );
        var other = new MatchLedger(
            [match with { Players = [match.Players[0], match.Players[1] with { BattleTag = "Other#1234" }] }],
            [],
            []
        );
        Check(
            PostGameReviewTracker.FindMatch(session!, other.Matches) == null,
            "a different player's replay cannot attach to this session"
        );
        var review = MatchReviewView.From(ledger.Matches[0], ledger);
        var replayReview = MatchReviewView.From(ledger.Matches[0], ledger, session);
        Check(
            replayReview.Players is [{ ColorIndex: 0 }, { ColorIndex: 4 }],
            "the replay's recorded colors take precedence over the earlier lobby"
        );
        var heldReview = MatchReviewView.From(
            ledger.Matches[0] with
            {
                Map = new(MapStanding.Unreviewed, "Fixture map"),
            },
            ledger
        );
        Check(
            review.Counted
                && !review.NeedsMapReview
                && !heldReview.Counted
                && heldReview.NeedsMapReview
                && heldReview.Result == "Team 1 won"
                && heldReview.WinningSide == 0
                && heldReview.Source == ledger.Matches[0].Source
                && heldReview.Date == match.SavedUtc
                && heldReview.MapName == match.MapName,
            "held and counted headers keep result, standing, source and context distinct"
        );
        Check(
            review.Players[0].Result == "Win"
                && review.Players[1].Result == "Loss"
                && review.Players[1].Departure.Contains("Left early"),
            "review exposes recorded winner, loser and departure separately"
        );
        Check(
            review.Players[0].GameElo == "2500" && review.Players[0].LocalSkill.Contains("1500"),
            "reported in-game ELO remains separate from local skill"
        );
        var winningLeaver = new MatchLedger(
            [match with { Players = [match.Players[0] with { LeftEarly = true }, match.Players[1]] }],
            [],
            []
        );
        Check(
            MatchReviewView.From(winningLeaver.Matches[0], winningLeaver).Players[0].Result == "Loss",
            "a winning-team leaver retains the existing personal-loss rule"
        );
        var draw = new MatchLedger([match with { ExplicitWinnerTeam = null, ExplicitDraw = true }], [], []);
        var drawReview = MatchReviewView.From(draw.Matches[0], draw);
        Check(
            draw.Ratings.Count == 1
                && drawReview.Draw
                && drawReview.Players[0] is { Result: "Draw", LocalSkill: "—" }
                && drawReview.Players[1] is { Result: "Loss", LocalSkill: "1500 → 1484" },
            "a drawn team's early leaver receives the only personal loss in the review"
        );
        var unknown = new MatchLedger([match with { ExplicitWinnerTeam = null }], [], []);
        Check(
            MatchReviewView.From(unknown.Matches[0], unknown).Players.All(p => p.Result == "Unresolved"),
            "departure timing alone does not infer a winner"
        );
        var disconnected = new MatchLedger(
            [match with { Players = [match.Players[0], match.Players[1] with { DisconnectReported = true }] }],
            [],
            []
        );
        Check(
            MatchReviewView.From(disconnected.Matches[0], disconnected).Players[1].Departure.Contains("DC reported"),
            "reported disconnect is visible rather than stated as deliberate leaving"
        );
        Console.WriteLine($"{checks} post-game review checks passed.");
    }
}
