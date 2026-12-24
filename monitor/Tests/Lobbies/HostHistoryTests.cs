using LobbyWatch;
using Wc3.SimpleApi;

internal static class HostHistoryTests
{
    public static void Run(Action<bool, string> check)
    {
        var warnings = new HostWarningSettings();
        var overall = new HostRecord(1, 2, 3, 2, 2);
        var recent = new HostRecord(7, 3, 10, 3, 3);
        check(
            warnings.Evaluate(overall) == (false, false)
                && warnings.Evaluate(recent) == (false, false)
                && overall.Cheater
                && recent.Cheater,
            "Host history remains available when automatic icons are off by default"
        );
        warnings = warnings with { Enabled = true };
        check(
            warnings.Evaluate(overall) == (true, false)
                && warnings.Evaluate(recent) == (false, true)
                && warnings.Evaluate(new(2, 2, 4, 2, 2)) == (false, false),
            "Opting in restores majority and last-five tests without flagging a tie"
        );
        check(
            (warnings with { MinimumSessions = 11 }).Evaluate(recent) == (false, false)
                && (warnings with { MinimumSessions = 4 }).Evaluate(overall) == (false, false)
                && (warnings with { RecentFake = 1, OverallPercent = 100 }).Evaluate(overall) == (false, false),
            "Both rules honor the minimum and recent history needs a full window"
        );
        check(
            (warnings with { OverallPercent = 66 }).Evaluate(overall).Overall
                && !(warnings with { OverallPercent = 67 }).Evaluate(overall).Overall
                && !(warnings with { OverallPercent = 30 }).Evaluate(recent).Overall
                && !(warnings with { RecentFake = 4 }).Evaluate(recent).Recent
                && (warnings with { RecentFake = 0, OverallPercent = 100 }).Evaluate(new(0, 5, 5, 5, 5))
                    == (false, false),
            "Overall percentages are strict, recent counts inclusive, and either test can be disabled"
        );
        const string host = "FixtureHost#3100",
            other = "FixtureHost#3101";
        BattleTag.TryParse(host.ToLowerInvariant(), out var tag);
        BattleTag.TryParse(other, out var namesake);
        var now = DateTimeOffset.UtcNow;
        ListingAssociation Listing(
            int generation,
            char digest,
            string name = host,
            string connection = "first",
            DateTimeOffset? start = null
        )
        {
            var first = start ?? now.AddMinutes((generation - 30) * 11);
            var row = new GameListing(
                7,
                "Fixture",
                "Map",
                "Map.w3x",
                name,
                2,
                4,
                30,
                first,
                now,
                connection,
                generation
            );
            var hash = new string(digest, 40);
            var proof = new NativeListingProof(
                7,
                connection,
                generation,
                "fixture",
                1,
                2,
                new(row.MapFile, name, hash, ""),
                now
            );
            return new(row, AssociationStatus.ListingIdBound, hash, "fixture", now) { NativeBinding = proof };
        }
        static MapReputationKind? Resolve(GameListing row, string hash) =>
            hash[0] switch
            {
                'a' => MapReputationKind.OfficialRelease,
                'b' => MapReputationKind.KnownCheat,
                'c' => MapReputationKind.FraudulentClaim,
                'd' => MapReputationKind.PersonalTrust,
                _ => null,
            };
        string path = Path.Combine(Path.GetTempPath(), $"lobbywatch-hosts-{Guid.NewGuid():N}.sqlite");
        try
        {
            // Recreate the pre-attendance schema in this test's private database.
            using (var legacy = new Catalog(path))
            {
                legacy.Execute("DROP TABLE hosted_lobbies");
                legacy.Execute(
                    """
                    CREATE TABLE hosted_lobbies (
                        connection TEXT NOT NULL, listing INTEGER NOT NULL, generation INTEGER NOT NULL,
                        host TEXT NOT NULL, first_seen INTEGER NOT NULL, fake INTEGER NOT NULL,
                        PRIMARY KEY(connection, listing, generation))
                    """
                );
                legacy.Execute("CREATE INDEX hosted_by_player ON hosted_lobbies(host, first_seen, fake)");
                legacy.Execute(
                    "INSERT INTO hosted_lobbies VALUES ('old', 1, 2, ?, 1, 0), ('old', 3, 4, ?, 2, 1)",
                    tag!.Key,
                    tag.Key
                );
            }
            using (var catalog = new Catalog(path))
            {
                check(
                    new HostHistory(catalog).For(tag!) is { Legit: 1, Uncredited: 1, Fake: 1, Sessions: 1 },
                    "upgrade preserves both raw counts without inferring attendance from old legit listings"
                );
                var migrated = new HostHistory(catalog).All().Single();
                check(
                    migrated.Tag == tag
                        && migrated.Tag.Display == host.ToUpperInvariant()
                        && migrated.Record is { Legit: 1, Uncredited: 1, Fake: 1 }
                        && migrated.LastFakeUtc?.Ticks == 2,
                    "the directory can recover a full legacy BattleTag and both classifications"
                );
                catalog.Execute("DELETE FROM hosted_lobbies WHERE connection = 'old'");
                var history = new HostHistory(catalog);
                long revision = catalog.Revision;
                var item = Listing(1, 'b', "|cffff0000" + host + "|r");
                void Observe(params ListingAssociation[] rows)
                {
                    history.Collect(rows, now);
                    history.Save(new(namesake), Resolve);
                }
                Observe(
                    item with
                    {
                        NativeBinding = null,
                    },
                    item with
                    {
                        Status = AssociationStatus.Candidate,
                    },
                    Listing(2, 'b', "FixtureHost"),
                    Listing(3, 'a', other),
                    Listing(4, 'e')
                );
                history.Collect([item], now.AddSeconds(16));
                history.Save(default, Resolve);
                check(
                    history.Revision == 0 && history.For(tag!) == default && history.For(namesake!) == default,
                    "stale, unbound, unknown, nickname-only and own listings add no votes"
                );
                history.Collect([item], now);
                try
                {
                    history.Save(default, (_, _) => throw new IOException("Temporary catalog failure"));
                }
                catch (IOException) { }
                check(history.Revision == 0, "a failed lookup cannot publish a partial result");
                history.Save(default, Resolve);
                check(history.For(tag!).Fake == 1, "a short-lived listing survives a temporary catalog failure");
                check(
                    history.All().Single() is { Tag.Display: host, LastLegitUtc: null, Record.Fake: 1 },
                    "unsaved hosts appear with their original spelling and no color codes"
                );
                var counted = history.Revision;
                Observe(item with { Listing = item.Listing with { Players = 3, Name = "Updated title" } });
                Observe(item with { Status = AssociationStatus.Missing, Sha1 = null });
                check(
                    history.For(tag!) is { Legit: 0, Fake: 1, Cheater: false } && history.Revision == counted,
                    "one fake stays in the counts without a warning across refreshes, player changes and missing evidence"
                );
                Observe(Listing(2, 'a'));
                check(
                    history.For(tag!) is { Legit: 1, Fake: 1, Cheater: false },
                    "a new listing generation counts and a tie is unmarked"
                );
                Observe(Listing(2, 'b'));
                Observe(Listing(2, 'a'));
                check(
                    history.For(tag!).Total == 1,
                    "a conflicting digest withdraws a vote permanently for this generation"
                );
                Observe(item with { Status = AssociationStatus.Ambiguous });
                check(history.For(tag!) == default, "an ambiguous listing withdraws its earlier vote");
                check(history.All().Count == 0, "withdrawal of the last classified listing removes the host");
                history.Collect([Listing(5, 'b')], now);
                Observe(Listing(5, 'a'));
                check(history.For(tag!) == default, "opposing samples between ticks never become votes");
                foreach (var kind in Enum.GetValues<MapReputationKind>())
                {
                    history.Collect([Listing(6, 'e')], now);
                    history.Save(default, (_, _) => kind);
                    var record = history.For(tag!);
                    check(
                        kind switch
                        {
                            MapReputationKind.KnownCheat or MapReputationKind.FraudulentClaim => record
                                is { Total: 1, Fake: 1 },
                            MapReputationKind.PersonalTrust
                            or MapReputationKind.TrustedRelease
                            or MapReputationKind.OfficialRelease => record is { Total: 1, Legit: 1 },
                            _ => record.Total == 0,
                        },
                        "live reclassification replaces the existing vote for " + kind
                    );
                }
                Observe(Listing(6, 'e'));
                Observe(
                    Listing(12, 'c'),
                    Listing(11, 'b'),
                    Listing(10, 'c'),
                    Listing(9, 'a'),
                    Listing(8, 'a'),
                    Listing(7, 'd'),
                    Listing(6, 'd', connection: "second"),
                    Listing(13, 'e')
                );
                check(
                    history.For(tag!) is { Legit: 4, Fake: 3, RecentFake: 3, RecentMajority: true, Cheater: true },
                    "the last five classified lobbies follow first appearance, ignoring unknowns and batch order"
                );
                Observe(
                    Enumerable
                        .Range(31, 12)
                        .Select(id => Listing(id, 'a', start: now.AddMinutes(-198).AddSeconds(id)))
                        .ToArray()
                );
                check(
                    history.For(tag!) is { Legit: 16, Sessions: 7, RecentFake: 3, RecentMajority: true, Cheater: true },
                    "a batch of clean rehosts cannot push fake sessions out of the recent five"
                );
                Observe(Listing(14, 'a'), Listing(15, 'a'), Listing(16, 'a'));
                check(
                    history.For(tag!) is { Legit: 19, Fake: 3, Sessions: 10, RecentFake: 2, Cheater: false },
                    "a recent majority can clear"
                );
                history.Collect([Listing(17, 'b', other)], now);
                history.Save(default, Resolve);
                check(
                    history.For(namesake!).Fake == 1 && history.For(tag!).Fake == 3 && catalog.Revision == revision,
                    "namesakes have separate histories and host writes do not invalidate map evidence"
                );
                var profiles = history.All();
                var primary = profiles.Single(p => p.Tag == tag);
                check(
                    profiles.Count == 2
                        && primary.Record == history.For(tag!)
                        && primary.FirstListingUtc == Listing(6, 'd').Listing.FirstSeenUtc
                        && primary.LastFakeUtc == Listing(12, 'c').Listing.FirstSeenUtc
                        && primary.LastLegitUtc == Listing(16, 'a').Listing.FirstSeenUtc
                        && primary.LatestListingUtc == primary.LastLegitUtc
                        && profiles.Single(p => p.Tag == namesake).LatestListingUtc
                            == Listing(17, 'b').Listing.FirstSeenUtc,
                    "newest listings by classification use first appearances, independent of batch order, rehosts and namesakes"
                );
                const string rapid = "RehostFixture#3300";
                BattleTag.TryParse(rapid, out var account);
                var first = now.AddMinutes(-45);
                ListingAssociation Rehost(int id, int seconds, char digest, string connection = "first") =>
                    Listing(id, digest, rapid, connection, first.AddSeconds(seconds));
                Observe(Rehost(101, 0, 'b'), Rehost(102, 599, 'c'), Rehost(103, 600, 'b'), Rehost(104, 1200, 'e'));
                check(
                    history.For(account!) is { Fake: 3, Cheater: false },
                    "three fakes across two sessions plus an unknown cannot mark a host"
                );
                Observe(Rehost(105, 1200, 'a'));
                check(
                    history.For(account!) is { Legit: 1, Fake: 3, Cheater: true },
                    "a third session exactly ten minutes later enables the majority"
                );
                Observe(
                    Enumerable
                        .Range(106, 20)
                        .Select(id => Rehost(id, 1100 + id, id % 2 == 0 ? 'a' : 'd', "reconnect"))
                        .ToArray()
                );
                check(
                    history.For(account!) is { Legit: 21, Fake: 3, Cheater: true, RecentMajority: false },
                    "rapid legit rehosts across hashes and connections remain visible without washing out the warning"
                );
                Observe(Rehost(126, 1220, 'c'), Rehost(127, 1230, 'a'));
                Observe(Rehost(128, 1800, 'a'));
                check(
                    history.For(account!) is { Legit: 23, Fake: 4, Cheater: true },
                    "a fake between legit rehosts wins the session"
                );
                Observe(Rehost(126, 1220, 'c') with { Status = AssociationStatus.Ambiguous });
                check(
                    history.For(account!) is { Legit: 23, Fake: 3, Cheater: false },
                    "withdrawing the mixed session's only fake restores a tie"
                );
                const string solo = "EmptyFixture#3301";
                BattleTag.TryParse(solo, out var soloTag);
                ListingAssociation Empty(int id, char digest, int? players)
                {
                    var item = Listing(id, digest, solo, start: now.AddMinutes(-11 * (215 - id)));
                    return item with { Listing = item.Listing with { Players = players } };
                }
                Observe(Empty(201, 'b', 1), Empty(202, 'c', 1), Empty(203, 'b', 1));
                for (int id = 204; id <= 213; id++)
                    Observe(Empty(id, 'a', id == 207 ? null : 1));
                check(
                    history.For(soloTag!) is { Legit: 10, Uncredited: 10, Fake: 3, Sessions: 3, Cheater: true },
                    "solo or unreported legit listings cannot erase warnings even when spaced across sessions"
                );
                check(
                    history.All().Single(p => p.Tag == soloTag).Record.Cheater,
                    "the host directory uses the live warning"
                );
                Observe(Empty(211, 'a', 2), Empty(212, 'a', 3), Empty(213, 'a', 2));
                check(
                    history.For(soloTag!) is { Legit: 10, Fake: 3, Sessions: 6, Cheater: false },
                    "attendance gives the existing listings credit exactly once"
                );
                check(
                    !history.All().Any(p => p.Record.Cheater),
                    "attendance and withdrawn fakes clear the directory warning"
                );
                Observe(Empty(213, 'a', 1));
                check(history.For(soloTag!).Sessions == 6, "a departure cannot erase observed attendance");
                var early = Empty(214, 'a', 1);
                var reference = ObservedListing.From(early.Listing);
                history.Collect([Empty(214, 'a', 3)], now);
                Observe(early);
                check(
                    history.ActivityFor(reference) is { ObservedSeconds: 660, PeakPlayers: 3, Joins: 2 },
                    "attendance between save ticks survives a return to host-only occupancy"
                );
            }
            using var reopened = new Catalog(path);
            var restored = new HostHistory(reopened);
            check(
                restored.ActivityFor(new("first", 7, 214, default))
                    is { ObservedSeconds: 660, PeakPlayers: 3, Joins: 2 }
                    && restored.ActivityFor(new("second", 7, 214, default)) == default,
                "time and attendance survive reopen only for the same listing"
            );
            restored.Collect([Listing(16, 'a')], now);
            restored.Save(default, Resolve);
            check(
                restored.For(tag!) is { Legit: 19, Fake: 3, Sessions: 10, FakeSessions: 3, RecentFake: 2 }
                    && !restored.For(namesake!).Cheater,
                "stored counts and recent order survive reopen and replay of the same listing"
            );
            check(
                restored.All().Count == 4
                    && restored.All().Single(p => p.Tag == tag).Tag.Display == host
                    && restored.All().All(p => p.Record == restored.For(p.Tag)),
                "every reopened directory row agrees with individual host lookup"
            );
        }
        finally
        {
            File.Delete(path);
        }
    }
}
