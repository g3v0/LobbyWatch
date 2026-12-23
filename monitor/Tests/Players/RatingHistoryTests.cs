using System.Text.Json.Nodes;
using LobbyWatch;
using LobbyWatch.Replays;
using Wc3.SimpleApi;

static partial class RatingHistoryTests
{
    static BattleTag Tag(string text = "Synthetic#1234")
    {
        if (!BattleTag.TryParse(text, out var tag))
            throw new Exception("Bad fixture identity");
        return tag!;
    }

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok)
                throw new Exception(why);
            checks++;
        }
        void Reject(Action action, string why)
        {
            try
            {
                action();
            }
            catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException)
            {
                checks++;
                return;
            }
            throw new Exception(why);
        }
        var importer = new ReplayRatingImporter();
        var saved = DateTimeOffset.Parse("2026-11-15T13:00:00Z");
        var prepared = new ImportedRatingReplay(
            new string('a', 64),
            "fixture-provider",
            "Fixture",
            "1",
            new string('e', 64),
            "fixture-schema",
            "unspecified",
            "unspecified",
            "replay-startup-reported",
            saved,
            saved,
            [new(Tag().Display, 1, 1531, 12)],
            [new(2, "Unknown#1234", "Fixture issue")]
        );
        string root = Path.Combine(Path.GetTempPath(), "WC3RatingFixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "ratings.json");
            var a = new PlayerRatingHistoryStore(path);
            var b = new PlayerRatingHistoryStore(path);
            var notes = new PlayerNotesStore(Path.Combine(root, "players.json"));
            CheckRatingRevisions(Path.Combine(root, "revisions.json"), prepared, Check);
            CheckMissingStats(Path.Combine(root, "missing.json"), prepared, Check, Reject);
            CheckMigration(root, saved, Check, Reject);
            notes.Save(Tag(), "Keep me", true, null);
            byte[] noteBytes = File.ReadAllBytes(Path.Combine(root, "players.json"));
            Check(
                a.Import(prepared) && a.For(Tag()).Count == 1 && a.For(Tag("Synthetic#9999")).Count == 0,
                "identity-discriminated history saved"
            );
            byte[] original = File.ReadAllBytes(path);
            Check(
                !b.Import(prepared with { ReplaySavedUtc = saved.AddDays(1), ImportedUtc = saved.AddDays(2) })
                    && original.SequenceEqual(File.ReadAllBytes(path)),
                "duplicate replay keeps original timestamps and bytes"
            );
            Check(
                b.Issues(prepared.ReplaySha256).Count == 1 && b.For(Tag("Unknown#1234")).Count == 0,
                "partial import retains skipped reasons without rating"
            );
            var older = prepared with
            {
                ReplaySha256 = new string('b', 64),
                ReplaySavedUtc = saved.AddDays(-1),
                Players = [new(Tag().Display, 1, 1500, 11)],
            };
            Check(
                b.Import(older)
                    && a.Import(
                        prepared with
                        {
                            ReplaySha256 = new string('c', 64),
                            ReplaySavedUtc = saved.AddDays(1),
                            Players = [new(Tag().Display, 1, 1556, 13)],
                        }
                    ),
                "stale writers merge imports"
            );
            b.Reload();
            Check(
                b.For(Tag()).Select(p => p.GamesPlayed).SequenceEqual(new[] { 13, 12, 11 }),
                "history follows saved replay time, not import order"
            );
            Check(
                File.Exists(path + ".bak")
                    && noteBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(root, "players.json"))),
                "atomic backup and notes untouched"
            );
            using (var held = new FileStream(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Reject(() => a.RemoveReplay(older.ReplaySha256), "concurrent writer fails visibly");
            Check(
                a.RemoveReplay(older.ReplaySha256) && !a.RemoveReplay(older.ReplaySha256),
                "delete one import idempotently"
            );
            Check(
                a.For(Tag()).Count == 2
                    && noteBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(root, "players.json"))),
                "delete keeps other history and notes"
            );
            Reject(
                () =>
                    a.Import(
                        prepared with
                        {
                            ReplaySha256 = new string('d', 64),
                            Players = [new(Tag().Display, 1, -1, 12)],
                        }
                    ),
                "negative rating rejected"
            );
            Reject(
                () =>
                    a.Import(
                        prepared with
                        {
                            ReplaySha256 = new string('d', 64),
                            Players = [prepared.Players[0], prepared.Players[0]],
                        }
                    ),
                "duplicate players rejected"
            );
            var disk = new PlayerRatingHistoryStore(path);
            Check(disk.All().Count == 2, "history reload roundtrip");
            File.WriteAllText(path, "{broken");
            Reject(() => a.Reload(), "corrupt history visible");
            Check(
                a.All().Count == 2 && File.ReadAllText(path) == "{broken",
                "corruption preserves file and loaded snapshot"
            );
            Reject(() => a.Import(older), "mutation cannot overwrite corruption");
            string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "synthetic-match.w3g");
            string active = Path.Combine(root, "TempReplay.w3g");
            File.Copy(fixture, active);
            Reject(() => importer.Prepare(active), "TempReplay never imported");
            string shared = Path.Combine(root, "saved.w3g");
            File.Copy(fixture, shared);
            using (var writer = new FileStream(shared, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                Reject(() => importer.Prepare(shared), "actively written replay not imported");
            File.WriteAllBytes(shared, File.ReadAllBytes(fixture)[..100]);
            Reject(() => importer.Prepare(shared), "incomplete saved replay not imported");
        }
        finally
        {
            Directory.Delete(root, true);
        }
        LegionScoreboardReaderTests.Run(Check);
        Console.WriteLine($"{checks} rating history checks passed.");
    }

    static void CheckMigration(
        string root,
        DateTimeOffset saved,
        Action<bool, string> check,
        Action<Action, string> reject
    )
    {
        var map = LegionReplayMaps.Supported[0];
        var match = new RecordedMatch(
            new string('c', 64),
            new string('a', 64),
            "fixture.w3g",
            saved,
            saved,
            "Legion TD",
            map.Sha1,
            "Fixture",
            LegionReplayMaps.CounterProfile,
            1800000,
            true,
            "Fixture teams",
            [
                new(Tag().Display, 1, 0, 0, null, null, null, null, false),
                new("Other#2222", 2, 1, 4, 1700, 36, 20, 0, false),
            ],
            null,
            "Unknown"
        )
        {
            ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
        };
        var entry = new ImportedRatingReplay(
            match.ReplaySha256,
            "team-oze-legion-td",
            "Legion TD Team OZE",
            map.Version,
            map.Sha256,
            "team-oze-save-29-v1",
            "unspecified",
            "unspecified",
            "replay-startup-reported",
            saved.AddDays(3),
            saved.AddDays(4),
            [new("synthetic#1234", 1, 1531, 12), new("Other#2222", 2, 999, 10), new("Observer#3333", 3, 2000, 40)],
            []
        );
        string archivePath = Path.Combine(root, "archive.json"),
            path = Path.Combine(root, "matches.json");
        var archive = new PlayerRatingHistoryStore(archivePath);
        var history = new MatchHistoryStore(path);
        var missing = new MatchReviewPlayer(Tag().Display, Tag(), 0, "Loss", "Not recorded", "Not reported", "")
        {
            HasReportedElo = false,
        };
        archive.Import(entry);
        check(
            history.LinkLegacyRatings(archive.LegionImports()) == 0
                && !File.Exists(path)
                && missing.WithRatingHistory(history.Snapshot).GameElo == "Not reported",
            "an archive alone never fabricates a match, roster or prior rating"
        );
        history.Import([match]);
        history.Decide(match.Id, MatchResultKind.Draw);
        var initial = File.ReadAllBytes(path);
        foreach (
            var mismatch in new[]
            {
                entry with
                {
                    ReplaySha256 = match.Id,
                },
                entry with
                {
                    Provider = "other",
                },
                entry with
                {
                    Schema = "other",
                },
                entry with
                {
                    MapSha256 = LegionReplayMaps.Supported[3].Sha256,
                },
                entry with
                {
                    MapVersion = "other",
                },
                entry with
                {
                    Players = [entry.Players[0] with { PlayerId = 2 }],
                },
                entry with
                {
                    Players = [entry.Players[0] with { BattleTag = "Synthetic#9999" }],
                },
            }
        )
        {
            archive.RemoveReplay(entry.ReplaySha256);
            archive.Import(mismatch);
            check(
                history.LinkLegacyRatings(archive.LegionImports()) == 0
                    && initial.SequenceEqual(File.ReadAllBytes(path)),
                "a content hash, namesake, different ID, map or provider cannot authorize migration"
            );
            archive.RemoveReplay(mismatch.ReplaySha256);
        }
        archive.Import(entry);
        var ambiguous = new MatchHistoryStore(Path.Combine(root, "ambiguous.json"));
        ambiguous.Import([match, match with { Id = new string('f', 64) }]);
        check(
            ambiguous.LinkLegacyRatings(archive.LegionImports()) == 0,
            "multiple matches claiming one file hash never receive archive evidence"
        );
        var board = new MatchHistoryStore(Path.Combine(root, "archived-board.json"));
        var roster = match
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
            "fixture.w3x",
            saved.AddMinutes(-30),
            saved,
            roster
        )
        {
            MapSha1 = map.Sha1,
        };
        board.RecordScoreboard(session, saved, [new("Synthetic", "Win", 1550, 8)]);
        board.Import([match]);
        check(
            board.LinkLegacyRatings(archive.LegionImports()) == 0 && board.Snapshot.LatestElo(Tag())?.Elo == 1558,
            "a recorded scoreboard opening blocks a conflicting archived starting rating"
        );
        var original = File.ReadAllBytes(archivePath);
        int migrated = history.LinkLegacyRatings(archive.LegionImports());
        var copy = new MatchHistoryStore(path);
        var loaded = copy.Snapshot.Matches.Single();
        check(
            migrated == 1
                && original.SequenceEqual(File.ReadAllBytes(archivePath))
                && loaded.Result == MatchResultKind.Draw
                && loaded.Match.SavedUtc == saved
                && loaded.Match.Players.Count == 2
                && loaded.Match.Players[1].LegacyStartup == null
                && loaded.Match.Players[0]
                    is {
                        ReportedGames: null,
                        ReportedWins: null,
                        ReportedLeaves: null,
                        ReportedElo: null,
                        RemoteStartupVerified: false
                    },
            "links preserve the archive, full counter evidence, review and original match date without inventing counters"
        );
        long revision = history.Revision;
        check(
            history.LinkLegacyRatings(archive.LegionImports()) == 0 && history.Revision == revision,
            "migration is idempotent"
        );
        check(archive.All().Count > 0, "conversion preserves the standalone archive for inspection");
        check(
            loaded.Match.Players[0].LegacyStartup is { Elo: 1531, GamesPlayed: 12 }
                && copy.Document.Matches.Single().Players[1].ReportedElo == 1700
                && File.ReadAllText(path).Contains("\"SchemaVersion\":11"),
            "only a uniquely linked participant without stronger evidence receives the two legacy fields"
        );
        var prior = missing.WithRatingHistory(copy.Snapshot, saved);
        check(
            prior.LastEloDate == saved
                && prior.GameElo == "1531"
                && missing.WithRatingHistory(copy.Snapshot, saved.AddTicks(-1)).GameElo == "Not reported"
                && (missing with { Identity = Tag("Synthetic#9999") }).WithRatingHistory(copy.Snapshot).GameElo
                    == "Not reported",
            "dated fallback respects the original replay's date and full BattleTag"
        );
        archive.RemoveReplay(entry.ReplaySha256);
        copy.Decide(match.Id, MatchResultKind.Excluded);
        check(copy.Snapshot.LatestElo(Tag()) == null, "excluded matches supply no archived ELO");
        copy.Decide(match.Id, null);
        check(copy.Snapshot.LatestElo(Tag())?.Elo == 1531, "archive removal leaves migrated evidence intact");
        copy.Import([
            match with
            {
                RemoteStartupVersion = 1,
                Players =
                [
                    match.Players[0] with
                    {
                        RemoteStartupVerified = true,
                        ReportedElo = 1550,
                        ReportedGames = 12,
                        ReportedWins = 7,
                        ReportedLeaves = 1,
                    },
                    match.Players[1],
                ],
            },
        ]);
        check(
            copy.Snapshot.LatestGameReport(Tag()) is { Elo: 1550, GamesPlayed: 12, Wins: 7, Leaves: 1 }
                && copy.Snapshot.Matches.Single().Match.Players[0].LegacyStartup is { Elo: 1531, GamesPlayed: 12 },
            "a complete verified replay reading supersedes the weaker observation while preserving it on disk"
        );
        var damaged = JsonNode.Parse(File.ReadAllBytes(path))!;
        damaged["Matches"]![0]!["Players"]![0]!["LegacyStartup"]!.AsObject().Remove("Elo");
        File.WriteAllText(path, damaged.ToJsonString());
        reject(copy.Reload, "missing legacy ELO silently became zero");
    }

    static void CheckMissingStats(
        string path,
        ImportedRatingReplay replay,
        Action<bool, string> check,
        Action<Action, string> reject
    )
    {
        var store = new PlayerRatingHistoryStore(path);
        store.Import(replay with { Players = [replay.Players[0] with { Elo = 0, GamesPlayed = 0 }] });
        var original = File.ReadAllBytes(path);
        var other = replay with { ReplaySha256 = new string('d', 64) };
        var revision = store.Revision;
        foreach (string field in new[] { nameof(StoredPlayerRating.Elo), nameof(StoredPlayerRating.GamesPlayed) })
        {
            var document = JsonNode.Parse(original)!;
            document["Replays"]![0]!["Players"]![0]!.AsObject().Remove(field);
            string damaged = document.ToJsonString();
            File.WriteAllText(path, damaged);
            reject(store.Reload, "Missing " + field + " was accepted as a reported zero.");
            reject(() => store.Import(other), "Import rewrote a history with missing " + field + ".");
            check(
                store.Revision == revision && File.ReadAllText(path) == damaged,
                "Failed reads preserve the snapshot and file with missing " + field
            );
        }
        File.WriteAllBytes(path, original);
        check(
            store.Import(other)
                && new PlayerRatingHistoryStore(path).All().Single(p => p.ReplaySha256 == replay.ReplaySha256)
                    is { Elo: 0, GamesPlayed: 0 },
            "Retry after restoring the history keeps both explicitly reported zero stats"
        );
    }

    static void CheckRatingRevisions(string path, ImportedRatingReplay replay, Action<bool, string> check)
    {
        var store = new PlayerRatingHistoryStore(path);
        var writer = new PlayerRatingHistoryStore(path);
        var players = replay.Players.ToArray();
        var issues = replay.Issues.ToArray();
        store.Import(replay with { Players = players, Issues = issues });
        var firstIssues = store.Issues(replay.ReplaySha256);
        players[0] = players[0] with { Elo = players[0].Elo + 1 };
        issues[0] = issues[0] with { Reason = "Revised fixture reason" };
        check(
            store.All().Single().Elo == replay.Players[0].Elo && firstIssues.Single() == replay.Issues[0],
            "changing the caller's arrays cannot edit imported ratings or skipped players"
        );

        long revision = store.Revision;
        string absent = new string('f', 64);
        store.Reload();
        check(
            !store.Import(replay) && !store.RemoveReplay(absent) && store.Revision == revision,
            "unchanged reload, duplicate rating import and absent removal preserve the revision"
        );
        check(
            !writer.Import(replay) && writer.All().SequenceEqual(store.All()),
            "a duplicate import refreshes a stale writer's ratings"
        );
        writer.RemoveReplay(replay.ReplaySha256);
        writer.Import(replay with { Issues = issues });
        check(
            !store.RemoveReplay(absent)
                && store.Revision == revision + 1
                && store.Issues(replay.ReplaySha256).Single() == issues[0]
                && firstIssues.Single() == replay.Issues[0],
            "an absent removal picks up another writer's changed issue for the same replay and preserves the earlier snapshot"
        );
    }
}
