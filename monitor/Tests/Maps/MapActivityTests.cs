using LobbyWatch;
using Wc3.SimpleApi;

internal static class MapActivityTests
{
    public static void Run()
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
        const string root = @"C:\User\Warcraft III\Maps\Download",
            relative = "Maps/Download/Legion.w3x",
            path = root + @"\Legion.w3x",
            turtle = root + @"\Turtle Rock.w3x";
        var settings = new Settings { MapsFolder = root };
        var listing = new GameListing(7, "Legion lobby", "Legion", relative, "host", 1, 8, 10, now, now, "session", 1);
        var selected = new SelectedListing(listing, now);
        MenuActivityView View(
            MenuPhase phase,
            SelectedListing? selection = null,
            string map = "",
            bool connected = true,
            long process = 1,
            long connection = 1,
            bool countdown = false
        ) =>
            new(
                new(phase, MapFile: map, MapName: map.Length > 0 ? "Legion" : "", Countdown: countdown),
                new(selection, null, "fixture", true),
                connected,
                process,
                connection
            );
        var tracker = new MapActivityTracker();
        MapActivity Activity(MenuActivityView view) => tracker.Update(view, settings, now);
        string hash = new('a', 64);
        EvidencePresentation Resolve(MapRow row) =>
            PresentationPolicy.ForLocal(
                new(
                    row.DetailsHash,
                    MapReputationKind.OfficialRelease,
                    "Official",
                    "fixture",
                    null,
                    null,
                    null,
                    null,
                    []
                ),
                row.DetailsHash,
                settings.Presentation
            );
        SelectedLobbyDisplay Display(MapActivity state, params MapRow[] rows) =>
            LocalActivityDisplay.Create(state, rows, root, Resolve, settings.Presentation);
        MapRow Observed(string file, string key) =>
            new()
            {
                Path = file,
                ActivityKey = key,
                Observation = "Held open by Warcraft III",
                Hash = hash,
                Identity = "file",
                Status = "Official release (Verified)",
            };

        var browsing = Activity(View(MenuPhase.Browser, selected));
        Check(
            browsing.CanObserve && browsing.Accepts(path, root),
            "fresh selection permits only the corresponding observed local file"
        );
        Check(!browsing.Accepts(turtle, root), "background Turtle Rock handle cannot become the selected map");
        var idle = Activity(View(MenuPhase.Menus, connected: false));
        Check(
            idle.HistoryIsIdle([new MapRow { Path = path }]) && !browsing.HistoryIsIdle([]),
            "only a quiet menu state can skip rebuilding local history"
        );
        Check(
            !idle.HistoryIsIdle([Observed(path, browsing.Key)])
                && !idle.HistoryIsIdle([new MapRow { Observation = MapFileObservation.HeldOpen }])
                && !idle.HistoryIsIdle([new MapRow { VerificationState = MapVerificationState.Checking }]),
            "ending a game or pausing outstanding file work still refreshes history"
        );
        var good = Observed(path, browsing.Key);
        var background = Observed(turtle, browsing.Key);
        Check(
            Display(browsing, background).Body == "Waiting for local map",
            "a lone unrelated handle cannot drive a local status card"
        );
        Check(
            Display(browsing, good, background).Title == "Legion.w3x",
            "unrelated handles cannot override a matched local result"
        );
        Check(
            MapActivity.MapPathMatches(
                @"\\?\C:\User\Warcraft III\Maps\Download\Legion.w3x",
                @"Maps\Download\Legion.w3x",
                root
            ),
            "normal Windows handle prefix and separators normalize for a complete path match"
        );
        Check(
            !MapActivity.MapPathMatches(root + @"\other\Legion.w3x", relative, root),
            "same filename in another subdirectory is not a match"
        );
        Check(
            !MapActivity.MapPathMatches(root + @"-other\Legion.w3x", relative, root),
            "a sibling root cannot inherit map context"
        );
        Check(
            !MapActivity.MapPathMatches(path, "Maps/Download/../Legion.w3x", root),
            "traversal paths cannot bind a handle"
        );
        Check(
            !MapActivity.MapPathMatches(path, "Legion.w3x", root),
            "basename-only lobby metadata cannot select a file"
        );
        Check(
            MapActivity.MapPathMatches(@"C:\Archive\Legion.w3x", relative, @"C:\Archive"),
            "an explicitly configured downloads directory maps the full Download-relative path"
        );
        Check(
            MapActivity.MapPathMatches(path, relative, @"C:\User\Warcraft III\Maps"),
            "a configured Maps root preserves the Download path component"
        );
        Check(
            MapActivity.MapPathMatches(
                root + @"\version\Legion.w3x",
                "Maps/Download/version/Legion.w3x",
                root + @"\version"
            ),
            "configured subfolders retain their full map-relative identity"
        );

