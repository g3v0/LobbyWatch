using System.Diagnostics;
using System.Text.Json;
using LobbyWatch;
using Wc3.SimpleApi;

/// <summary>
/// The observer receives the lobby screen followed by two setup messages.
/// The first gives the host's map file name and no players. A local map
/// already has that name and different contents, so the second setup
/// message names the downloaded copy Warcraft saved as "~1".
/// All messages must share one visit and preserve the host and advertised hash.
/// </summary>
internal static class LobbyVisitTests
{
    const string Host = "FixtureHost#1234",
        Me = "Fixture#5678",
        Name = "PHCCLGEZX1",
        Map = "Legion TD |cffFFcc0011.5-beta2 Team OZE|r";
    const string Listed = "Maps/Download/Legion_TD_11.5-beta2_Team_OZE.w3x";
    const string First = "C:/Fixture/Maps/Download/Legion_TD_11.5-beta2_Team_OZE.w3x",
        Saved = "C:/Fixture/Maps/Download/Legion_TD_11.5-beta2_Team_OZE~1.w3x";
    static readonly string Advertised = new('a', 40);

    enum JoinBindingCase
    {
        WithdrawnDownload,
        LiveListing,
        CompetingListings,
        RecycledListing,
        ExpiredDownload,
        UnrelatedDownload,
    }

    enum SelectionHandoffCase
    {
        EmptyRead,
        HostlessRemovedListing,
        AmbiguousRead,
        ChangedHash,
        AnotherLobby,
    }

