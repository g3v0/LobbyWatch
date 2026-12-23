using LobbyWatch;
using Wc3.SimpleApi;

internal static class PlayedVisitImportTests
{
    internal static void Run(Action<bool, string> check)
    {
        var start = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddMinutes(25);
        const string owner = "FixturePlayer#1234",
            host = "FixtureHost#5678",
            lobby = "Recorded fixture lobby";
        const string original = "Maps/Download/Example.w3x",
            alias = @"C:\Fixture\Maps\Download\Example~1.w3x";
        string sha1 = new('a', 40);
        var file = new FileFingerprint(alias, new string('c', 64), 24, 10, "fixture identity", sha1);
        var selected = new SelectedListingEvidence(lobby, original, sha1, start.AddMinutes(-1));
        var played = new LobbyVisit("observed-visit", lobby, "", "Example", original, "", "Played", start)
        {
            CheckedFileInUse = file,
            GameReportedPath = alias,
            BeforeJoin = selected,
        };
        var replay = new RecordedMatch(
            new string('1', 64),
            new string('a', 64),
            "Fixture.w3g",
            end,
            end,
            "Example",
            sha1,
            "Example",
            "",
            (long)(end - start).TotalMilliseconds,
            true,
            "Fixture teams",
            [new(owner, 1, 0, 0, null, null, null, null, false), new(host, 2, 1, 1, null, null, null, null, false)],
            0,
            "Fixture"
        )
        {
            MapFile = original,
            Host = host,
            LobbyName = lobby,
            ReplayEvidenceVersion = 4,
        };
        var legacy = new LobbyVisit(replay.Id, lobby, host, replay.MapName, original, sha1, "Played", end)
        {
            ReplayId = replay.Id,
        };
        var matches = new MatchLedger([replay], [], [], owner);
        var labels = new VisitMapLabels(lobby, "", "Example", original);
        LobbyVisits Import(LobbyVisit[] rows, params RecordedMatch[] replays)
        {
            var visits = new LobbyVisits();
            visits.Load(rows);
            visits.ImportPlayed([], new MatchLedger(replays, [], [], owner), owner);
            return visits;
        }

        var scratch = Directory.CreateTempSubdirectory("ward-played-merge-");
        try
        {
            string database = Path.Combine(scratch.FullName, "catalog.sqlite");
            using (var catalog = new Catalog(database))
            {
                catalog.SaveLobby(played);
                catalog.SaveLobby(legacy);
                var visits = new LobbyVisits(catalog.UpdateLobbies);
                visits.Load(catalog.RecentLobbies());
                visits.ImportPlayed([], matches, owner);
                check(
                    visits.All.Single()
                        == played with
                        {
                            Host = host,
                            ReplayId = replay.Id,
                            ReplayMapSha1 = sha1,
                            ReplaySavedUtc = end,
                            ReplayDurationMilliseconds = replay.DurationMilliseconds,
                            BeforeReplay = labels,
                        },
                    "a stored replay supplies the missing host on the original Played visit by its checked numbered copy, keeping both times and the missing lobby hash"
                );
            }
            using (var catalog = new Catalog(database))
            {
                var visits = new LobbyVisits(catalog.UpdateLobbies);
                visits.Load(catalog.RecentLobbies());
                long revision = visits.Revision;
                visits.ImportPlayed([], matches, owner);
                check(
                    visits.Revision == revision
                        && visits.All.Single().GameReportedPath == alias
                        && visits.All.Single().CheckedFileInUse == file
                        && visits.All.Single().BeforeJoin == selected
                        && visits.All.Single().ReplayDurationMilliseconds == replay.DurationMilliseconds,
                    "reopening and importing again keeps the same SQLite row, exact path, fingerprint and selected-listing evidence"
                );
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }

        var otherReplay = replay with { Id = new string('2', 64), ReplaySha256 = new string('b', 64) };
        check(
            Import([played], replay, otherReplay).All.Count == 3
                && Import([played], otherReplay, replay).All.Count(v => v.Id == played.Id && v.ReplayId == "") == 1,
            "two recordings fit the same Played visit in either import order and neither gets its path"
        );
        var arrivedLater = Import([played], replay);
        arrivedLater.ImportPlayed([], new MatchLedger([otherReplay, replay], [], [], owner), owner);
        check(
            arrivedLater.All.Count == 3 && arrivedLater.All.Single(v => v.Id == played.Id) == played,
            "a competing replay arriving after the first attachment restores the observed row, including its originally unknown host"
        );
        check(
            Import([played, played with { Id = "other visit" }], replay).All.Count == 3,
            "two Played visits with the same checked map and overlapping time stay separate from the recording"
        );
        check(
            Import([played with { Host = host }], replay with { Host = "OtherHost#8910" }).All.Count == 2
                && Import([played], replay with { SavedUtc = end.AddMinutes(5) }).All.Count == 2
                && Import([played], replay with { LobbyName = "A different room" }).All.Count == 2,
            "a different host, replay interval or lobby name cannot acquire the alias from a Played visit"
        );
        check(
            Import([played with { CheckedFileInUse = null }], replay).All.Count == 2
                && Import([played with { Sha1 = new string('f', 40) }], replay).All.Count == 2,
            "the shared filename, reported path or earlier selection alone cannot link a replay, and a conflicting joined digest prevents a merge"
        );
        var wrong = file with { Sha1 = new string('d', 40) };
        var different = played with { Sha1 = sha1, CheckedFileInUse = null, WrongFileInUse = wrong };
        check(
            Import([different], replay).All.Single()
                == different with
                {
                    Host = host,
                    ReplayId = replay.Id,
                    ReplayMapSha1 = sha1,
                    ReplaySavedUtc = end,
                    ReplayDurationMilliseconds = replay.DurationMilliseconds,
                    BeforeReplay = labels,
                },
            "a known advertisement and a different file observed in use both survive replay attachment"
        );
        check(
            Import([legacy], replay).All.Single() is { Sha1: "", CheckedFileInUse: null, GameReportedPath: "" } only
                && only.ReplayMapSha1 == sha1
                && only.ReplaySavedUtc == end,
            "a legacy replay-only row retains the replay digest and never treats its recorded filename as a local observation"
        );
        check(
            Import([played, legacy with { GameReportedPath = @"C:\Fixture\Maps\Elsewhere.w3x" }], replay).All.Count
                == 2,
            "conflicting retained paths prevent removal of either saved row"
        );

        BattleTag.TryParse(owner, out var me);
        BattleTag.TryParse(host, out var them);
        var session = new PostGameSession(
            Guid.NewGuid().ToString("N"),
            alias,
            start,
            end,
            [new(0, 1, 0, owner, me, true, false, "", ""), new(1, 2, 1, host, them, false, false, "", "")]
        )
        {
            Host = host,
            LobbyName = lobby,
            MapName = "Example",
        };
        var localSession = played with
        {
            Id = session.Id,
            SessionId = session.Id,
            CheckedFileInUse = null,
            BeforeJoin = null,
            GameReportedPath = "",
        };
        var split = new LobbyVisits();
        split.Load([played, localSession, legacy]);
        split.ImportPlayed([session], matches, owner);
        check(
            split.All.Single()
                == played with
                {
                    Host = host,
                    SessionId = session.Id,
                    ReplayId = replay.Id,
                    ReplayMapSha1 = sha1,
                    ReplaySavedUtc = end,
                    ObservedStartUtc = start,
                    ObservedEndUtc = end,
                    ReplayDurationMilliseconds = replay.DurationMilliseconds,
                    BeforeReplay = labels with { Host = host },
                },
            "a separately stored session, observed visit and separately imported replay converge on the original visit"
        );
        var partial = session with { Players = [session.Players[0], session.Players[1] with { Identity = null }] };
        var partialVisits = new LobbyVisits();
        partialVisits.Load([played]);
        partialVisits.ImportPlayed([partial], matches, owner);
        check(
            partialVisits.All.Single() is { ReplayId.Length: > 0, SessionId.Length: > 0, Sha1: "" },
            "the checked file and matching interval identify the replay when only part of the observed roster has BattleTags"
        );
        var contradicts = new LobbyVisits();
        contradicts.Load([played]);
        BattleTag.TryParse("OtherPlayer#3300", out var outsider);
        contradicts.ImportPlayed(
            [partial with { Players = [partial.Players[0] with { Identity = outsider }, partial.Players[1]] }],
            matches,
            owner
        );
        check(
            contradicts.All.Count == 2,
            "a known contradictory player still blocks a replay link for a partial roster"
        );
        var ambiguous = new LobbyVisits();
        ambiguous.Load([played]);
        ambiguous.ImportPlayed([session, session with { Id = Guid.NewGuid().ToString("N") }], matches, owner);
        check(
            ambiguous.All.Count == 4
                && ambiguous.All.Single(v => v.Id == played.Id) == played
                && ambiguous.All.Single(v => v.Id == replay.Id).SessionId == "",
            "a replay and visit that fit two observed sessions stay unlinked in both directions"
        );
    }
}
