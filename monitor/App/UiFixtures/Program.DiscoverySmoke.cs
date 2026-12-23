using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    static void DiscoverySmoke(string destination)
    {
        string output = Path.GetFullPath(destination),
            scratch = Path.Combine(Path.GetDirectoryName(output)!, "discovery-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        using var form = new MainForm(true, Path.Combine(scratch, "state"), false);
        int activations = 0;
        bool everShown = false;
        form.Activated += (_, _) => activations++;
        form.VisibleChanged += (_, _) => everShown |= form.Visible;
        PreviewHandles(form);
        form.DiagnosticClearRows();
        var checks = new List<string>();
        form.BeginInvoke(async () =>
        {
            void Check(bool ok, string label)
            {
                if (!ok)
                    throw new Exception(label);
                checks.Add(label);
            }
            async Task Ready(string path, MainForm? scope = null)
            {
                scope ??= form;
                for (int i = 0; i < 180; i++)
                {
                    scope.DiagnosticDiscoveryTick();
                    await Task.Delay(60);
                    if (
                        !scope.DiagnosticWork.Hashing
                        && scope.DiagnosticWork.Pending == 0
                        && scope.DiagnosticHash(path)?.Length == 64
                    )
                        return;
                }
                throw new TimeoutException("Discovery did not settle: " + Json.Write(scope.DiagnosticSnapshot()));
            }
            try
            {
                await CheckLocalMaps(form, scratch, Check);
                string path = Path.Combine(scratch, "Legion(1).w3x");
                var lobby = new MapActivity(
                    MapActivityKind.Lobby,
                    "fixture-lobby:1",
                    "Maps/Download/Legion(1).w3x",
                    "Legion",
                    "Waiting for local map",
                    "Lobby",
                    true,
                    false
                );
                form.DiagnosticDiscoveryActivity(lobby, scratch);
                form.DiagnosticDiscoveryTick();
                await Task.Delay(650);
                Check(form.DiagnosticHash(path)?.Length != 64, "missing file cannot inherit a trusted result");
                using (var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    writer.Write("Harmless downloaded fixture bytes"u8);
                    writer.Flush();
                    await Task.Delay(600);
                    form.DiagnosticDiscoveryTick();
                    Check(
                        form.DiagnosticHash(path)?.Length != 64,
                        "active download is not accepted before its writer closes"
                    );
                }
                await Ready(path);
                var verified = form.DiagnosticDiscoveryRow(path)!;
                string hash = verified.Hash;
                Check(
                    verified.LocalDiscovery
                        && verified.ActivityKey == lobby.Key
                        && verified.Observation == "Local map file",
                    "new completed download becomes current without any game-handle observation"
                );
                var fp = await Fingerprints.Hash(path, requiredRoot: scratch);
                Check(hash == fp.Sha256, "displayed file result comes from the downloaded bytes");
                for (int tick = 0; tick < 4; tick++)
                {
                    form.DiagnosticDiscoveryHandle(new(path, 1, fp.Identity));
                    Check(
                        verified.Hash == hash
                            && !verified.VerificationPending
                            && !form.DiagnosticCurrentMapText.Contains("Recheck pending"),
                        "unchanged game-handle confirmation retains verification on tick " + tick
                    );
                    await Task.Delay(100);
                }
                long count = form.DiagnosticWork.HashStarts,
                    priorReuses = form.DiagnosticWork.HashReuses;
                await Task.Delay(5200);
                await Ready(path);
                Check(
                    form.DiagnosticWork.HashStarts == count
                        && form.DiagnosticWork.HashReuses == priorReuses
                        && form.DiagnosticWork.Pending == 0,
                    "periodic discovery does not requeue an already verified map"
                );
                form.DiagnosticDiscoveryHandle(new(path, 1, fp.Identity));
                Check(
                    verified.Hash == hash && !verified.VerificationPending && form.DiagnosticWork.Pending == 0,
                    "handle confirmation after periodic local verification does not restart the recheck cycle"
                );
                form.DiagnosticDiscoveryActivity(
                    lobby with
                    {
                        CanObserve = false,
                        Paused = true,
                        Cue = "Lobby · Starting…",
                    },
                    scratch
                );
                form.DiagnosticDiscoveryActivity(lobby, scratch);
                form.DiagnosticDiscoveryHandle(new(path, 1, fp.Identity));
                Check(
                    verified.Hash == hash && !verified.VerificationPending && form.DiagnosticWork.Pending == 0,
                    "countdown ending briefly before loading does not clear the verified file"
                );
                var playing = lobby with
                {
                    Kind = MapActivityKind.Match,
                    CanObserve = false,
                    Paused = true,
                    IdleText = "No local map result",
                    Cue = "Playing",
                };
                form.DiagnosticDiscoveryActivity(playing, scratch);
                for (int i = 0; i < 8; i++)
                {
                    form.DiagnosticDiscoveryTick(path);
                    await Task.Delay(50);
                }
                Check(
                    form.DiagnosticHash(path) == hash
                        && form.DiagnosticDiscoveryRow(path)!.Observation == "Observation paused"
                        && form.DiagnosticWork.HashStarts == count,
                    "gameplay preserves the verified result and starts no file work"
                );
                Check(
                    !form.DiagnosticCurrentMapText.Contains("Waiting for local map"),
                    "badge leaves the waiting state after local verification"
                );
                Check(
                    !form.DiagnosticCurrentMapText.Contains("Last check:")
                        && !form.DiagnosticCurrentMapText.Contains("recheck"),
                    "the verified match never becomes a historical or recheck label just because loading started"
                );
                var menus = new MapActivity(
                    MapActivityKind.None,
                    "",
                    "",
                    "Menus",
                    "No active map",
                    "Menus",
                    false,
                    false
                );
                form.DiagnosticDiscoveryActivity(menus, scratch);
                Check(
                    verified.ActivityKey == "" && form.DiagnosticCurrentMapText.Contains("No active map"),
                    "leaving gameplay retires current identity and retains history"
                );

                // GameList supplies a relative map path. GameLobbySetup can supply an absolute one.
                var tracker = new MapActivityTracker();
                var fixtureSettings = new Settings { MapsFolder = scratch };
                var now = DateTimeOffset.UtcNow;
                var listing = new GameListing(
                    7,
                    "Sample Lobby",
                    "Legion",
                    lobby.MapFile,
                    "FixtureHost",
                    1,
                    8,
                    10,
                    now,
                    now,
                    "fixture",
                    1
                );
                var browser = tracker.Update(
                    new(new(MenuPhase.Browser), new(new(listing, now), null, "fixture", true), true, 1, 1),
                    fixtureSettings,
                    now
                );
                form.DiagnosticDiscoveryActivity(browser, scratch);
                await Ready(path);
                var menu = new MenuState();
                void Event(string type, object payload) =>
                    menu.Apply(System.Text.Json.JsonSerializer.Serialize(new { messageType = type, payload }));
                // The observer settles a lobby when its players arrive; this fixture
                // drives the menu state alone, so it says when they have.
                MapActivity Activity(bool players = true) =>
                    tracker.Update(
                        new(
                            players ? menu.Snapshot with { LobbyPending = false } : menu.Snapshot,
                            new(null, null, "fixture", true),
                            true,
                            1,
                            1
                        ),
                        fixtureSettings,
                        DateTimeOffset.UtcNow
                    );
                Event(
                    "GameLobbySetup",
                    new { isHost = false, mapData = new { mapName = "Legion", mapPath = path.Replace('\\', '/') } }
                );
                var arriving = Activity(false);
                form.DiagnosticDiscoveryActivity(arriving, scratch);
                long beforePlayers = form.DiagnosticWork.HashStarts;
                for (int i = 0; i < 4; i++)
                {
                    form.DiagnosticDiscoveryTick();
                    await Task.Delay(50);
                }
                Check(
                    arriving.Key != browser.Key
                        && !arriving.CanObserve
                        && form.DiagnosticCurrentMapText.Contains(MapActivityTracker.WaitingForLobby)
                        && form.DiagnosticWork.HashStarts == beforePlayers
                        && !arriving.Contains(form.DiagnosticDiscoveryRow(path)!, scratch),
                    "a lobby whose players have not arrived starts no file check and shows no verdict for the path it names"
                );
                Check(
                    Activity().HostNamed && menu.Snapshot.GameReportedPath.Length == 0,
                    "a roster alone does not turn the host's initial filename into a local path observation"
                );
                Event(
                    "GameLobbySetup",
                    new { isHost = false, mapData = new { mapName = "Legion", mapPath = path.Replace('\\', '/') } }
                );
                var joined = Activity();
                Check(
                    !joined.HostNamed && menu.Snapshot.GameReportedPath == path.Replace('\\', '/'),
                    "the later setup confirms the local path even when its filename did not change"
                );
                form.DiagnosticDiscoveryActivity(joined, scratch);
                Check(
                    joined.Key != browser.Key && form.DiagnosticCurrentMapText.Contains("Waiting for local map"),
                    "joining with an absolute path starts fresh verification instead of inheriting browsing history"
                );
                long reuses = form.DiagnosticWork.HashReuses;
                await Ready(path);
                Check(
                    form.DiagnosticDiscoveryRow(path)!.VerifiedActivityKey == joined.Key
                        && joined.Contains(form.DiagnosticDiscoveryRow(path)!, scratch)
                        && form.DiagnosticWork.HashReuses > reuses,
                    "already installed map obtains a fresh lobby binding through file metadata verification without a download"
                );
                long starts = form.DiagnosticWork.HashStarts;
                foreach (string stage in new[] { "countdown", "LOADING_SCREEN", "DISABLED_SCREEN" })
                {
                    if (stage == "countdown")
                        Event("LobbyCountdown", new { details = new { countdownActive = true } });
                    else
                        Event("SetGlueScreen", new { screen = stage });
                    var current = Activity();
                    form.DiagnosticDiscoveryActivity(current, scratch);
                    form.DiagnosticDiscoveryTick();
                    await Task.Delay(60);
                    Check(
                        current.Key == joined.Key
                            && current.Paused
                            && !current.CanObserve
                            && form.DiagnosticCurrentMapText.Contains("Legion(1).w3x")
                            && !form.DiagnosticCurrentMapText.Contains("No local map result")
                            && form.DiagnosticWork.HashStarts == starts,
                        "absolute-path installed result survives " + stage + " without new file work"
                    );
                }
                form.DiagnosticDiscoveryActivity(menus, scratch);

                string renamed = Path.Combine(scratch, "unrelated-name.w3x");
                File.Copy(path, renamed);
                var selection = lobby with
                {
                    Kind = MapActivityKind.Highlight,
                    Key = "fixture-listing:3",
                    MapFile = "Maps/Download/missing-advertised-name.w3x",
                    AdvertisedSha1 = fp.Sha1,
                };
                // Use an existing exact file too, so the fixture has no permanent missing-file retry.
                selection = selection with { MapFile = lobby.MapFile };
                form.DiagnosticDiscoveryActivity(selection, scratch);
                form.DiagnosticDiscoveryTick(renamed);
                await Ready(renamed);
                Check(
                    selection.Contains(form.DiagnosticDiscoveryRow(renamed)!, scratch)
                        && form.DiagnosticHash(renamed) == hash,
                    "actual UI hash pipeline binds a filename-independent digest match"
                );
                await File.WriteAllTextAsync(renamed, "Different map bytes despite the same filename");
                await Task.Delay(600);
                await Ready(renamed);
                Check(
                    form.DiagnosticDiscoveryRow(renamed)!.ActivityKey == ""
                        && !selection.Contains(form.DiagnosticDiscoveryRow(renamed)!, scratch),
                    "changed alias bytes lose the listing binding after rehash"
                );
                form.DiagnosticDiscoveryActivity(lobby with { Key = "fixture-lobby:2" }, scratch);
                await Ready(path);
                Check(
                    form.DiagnosticDiscoveryRow(path)!.ActivityKey == "fixture-lobby:2",
                    "a new lobby obtains its own fresh file binding"
                );
                var rushed = lobby with { Key = "fixture-lobby:3" };
                form.DiagnosticDiscoveryActivity(rushed, scratch);
                form.DiagnosticDiscoveryTick();
                form.DiagnosticDiscoveryActivity(playing with { Key = rushed.Key }, scratch);
                await Task.Delay(500);
                Check(
                    form.DiagnosticCurrentMapText.Contains("No local map result"),
                    "starting before a new lobby is verified cannot promote a previous lobby's saved result"
                );
                using var snapshot = System.Text.Json.JsonDocument.Parse(Json.Write(form.DiagnosticSnapshot()));
                Check(
                    snapshot.RootElement.GetProperty("handle_snapshots").GetInt64() == 0
                        && snapshot.RootElement.GetProperty("discovery_attempted_bytes").GetInt64() == 0,
                    "workflow never queried Warcraft handles or memory"
                );
                Check(
                    snapshot.RootElement.GetProperty("error").ValueKind == System.Text.Json.JsonValueKind.Null,
                    "workflow completed without hidden errors"
                );
                // This async fixture waits several seconds. Other desktop windows
                // may change focus; detect this form's activation instead.
                Check(
                    !everShown
                        && !form.Visible
                        && !form.ContainsFocus
                        && activations == 0
                        && GetForegroundWindow() != form.Handle,
                    "hidden integration test never appeared or took foreground focus"
                );

                string joinState = Path.Combine(scratch, "join-state");
                var fixture = WriteIdentityFixture(joinState);
                var officialFile = await Fingerprints.Hash(fixture.OfficialPath, requiredRoot: fixture.Maps);
                var namesake = await Fingerprints.Hash(fixture.SavedPath, requiredRoot: fixture.Maps);
                using (var seeded = new Catalog(Path.Combine(joinState, "catalog.sqlite")))
                {
                    seeded.RecordFingerprint(officialFile);
                    seeded.RecordFingerprint(namesake);
                }
                string sourcesPath = Path.Combine(joinState, "official-sources.json");
                var publisher = Json.Read<OfficialSnapshot>(File.ReadAllText(sourcesPath));
                File.WriteAllText(
                    sourcesPath,
                    Json.Write(
                        publisher with
                        {
                            Releases = [publisher.Releases.Single() with { Sha256 = officialFile.Sha256 }],
                        }
                    )
                );
                using var joining = new MainForm(true, joinState, false);
                PreviewHandles(joining);
                var highlighted = joining.DiagnosticMonitoringView(fixture.Highlighted(officialFile.Sha1));
                Check(
                    highlighted.Card.Contains("Older release (Verified)"),
                    "the highlighted lobby is identified by the official file's hash"
                );
                var reported = fixture.Joined(officialFile.Sha1);
                var noHash = reported with
                {
                    Menu = reported.Menu with { LobbySha1 = "", JoinedListing = null },
                    Highlight = new(null, null, "fixture", true),
                };
                var pendingJoin = joining.DiagnosticMonitoringView(
                    noHash with
                    {
                        Menu = noHash.Menu with { LobbyPending = true },
                    }
                );
                Check(
                    pendingJoin.Card.Contains(MapActivityTracker.WaitingForLobby)
                        && joining.DiagnosticWork.HashStarts == 0,
                    "the pending lobby has no verdict or file check"
                );
                var unverified = joining.DiagnosticMonitoringView(noHash);
                Check(
                    unverified.Badge == "Map hash unavailable" && !unverified.Card.Contains(MapFlagText.HashFailure),
                    "a same-name file indexed before this join cannot supply a verdict while the host hash is missing"
                );
                await Ready(namesake.Path, joining);
                var withoutHash = joining.DiagnosticMonitoringView(noHash);
                var flags = (WardFlags)joining.Controls.Find("CurrentMapFlags", true).Single();
                var checkedNamesake = joining.DiagnosticDiscoveryRow(namesake.Path)!;
                Check(
                    flags.Flags == MapFlags.OfficialNameDifferentHash
                        && withoutHash.Badge == CompactMapStatus.SuspiciousCaption
                        && withoutHash.Card.Contains(MapFlagText.HashFailure)
                        && !withoutHash.Card.Contains("(Verified)")
                        && !joining.FileMatchesLobby("", checkedNamesake)
                        && !joining.FileMatchesLobby(officialFile.Sha1, checkedNamesake),
                    "the freshly checked file at Warcraft’s settled path differs from the listed official bytes: "
                        + withoutHash.Card
                );

                joining.DiagnosticMonitoringView(reported);
                await Ready(namesake.Path, joining);
                joining.DiagnosticDiscoveryHandle(new(namesake.Path, 1, namesake.Identity));
                var wrong = joining.DiagnosticMonitoringView(reported);
                Check(
                    flags.Flags.HasFlag(MapFlags.NotTheAdvertisedFile)
                        && wrong.Badge.Length == 0
                        && wrong.Card.Contains("Wrong file in use")
                        && !wrong.Card.Contains("(Verified)"),
                    "a freshly checked wrong file replaces the official headline until the file changes"
                );
                var actual = reported with
                {
                    Menu = reported.Menu with { MapFile = officialFile.Path.Replace('\\', '/') },
                };
                joining.DiagnosticMonitoringView(actual);
                await Ready(officialFile.Path, joining);
                Check(
                    joining.FileMatchesLobby(officialFile.Sha1, joining.DiagnosticDiscoveryRow(officialFile.Path)!),
                    "the checked official file qualifies for the correct lobby's alert"
                );
                var loaded = joining.DiagnosticMonitoringView(
                    actual with
                    {
                        Menu = actual.Menu with { Phase = MenuPhase.Loading },
                    }
                );
                Check(
                    flags.Flags == MapFlags.None
                        && !loaded.Card.Contains("Checks paused")
                        && loaded.Card.Contains("Older release (Verified)")
                        && joining.CurrentEvidencePage().OfType<EvidenceField>().Any(f => f.Label == "File checks")
                        && loaded.Badge == "Older release (Verified)",
                    "loading the verified beta clears the wrong-file warning and keeps only its release age"
                );
                File.WriteAllText(
                    output,
                    Json.Write(
                        new
                        {
                            passed = true,
                            checks,
                            game_access = false,
                            window_shown = false,
                            snapshot = form.DiagnosticSnapshot(),
                        }
                    )
                );
            }
            catch (Exception e)
            {
                Environment.ExitCode = 1;
                File.WriteAllText(
                    output,
                    Json.Write(
                        new
                        {
                            passed = false,
                            checks,
                            error = e.ToString(),
                            snapshot = form.DiagnosticSnapshot(),
                        }
                    )
                );
            }
            finally
            {
                Application.ExitThread();
            }
        });
        Application.Run(new ApplicationContext());
    }
}