        var removed = Activity(View(MenuPhase.Browser));
        Check(
            !removed.CanObserve
                && !removed.Accepts(turtle, root)
                && Display(removed, good, background).Body == "No active selection",
            "removed listing plus lingering handles gives a neutral state without checks"
        );
        good.RememberVerifiedResult(now);
        Check(
            removed.Reconcile(good, root, true)
                && good.Observation == "Previously observed"
                && good.ActivityKey == ""
                && good.Hash == hash
                && good.LastVerified?.Sha256 == hash,
            "ending selection retires activity while preserving verified history"
        );
        Check(
            good.DetailsHeader().Contains("Last verified SHA-256") && good.DetailsHeader().Contains("Saved result"),
            "local history details cannot masquerade as a current selection"
        );
        Check(
            !Json.Write(Observed(path, browsing.Key)).Contains("activity_key"),
            "current activity bindings never survive serialization or an app restart"
        );
        var pending = Observed(path, browsing.Key);
        pending.BeginVerification("fixture");
        removed.Reconcile(pending, root, true);
        pending.InterruptVerification(true);
        Check(
            pending.VerificationState == MapVerificationState.AwaitingObservation,
            "late cancelled work cannot reactivate a retired file"
        );
        var scheduler = new MapHashScheduler();
        scheduler.Request(path, "selected");
        scheduler.TryStart(now, out var work);
        var oldWorkRow = Observed(path, browsing.Key);
        if (removed.Reconcile(oldWorkRow, root, true))
            scheduler.Forget(path, "map_context_ended");
        Check(
            !scheduler.Complete(work!, MapHashOutcome.Success, now).AcceptResult
                && scheduler.Snapshot.PendingPaths == 0,
            "a hash finishing after selection removal cannot publish or requeue its result"
        );
        var changed = Activity(View(MenuPhase.Browser, new(listing with { Id = 8 }, now)));
        Check(
            changed.Key != browsing.Key && !changed.Contains(Observed(path, browsing.Key), root),
            "a different lobby sharing the same path needs a new observation"
        );
        var stale = tracker.Update(View(MenuPhase.Browser, selected), settings, now.AddSeconds(3));
        Check(
            !stale.CanObserve && stale.Kind == MapActivityKind.None,
            "expired selection cannot keep handle polling active"
        );
        var disconnected = Activity(View(MenuPhase.Browser, selected, connected: false));
        Check(
            !disconnected.CanObserve && !disconnected.Contains(good, root),
            "disconnect clears browsing activity instead of pausing arbitrary files"
        );
        var menus = Activity(View(MenuPhase.Menus));
        Check(
            Display(menus, background).Body == "No active map" && !menus.CanObserve,
            "multiplayer menus and chat show no active map even with held handles"
        );

