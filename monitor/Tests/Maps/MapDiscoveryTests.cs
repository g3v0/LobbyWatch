using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class MapDiscoveryTests
{
    static partial void CheckPrivateCommands(string folder, Action<bool, string> check);

    public static async Task Run()
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok)
                throw new Exception(label);
            checks++;
            Console.WriteLine("PASS " + label);
        }
        var now = DateTimeOffset.UtcNow;
        const string root = @"C:\Fixture\Maps\Download",
            map = "Maps/Download/Legion(1).w3x",
            exact = root + @"\Legion(1).w3x",
            renamed = root + @"\anything.w3x";
        string sha1 = new('a', 40),
            sha256 = new('b', 64);
        var lobby = new MapActivity(
            MapActivityKind.Lobby,
            "lobby:1",
            map,
            "Legion",
            "Waiting for local map",
            "Lobby",
            true,
            false
        );
        var selected = lobby with { Kind = MapActivityKind.Highlight, Key = "listing:7:1", AdvertisedSha1 = sha1 };
        var listing = new GameListing(7, "Fixture lobby", "Legion", map, "host", 1, 8, 10, now, now, "session", 1);
        var proof = new NativeListingProof(7, "session", 1, "fixture", 0x1000, 0x2000, new(map, "host", sha1, ""), now);
        var association = new ListingAssociation(listing, AssociationStatus.ListingIdBound, sha1, "fixture", now)
        {
            NativeBinding = proof,
        };
        var view = new MenuActivityView(
            new(MenuPhase.Browser),
            new(new(listing, now), association, "fixture", true),
            true,
            1,
            1
        );
        Check(
            new MapActivityTracker().Update(view, new Settings { MapsFolder = root }, now).AdvertisedSha1 == sha1,
            "discovery accepts a fresh listing-ID-bound advertisement"
        );
        Check(
            new MapActivityTracker()
                .Update(
                    view with
                    {
                        Highlight = view.Highlight with { Association = association with { NativeBinding = null } },
                    },
                    new Settings { MapsFolder = root },
                    now
                )
                .AdvertisedSha1 == "",
            "heuristic host/path associations cannot enable filename-independent discovery"
        );
        Check(
            new MapActivityTracker().Update(view, new Settings { MapsFolder = root }, now.AddSeconds(16)).AdvertisedSha1
                == "",
            "expired selection and advertisement cannot authorize alias hashing"
        );
        var planner = new MapDiscovery();
        var installed = lobby with { MapFile = exact.Replace('\\', '/') };
        Check(
            planner.Plan(installed, root, [], [], [], now) is { Count: 1 } installedWork
                && installedWork[0].Candidate.Path == exact,
            "absolute joined-lobby map path discovers an installed file without a download event"
        );
        planner = new MapDiscovery();
        var initial = planner.Plan(lobby, root, [], [], [], now);
        Check(
            initial.Count == 1 && initial[0].Candidate.Path == exact,
            "lobby entry discovers its exact file without a handle or folder event"
        );
        Check(
            planner.Plan(lobby, root, [], [], [], now.AddSeconds(1)).Count == 0,
            "unchanged lobby avoids filesystem probes on every UI tick"
        );
        Check(
            planner.Plan(lobby, root, [], [], [], now.AddSeconds(5)).Count == 1,
            "bounded periodic probe recovers a missed create event"
        );
        Check(
            planner.Plan(lobby, root, [exact, exact], [], [], now.AddSeconds(6)) is { Count: 1 } burst
                && burst[0].Force,
            "download event burst forces one fresh hash even with matching metadata"
        );
        Check(
            planner.Plan(lobby, root, [renamed], [], [], now.AddSeconds(7)).Count == 0,
            "an unrelated download cannot bind to a lobby without a digest"
        );
        var candidates = planner.Plan(selected, root, [renamed], [], [sha256], now);
        var alias = candidates.Single(x => x.Candidate.Path == renamed).Candidate;
        var fingerprint = new FileFingerprint(renamed, sha256, 10, 100, "volume:file", sha1, 200);
        Check(alias.Matches(fingerprint), "matching advertised SHA-1 and pinned SHA-256 accept an arbitrary filename");
        Check(
            !alias.Matches(fingerprint with { Sha1 = new('c', 40) }),
            "a similarly named or concurrent download with different bytes is rejected"
        );
        Check(
            !alias.Matches(fingerprint with { Sha256 = new('c', 64) }),
            "SHA-1 equality cannot reuse a conflicting known SHA-256 identity"
        );
        var row = new MapRow
        {
            Path = renamed,
            ActivityKey = selected.Key,
            LocalDiscovery = true,
            Hash = sha256,
        };
        Check(
            !selected.Contains(row, root) && planner.CanVerify(row, selected, root),
            "unverified alias is eligible for work but cannot drive the current map display"
        );
        MapDiscovery.Bind(row, alias, fingerprint, "now");
        row.AcceptVerification(now);
        Check(
            selected.Contains(row, root) && row.Observation == "Local map file",
            "verified content binds the renamed file to the selected listing lifetime"
        );
        var restored = Json.Read<MapRow>(Json.Write(row));
        Check(
            !restored.LocalDiscovery
                && restored.ActivityKey == ""
                && restored.VerifiedActivityKey == ""
                && restored.BoundSha1 == ""
                && restored.BoundSha256 == "",
            "live discovery and content bindings never survive an application restart"
        );
        Check(
            !(selected with { Key = "listing:7:2" }).Contains(row, root),
            "reused listing IDs cannot inherit another lifetime's content binding"
        );
        Check(
            !(selected with { AdvertisedSha1 = new('c', 40) }).Contains(row, root),
            "changed advertised digest invalidates a prior alias binding"
        );
        Check(
            !lobby.Contains(row, root),
            "joining cannot promote an unrelated browsing alias without fresh lobby-file verification"
        );
        // Keep the data model mutable, but pin each acquisition to its old context.
        row.ActivityKey = "new-context";
        try
        {
            MapDiscovery.Bind(row, alias, fingerprint, "now");
            throw new Exception("Old result accepted");
        }
        catch (InvalidOperationException)
        {
            checks++;
            Console.WriteLine("PASS late acquisition cannot bind to a changed context");
        }
        row.ActivityKey = selected.Key;
        MapDiscovery.Bind(row, alias, fingerprint with { Sha1 = new('c', 40) }, "now");
        Check(
            row.ActivityKey == "" && row.Observation == "Previously observed",
            "rejected digest candidates remain history instead of current maps"
        );
        var exactCandidate = candidates.Single(x => x.Candidate.ExactPath).Candidate;
        var wrongExact = new MapRow
        {
            Path = exact,
            ActivityKey = selected.Key,
            LocalDiscovery = true,
            Hash = sha256,
        };
        MapDiscovery.Bind(wrongExact, exactCandidate, fingerprint with { Path = exact, Sha1 = new('c', 40) }, "now");
        Check(
            wrongExact.AdvertisementMismatch.Length == 0 && wrongExact.BoundSha1 == "",
            "a browser filename collision never marks the local file for review"
        );
        MapDiscovery.Bind(
            wrongExact,
            exactCandidate with
            {
                JoinedLobby = true,
            },
            fingerprint with
            {
                Path = exact,
                Sha1 = new('c', 40),
            },
            "now"
        );
        Check(
            wrongExact.AdvertisementMismatch.Length > 0 && wrongExact.BoundSha1 == "",
            "a joined lobby compares verified local bytes to the lobby digest"
        );
        // A lobby that never settled still names the host's file. A local file under that name is a namesake.
        var hostNamed = lobby with { Key = "lobby:host-named", HostNamed = true };
        Check(
            new MapDiscovery().Plan(hostNamed, root, [exact], [], [], now).Count == 0
                && new MapDiscovery().Plan(selected with { AdvertisedSha1 = "" }, root, [exact], [], [], now).Count
                    == 0,
            "with no advertised hash, a file that only has the host's file name is never checked as the lobby's map"
        );
        var namesake = new MapDiscovery()
            .Plan(hostNamed with { AdvertisedSha1 = sha1 }, root, [], [], [], now)
            .Single()
            .Candidate;
        Check(
            namesake.ExactPath
                && !namesake.JoinedLobby
                && namesake.Matches(fingerprint with { Path = exact })
                && !namesake.Matches(fingerprint with { Path = exact, Sha1 = new('c', 40) }),
            "under the host's file name a file is the lobby's map by its hash, and only by its hash"
        );
        var namesakeRow = new MapRow
        {
            Path = exact,
            ActivityKey = hostNamed.Key,
            LocalDiscovery = true,
            Hash = sha256,
        };
        MapDiscovery.Bind(namesakeRow, namesake, fingerprint with { Path = exact, Sha1 = new('c', 40) }, "now");
        Check(
            namesakeRow.AdvertisementMismatch.Length == 0 && namesakeRow.BoundSha1 == "",
            "a different file under the host's file name is not reported as a mismatch: the game never said it uses that file"
        );
        Check(
            !(exactCandidate with { Sha1 = "" }).Matches(fingerprint with { Path = exact })
                && (exactCandidate with { Sha1 = "", JoinedLobby = true }).Matches(fingerprint with { Path = exact }),
            "without a hash only the file the game named for a joined lobby stands for its map"
        );
        var noPrior = alias with { KnownSha256 = [] };
        Check(
            noPrior.Matches(fingerprint),
            "a previously unknown digest can acquire its first independently hashed local identity"
        );
        var playing = lobby with { Kind = MapActivityKind.Match, CanObserve = false, Paused = true };
        Check(
            planner.Plan(playing, root, [exact], [], [], now.AddHours(1)).Count == 0,
            "gameplay never schedules download discovery even after an hour"
        );
        var local = new MapRow
        {
            Path = exact,
            ActivityKey = lobby.Key,
            LocalDiscovery = true,
            Hash = sha256,
            Observation = "Local map file",
            Status = "Official release (Verified)",
        };
        local.VerifiedActivityKey = lobby.Key;
        local.AcceptVerification(now);
        playing.Reconcile(local, root, true);
        Check(
            local.Hash == sha256 && local.Observation == "Observation paused" && local.LastVerified?.Sha256 == sha256,
            "a handle-free verified local result is preserved through gameplay"
        );
        var newLobby = lobby with { Key = "lobby:2" };
        newLobby.Reconcile(local, root, true);
        Check(
            local.ActivityKey == "" && !local.LocalDiscovery,
            "a later lobby requires new file verification even for the same path"
        );
        local.LocalDiscovery = true;
        local.ActivityKey = newLobby.Key;
        local.BeginVerification("new_lobby");
        local.PauseObservation();
        var noResult = LocalActivityDisplay.Create(
            newLobby with
            {
                CanObserve = false,
                Paused = true,
                IdleText = "No local map result",
            },
            [local],
            root,
            _ => throw new Exception("Old history was promoted"),
            new()
        );
        Check(
            !noResult.Current && noResult.Body == "No local map result",
            "pausing before new-lobby verification cannot promote the previous lobby's saved result"
        );
        Check(
            planner
                .Plan(selected, root, [], [renamed], [sha256], now.AddMinutes(1))
                .Any(x => x.Candidate.Path == renamed),
            "known content locations are rediscovered without scanning directories"
        );
        string[] knownPaths = Enumerable
            .Range(0, MapDiscovery.MaximumCandidates)
            .Select(i => root + "\\known" + i + ".w3x")
            .ToArray();
        var fullPlan = new MapDiscovery().Plan(
            selected,
            root,
            [renamed, knownPaths[0].ToUpperInvariant(), exact.ToUpperInvariant()],
            knownPaths,
            [sha256],
            now
        );
        Check(
            fullPlan
                .Select(work => work.Candidate.Path)
                .SequenceEqual(knownPaths.Take(MapDiscovery.MaximumCandidates - 1).Prepend(exact)),
            "the exact path and then known content locations take priority when the candidate limit is reached"
        );
        Check(
            fullPlan[0].Force && fullPlan[1].Force && fullPlan.Skip(2).All(work => !work.Force),
            "a notification forces a hash even when the same path came from the listing or the known locations"
        );
        var createGame = lobby with { Kind = MapActivityKind.CreateGame, Key = "create:fixture", MapFile = exact };
        var chosen = new MapDiscovery().Plan(createGame, root, [renamed], [renamed], [], now).Single().Candidate;
        Check(
            chosen.Path == exact
                && chosen.ExactPath
                && chosen.SelectedFile
                && !chosen.JoinedLobby
                && chosen.Matches(fingerprint with { Path = exact }),
            "Create Game can verify its exact selected file without an advertised digest"
        );
        var many = Enumerable.Range(0, 5000).Select(i => root + "\\map" + i + ".w3x");
        planner.Plan(selected, root, many, many, [sha256], now.AddMinutes(2));
        Check(
            planner.Count <= MapDiscovery.MaximumCandidates,
            "candidate storage stays bounded during a large event burst"
        );
        var performance = new MapDiscovery();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        int requests = 0;
        for (int i = 0; i < 10000; i++)
            requests += performance.Plan(lobby, root, [], [], [], now.AddMilliseconds(i)).Count;
        stopwatch.Stop();
        Check(requests == 2, "ten thousand unchanged updates schedule only two five-second probes");
        Console.WriteLine(
            $"DISCOVERY_BENCH updates=10000 elapsed_ms={stopwatch.Elapsed.TotalMilliseconds:F1} file_io=0 requests={requests}"
        );
        foreach (
            string invalid in new[]
            {
                "../evil.w3x",
                "Maps/Download/../evil.w3x",
                "Maps/Download/a.w3x:evil",
                "Maps/Download/a. /x.w3x",
                "Maps/Download/a?/x.w3x",
                "Maps/Download//x.w3x",
                "Maps/Download/./x.w3x",
                "Maps/Download/a\n.w3x",
                "Maps/Download/CON.w3x",
                "Maps/Download/NUL/f.w3x",
                "Maps/Download/COM1.w3x",
            }
        )
            Check(
                LocalMapPaths.Resolve(invalid, root) == null,
                "unsafe map path rejected: " + invalid.Replace('\n', ' ')
            );
        Check(
            LocalMapPaths.Resolve(map, root) == exact && LocalMapPaths.Resolve(map, @"C:\Fixture\Maps") == exact,
            "Download and Maps roots resolve the same exact local map"
        );
        Check(
            LocalMapPaths.Resolve(exact, root) == exact
                && LocalMapPaths.Resolve(exact.Replace('\\', '/'), root) == exact
                && LocalMapPaths.Resolve(exact, @"C:\Fixture\Maps") == exact,
            "full lobby paths accept both Warcraft slash forms beneath the configured root"
        );
        Check(
            LocalMapPaths.Resolve(exact.ToLowerInvariant(), root) == exact.ToLowerInvariant(),
            "absolute lobby path containment follows Windows case-insensitive identity"
        );
        foreach (
            string invalid in new[]
            {
                @"C:\Fixture\Maps\Download-other\Legion(1).w3x",
                @"C:\Fixture\Maps\Legion(1).w3x",
                @"D:\Fixture\Maps\Download\Legion(1).w3x",
                @"C:Legion(1).w3x",
                @"\Fixture\Maps\Download\Legion(1).w3x",
                @"\\server\share\Legion(1).w3x",
                @"\\?\C:\Fixture\Maps\Download\Legion(1).w3x",
                @"\\.\C:\Fixture\Maps\Download\Legion(1).w3x",
                root + @"\sub\..\Legion(1).w3x",
                root + @"\Legion(1).w3x:other.w3x",
                root + @"\CON.w3x",
                root + "\\Legion\n(1).w3x",
                root + @"\sub.\Legion(1).w3x",
                root + @"\\Legion(1).w3x",
                exact + @"\",
                root + "\\" + new string('a', 2048) + ".w3x",
            }
        )
            Check(
                LocalMapPaths.Resolve(invalid, root) == null,
                "unsafe or out-of-root absolute map rejected: " + invalid.Replace('\n', ' ')
            );

        string scratch = Path.Combine(Path.GetTempPath(), "WC3Discovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            string a = Path.Combine(scratch, "original.w3x"),
                b = Path.Combine(scratch, "renamed(1).w3x");
            await File.WriteAllTextAsync(a, "Harmless discovery fixture");
            File.Copy(a, b);
            var first = await Fingerprints.Hash(a, requiredRoot: scratch);
            var second = await Fingerprints.Hash(b, requiredRoot: scratch);
            Check(
                first.Sha1 == second.Sha1 && first.Sha256 == second.Sha256 && first.Identity != second.Identity,
                "real renamed copies share content identity while retaining separate Windows file IDs"
            );
            using (var writer = new FileStream(b, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                try
                {
                    await Fingerprints.Hash(b, requiredRoot: scratch);
                    throw new Exception("Writer accepted");
                }
                catch (IOException)
                {
                    checks++;
                    Console.WriteLine("PASS active download writer prevents premature verification");
                }
            }
            var complete = await Fingerprints.Hash(b, requiredRoot: scratch);
            Check(complete.Sha256 == first.Sha256, "closed download becomes readable and verifiable on retry");
            string db = Path.Combine(scratch, "catalog.sqlite");
            using (var catalog = new Catalog(db))
            {
                var index = new MapDirectoryIndex(catalog, scratch);
                index.ValidateKnown(default);
                Check(
                    catalog.IndexedPaths().Count == 0,
                    "starting monitoring leaves previously unseen maps unread and unhashed"
                );
                string dotted = Directory.CreateDirectory(Path.Combine(scratch, "maps.1")).FullName;
                string movedFile = Path.Combine(dotted, "moving.w3x");
                File.Copy(a, movedFile);
                catalog.RecordFingerprint(await Fingerprints.Hash(movedFile, requiredRoot: scratch));
                using (var stop = new CancellationTokenSource())
                {
                    var watching = index.Run(stop.Token);
                    Directory.Move(dotted, dotted + ".old");
                    index.Changed(dotted);
                    for (int attempt = 0; attempt < 100 && catalog.Location(movedFile) != null; attempt++)
                        await Task.Delay(10);
                    stop.Cancel();
                    try
                    {
                        await watching;
                    }
                    catch (OperationCanceledException) { }
                    Check(
                        catalog.Location(movedFile) == null,
                        "a dotted directory rename invalidates its indexed children"
                    );
                }
                using (var frames = new StreamReader(new MemoryStream("123456789\n"u8.ToArray())))
                    Check(
                        await ProbeClient.ReadFrame(frames, 8) == null,
                        "helper rejects an oversized frame while reading"
                    );
                catalog.RecordFingerprint(first);
                catalog.RecordFingerprint(second);
                const string advertised = "Maps/Download/original.w3x";
                MapIdentityReport Find(string name, string sha) =>
                    MapIdentityReport.Resolve(catalog, scratch, name, sha);
                Check(
                    Find(advertised, first.Sha1) is { Collision: false, Renamed: false, Match.Path: var path }
                        && path == a,
                    "matching advertised filename preferred among identical copies"
                );
                Check(
                    Find("Maps/Download/absent.w3x", first.Sha1)
                        is { Match: not null, Renamed: true, Collision: false },
                    "renamed content available with absent filename"
                );
                string unknown = new('d', 40);
                Check(
                    Find(advertised, unknown) is { Collision: true, Match: null },
                    "same filename alone never supplies an Analyze target"
                );
                Check(
                    Find("Maps/Download/absent.w3x", unknown) is { Collision: false, Match: null },
                    "unknown hash with no local matches"
                );
                await File.WriteAllTextAsync(a, "Different content");
                index.ValidateKnown(default);
                Check(
                    catalog.Location(a) == null && catalog.Location(b) == second,
                    "changed files lose their old verification without an automatic rehash"
                );
                catalog.RecordFingerprint(await Fingerprints.Hash(a, requiredRoot: scratch));
                Check(
                    Find(advertised, first.Sha1) is { Collision: true, Renamed: true, Match.Path: var aliasPath }
                        && aliasPath == b,
                    "collision and differently named matching bytes are reported together"
                );
            }
            using (var catalog = new Catalog(db))
            {
                var warm = new MapDirectoryIndex(catalog, scratch);
                warm.ValidateKnown(default);
                Check(
                    catalog.Locations(first.Sha1).Single() == second,
                    "restart resolves a previously verified renamed file"
                );
                catalog.Import(new(1, [new(first.Sha256, "Fixture map", "", "fixture", "known_cheat")]));
                File.Delete(b);
                warm.ValidateKnown(default);
                Check(
                    catalog.Location(b) == null
                        && catalog.LookupSha1(first.Sha1).Contains(first.Sha256)
                        && catalog.Lookup(first.Sha256).Count == 1
                        && MapIdentityReport.Resolve(catalog, scratch, "Maps/Download/original.w3x", first.Sha1)
                            is { Collision: true, Match: null },
                    "deleted copy loses its local action while its catalog reputation survives"
                );
            }
            string sub = Path.Combine(scratch, "sub");
            Directory.CreateDirectory(sub);
            try
            {
                await Fingerprints.Hash(a, requiredRoot: sub);
                throw new Exception("Outside root accepted");
            }
            catch (IOException)
            {
                checks++;
                Console.WriteLine("PASS final handle path is checked against the configured root before hashing");
            }
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try
            {
                await Fingerprints.Hash(a, cancelled.Token, scratch);
                throw new Exception("Cancelled work accepted");
            }
            catch (OperationCanceledException)
            {
                checks++;
                Console.WriteLine("PASS paused/cancelled acquisition cannot publish a hash");
            }
            CheckPrivateCommands(scratch, Check);
        }
        finally
        {
            Directory.Delete(scratch, true);
        }
        Console.WriteLine($"{checks} map discovery checks passed.");
    }
}