    static async Task Until(Func<bool> predicate)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate())
        {
            if (watch.ElapsedMilliseconds > 6000)
                throw new TimeoutException("Lobby fixture timed out");
            await Task.Delay(10);
        }
    }

    public static async Task Run()
    {
        int checks = 0;
        void Check(bool ok, string name)
        {
            if (!ok)
                throw new Exception(name);
            checks++;
            Console.WriteLine("PASS " + name);
        }

        var original = new LobbyVisit("fixture", "Example", "", "", "", "", "Joined", DateTimeOffset.UnixEpoch);
        foreach (string stage in new[] { "Selected", "Joined", "Played", "unrecognized" })
        {
            string savedVisit = Json.Write(original with { Stage = stage });
            var restored = Json.Read<LobbyVisit>(savedVisit);
            Check(
                restored.Stage == stage
                    && restored.WasJoined == (stage is "Joined" or "Played")
                    && !savedVisit.Contains("was_joined", StringComparison.Ordinal),
                $"saved stage {stage} round-trips and determines whether the lobby was joined"
            );
        }

        CheckListingActivity(Check);
        await CheckSelectedHistory(Check, revisitA: false);
        await CheckSelectedHistory(Check, revisitA: true);
        foreach (var scenario in Enum.GetValues<SelectionHandoffCase>())
            await CheckPreviousSelectionEvidence(Check, scenario);
        foreach (var scenario in Enum.GetValues<JoinBindingCase>())
            await CheckJoinMapBinding(Check, scenario);
        CheckLateLobbyHash(Check);
        PlayedVisitImportTests.Run(Check);
        CheckBeforeJoinHistory(Check);
        await CheckWithdrawnBeforeJoinHistory(Check, otherHost: false);
        await CheckWithdrawnBeforeJoinHistory(Check, otherHost: true);
        await CheckQuickLobbyLeave(Check, settled: false, explicitLeave: true);
        await CheckQuickLobbyLeave(Check, settled: true, explicitLeave: true);
        await CheckQuickLobbyLeave(Check, settled: true, explicitLeave: false);
        await CheckLateConnection(Check);
        await CheckColdLobbyBroadcast(Check);
        await CheckStartupRecovery(Check);
        await CheckFinalScoreboard(Check);
        var transport = new Transport();
        var gate = new object();
        var visits = new LobbyVisits();
        List<LobbyVisit> saved = [];
        var stored = new LobbyVisits(
            (visit, _) =>
            {
                if (visit != null)
                    saved.Add(visit);
            }
        );
        await using (
            var observer = new MenuObserver(
                (p, t, e, n) => new(p, t, e, "fixture"),
                transport,
                _ => new Identity(),
                TimeSpan.FromMilliseconds(20),
                createSelectionReader: _ => new Reader()
            )
        )
        {
            // The window does both of these: it records each observation the
            // observer publishes, and looks again on its one-second tick.
            void Record(MenuActivityView view, DateTimeOffset now)
            {
                lock (gate)
                {
                    visits.Observe(view, true, now, @"C:\Fixture\Maps\Download");
                    stored.Observe(view, true, now, @"C:\Fixture\Maps\Download");
                }
            }
            observer.LobbyObserved += Record;
            void Tick() => Record(observer.GetActivityView(true), DateTimeOffset.UtcNow);
            LobbyVisit[] All()
            {
                lock (gate)
                    return visits.All.ToArray();
            }

            observer.Observe(1, 1, "fixture.exe", "fixture");
            await Until(() => transport.Started);
            observer.FollowSelectionEnabled = true;
            observer.IdentityEnabled = true;
            await Until(() => observer.SelectedAdvertisement != null);
            Tick();
            Check(
                All() is [{ Stage: "Selected", LobbyName: Name, Host: Host }] && All()[0].Sha1 == Advertised,
                "the highlighted listing is one entry with its host and advertised hash"
            );
            string listing = All()[0].Id;

            transport.Screen("GAME_LOBBY");
            Tick();
            Check(
                All().Length == 1 && All().All(v => v.LobbyName.Length > 0),
                "the lobby screen alone, before the game says which lobby, adds no empty entry"
            );
            Check(observer.Snapshot.LobbyPending, "a lobby is provisional until its players arrive");
            long stay = observer.Snapshot.LobbyStay;
            var badge = new BadgeVisibility();
            BadgeTarget BadgeAt(int seconds) =>
                badge.Update(
                    observer.Snapshot,
                    null,
                    MapDisplayCategory.Unknown,
                    "",
                    MapFlags.None,
                    BadgeMode.Brief,
                    true,
                    false,
                    8,
                    DateTimeOffset.UnixEpoch.AddSeconds(seconds)
                );
            Check(BadgeAt(0) == BadgeTarget.Shown, "the badge opens when the real lobby screen starts a stay");
            Check(stay > 0, "entering a lobby starts a stay");

            transport.Setup(First);
            Check(
                observer.Snapshot.GameReportedPath.Length == 0,
                "the host's initial path is not stored as the local file"
            );
            Check(BadgeAt(8) == BadgeTarget.FadeOut, "receiving the host's path later does not extend the join badge");
            Tick();
            Check(
                All() is [{ Stage: "Selected", MapFile: Listed }] && All()[0].Id == listing,
                "the first setup message, naming the map by the host's file name, changes no entry"
            );
            Check(
                observer.Snapshot.LobbyStay == stay && observer.Snapshot.LobbyPending,
                "the first setup message, without players, leaves the lobby provisional"
            );

            long rosterLobby = 0;
            transport.Setup(Saved, players: true, mapName: "");
            Check(
                observer.Snapshot is { LobbyPending: false, JoinedListing.Id: 7 } settled
                    && settled.LobbySha1 == Advertised,
                "the first settled roster keeps the listing's verified 40-digit hash when the map title is missing and Warcraft reports the ~1 copy"
            );
            Check(
                BadgeAt(9) == BadgeTarget.Shown && BadgeAt(17) == BadgeTarget.FadeOut,
                "the settled lobby reopens the badge once"
            );
            Tick();
            rosterLobby = observer.Players.Lobby;
            Check(
                observer.Snapshot.LobbyStay == stay && !observer.Snapshot.LobbyPending,
                "the map being saved under another name is the same lobby, now settled"
            );
            Check(
                observer.Snapshot.Host == Host && observer.Snapshot.LobbySha1 == Advertised,
                "the lobby keeps the host and advertised hash of the listing it was joined from when the map path changes"
            );
            Check(
                All() is [{ Stage: "Joined", LobbyName: Name, Host: Host, MapFile: Listed }]
                    && All()[0].Sha1 == Advertised
                    && All()[0].Id == listing,
                "highlighting, joining and the map being saved under another name are one entry"
            );
            Check(
                All()[0].GameReportedPath == Saved.Replace('/', '\\') && All()[0].CheckedFileInUse == null,
                "the same visit saves Warcraft's later local path before hashing completes"
            );

            var scratch = Directory.CreateTempSubdirectory("ward-visit-file-");
            try
            {
                using var catalog = new Catalog(Path.Combine(scratch.FullName, "catalog.sqlite"));
                var used = new FileFingerprint(Saved, new string('b', 64), 24, 10, "fixture", new string('b', 40));
                var wrong = MapIdentityReport.Resolve(catalog, scratch.FullName, Listed, Advertised, inUse: used);
                var current = observer.GetActivityView(true);
                lock (gate)
                {
                    visits.RecordCheckedFile(current with { Menu = current.Menu with { LobbyStay = stay + 1 } }, wrong);
                    Check(
                        visits.All.Single().WrongFileInUse == null,
                        "a later stay cannot supply this lobby's file evidence"
                    );
                    visits.RecordCheckedFile(current, wrong);
                    long revision = visits.Revision;
                    visits.RecordCheckedFile(current, wrong);
                    catalog.SaveLobby(visits.All.Single());
                    Check(
                        revision == visits.Revision && catalog.RecentLobbies().Single().WrongFileInUse == used,
                        "a confirmed wrong file survives history reload, and an identical check leaves the rows alone"
                    );
                }
            }
            finally
            {
                scratch.Delete(recursive: true);
            }
            transport.Setup(Saved, players: true, extra: true);
            Check(BadgeAt(18) == BadgeTarget.FadeOut, "another player's arrival does not reopen the settled badge");
            Tick();
            Check(
                observer.Players.Lobby == rosterLobby && observer.Players.Players.Count == 3,
                "another player joining is the same lobby for the player list"
            );
            Check(
                All() is [{ WrongFileInUse: not null }],
                "a player joining keeps the same entry and its file evidence"
            );

            // Leaving the lobby and joining it again from the list is the same lobby.
            transport.Screen("MULTIPLAYER_CUSTOM_GAMES_SETUP");
            transport.List();
            // Wait for the highlight to be read again in the browser. The value left
            // over from before the first join also satisfies "not null", and joining
            // on it raced the reader about one run in ten.
            await Until(() =>
                observer.GetActivityView(true)
                    is { Menu.Phase: MenuPhase.Browser, Highlight: { Selection: not null, Association.Sha1: var read } }
                && read == Advertised
            );
            Tick();
            Check(All() is [{ Stage: "Joined" }], "back in the list, the joined lobby is still the one entry");
            transport.Screen("GAME_LOBBY");
            Check(
                observer.Snapshot.LobbyStay > stay && observer.Snapshot.LobbySha1 == "",
                "a later visit is a new stay that starts with nothing carried over"
            );
            stay = observer.Snapshot.LobbyStay;
            transport.Setup(First);
            transport.Setup(Saved, players: true);
            Tick();
            rosterLobby = observer.Players.Lobby;
            var rejoined = All();
            var snapshot = observer.Snapshot;
            bool reused =
                rejoined is [{ Stage: "Joined", Host: Host, Id: var joinedId }]
                && joinedId == listing
                && snapshot.LobbySha1 == Advertised;
            string message = "joining the same listing again reuses its entry";
            if (!reused)
            {
                var entries = rejoined.Select(v =>
                    $"{v.Stage}/{v.Host}/{v.Sha1.Length}/{(v.Id == listing ? "same" : "new")}"
                );
                message +=
                    $" [entries: {string.Join(" | ", entries)}; lobby host '{snapshot.Host}', sha {snapshot.LobbySha1.Length}, pending {snapshot.LobbyPending}, players {observer.Players.Players.Count}]";
            }
            Check(reused, message);

            Check(
                All().Single().WrongFileInUse == null,
                "rejoining the same listing starts with fresh in-use evidence"
            );
            transport.Screen("LOADING_SCREEN");
            transport.Screen("DISABLED_SCREEN");
            Tick();
            Check(
                All() is [{ Stage: "Played", Host: Host }] && All()[0].Id == listing && All()[0].Sha1 == Advertised,
                "playing the game promotes the same entry"
            );
            Check(
                observer.Snapshot.LobbyStay == stay && observer.Players.Lobby == rosterLobby,
                "the game belongs to the lobby stay it started from"
            );
            Check(
                observer.ActiveGame is { Host: Host } game && game.MapSha1 == Advertised && game.MapFile == Saved,
                "the game session carries the lobby's host, advertised hash and settled map file"
            );

            // What reaches the saved list: every write is the one entry.
            Check(
                saved.Count > 0 && saved.Select(v => v.Id).Distinct().Count() == 1,
                "only one entry is ever written to the saved list"
            );
            transport.Event("ExitedGame", new { });
            transport.Screen("SCORE_SCREEN");
            Tick();
            Check(
                All().Single() is { ObservedStartUtc: { } start, ObservedEndUtc: { } end } finished
                    && start == finished.SeenUtc
                    && end >= start,
                "the live Played entry records the playing and exit transitions"
            );
            Check(
                observer.LastPlayedPlayers?.Select(p => p.Name).SequenceEqual([Host, Me]) == true,
                "the score screen retains the players after the live roster clears"
            );

            // A different lobby reached without the list (an invite) is not the highlighted one.
            transport.Screen("MULTIPLAYER_CUSTOM_GAMES_SETUP");
            transport.List();
            await Until(() => observer.SelectedAdvertisement != null);
            Tick();
            transport.Screen("GAME_LOBBY");
            transport.Setup(First, players: true, lobby: "Another lobby", host: "Other#4321");
            Tick();
            Check(
                All().Length == 2 && All().Single(v => v.LobbyName == "Another lobby") is { Sha1: "", Host: "" },
                "a lobby with another name does not inherit the highlighted listing's entry, host or hash"
            );
            Check(observer.Snapshot.LobbySha1 == "" && observer.Snapshot.Host == "", "nor does the lobby itself");

            // A fresh listing with the same name and map is highlighted, but the
            // lobby entered next does not have that listing's host in the room.
            transport.Screen("MULTIPLAYER_CUSTOM_GAMES_SETUP");
            transport.List(8);
            await Until(() => observer.SelectedAdvertisement?.Listing.Id == 8);
            Tick();
            Check(
                All().Length == 3 && All().Count(v => v.Stage == "Selected") == 1,
                "the new listing is its own highlighted entry"
            );
            string fresh = All().Single(v => v.Stage == "Selected").Id;
            transport.Screen("GAME_LOBBY");
            transport.Setup(Saved, players: true, host: "Other#4321");
            Check(
                observer.Snapshot.LobbySha1 == "" && !observer.Snapshot.LobbyPending,
                "a same-named lobby without the listing's host gets no advertised hash"
            );
            Tick();
            Check(
                All().Length == 4
                    && All().Single(v => v.Id == fresh) is { Stage: "Selected", Host: Host }
                    && All().Single(v => v.Id == fresh).Sha1 == Advertised
                    && All().Single(v => v.Stage == "Joined" && v.LobbyName == Name)
                        is { Host: "", Sha1: "", MapFile: Saved },
                "a same-named lobby without the listing's host is its own entry and leaves the highlighted entry alone"
            );

            // The same lobby and host names can be reused for a different map.
            transport.Screen("MULTIPLAYER_CUSTOM_GAMES_SETUP");
            transport.List(9);
            await Until(() => observer.SelectedAdvertisement?.Listing.Id == 9);
            Tick();
            var priorHighlight = All().Single(v => v.Stage == "Selected");
            int beforeJoin = All().Length;
            const string otherPath = "Maps/Download/Fixture Crossing.w3x",
                otherMap = "Fixture Crossing";
            transport.Screen("GAME_LOBBY");
            transport.Setup(otherPath, mapName: otherMap, localHost: true);
            transport.Setup(otherPath, players: true, mapName: otherMap, localHost: true);
            Check(
                observer.Snapshot is { LobbyPending: false, JoinedListing: null, Host: Host, LobbySha1: "" }
                    && priorHighlight.Sha1 == Advertised,
                "the same lobby and host names do not bind a different map to the old listing"
            );
            Tick();
            Check(
                All().Length == beforeJoin + 1
                    && All().Single(v => v.Id == priorHighlight.Id) == priorHighlight
                    && All().Any(v => v is { Stage: "Joined", Sha1: "", MapFile: otherPath, BeforeJoin: null }),
                "the unrelated join records its own file and preserves the earlier selected row and digest"
            );
            long joinedRevision = visits.Revision;
            Tick();
            Check(
                visits.Revision == joinedRevision,
                "the unbound joined history row stays steady on another observation"
            );
        }

        // Discard incomplete history rows saved before Warcraft supplied the lobby name.
        var reloaded = new LobbyVisits();
        reloaded.Load([
            new("blank", "", "", "", "", "", "Joined", DateTimeOffset.UtcNow),
            new("named", "A lobby", "", "", "", "", "Joined", DateTimeOffset.UtcNow),
            new("file-only", "", "", "", "Maps/Download/x.w3x", "", "Joined", DateTimeOffset.UtcNow),
        ]);
        Check(
            reloaded.All.Select(v => v.Id).Order().SequenceEqual(["file-only", "named"]),
            "an entry with no lobby name and no map is not loaded"
        );
        var split = new LobbyVisits();
        var then = DateTimeOffset.UtcNow.AddHours(-1);
        split.Load([
            new("first", Name, "", Map, First, "", "Joined", then),
            new("second", Name, "", Map, Saved, "", "Joined", then.AddSeconds(3)),
            new("later", Name, "", Map, Saved, "", "Joined", then.AddMinutes(4)),
            new("listing", Name, Host, Map, Listed, Advertised, "Selected", then.AddSeconds(-7)),
        ]);
        Check(
            split.All.Select(v => v.Id).Order().SequenceEqual(["later", "listing", "second"]),
            "of two saved entries for one lobby seconds apart, only the settled one is loaded; a later visit and the listing are kept"
        );

        // Without the advertised hash the lobby's own settled path is the only pointer to the file.
        var plain = new LobbyVisits();
        var now = DateTimeOffset.UtcNow;
        MenuActivityView Lobby(string file, bool pending, long stay = 1) =>
            new(
                new(MenuPhase.Lobby, MapName: Map, MapFile: file)
                {
                    LobbyName = Name,
                    LobbyStay = stay,
                    LobbyPending = pending,
                },
                new(null, null, "fixture", true),
                true,
                1,
                1
            );
        var lost = new LobbyVisits();
        var connected = Lobby(Saved, false);
        lost.Observe(connected, true, now);
        lost.Observe(
            connected with
            {
                Menu = connected.Menu with { Phase = MenuPhase.Playing },
            },
            true,
            now.AddSeconds(5)
        );
        lost.Observe(connected with { Menu = new(MenuPhase.Unknown), Connected = false }, true, now.AddMinutes(1));
        lost.Observe(connected with { Menu = new(MenuPhase.Menus), ConnectionGeneration = 2 }, true, now.AddMinutes(2));
        Check(
            lost.All.Single() is { ObservedEndUtc: null } interrupted
                && interrupted.ObservedStartUtc == now.AddSeconds(5),
            "losing the feed and reconnecting in menus does not record a game end"
        );
        plain.Observe(Lobby(First, true), true, now);
        Check(plain.All.Count == 0, "a lobby that has not settled is not written under its provisional path");
        plain.Observe(Lobby(First, false), true, now.AddSeconds(1));
        plain.Observe(Lobby(Saved, false), true, now.AddSeconds(3));
        Check(
            plain.All.ToArray() is [{ MapFile: Saved, Stage: "Joined" }],
            "without an advertised hash the entry follows the lobby to the file it settled on"
        );
        plain.Observe(Lobby(Saved, false, 2), true, now.AddSeconds(4));
        Check(plain.All.Count == 2, "another stay with no listing behind it is another entry");
        plain.Observe(Lobby(First, true, 3), true, now.AddSeconds(5));
        plain.Observe(Lobby(First, true, 3), true, now.AddSeconds(5) + MenuSnapshot.SettleLimit);
        Check(plain.All.Count == 2, "a lobby is given the full limit to settle");
        plain.Observe(Lobby(First, true, 3), true, now.AddSeconds(6) + MenuSnapshot.SettleLimit);
        Check(
            plain.All.Count == 3 && plain.All.Count(v => v.MapFile == First) == 1,
            "a lobby whose players never arrive is still recorded, once, after the limit"
        );

        // The lobby screen with nothing behind it never becomes an entry, however long it lasts.
        var empty = new LobbyVisits();
        MenuActivityView Screen(bool pending) =>
            new(
                new(MenuPhase.Lobby) { LobbyStay = 1, LobbyPending = pending },
                new(null, null, "fixture", true),
                true,
                1,
                1
            );
        empty.Observe(Screen(true), true, now);
        empty.Observe(Screen(true), true, now.AddSeconds(1) + MenuSnapshot.SettleLimit);
        empty.Observe(Screen(false), true, now.AddSeconds(2) + MenuSnapshot.SettleLimit);
        Check(empty.All.Count == 0, "a lobby the game never named is not an entry");

        string database = Path.Combine(Path.GetTempPath(), $"lobbywatch-history-{Guid.NewGuid():N}.sqlite");
        try
        {
            using (var catalog = new Catalog(database))
            {
                var kept = new LobbyVisits(catalog.UpdateLobbies) { OnlyLatestSelected = false };
                kept.Save(new("A", "Fixture A", "", "", "", "", "Selected", now));
                kept.Save(new("B", "Fixture B", "", "", "", "", "Selected", now.AddSeconds(1)));
                kept.Save(new("stay", "Fixture stay", "", "", "", "", "Played", now));
                kept.OnlyLatestSelected = true;
            }
            using var reopened = new Catalog(database);
            Check(
                reopened.RecentLobbies().Select(v => v.Id).Order().SequenceEqual(["B", "stay"]),
                "turning on latest-only removes older selected rows from disk and preserves a played stay"
            );
        }
        finally
        {
            File.Delete(database);
        }
        Console.WriteLine($"{checks} lobby visit checks passed.");
    }

    static void CheckListingActivity(Action<bool, string> check)
    {
        var start = DateTimeOffset.UtcNow;
        var listing = new GameListing(7, Name, Map, Listed, Host, 1, 8, 12, start, start, "fixture", 3);
        MenuActivityView Show(GameListing row) =>
            new(new(MenuPhase.Browser), new(new(row, row.LastSeenUtc), null, "", false), true, 1, 1);
        var visits = new LobbyVisits();
        visits.Observe(Show(listing), true, start);
        var revision = visits.Revision;
        var later = listing with { Players = 3, LastSeenUtc = start.AddSeconds(12) };
        visits.Observe(Show(later), true, later.LastSeenUtc);
        check(
            visits.Revision == revision
                && visits.ListingFor(visits.All.Single())?.Activity == new ListingActivity(12, 3, 2),
            "unclassified highlights update live without rewriting history on each refresh"
        );
        visits.SaveBeforeClose(Show(later), later.LastSeenUtc);
        var saved = Json.Read<LobbyVisit>(Json.Write(visits.All.Single()));
        check(
            saved.BrowserListing is { Generation: 3, Activity: { ObservedSeconds: 12, PeakPlayers: 3, Joins: 2 } },
            "the final activity sample survives a history save without a hash reader"
        );
    }

    static void CheckLateLobbyHash(Action<bool, string> check)
    {
        var scratch = Directory.CreateTempSubdirectory("ward-late-lobby-hash-");
        try
        {
            using var catalog = new Catalog(Path.Combine(scratch.FullName, "catalog.sqlite"));
            foreach (bool matches in new[] { true, false })
            {
                var visits = new LobbyVisits();
                var now = DateTimeOffset.UtcNow;
                var used = new FileFingerprint(
                    Saved,
                    new string('b', 64),
                    24,
                    10,
                    "fixture",
                    matches ? Advertised : new string('b', 40)
                );
                var view = new MenuActivityView(
                    new(MenuPhase.Lobby, MapFile: Saved)
                    {
                        LobbyName = Name,
                        Host = Host,
                        LobbyStay = 1,
                    },
                    new(null, null, "fixture", true),
                    true,
                    1,
                    1
                );
                visits.Observe(view, true, now);
                visits.RecordCheckedFile(
                    view,
                    MapIdentityReport.Resolve(catalog, scratch.FullName, Saved, "", inUse: used)
                );
                check(
                    visits.All.Single() is { Sha1: "", CheckedFileInUse: var original } && original == used,
                    "The settled file was checked while the same lobby still lacked an advertised hash"
                );
                var listing = new GameListing(7, Name, Map, Listed, Host, 2, 8, 50, now, now, "fixture", 1);
                var bound = view with { Menu = view.Menu with { LobbySha1 = Advertised, JoinedListing = listing } };
                visits.Observe(bound, true, now.AddSeconds(1));
                var retained = visits.All.Single();
                check(
                    retained.Sha1 == Advertised
                        && retained.CheckedFileInUse == (matches ? used : null)
                        && retained.WrongFileInUse == (matches ? null : used),
                    matches
                        ? "The first advertisement keeps the matching file checked earlier in the same stay"
                        : "The first advertisement flags the independently checked file when its hash differs"
                );
                visits.Observe(
                    bound with
                    {
                        Menu = bound.Menu with { LobbyStay = 2, JoinedListing = null },
                    },
                    true,
                    now.AddSeconds(2)
                );
                check(
                    visits.All.Count == 2
                        && visits.All.Single(v => v.Id == visits.CurrentId)
                            is { CheckedFileInUse: null, WrongFileInUse: null },
                    "The same filename and advertisement on a new stay do not inherit the previous check"
                );
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    static void CheckBeforeJoinHistory(Action<bool, string> check)
    {
        var now = DateTimeOffset.UtcNow;
        var row = new GameListing(7, Name, Map, Listed, Host, 2, 8, 50, now, now, "fixture", 1);
        var read = now.AddMilliseconds(20);
        NativeListingProof Proof(DateTimeOffset time) =>
            new(
                row.Id,
                row.ConnectionId,
                row.Generation,
                "fixture",
                0x10000,
                0x20000,
                new MapCandidate(row.MapFile, row.Host, Advertised, ""),
                time
            );
        var association = new ListingAssociation(row, AssociationStatus.ListingIdBound, Advertised, "fixture", read)
        {
            NativeBinding = Proof(read),
        };
        var listingEvidence = new SelectedListingEvidence(row.Name, row.MapFile, Advertised, read);
        var browser = new MenuActivityView(
            new(MenuPhase.Browser),
            new(new(row, now.AddMilliseconds(100)), association, "fixture", true),
            true,
            1,
            1
        );
        var join = new MenuActivityView(
            new(MenuPhase.Lobby, MapName: Map, MapFile: Saved)
            {
                LobbyName = Name,
                Host = Host,
                LobbyStay = 1,
                JoinedListing = row,
            },
            new(null, null, "fixture", true),
            true,
            1,
            1
        );

        var exact = new LobbyVisits();
        exact.Observe(browser, true, now.AddMilliseconds(100));
        var selected = exact.All.Single();
        long selectedRevision = exact.Revision;
        var reread = read.AddMilliseconds(40);
        exact.Observe(
            browser with
            {
                Highlight = browser.Highlight with
                {
                    Association = association with { EvidenceUtc = reread, NativeBinding = Proof(reread) },
                },
            },
            true,
            now.AddMilliseconds(200)
        );
        check(
            exact.Revision == selectedRevision && exact.All.Single() == selected,
            "another native read of the same selected digest preserves the initial read time and does not rewrite the row"
        );
        exact.Observe(join, true, now.AddSeconds(1));
        check(
            exact.All.Single() is { Stage: "Joined", Sha1: "", BeforeJoin: var earlier } same
                && same.Id == selected.Id
                && earlier == listingEvidence,
            "the exact listing keeps its earlier native hash and read time as history without filling the joined digest"
        );

        var unconfirmed = new LobbyVisits();
        unconfirmed.Observe(browser, true, now.AddMilliseconds(100));
        var unconfirmedSelection = unconfirmed.All.Single();
        unconfirmed.Observe(join with { Menu = join.Menu with { JoinedListing = null } }, true, now.AddSeconds(1));
        check(
            unconfirmed.All.Count == 2
                && unconfirmed.All.Contains(unconfirmedSelection)
                && unconfirmed.All.Any(v => v is { Stage: "Joined", Sha1: "", BeforeJoin: null }),
            "a name, host and file match without confirmed listing provenance retains the original selected digest separately"
        );

        var compatible = new LobbyVisits();
        compatible.Observe(browser, true, now.AddMilliseconds(100));
        string compatibleId = compatible.All.Single().Id;
        compatible.Observe(
            join with
            {
                Menu = join.Menu with { JoinedListing = null, BeforeJoin = listingEvidence },
            },
            true,
            now.AddSeconds(1)
        );
        check(
            compatible.All.Single() is { Stage: "Joined", Sha1: "", BeforeJoin: var known } promoted
                && promoted.Id == compatibleId
                && known == listingEvidence,
            "the roster and numbered path can reuse the selected row when the observer attaches matching earlier listing evidence"
        );

        var provisional = new LobbyVisits();
        var pending = join with
        {
            Menu = join.Menu with
            {
                Host = "",
                JoinedListing = null,
                BeforeJoin = listingEvidence,
                LobbyPending = true,
            },
        };
        provisional.Observe(pending, true, now);
        var settledAt = now + MenuSnapshot.SettleLimit + TimeSpan.FromSeconds(1);
        provisional.Observe(pending, true, settledAt);
        string provisionalId = provisional.CurrentId;
        check(
            provisional.All.Single().BeforeJoin == listingEvidence,
            "a timed-out named stay records the observer's earlier listing evidence"
        );
        provisional.Observe(join, true, settledAt.AddSeconds(1));
        long revision = provisional.Revision;
        provisional.Observe(join, true, settledAt.AddSeconds(2));
        check(
            provisional.All.Single().BeforeJoin == listingEvidence
                && provisional.CurrentId != provisionalId
                && provisional.Revision == revision,
            "recognizing the listing moves the same stay's provenance to its new ID and an empty repeat changes nothing"
        );
        var named = provisional.All.Single();
        provisional.Observe(
            join with
            {
                Menu = join.Menu with { Phase = MenuPhase.Playing, LobbyStay = 2 },
            },
            true,
            settledAt.AddMilliseconds(2500)
        );
        check(
            provisional.All.Single() == named,
            "a Playing observation from another stay does not promote the previous row"
        );
        provisional.Observe(
            join with
            {
                Menu = join.Menu with { Phase = MenuPhase.Playing },
            },
            true,
            settledAt.AddSeconds(3)
        );
        check(
            provisional.All.Single() is { Stage: "Played", Sha1: "", BeforeJoin: var recorded }
                && recorded == listingEvidence,
            "playing keeps the earlier native read under historical provenance"
        );
        provisional.Observe(join with { Menu = join.Menu with { LobbyStay = 2 } }, true, settledAt.AddSeconds(4));
        check(
            provisional.All.Count == 2
                && provisional.All.Single(v => v.Id == provisional.CurrentId) is { BeforeJoin: null, Sha1: "" },
            "a different stay for the same listing cannot reuse the previous visit's earlier read"
        );

        var reopened = new LobbyVisits();
        reopened.Load([
            named with
            {
                Host = "",
            },
            named with
            {
                Id = "later",
                BeforeJoin = null,
                SeenUtc = named.SeenUtc.AddSeconds(2),
            },
        ]);
        check(
            reopened.All.Count == 2 && reopened.All.Any(v => v.BeforeJoin == listingEvidence),
            "legacy provisional-row cleanup preserves earlier evidence from a separate saved stay"
        );

        var ambiguous = new LobbyVisits();
        ambiguous.Observe(browser, true, now.AddMilliseconds(100));
        ambiguous.Observe(
            browser with
            {
                Highlight = browser.Highlight with
                {
                    Association = association with
                    {
                        Status = AssociationStatus.Ambiguous,
                        Sha1 = null,
                        NativeBinding = null,
                    },
                },
            },
            true,
            now.AddMilliseconds(200)
        );
        ambiguous.Observe(join, true, now.AddSeconds(1));
        check(
            ambiguous.All.Single() is { BeforeJoin: null, Sha1: "" },
            "a conflicting listing observation retires its earlier read before joining"
        );
    }

    static async Task CheckWithdrawnBeforeJoinHistory(Action<bool, string> check, bool otherHost)
    {
        const string alternateHost = "FixtureOther#9012",
            alternateMap = "Fixture Crossing",
            alternatePath = "Maps/Download/Fixture Crossing.w3x";
        string alternateHash = new('f', 40);
        var transport = new Transport();
        await using var observer = new MenuObserver(
            (p, t, e, n) => new(p, t, e, "fixture"),
            transport,
            _ => new Identity(alternateHash),
            TimeSpan.FromMilliseconds(20),
            createSelectionReader: _ => new Reader { Wanted = 7 }
        );
        observer.FollowSelectionEnabled = observer.IdentityEnabled = true;
        observer.Observe(1, 1, "fixture.exe", "fixture");
        await Until(() => observer.SelectedAdvertisement?.Sha1 == Advertised);
        if (otherHost)
        {
            transport.Event(
                "GameList",
                new
                {
                    games = new[]
                    {
                        new
                        {
                            id = 7,
                            name = Name,
                            mapFile = Listed,
                            mapProperties = new { playerHost = Host, mapName = Map },
                        },
                        new
                        {
                            id = 8,
                            name = Name,
                            mapFile = Listed,
                            mapProperties = new { playerHost = alternateHost, mapName = Map },
                        },
                    },
                }
            );
            await Until(() =>
                observer.Listings.Any(a => a.Listing.Id == 8 && a.NativeBindingVerified && a.Sha1 == alternateHash)
            );
        }

        string database = Path.Combine(Path.GetTempPath(), $"lobbywatch-withdrawn-listing-{Guid.NewGuid():N}.sqlite");
        try
        {
            LobbyVisit selected;
            using (var catalog = new Catalog(database))
            {
                var visits = new LobbyVisits(catalog.UpdateLobbies);
                var now = DateTimeOffset.UtcNow;
                visits.Observe(observer.GetActivityView(true), true, now);
                selected = visits.All.Single();
                transport.Screen("GAME_LOBBY");
                transport.Setup(First);
                var pending = observer.GetActivityView(true);
                var timedOut = now + MenuSnapshot.SettleLimit + TimeSpan.FromSeconds(2);
                visits.Observe(pending, true, now.AddSeconds(1));
                visits.Observe(pending, true, timedOut);
                check(
                    pending.Menu is { LobbyPending: true, BeforeJoin.Sha1: var prior }
                        && prior == Advertised
                        && visits.All.Single(v => v.Stage == "Joined").BeforeJoin == pending.Menu.BeforeJoin,
                    "the timeout retains the provisionally compatible native selection in history"
                );

                transport.Setup(
                    otherHost ? Saved : alternatePath,
                    players: true,
                    host: otherHost ? alternateHost : Host,
                    mapName: otherHost ? Map : alternateMap
                );
                var settled = observer.GetActivityView(true);
                check(
                    settled.Menu is { BeforeJoin: null, BeforeJoinWithdrawn: true }
                        && settled.Menu.LobbyStay == pending.Menu.LobbyStay
                        && (
                            !otherHost || settled.Menu.JoinedListing?.Id == 8 && settled.Menu.LobbySha1 == alternateHash
                        ),
                    "the real observer withdraws the earlier selection when settled evidence contradicts it in the same stay"
                );
                visits.Observe(settled, true, timedOut.AddSeconds(1));
                transport.Screen("LOADING_SCREEN");
                visits.Observe(observer.GetActivityView(true), true, timedOut.AddSeconds(2));
                transport.Screen("DISABLED_SCREEN");
                visits.Observe(observer.GetActivityView(true), true, timedOut.AddSeconds(3));
                check(
                    observer.Snapshot.BeforeJoinWithdrawn && observer.ActiveGame is { BeforeJoin: null },
                    "the Playing state remembers the withdrawal and the active game excludes the contradicted selection"
                );
                transport.Event("ExitedGame", new { });
                transport.Screen("GAME_LOBBY");
                check(
                    !observer.Snapshot.BeforeJoinWithdrawn && observer.Snapshot.LobbyStay != settled.Menu.LobbyStay,
                    "the withdrawal belongs only to the completed lobby stay"
                );
            }

            using var reopened = new Catalog(database);
            var saved = reopened.RecentLobbies();
            check(
                saved.Count == 2
                    && saved.Any(v => v == selected && v.Sha1 == Advertised)
                    && saved.Single(v => v.Stage == "Played").BeforeJoin == null,
                otherHost
                    ? "a different joined listing with the same title and file clears the stale proof in saved Played history"
                    : "a different settled map clears the stale proof in saved Played history"
            );
        }
        finally
        {
            File.Delete(database);
        }
    }

    static async Task CheckSelectedHistory(Action<bool, string> check, bool revisitA)
    {
        var transport = new Transport();
        var reader = new Reader();
        var latest = new LobbyVisits();
        var all = new LobbyVisits { OnlyLatestSelected = false };
        await using var observer = new MenuObserver(
            (p, t, e, n) => new(p, t, e, "fixture"),
            transport,
            _ => new Identity(),
            TimeSpan.FromMilliseconds(20),
            createSelectionReader: _ => reader
        );
        void Sample()
        {
            var view = observer.GetActivityView(true);
            var now = DateTimeOffset.UtcNow;
            latest.Observe(view, true, now);
            all.Observe(view, true, now);
        }
        observer.Observe(1, 1, "fixture.exe", "fixture");
        observer.FollowSelectionEnabled = true;
        await Until(() => observer.Selected?.Listing.Id == 7);
        Sample();
        transport.ListPair();
        reader.Wanted = 8;
        await Until(() => observer.Selected?.Listing.Id == 8);
        Sample();
        check(
            latest.All.ToArray() is [{ Stage: "Selected", LobbyName: Name + " B" }]
                && all.All.Count(v => v.Stage == "Selected") == 2,
            "A then B keeps one or two selected listings according to the saved option"
        );
        string idB = all.All.Single(v => v.LobbyName == Name + " B").Id;
        if (revisitA)
        {
            reader.Wanted = 7;
            await Until(() => observer.Selected?.Listing.Id == 7);
            Sample();
        }
        transport.Screen("GAME_LOBBY");
        transport.Setup(Saved, players: true, lobby: Name + " B");
        Sample();
        check(
            latest.All.Count == (revisitA ? 2 : 1)
                && latest.All.Any(v => v.Stage == "Joined" && v.LobbyName == Name + " B")
                && all.All.Count == 2
                && all.All.Any(v => v.Stage == "Selected" && v.LobbyName == Name)
                && all.All.Any(v => v.Stage == "Joined" && v.LobbyName == Name + " B" && v.Id == idB),
            "joining B promotes B while A has the same host and map path"
        );
        long revision = all.Revision;
        Sample();
        check(all.Revision == revision, "another observation of the same stay leaves the history revision alone");
    }

    static async Task CheckQuickLobbyLeave(Action<bool, string> check, bool settled, bool explicitLeave)
    {
        var transport = new Transport();
        var reader = new Reader { Wanted = 7 };
        string nextHash = new('d', 40);
        using var release = new ManualResetEventSlim();
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var observer = new MenuObserver(
            (p, t, e, n) => new(p, t, e, "fixture"),
            transport,
            _ => new Identity(nextHash),
            TimeSpan.FromMilliseconds(20),
            createSelectionReader: _ => reader
        );
        observer.Observe(1, 1, "fixture.exe", "fixture");
        observer.FollowSelectionEnabled = true;
        observer.IdentityEnabled = true;
        await Until(() => observer.SelectedAdvertisement?.Listing.Id == 7);
        var visits = new LobbyVisits();
        void Sample() => visits.Observe(observer.GetActivityView(true), true, DateTimeOffset.UtcNow);
        Sample();
        reader.BeforeReturn = () =>
        {
            readStarted.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(4)))
                throw new TimeoutException("The prior selection read was not released");
        };

        await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        long firstStay;
        try
        {
            transport.Screen("GAME_LOBBY");
            transport.Setup(First);
            if (settled)
                transport.Setup(Saved, players: true);
            Sample();
            var joined = observer.Snapshot;
            firstStay = joined.LobbyStay;
            string stage = settled ? "Joined" : "Selected";
            check(
                joined.Phase == MenuPhase.Lobby
                    && joined.LobbyPending == !settled
                    && joined.LobbySha1 == (settled ? Advertised : "")
                    && visits.All.Single().Stage == stage,
                $"quick-exit fixture starts in a {(settled ? "settled" : "pending")} lobby"
            );
            transport.ListPair();
            transport.Event("GameListClear", new { });
            transport.ListPair();
            transport.Event("GameListClear", new { });
            transport.Event("MultiplayerGameListFilters", new { });
            transport.Event("GameListUpdate", new { game = new { id = 7, currentPlayers = 2 } });
            check(
                observer.Snapshot.Phase == MenuPhase.Lobby && observer.Snapshot.LobbyStay == firstStay,
                "ambient lists, an isolated clear and list deltas cannot end the current stay"
            );
            transport.Setup(settled ? Saved : First, players: settled);
            transport.ListPair();
            check(
                observer.Snapshot.Phase == MenuPhase.Lobby && observer.Snapshot.LobbyStay == joined.LobbyStay,
                "a new lobby setup cancels the tentative browser return"
            );

            // In the receive-only stream no browser screen notification is sent.
            // The server can confirm departure directly, or confirm the browser
            // opening with its ordered clear, filters and full listings.
            MenuSnapshot? left = null,
                beforeList = null;
            if (explicitLeave)
            {
                transport.Event(settled ? "MultiplayerGameLeave" : "ExitedGame", new { });
                left = observer.Snapshot;
                transport.Setup(Saved, players: true);
                beforeList = observer.Snapshot;
            }
            else
            {
                var expired = DateTimeOffset.UtcNow.AddSeconds(-10);
                transport.Event("GameListClear", new { }, expired);
                transport.Event("MultiplayerGameListFilters", new { }, expired.AddMilliseconds(250));
                transport.ListPair();
                check(
                    observer.Snapshot.Phase == MenuPhase.Lobby,
                    "old clear and filters cannot confirm a later full list"
                );
                transport.Event("GameListClear", new { });
                transport.Event("MultiplayerGameListFilters", new { });
                transport.Event("GameList", new { games = new[] { new { id = 7 } } });
                check(
                    observer.Snapshot.Phase == MenuPhase.Lobby,
                    "a malformed full list cannot confirm a browser return"
                );
                transport.Event("LobbyCountdown", new { details = new { countdownActive = true } });
                transport.Event("GameListClear", new { });
                transport.Event("MultiplayerGameListFilters", new { });
                transport.ListPair();
                check(
                    observer.Snapshot is { Phase: MenuPhase.Lobby, Countdown: true },
                    "browser refresh traffic stays inert during countdown"
                );
                transport.Event("LobbyCountdown", new { details = new { countdownActive = false } });
                for (int i = 0; i < 2; i++)
                {
                    transport.Event("GameListClear", new { });
                    transport.Event("MultiplayerGameListFilters", new { });
                }
            }
            transport.ListPair();
            var returned = observer.GetActivityView(true);
            transport.Setup(Saved, players: true);
            var afterLateSetup = observer.Snapshot;
            int remainingPlayers = observer.Players.Players.Count;

            // Also test the explicit screen path before the blocked read completes.
            transport.Screen("MULTIPLAYER_CUSTOM_GAMES_SETUP");
            var explicitBrowser = observer.GetActivityView(true);
            check(
                explicitBrowser is { Menu.Phase: MenuPhase.Browser, Highlight.Selection: null },
                "a rapid explicit browser transition cannot revive the selection read before the join"
            );
            check(
                (
                    !explicitLeave
                    || left is { LobbyStay: 0, LobbySha1: "", GameExited: false } && beforeList is { LobbyStay: 0 }
                )
                    && remainingPlayers == 0
                    && afterLateSetup is { Phase: MenuPhase.Browser, LobbyStay: 0 }
                    && returned is { Menu.Phase: MenuPhase.Browser, Highlight.Selection: null }
                    && observer.ActiveGame == null
                    && observer.LastGame == null
                    && observer.LastPlayedPlayers == null,
                $"{(explicitLeave ? "a receive-only leave" : "an ordered clear, filters and list")} retires the {stage} lobby without reviving its setup, selection or roster"
                    + $" (leave: {left?.Phase}/{left?.LobbyStay}, late setup: {afterLateSetup.Phase}/{afterLateSetup.LobbyStay}, list: {returned.Menu.Phase}/{returned.Highlight.Selection?.Listing.Id})"
            );
        }
        finally
        {
            reader.Wanted = 8;
            reader.BeforeReturn = null;
            release.Set();
        }

        await Until(() => observer.SelectedAdvertisement?.Listing.Id == 8);
        Sample();
        check(
            visits.All.Count == (settled ? 2 : 1)
                && visits.All.Any(v => v is { Stage: "Joined", LobbyName: Name } && v.Sha1 == Advertised) == settled
                && visits.All.Any(v => v.Stage == "Selected" && v.LobbyName == Name + " B" && v.Sha1 == nextHash),
            "the next selection uses its own bound hash and retains only a settled prior lobby"
        );
        transport.Setup(First, lobby: Name + " B");
        transport.Setup(Saved, players: true, lobby: Name + " B");
        Sample();
        check(
            observer.Snapshot is { LobbyPending: false, JoinedListing.Id: 8 } again
                && again.LobbyStay > firstStay
                && again.LobbySha1 == nextHash
                && visits.All.Count(v => v.Stage == "Joined") == (settled ? 2 : 1),
            "the next real lobby opens a new stay and can settle normally"
        );
        long secondStay = observer.Snapshot.LobbyStay;
        transport.Event("MultiplayerGameLeave", new { });
        transport.Screen("GAME_LOBBY");
        transport.Setup(Saved, players: true, lobby: Name + " B");
        check(
            observer.Snapshot is { Phase: MenuPhase.Lobby, LobbyPending: false }
                && observer.Snapshot.LobbyStay > secondStay,
            "a positive lobby screen allows even a same-name rejoin before a browser list arrives"
        );
    }

    static async Task CheckPreviousSelectionEvidence(Action<bool, string> check, SelectionHandoffCase scenario)
    {
        var transport = new Transport();
        var identity = new IntermittentIdentity();
        await using var observer = new MenuObserver(
            (p, t, e, n) => new(p, t, e, "fixture"),
            transport,
            _ => identity,
            TimeSpan.FromMilliseconds(20),
            createSelectionReader: _ => new Reader { Wanted = 7 }
        );
        observer.FollowSelectionEnabled = observer.IdentityEnabled = true;
        observer.Observe(1, 1, "fixture.exe", "fixture");
        await Until(() => observer.Selected != null);
        check(observer.SelectedAdvertisement == null, "The selected row is visible before its native hash arrives");
        identity.Mode = IntermittentIdentity.ReadMode.Verified;
        await Until(() => observer.SelectedAdvertisement?.Sha1 == Advertised);
        var readUtc = observer.SelectedAdvertisement!.EvidenceUtc!.Value;
        identity.Mode = scenario switch
        {
            SelectionHandoffCase.AmbiguousRead => IntermittentIdentity.ReadMode.Ambiguous,
            SelectionHandoffCase.ChangedHash => IntermittentIdentity.ReadMode.Changed,
            _ => IntermittentIdentity.ReadMode.Empty,
        };
        await Until(() => observer.Listings is [{ Sha1: var current }] && current != Advertised);
        if (scenario == SelectionHandoffCase.HostlessRemovedListing)
        {
            transport.Event("GameList", new { games = Array.Empty<object>() });
            check(
                observer.Selected == null && observer.Listings.Length == 0,
                "The native-read highlight is no longer a current selection after a list refresh"
            );
        }
        transport.Screen("GAME_LOBBY");
        string name = scenario == SelectionHandoffCase.AnotherLobby ? Name + " invite" : Name;
        transport.Setup(First, lobby: name);
        transport.Setup(
            Saved,
            players: true,
            lobby: name,
            host: scenario == SelectionHandoffCase.HostlessRemovedListing ? "FixtureOther#9012" : Host,
            mapName: ""
        );
        var joined = observer.Snapshot;
        switch (scenario)
        {
            case SelectionHandoffCase.EmptyRead:
                check(
                    joined is { LobbySha1: var ad, JoinedListing.Id: 7, Host: Host, BeforeJoin: { Sha1: var selected } }
                        && ad == Advertised
                        && selected == Advertised,
                    "An intermittent empty native read cannot erase the advertised hash of the corroborated joined listing"
                );
                break;
            case SelectionHandoffCase.HostlessRemovedListing:
                check(
                    joined
                        is {
                            LobbySha1: "",
                            JoinedListing: null,
                            Host: "",
                            BeforeJoin: { LobbyName: Name, MapFile: Listed } before
                        }
                        && before.Sha1 == Advertised
                        && before.ReadUtc >= readUtc,
                    "A hostless join retains the previous selection's actual hash separately after removal"
                );
                transport.Screen("LOADING_SCREEN");
                transport.Screen("DISABLED_SCREEN");
                check(
                    observer.Snapshot
                        is { Phase: MenuPhase.Playing, LobbySha1: "", Host: "", BeforeJoin.Sha1: var prior }
                        && prior == Advertised,
                    "Playing carries only separate before-join provenance while the host and lobby hash stay unconfirmed"
                );
                transport.Event("ExitedGame", new { });
                check(
                    observer.Snapshot.BeforeJoin == null,
                    "Leaving the game drops its prior-selection evidence from the current snapshot"
                );
                break;
            default:
                check(
                    joined.LobbySha1 == "" && joined.BeforeJoin == null,
                    $"{scenario} does not preserve before-join evidence or promote its hash to the lobby"
                );
                break;
        }
    }

    sealed class IntermittentIdentity : IIdentityObservationReader
    {
        public enum ReadMode
        {
            Empty,
            Verified,
            Ambiguous,
            Changed,
        }

        public volatile ReadMode Mode;
        public long BytesRead => 0;
        public long AttemptedBytes => 0;

        public IdentityReadSnapshot Step(CancellationToken token) =>
            throw new InvalidOperationException("Needs listing rows");

        public IdentityReadSnapshot Step(IReadOnlyList<GameListing> rows, CancellationToken token)
        {
            var now = DateTimeOffset.UtcNow;
            string other = new('f', 40);
            string[] hashes = Mode switch
            {
                ReadMode.Verified => [Advertised],
                ReadMode.Ambiguous => [Advertised, other],
                ReadMode.Changed => [other],
                _ => [],
            };
            return new(
                rows.SelectMany(row =>
                        hashes.Select(sha =>
                        {
                            var map = new MapCandidate(row.MapFile, row.Host, sha, "");
                            return new MapEvidence(
                                map,
                                now,
                                new NativeListingProof(
                                    row.Id,
                                    row.ConnectionId,
                                    row.Generation,
                                    "fixture",
                                    0x10000,
                                    0x20000,
                                    map,
                                    now
                                )
                            );
                        })
                    )
                    .ToArray(),
                0,
                0,
                "fixture"
            );
        }

        public void Dispose() { }
    }

    static async Task CheckJoinMapBinding(Action<bool, string> check, JoinBindingCase scenario)
    {
        var transport = new Transport();
        var reader = new Reader { Wanted = 7 };
        string competingHash = new('f', 40);
        await using var observer = new MenuObserver(
            (p, t, e, n) => new(p, t, e, "fixture"),
            transport,
            _ => new Identity(competingHash, initialGenerationOnly: scenario == JoinBindingCase.RecycledListing),
            TimeSpan.FromMilliseconds(20),
            createSelectionReader: _ => reader
        );
        observer.FollowSelectionEnabled = observer.IdentityEnabled = true;
        observer.Observe(1, 1, "fixture.exe", "fixture");
        await Until(() => observer.SelectedAdvertisement?.Sha1 == Advertised);

        DateTimeOffset? received = null;
        if (scenario != JoinBindingCase.LiveListing)
        {
            transport.Event(
                "ShowDownloadModal",
                new { fileName = scenario == JoinBindingCase.UnrelatedDownload ? "Maps/Download/Other.w3x" : Listed }
            );
            if (scenario == JoinBindingCase.CompetingListings)
            {
                transport.ListPair(sameName: true);
                await Until(() => observer.Listings.Count(a => a.NativeBindingVerified) == 2);
                check(
                    observer.Listings.Any(a => a.Sha1 == competingHash),
                    "The second room offers a different native hash under the same visible name, host and path"
                );
                transport.Event("GameListRemove", new { game = new { id = 7 } });
                transport.Event("GameListRemove", new { game = new { id = 8 } });
            }
            else
            {
                transport.Event("GameListRemove", new { game = new { id = 7 } });
                check(
                    observer.SelectedAdvertisement == null && observer.Listings.Length == 0,
                    "The retired row is no longer a live highlight while the download completes"
                );
                if (scenario == JoinBindingCase.RecycledListing)
                {
                    transport.List();
                    check(
                        observer.Listings is [{ Listing.Generation: > 1, NativeBindingVerified: false }],
                        "The recycled listing ID is a new generation without native hash evidence"
                    );
                    transport.Event("GameListRemove", new { game = new { id = 7 } });
                }
            }
            transport.Event("ProgressDownloadModal", new { downloadPercentage = 0 });
            var closed = DateTimeOffset.UtcNow;
            transport.Event("HideDownloadModal", new Dictionary<string, string> { [""] = "" }, closed);
            if (scenario == JoinBindingCase.ExpiredDownload)
                received = closed.AddSeconds(6);
        }

        transport.Screen("GAME_LOBBY", received);
        long stay = observer.Snapshot.LobbyStay;
        transport.Setup(First, mapName: "", received: received);
        transport.Setup(Saved, mapName: "", received: received);
        transport.Setup(Saved, players: true, host: "FixtureOther#9012", mapName: "", received: received);
        check(
            observer.Snapshot.LobbyStay == stay
                && observer.Snapshot.JoinedListing == null
                && observer.Snapshot.LobbySha1 == "",
            "A renamed file and another account in the roster cannot inherit the verified listing's hash"
        );
        transport.Setup(Saved, players: true, mapName: "", received: received);
        var joined = observer.Snapshot;
        if (scenario is JoinBindingCase.WithdrawnDownload or JoinBindingCase.LiveListing)
        {
            check(
                joined is { LobbyPending: false, JoinedListing.Id: 7, Host: Host }
                    && joined.LobbyStay == stay
                    && joined.LobbySha1 == Advertised
                    && joined.MapFile == Saved,
                scenario == JoinBindingCase.WithdrawnDownload
                    ? "A verified download whose listing was removed binds only when the settled lobby's roster corroborates it"
                    : "Repeated provisional paths and an incomplete first roster retain the original host path until the same lobby can be bound"
            );
        }
        else
        {
            check(
                !joined.LobbyPending
                    && joined.LobbyStay == stay
                    && joined.LobbySha1 == ""
                    && joined.JoinedListing == null,
                $"{scenario} cannot transfer the download's native hash to the settled lobby"
            );
        }
    }

    sealed class Reader : ISelectedListingReader
    {
        public long BytesRead => 0;
        public long AttemptedBytes => 0;
        public volatile int Wanted;
        public volatile Action? BeforeReturn;

        public SelectionReadResult Read(SelectionReadRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var r = request.Listings.FirstOrDefault(row => row.Id == Wanted) ?? request.Listings.Last();
            BeforeReturn?.Invoke();
            return new(new(r.Id, r.Name, r.MapFile, r.Host, DateTimeOffset.UtcNow), "fixture");
        }

        public void Dispose() { }
    }

    sealed class Identity(string? nextHash = null, bool initialGenerationOnly = false) : IIdentityObservationReader
    {
        public long BytesRead => 0;
        public long AttemptedBytes => 0;

        public IdentityReadSnapshot Step(CancellationToken token) => throw new Exception("Needs listing rows");

        public IdentityReadSnapshot Step(IReadOnlyList<GameListing> rows, CancellationToken token)
        {
            var now = DateTimeOffset.UtcNow;
            return new(
                rows.Where(r => !initialGenerationOnly || r.Generation == 1)
                    .Select(r =>
                    {
                        var c = new MapCandidate(
                            r.MapFile,
                            r.Host,
                            r.Id == 8 && nextHash != null ? nextHash : Advertised,
                            ""
                        );
                        return new MapEvidence(
                            c,
                            now,
                            new NativeListingProof(
                                r.Id,
                                r.ConnectionId,
                                r.Generation,
                                "fixture",
                                0x10000,
                                0x20000,
                                c,
                                now
                            )
                        );
                    })
                    .ToArray(),
                0,
                0,
                "fixture"
            );
        }

        public void Dispose() { }
    }

    static async Task CheckLateConnection(Action<bool, string> check)
    {
        var transport = new Transport(sendInitialList: false);
        await using var observer = new MenuObserver(
            (pid, started, exe, _) => new(pid, started, exe, "fixture"),
            transport,
            _ => throw new Exception("Late attachment must not require a listing lookup"),
            TimeSpan.FromMilliseconds(10)
        );
        observer.Observe(1, 1, "fixture.exe", "fixture");
        await Until(() => transport.Started);
        void Countdown(bool active) =>
            transport.Event("LobbyCountdown", new { details = new { countdownActive = active } });
        void Progress(double fraction) =>
            transport.Event("LoadProgressUpdate", new { details = new { fillPercentage = fraction } });
        void LoadingMap(string file = Listed, DateTimeOffset? at = null) =>
            transport.Event(
                "UpdateLoadingScreenInfo",
                new { gameData = new { gameType = "custom", mapInfo = new { name = Map, mapFile = file } } },
                at
            );
        Countdown(false);
        Progress(1.2);
        check(
            observer.Snapshot.Phase == MenuPhase.Unknown,
            "a cancelled countdown and invalid loading percentage do not identify a screen at startup"
        );
        Countdown(true);
        long stay = observer.Snapshot.LobbyStay;
        check(
            stay > 0
                && observer.Snapshot is { Phase: MenuPhase.Lobby, Countdown: true, LobbyPending: true }
                && !observer.AutomaticChecksAllowed,
            "an active countdown identifies a lobby on late attachment without starting file checks or inventing a map"
        );
        transport.Setup(Saved, players: true);
        check(
            observer.Snapshot is { Phase: MenuPhase.Lobby, LobbyPending: false, HostFileOnly: true }
                && observer.Snapshot.LobbyStay == stay
                && observer.Snapshot.LobbyName == Name
                && observer.Players.Players.Count == 2
                && observer.Snapshot.GameReportedPath.Length == 0
                && observer.Snapshot.LobbySha1.Length == 0,
            "the first full setup supplies this lobby and roster without claiming a verified path or listing hash"
        );
        Progress(0.4);
        check(
            observer.Snapshot is { Phase: MenuPhase.Loading, LoadingPercent: 40 }
                && observer.Snapshot.LobbyStay == stay
                && observer.Players.Frozen,
            "loading progress after a countdown recovers a missed loading-screen transition and freezes the same roster"
        );
        LoadingMap();
        check(
            observer.Snapshot.MapFile == Saved,
            "loading-screen presentation cannot replace a path already reported by the lobby"
        );
        transport.Screen("DISABLED_SCREEN");
        check(observer.Snapshot.Phase == MenuPhase.Playing, "the same late-attached stay proceeds into gameplay");
        transport.Event("ExitedGame", new { });
        Countdown(true);
        Progress(0.7);
        LoadingMap();
        check(
            observer.Snapshot is { Phase: MenuPhase.Unknown, GameExited: true },
            "late startup hints cannot revive a game after its exit"
        );
        transport.Reconnect();
        LoadingMap();
        var report = observer.GetActivityView();
        var visits = new LobbyVisits();
        visits.Observe(report, true, DateTimeOffset.UtcNow);
        var activity = new MapActivityTracker().Update(report, new Settings(), DateTimeOffset.UtcNow);
        check(
            report.Menu is { Phase: MenuPhase.Unknown, MapFile: "", MapName: "", GameReportedPath: "" }
                && report.Menu.LastReportedMapTitle == GameText.Plain(Map)
                && !observer.AutomaticChecksAllowed
                && visits.All.Count == 0
                && activity is { Kind: MapActivityKind.None, Key: "", CanObserve: false },
            "a reported title alone is display-only and creates no history, observation target or local verification"
        );
        Progress(0.2);
        check(
            observer.Snapshot
                is {
                    Phase: MenuPhase.Loading,
                    LobbyStay: 0,
                    GameReportedPath: "",
                    LobbySha1: "",
                    LastReportedMapTitle: ""
                }
                && observer.Snapshot.MapName == Map
                && observer.Snapshot.MapFile == Listed
                && !observer.AutomaticChecksAllowed,
            "independent loading progress can corroborate a map just reported on the same connection"
        );
        transport.Screen("SCORE_SCREEN");
        Progress(0.3);
        LoadingMap();
        check(
            observer.Snapshot.Phase == MenuPhase.Results,
            "delayed loading broadcasts cannot reopen a completed game"
        );
        transport.Screen("MAIN_MENU");
        transport.Reconnect();
        LoadingMap();
        transport.Screen("DISABLED_SCREEN");
        check(
            observer.Snapshot.Phase == MenuPhase.Unknown,
            "a disabled screen by itself cannot identify a game already in progress"
        );
        transport.Event("IsGameUIActive", new { isActive = "true" });
        check(
            observer.Snapshot is { Phase: MenuPhase.Playing, LobbyStay: 0, GameReportedPath: "", LobbySha1: "" }
                && observer.Snapshot.MapFile == Listed
                && !observer.AutomaticChecksAllowed,
            "the active game UI and disabled menu identify gameplay and bind recently reported map metadata without local verification"
        );
        LoadingMap("Maps/Download/OtherFixture.w3x");
        check(
            observer.Snapshot.Phase == MenuPhase.Playing && observer.Snapshot.MapFile == Listed,
            "later loading metadata cannot roll gameplay back to loading or replace its map"
        );
        transport.Event("ExitedGame", new { });
        LoadingMap();
        transport.Screen("LOADING_SCREEN");
        check(
            observer.Snapshot is { Phase: MenuPhase.Loading, MapFile: "" },
            "a map reply received after exit cannot attach to the next game's loading screen"
        );
        transport.Screen("MAIN_MENU");
        transport.Reconnect();
        LoadingMap();
        transport.Screen("MULTIPLAYER_CUSTOM_GAMES_SETUP");
        LoadingMap();
        check(
            observer.Snapshot is { Phase: MenuPhase.Browser, MapFile: "", LastReportedMapTitle: "" },
            "the browser clears the last reported title and a custom map reply cannot turn it into a loading screen"
        );
        transport.Screen("LOADING_SCREEN");
        check(observer.Snapshot.MapFile == "", "navigation invalidates the map candidate from the previous screen");
        LoadingMap();
        check(
            observer.Snapshot is { Phase: MenuPhase.Loading, GameReportedPath: "" }
                && observer.Snapshot.MapFile == Listed,
            "a fresh map reply after a positive loading screen supplies missing presentation data"
        );
        transport.Screen("MAIN_MENU");
        transport.Reconnect();
        LoadingMap();
        transport.Reconnect();
        check(
            observer.Snapshot is { Phase: MenuPhase.Unknown, MapFile: "", LastReportedMapTitle: "" },
            "reconnecting clears the former connection's unconfirmed map title"
        );
        transport.Screen("LOADING_SCREEN");
        check(
            observer.Snapshot.MapFile == "",
            "loading evidence from a former connection cannot populate the new connection"
        );
        transport.Screen("MAIN_MENU");
        transport.Reconnect();
        var now = DateTimeOffset.UtcNow;
        LoadingMap(at: now);
        transport.Screen("LOADING_SCREEN", now + MenuSnapshot.SettleLimit + TimeSpan.FromSeconds(1));
        check(
            observer.Snapshot is { Phase: MenuPhase.Loading, MapFile: "" },
            "an expired uncorroborated map cannot populate a later loading screen"
        );
        transport.Screen("MAIN_MENU");
        transport.Reconnect();
        LoadingMap();
        LoadingMap("Maps/Download/OtherFixture.w3x");
        Progress(0.1);
        check(
            observer.Snapshot is { Phase: MenuPhase.Loading, MapFile: "" },
            "conflicting map replies stay unresolved when loading is first confirmed"
        );
        transport.Screen("GAME_LOBBY");
        transport.Setup("", players: true, mapName: "A different fixture");
        transport.Screen("LOADING_SCREEN");
        LoadingMap();
        check(
            observer.Snapshot is { Phase: MenuPhase.Loading, MapFile: "", MapName: "A different fixture" },
            "a differently titled loading map cannot fill a known lobby's missing map file"
        );
        transport.Screen("MAIN_MENU");
        transport.Reconnect();
        transport.Event(
            "UpdateLoadingScreenInfo",
            new
            {
                gameData = new
                {
                    gameType = "custom",
                    mapInfo = new { name = @"C:\Fixture\Maps\Private.w3x", mapFile = "Maps/Download/FixtureMap.w3x" },
                },
            }
        );
        check(
            observer.Snapshot is { LastReportedMapTitle: "FixtureMap.w3x", MapFile: "", GameReportedPath: "" },
            "a reported title shaped like a local path displays only the map filename"
        );
    }

    static async Task CheckColdLobbyBroadcast(Action<bool, string> check)
    {
        var transport = new Transport(sendInitialList: false);
        await using var observer = new MenuObserver(
            (pid, started, exe, _) => new(pid, started, exe, "fixture"),
            transport,
            _ => throw new Exception("A spontaneous lobby broadcast must not require a listing lookup"),
            TimeSpan.FromMilliseconds(10)
        );
        observer.Observe(1, 1, "fixture.exe", "fixture");
        await Until(() => transport.Started);
        transport.Event("GameLobbySetup", new { });
        check(
            observer.Snapshot is { Phase: MenuPhase.Unknown, LobbyStay: 0 } && !observer.AutomaticChecksAllowed,
            "a quiet connection and an empty setup cannot identify a room or start file checks"
        );
        transport.Setup(Saved, players: true, received: DateTimeOffset.UtcNow + TimeSpan.FromMinutes(1));
        check(
            observer.Snapshot
                is {
                    Phase: MenuPhase.Lobby,
                    HostFileOnly: true,
                    LobbyPending: false,
                    JoinedListing: null,
                    BeforeJoin: null,
                    LobbySha1: "",
                    GameReportedPath: ""
                }
                && observer.Snapshot.LobbyName == Name
                && observer.Snapshot.MapFile == Saved
                && observer.Players.Players.Count == 2,
            "the first spontaneous populated setup recovers an already-open room and its roster even after a quiet minute"
        );
        transport.Reconnect();
        transport.Setup(Saved, players: true, received: DateTimeOffset.UtcNow - TimeSpan.FromMinutes(1));
        check(
            observer.Snapshot.Phase == MenuPhase.Unknown && observer.Players.Players.Count == 0,
            "a frame predating the current connection cannot restore its previous room"
        );
        transport.Screen("GAME_LOBBY");
        transport.Setup(First);
        transport.Setup(Saved, players: true);
        check(
            observer.Snapshot is { Phase: MenuPhase.Lobby, LobbyPending: false }
                && observer.Snapshot.GameReportedPath == Saved,
            "the normal join sequence after a late connection still confirms Warcraft's later reported path"
        );
    }

    static async Task CheckStartupRecovery(Action<bool, string> check)
    {
        var started = DateTimeOffset.UtcNow.AddHours(-1);
        var transport = new Transport(sendInitialList: false);
        MenuObserver Observer(Transport t) =>
            new(
                (p, ticks, exe, _) => new(p, ticks, exe, "fixture"),
                t,
                _ => throw new Exception("No listing needed"),
                TimeSpan.FromMilliseconds(20)
            );
        string root = Directory.CreateTempSubdirectory("ward-recover-").FullName;
        try
        {
            using var catalog = new Catalog(Path.Combine(root, "catalog.sqlite"));
            var visits = new LobbyVisits(catalog.UpdateLobbies);
            await using var first = Observer(transport);
            first.LobbyObserved += (view, now) => visits.Observe(view, true, now);
            first.Observe(42, started.UtcTicks, "fixture.exe", "fixture");
            await Until(() => transport.Started);
            transport.Setup(Listed, players: true, reportedHost: Host);
            check(
                first.Snapshot.Host == Host && visits.All.Single().Host == Host,
                "opening the app inside a guest lobby recovers the host from Warcraft's own setup"
            );
            var roster = first.Players.Players;
            var id = visits.CurrentId;
            visits.SaveBeforeClose(first.GetActivityView(), DateTimeOffset.UtcNow);
            check(
                catalog.RecentLobbies().Single().Recovery?.LastSeenInLobbyUtc != null,
                "closing in a lobby saves when the app last saw the room without changing its original history time"
            );
            var secondTransport = new Transport(sendInitialList: false);
            await using var second = Observer(secondTransport);
            var reopened = new LobbyVisits(catalog.UpdateLobbies);
            reopened.Load(catalog.RecentLobbies());
            second.LobbyObserved += (view, now) => reopened.Observe(view, true, now);
            second.Observe(42, started.UtcTicks, "fixture.exe", "fixture");
            await Until(() => secondTransport.Started);
            secondTransport.Setup(Listed, players: true, reportedHost: Host);
            check(
                reopened.All.Count == 1 && reopened.CurrentId == id,
                "a fresh observer and reloaded catalog recover the same settled room"
            );
            secondTransport.Screen("LOADING_SCREEN");
            secondTransport.Screen("DISABLED_SCREEN");
            var originalSession = second.ActiveGame!;
            var recording = new LobbyWatch.Replays.ActiveRecording(
                new(
                    new string('b', 64),
                    Name,
                    new(Listed, Host, Advertised, ""),
                    roster.Select(p => p with { IsSelf = false }).ToArray()
                ),
                DateTimeOffset.UtcNow
            );
            var played = catalog.RecentLobbies().Single();
            var target = second.CurrentRecordingTarget!;
            check(
                MenuObserver.FindRecordingVisit(target.Game, recording, played.Recovery!.Roster, [played])?.Id == id
                    && MenuObserver.FindRecordingVisit(
                        target.Game,
                        recording,
                        played.Recovery.Roster,
                        [played, played with { Id = "another" }]
                    ) == null
                    && MenuObserver.FindRecordingVisit(
                        target.Game with
                        {
                            StartedTicks = started.UtcTicks + 1,
                        },
                        recording,
                        played.Recovery.Roster,
                        [played]
                    ) == null
                    && MenuObserver.FindRecordingVisit(
                        target.Game,
                        recording with
                        {
                            Created = recording.Created.AddHours(1),
                        },
                        played.Recovery.Roster,
                        [played]
                    ) == null,
                "before the opening is saved, process, room, map, roster and game time must identify one visit"
            );
            check(
                second.RecoverRecording(target, recording, reopened.All)
                    && catalog.RecentLobbies().Single().Recovery?.RecordingKey == recording.Setup.Key,
                "an observed match saves its recording identity on the original visit"
            );
            var thirdTransport = new Transport(sendInitialList: false);
            await using var third = Observer(thirdTransport);
            var resumed = new LobbyVisits(catalog.UpdateLobbies);
            resumed.Load(catalog.RecentLobbies());
            third.LobbyObserved += (view, now) => resumed.Observe(view, true, now);
            third.Observe(42, started.UtcTicks, "fixture.exe", "fixture");
            await Until(() => thirdTransport.Started);
            var coldTarget = third.CurrentRecordingTarget!;
            check(
                MenuObserver.FindRecordingVisit(
                    coldTarget.Game,
                    recording with
                    {
                        Setup = recording.Setup with { Key = new string('c', 64) },
                    },
                    played.Recovery.Roster,
                    resumed.All
                ) == null,
                "a rematch with identical teams and map cannot reuse another recording's lobby"
            );
            check(
                third.RecoverRecording(coldTarget, recording, resumed.All)
                    && third.Snapshot.Phase == MenuPhase.Playing
                    && third.ActiveGame?.Id == originalSession.Id
                    && third.ActiveGame.StartedUtc == originalSession.StartedUtc
                    && resumed.All.Count == 1
                    && resumed.CurrentId == id
                    && third.Players is { Frozen: true, Players.Count: 2 }
                    && third.Players.Players.Single(p => p.IsSelf).Name == Me,
                "restarting during play restores the original row, session, start time and self identity"
            );
            thirdTransport.Reconnect();
            check(
                third.CurrentRecordingTarget is { } again
                    && third.RecoverRecording(again, recording, resumed.All)
                    && third.Players.Players.Count == 2
                    && third.ActiveGame?.Id == originalSession.Id
                    && resumed.All.Single().Id == id,
                "a socket reconnect during a recovered game can rebind the roster and keep its history row"
            );
            thirdTransport.Event("ExitedGame", new { });
            check(
                third.LastGame?.Id == originalSession.Id
                    && resumed.All.Single().ObservedEndUtc != null
                    && !third.RecoverRecording(coldTarget, recording, resumed.All),
                "a late file read after exit cannot revive the recovered match"
            );
            thirdTransport.Reconnect();
            var empty = new LobbyVisits();
            check(
                !third.RecoverRecording(third.CurrentRecordingTarget!, recording, resumed.All),
                "a final file flush cannot resurrect an already finished recording after reconnecting"
            );
            third.LobbyObserved += (view, now) => empty.Observe(view, true, now);
            thirdTransport.Event(
                "UpdateLoadingScreenInfo",
                new
                {
                    gameData = new
                    {
                        gameType = "custom",
                        mapInfo = new { name = "Earlier fixture", mapFile = "Maps/Earlier.w3x" },
                    },
                }
            );
            check(
                third.RecoverRecording(third.CurrentRecordingTarget!, recording, [])
                    && third.Snapshot
                        is {
                            AttachedDuringPlay: true,
                            LobbyName: Name,
                            Host: Host,
                            LobbySha1.Length: 0,
                            GameReportedPath.Length: 0
                        }
                    && third.Snapshot.MapFile == Listed
                    && third.Snapshot.RecordingSha1 == Advertised
                    && third.ActiveGame is { MissedStart: true, MapSha1FromRecording: true }
                    && empty.All.Single() is { Stage: LobbyVisitStage.Played, ObservedStartUtc: null, Sha1.Length: 0 }
                    && !third.AutomaticChecksAllowed,
                "first startup mid-game recovers a roster and replay map identity without inventing a lobby hash, start time or local verification"
            );
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static async Task CheckFinalScoreboard(Action<bool, string> check)
    {
        var transport = new Transport(sendInitialList: false);
        long clock = 100;
        await using var observer = new MenuObserver(
            (p, t, e, n) => new(p, t, e, "fixture"),
            transport,
            _ => new Identity(),
            TimeSpan.FromMilliseconds(20),
            milliseconds: () => clock
        );
        observer.Observe(1, 1, "fixture.exe", "fixture");
        await Until(() => transport.Started);
        void Load(string path)
        {
            transport.Screen("GAME_LOBBY");
            transport.Setup(path);
            transport.Setup(path, players: true);
            transport.Screen("LOADING_SCREEN");
        }
        int calls = 0;
        IReadOnlyList<LegionScoreboardPlayer> Read(GameProcess game, CancellationToken token)
        {
            calls++;
            return [new("FixtureHost", "Draw", 1800, 2) { LeftAtSeconds = 134 }, new("Fixture", "Draw", 1700, 9)];
        }
        Load("Maps/Different.w3x");
        transport.Screen("DISABLED_SCREEN");
        await observer.CaptureFinalScoreboardAsync(Read);
        check(calls == 0, "other maps do not start the Legion scoreboard reader");
        transport.Event("ExitedGame", new { });
        Load("Maps/Download/Legion_TD_99.1_Team_OZE.w3x");
        transport.Screen("DISABLED_SCREEN");
        check(
            observer.NextScoreboardPollMilliseconds == 0,
            "an unpinned Team OZE filename qualifies for scoreboard polling"
        );
        transport.Event("ExitedGame", new { });
        check(
            observer.NextScoreboardPollMilliseconds == null,
            "leaving before the first poll cancels the pending check"
        );
        Load(Saved);
        await observer.CaptureFinalScoreboardAsync(Read);
        check(calls == 0, "loading a recognized Legion map waits for confirmed play");
        transport.Screen("DISABLED_SCREEN");
        int emptyReads = 0;
        IReadOnlyList<LegionScoreboardPlayer> OrdinaryBoard(GameProcess game, CancellationToken token)
        {
            emptyReads++;
            return [];
        }
        check(observer.NextScoreboardPollMilliseconds == 0, "confirmed play can check the board immediately");
        await observer.CaptureFinalScoreboardAsync(OrdinaryBoard);
        check(observer.NextScoreboardPollMilliseconds == 2000, "the default scoreboard interval is two seconds");
        clock += 249;
        observer.ScoreboardPollMilliseconds = 250;
        await observer.CaptureFinalScoreboardAsync(OrdinaryBoard);
        check(
            emptyReads == 1 && observer.NextScoreboardPollMilliseconds == 1,
            "a shorter interval applies to the last read without polling early"
        );
        clock++;
        await observer.CaptureFinalScoreboardAsync(OrdinaryBoard);
        observer.ScoreboardPollMilliseconds = 5000;
        clock += 4999;
        await observer.CaptureFinalScoreboardAsync(OrdinaryBoard);
        check(
            emptyReads == 2 && observer.NextScoreboardPollMilliseconds == 1,
            "live interval changes support subsecond polls and a longer pause"
        );
        clock++;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stale = observer.CaptureFinalScoreboardAsync(
            (game, token) =>
            {
                started.SetResult();
                if (!token.WaitHandle.WaitOne(TimeSpan.FromSeconds(3)))
                    throw new TimeoutException("Board read survived exit");
                return Read(game, token);
            }
        );
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await observer.CaptureFinalScoreboardAsync(Read);
        check(calls == 0, "only one board read runs for the active game");
        transport.Event("ExitedGame", new { });
        check(
            await stale == null && observer.LastGame?.Scoreboard == null,
            "exiting cancels the in-flight read and discards late cells"
        );
        Load(Saved);
        transport.Screen("DISABLED_SCREEN");
        var partial = await observer.CaptureFinalScoreboardAsync(
            (game, token) =>
                [new("FixtureHost", "Draw", 1800, 2) { DepartureCellPending = true }, new("Fixture", "Draw", 1700, 9)]
        );
        check(
            partial?.Scoreboard?.Rows.Count == 2 && observer.NextScoreboardPollMilliseconds == 5000,
            "complete result and ELO rows are retained while an empty Left At cell settles"
        );
        clock += 5000;
        await observer.CaptureFinalScoreboardAsync((game, token) => [new("Fixture", "Draw", 1700, 9)]);
        check(
            observer.NextScoreboardPollMilliseconds == 5000,
            "a partial repeat cannot settle another player's missing departure"
        );
        clock += 5000;
        var captured = await observer.CaptureFinalScoreboardAsync(Read);
        check(
            captured?.Scoreboard?.Rows
                is [
                    { Result: "Draw", LeftAtSeconds: 134, DisplayedElo: 1800, ResultingElo: null },
                    { Result: "Draw", DisplayedElo: 1700, ResultingElo: null },
                ],
            "confirmed play binds each displayed outcome, departure and ELO to the original roster"
        );
        clock += 5000;
        int complete = calls;
        await observer.CaptureFinalScoreboardAsync(Read);
        transport.Event("ExitedGame", new { });
        check(
            calls == complete
                && observer.LastGame?.Scoreboard == captured?.Scoreboard
                && observer.NextScoreboardPollMilliseconds == null,
            "a complete scoreboard stops further reads and survives match exit without a replay"
        );
    }

    sealed class Transport(bool sendInitialList = true) : IMenuTransport
    {
        Action<ConnectionUpdate>? status;
        Action<SocketMessage>? message;
        public bool Started;
        public MenuTransportKind Kind => MenuTransportKind.DirectSocket;
        public string Label => "Fixture";

        public async Task RunAsync(
            GameProcess game,
            Action<ConnectionUpdate> status,
            Action<SocketMessage> message,
            CancellationToken token
        )
        {
            this.status = status;
            this.message = message;
            Connect();
            if (sendInitialList)
                List();
            Started = true;
            await Task.Delay(Timeout.Infinite, token);
        }

        void Connect() => status!(new(true, "fixture"));

        public void Reconnect()
        {
            status!(new(false, "fixture disconnected"));
            Connect();
        }

        public void Event(string type, object payload, DateTimeOffset? received = null) =>
            message!(
                new(received ?? DateTimeOffset.UtcNow, JsonSerializer.Serialize(new { messageType = type, payload }))
            );

        public void Screen(string screen, DateTimeOffset? received = null) =>
            Event("SetGlueScreen", new { screen }, received);

        public void List(int id = 7) =>
            Event(
                "GameList",
                new
                {
                    games = new[]
                    {
                        new
                        {
                            id,
                            name = Name,
                            mapFile = Listed,
                            mapProperties = new { playerHost = Host, mapName = Map },
                        },
                    },
                }
            );

        public void ListPair(bool sameName = false) =>
            Event(
                "GameList",
                new
                {
                    games = new[] { 7, 8 }.Select(id => new
                    {
                        id,
                        name = id == 7 || sameName ? Name : Name + " B",
                        mapFile = Listed,
                        mapProperties = new { playerHost = Host, mapName = Map },
                    }),
                }
            );

        static object Player(string name, int slot, bool self) =>
            new
            {
                name,
                slot,
                id = slot + 1,
                slotStatus = 2,
                slotType = 0,
                team = slot % 2,
                isSelf = self,
                isObserver = false,
                playerRegion = "eu",
                gatewayId = 20,
            };

        /// <summary>The first message of a lobby has the map but no players, as the game sends it.</summary>
        public void Setup(
            string path,
            bool players = false,
            bool extra = false,
            string lobby = Name,
            string host = Host,
            string mapName = Map,
            bool localHost = false,
            DateTimeOffset? received = null,
            string reportedHost = ""
        )
        {
            var people = new List<object>();
            if (players)
            {
                people.Add(Player(host, 0, localHost));
                people.Add(Player(Me, 1, !localHost));
                if (extra)
                    people.Add(Player("Third#9012", 2, false));
            }
            object mapData = new { mapName, mapPath = path };
            Event(
                "GameLobbySetup",
                new
                {
                    isHost = localHost,
                    lobbyName = lobby,
                    playerHost = reportedHost,
                    mapData,
                    teamData = new { filledPlayableSlots = people.Count, playableSlots = players ? 8 : 1 },
                    players = people,
                },
                received
            );
        }
    }
}