        var lobby = Activity(View(MenuPhase.Lobby, map: relative));
        var playingRow = Observed(path, lobby.Key);
        Check(
            lobby.CanObserve && lobby.Accepts(path, root) && !lobby.Accepts(turtle, root),
            "lobby map metadata filters background handles independently of highlight"
        );
        var countdown = Activity(View(MenuPhase.Lobby, map: relative, countdown: true));
        Check(
            countdown.Key == lobby.Key && !countdown.CanObserve && countdown.Paused,
            "countdown preserves the same lobby while stopping checks"
        );
        var loading = Activity(View(MenuPhase.Loading, map: relative));
        Check(
            !loading.Reconcile(playingRow, root, true)
                && playingRow.Observation == "Observation paused"
                && playingRow.Hash == hash,
            "only the matched lobby result survives the loading pause"
        );
        var playing = Activity(View(MenuPhase.Playing, map: relative, connected: false, connection: 2));
        var card = Display(playing, playingRow, background);
        Check(
            card.Title == "Legion.w3x"
                && card.Body == "Official release (Verified)"
                && card.Activity == "Checks paused"
                && !playing.CanObserve,
            "gameplay and socket reconnect retain the correct result without fresh handle reads"
        );
        playingRow.BeginVerification("watcher_map_change", true);
        playingRow.SetVerificationAvailability(false);
        var changedDuringGame = Display(playing, playingRow);
        Check(
            changedDuringGame.Body == "Last check: Official release"
                && changedDuringGame.Activity == "Checks paused"
                && changedDuringGame.Details.Contains("A change was reported for this map file"),
            "genuine changed-file state explains both what needs rechecking and when it can run"
        );
        var results = Activity(View(MenuPhase.Results, map: relative));
        Check(
            Display(results, playingRow).Body == "Game finished" && results.Reconcile(playingRow, root, true),
            "game end clears the current card and retains history only"
        );
        var nextLobby = Activity(View(MenuPhase.Lobby, map: relative));
        Check(
            nextLobby.Key != lobby.Key && !nextLobby.Contains(playingRow, root),
            "a new session on the same map cannot revive an old current binding"
        );
        var otherMap = Activity(View(MenuPhase.Lobby, map: "Maps/Download/Other.w3x"));
        Check(
            otherMap.Key != nextLobby.Key && !otherMap.Accepts(path, root),
            "changing lobby maps rejects the old local file immediately"
        );
        var restarted = Activity(View(MenuPhase.Playing, map: relative, process: 2));
        Check(
            !restarted.Contains(Observed(path, nextLobby.Key), root)
                && Display(restarted, playingRow).Body == "Map not verified before game",
            "process replacement cannot inherit the previous match result"
        );
        var noLobby = new MapActivityTracker().Update(View(MenuPhase.Playing, map: relative), settings, now);
        Check(
            !noLobby.Contains(Observed(path, browsing.Key), root),
            "loading or gameplay without a confirmed lobby cannot promote a browsing preview"
        );

        // A duplicate-style name is neither proof of identical bytes nor an 8.3
        // alias. Reproduce the reported browse/lobby/game transition without
        // opening Warcraft, a map file, or the user's saved catalog.
        const string duplicateMap = "Maps/Download/Legion_TD_11.5-beta_Team_OZE(1).w3x";
        const string originalPath = root + @"\Legion_TD_11.5-beta_Team_OZE.w3x";
        var duplicateTracker = new MapActivityTracker();
        MapActivity Duplicate(MenuPhase phase, bool countdown = false) =>
            duplicateTracker.Update(View(phase, map: duplicateMap, countdown: countdown), settings, now);
        var duplicateLobby = Duplicate(MenuPhase.Lobby);
        var savedOriginal = Observed(originalPath, browsing.Key);
        savedOriginal.RememberVerifiedResult(now);
        Check(
            !duplicateLobby.Accepts(originalPath, root)
                && duplicateLobby.Reconcile(savedOriginal, root, true)
                && savedOriginal.Observation == "Previously observed"
                && savedOriginal.LastVerified?.Sha256 == hash,
            "duplicate-suffixed lobby preserves unsuffixed verified history without promoting it to the current map"
        );
        Check(
            Display(duplicateLobby, savedOriginal).Body == "Waiting for local map" && duplicateLobby.CanObserve,
            "unmatched duplicate filename waits only while lobby observation is active"
        );
        var duplicateCountdown = Duplicate(MenuPhase.Lobby, true);
        Check(
            Display(duplicateCountdown, savedOriginal).Body == "No local map result" && !duplicateCountdown.CanObserve,
            "countdown without a matched file does not promise a pending local check"
        );
        var cancelledCountdown = Duplicate(MenuPhase.Lobby);
        Check(
            Display(cancelledCountdown, savedOriginal).Body == "Waiting for local map"
                && cancelledCountdown.CanObserve
                && cancelledCountdown.Key == duplicateLobby.Key,
            "cancelled countdown resumes waiting in the same lobby"
        );
        foreach (var phase in new[] { MenuPhase.Loading, MenuPhase.Playing })
        {
            var duplicateMatch = Duplicate(phase);
            var duplicateCard = Display(duplicateMatch, savedOriginal);
            Check(
                duplicateCard.Body == "No local map result"
                    && !duplicateCard.Current
                    && duplicateCard.Activity == "Checks paused"
                    && duplicateCard.Details.Contains(duplicateMap)
                    && duplicateMatch.Paused
                    && !duplicateMatch.CanObserve,
                phase + " with an unmatched duplicate filename shows a missing result instead of waiting"
            );
        }
        var exactDuplicate = Observed(root + @"\Legion_TD_11.5-beta_Team_OZE(1).w3x", duplicateLobby.Key);
        var duplicatePlaying = Duplicate(MenuPhase.Playing);
        duplicatePlaying.Reconcile(exactDuplicate, root, true);
        Check(
            Display(duplicatePlaying, exactDuplicate, savedOriginal).Body == "Official release (Verified)",
            "a genuinely matched duplicate-suffixed local result still survives the gameplay pause"
        );

        // A lobby as the game first reports it: no players yet, and the map
        // named by the host's file name. A file of that name is already on disk, but
        // the lobby's map is another one, saved moments later as "~1".
        const string savedAs = "Maps/Download/Legion~1.w3x";
        string advertised = new('b', 40);
        MenuActivityView Settling(string map, bool pending, string sha = "", long stay = 5) =>
            new(
                new(MenuPhase.Lobby, MapFile: map, MapName: "Legion")
                {
                    LobbyName = "Legion lobby",
                    LobbyStay = stay,
                    LobbyPending = pending,
                    LobbySha1 = sha,
                },
                new(null, null, "fixture", true),
                true,
                1,
                1
            );
        var settling = new MapActivityTracker();
        var waiting = settling.Update(Settling(relative, true), settings, now);
        Check(
            !waiting.CanObserve
                && !waiting.Accepts(path, root)
                && Display(waiting, Observed(path, waiting.Key)).Body == MapActivityTracker.WaitingForLobby,
            "a lobby that has not settled gives no verdict on a local file that only shares the reported name"
        );
        Check(
            settling.Update(Settling(relative, true), settings, now.AddSeconds(3)).Key == waiting.Key,
            "waiting for the lobby to settle is one unchanged state"
        );
        var settledLobby = settling.Update(Settling(savedAs, false, advertised), settings, now.AddSeconds(3));
        Check(
            settledLobby.CanObserve
                && settledLobby.Accepts(root + @"\Legion~1.w3x", root)
                && !settledLobby.Accepts(path, root)
                && settledLobby.AdvertisedSha1 == advertised,
            "the settled lobby checks the file the game settled on, against the advertised hash"
        );
        Check(
            settling.Update(Settling(savedAs, false, advertised), settings, now.AddSeconds(9)).Key == settledLobby.Key,
            "a settled lobby keeps one file check"
        );
        var verifiedCopy = Observed(root + @"\Legion~1.w3x", settledLobby.Key);
        var identicalNextStay = Settling(savedAs, false, advertised, stay: 6);
        var nextCheck = settling.Update(identicalNextStay, settings, now.AddSeconds(10));
        Check(
            nextCheck.Key != settledLobby.Key && !nextCheck.Contains(verifiedCopy, root),
            "a different stay with the same name, path and advertised hash cannot reuse the previous file check when the browser frame was missed"
        );
        var unsampled = new MapActivityTracker();
        var sampled = unsampled.Update(Settling(savedAs, false, advertised), settings, now);
        var sampledFile = Observed(verifiedCopy.Path, sampled.Key);
        var nextLoading = unsampled.Update(
            identicalNextStay with
            {
                Menu = identicalNextStay.Menu with { Phase = MenuPhase.Loading },
            },
            settings,
            now.AddSeconds(10)
        );
        Check(
            nextLoading.Paused && !nextLoading.Contains(sampledFile, root),
            "loading an unsampled stay cannot inherit another lobby's file check"
        );
        var hashCorrection = new MapActivityTracker();
        var oldHash = hashCorrection.Update(Settling(savedAs, false, advertised), settings, now);
        var oldHashFile = Observed(verifiedCopy.Path, oldHash.Key);
        var corrected = Settling(savedAs, false, new string('c', 40));
        var correctedLoading = hashCorrection.Update(
            corrected with
            {
                Menu = corrected.Menu with { Phase = MenuPhase.Loading },
            },
            settings,
            now.AddSeconds(11)
        );
        Check(
            correctedLoading.Paused && !correctedLoading.Contains(oldHashFile, root),
            "loading after an authoritative hash change cannot keep the old file check"
        );
        var unsettled = new MapActivityTracker();
        unsettled.Update(Settling(relative, true), settings, now);
        Check(
            !unsettled.Update(Settling(relative, true), settings, now + MenuSnapshot.SettleLimit).CanObserve,
            "a lobby is given the full limit to settle"
        );
        var expired = unsettled.Update(
            Settling(relative, true),
            settings,
            now + MenuSnapshot.SettleLimit + TimeSpan.FromSeconds(1)
        );
        Check(
            expired.CanObserve && expired.Accepts(path, root),
            "a lobby whose players never arrive is checked by its reported path after the limit"
        );
        var again = unsettled.Update(
            Settling(relative, true, stay: 6),
            settings,
            now + MenuSnapshot.SettleLimit + TimeSpan.FromSeconds(2)
        );
        Check(!again.CanObserve && again.Key != expired.Key, "the next lobby starts its own wait");

        settings.Observation.FollowHighlightedLobby = false;
        Check(
            !Activity(View(MenuPhase.Browser, selected)).CanObserve,
            "disabling highlight following does not restore guessing from handles"
        );
        Check(
            Activity(View(MenuPhase.Lobby, map: relative)).CanObserve,
            "lobby matching remains available when highlight following is disabled"
        );
        settings.Observation.OpenMapDetectionEnabled = false;
        var off = Activity(View(MenuPhase.Lobby, map: relative));
        Check(
            !off.CanObserve && off.Reconcile(Observed(path, off.Key), root, false),
            "disabling open-map detection retires its current local result"
        );
        settings.MenuDetectionEnabled = false;
        settings.Observation.OpenMapDetectionEnabled = true;
        var files = Activity(View(MenuPhase.Unknown));
        Check(
            files.CanObserve
                && files.Accepts(turtle, root)
                && Display(files, Observed(turtle, files.Key)).Activity == "",
            "explicit file-only mode labels observations without claiming selection"
        );
        settings.MonitoringEnabled = false;
        Check(
            Display(Activity(View(MenuPhase.Lobby, map: relative)), playingRow).Body == "Monitoring paused",
            "manual monitoring pause is a neutral state"
        );
        Console.WriteLine($"{checks} map activity checks passed.");
    }
}
