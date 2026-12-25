using System.Diagnostics;
using System.Text.Json;
using LobbyWatch;
using Wc3.SimpleApi;

internal static class SelectionIntegrationTests
{
    static async Task Until(Func<bool> predicate)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate())
        {
            if (watch.ElapsedMilliseconds > 6000)
                throw new TimeoutException("Selection fixture timed out");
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
        var transport = new Transport();
        var reader = new Reader();
        int created = 0,
            selectedEvents = 0,
            clearedEvents = 0,
            pollDelay = 0;
        await using (
            var observer = new MenuObserver(
                (p, t, e, n) => new(p, t, e, "fixture"),
                transport,
                _ => new Identity(),
                TimeSpan.FromMilliseconds(20),
                createSelectionReader: _ =>
                {
                    Interlocked.Increment(ref created);
                    return reader;
                },
                waitForSelectionPoll: (ms, token) =>
                {
                    Volatile.Write(ref pollDelay, ms);
                    return Task.Delay(ms, token);
                }
            )
        )
        {
            observer.LobbyObserved += (view, _) =>
            {
                if (view.Menu.Phase != MenuPhase.Browser)
                    return;
                if (view.Highlight.Selection != null)
                    Interlocked.Increment(ref selectedEvents);
                else
                    Interlocked.Increment(ref clearedEvents);
            };
            observer.Observe(1, 1, "fixture.exe", "fixture");
            await Until(() => transport.Started);
            await Task.Delay(100);
            Check(created == 0, "disabled selection creates no reader");
            int proven = 0;
            observer.ListingsObserved += (rows, now) =>
            {
                if (rows.Any(row => row.HasFreshNativeBinding(now)))
                    Interlocked.Increment(ref proven);
            };
            observer.IdentityEnabled = true;
            await Until(() => Volatile.Read(ref proven) > 0);
            Check(
                created == 0 && observer.Selected == null,
                "full listing evidence arrives even without a selection or overlay"
            );
            observer.FollowSelectionEnabled = true;
            await Until(() => observer.SelectedAdvertisement != null);
            var selected = observer.Selected!;
            var advert = observer.SelectedAdvertisement!;
            Check(
                selected.Listing.Id == 7 && advert.NativeBindingVerified,
                "fresh selection joins a native ID-bound advertisement"
            );
            await Until(() => Volatile.Read(ref pollDelay) == 500);
            int onSelection = Volatile.Read(ref selectedEvents);
            observer.HighlightPollMilliseconds = int.MinValue;
            await Until(() => Volatile.Read(ref pollDelay) == 250);
            Check(
                onSelection > 0 && Volatile.Read(ref selectedEvents) == onSelection && created == 1,
                "saving a faster highlight interval takes effect on the running reader without publishing repeat samples"
            );
            observer.HighlightPollMilliseconds = int.MaxValue;
            await Until(() => Volatile.Read(ref pollDelay) == 1500);
            Check(
                observer.HighlightPollMilliseconds == 1500,
                "the slowest highlight interval leaves time before selection evidence expires"
            );
            observer.HighlightPollMilliseconds = 250;
            selected = observer.Selected!;
            advert = observer.SelectedAdvertisement!;
            int lookups = 0;
            var display = SelectedLobbyDisplay.Create(
                selected,
                advert,
                h =>
                {
                    lookups++;
                    return new(h, []);
                },
                new(),
                "",
                DateTimeOffset.UtcNow
            );
            Check(
                display.Current
                    && display.Details.Contains(advert.Sha1!)
                    && lookups == 1
                    && display.Activity == "Not on this PC yet"
                    && display.HostName == selected.Listing.Host
                    && display.Body == "Unknown map",
                "selected lobby shows advertised hash without a local file and labels its scope"
            );
            var heuristic = advert with { Status = AssociationStatus.Candidate, NativeBinding = null };
            var unknown = SelectedLobbyDisplay.Create(
                selected,
                heuristic,
                _ => throw new Exception("Must not look up heuristic"),
                new(),
                "",
                DateTimeOffset.UtcNow
            );
            Check(
                !unknown.Details.Contains(advert.Sha1!) && unknown.Body == "Map hash unavailable",
                "selected lobby never promotes a heuristic digest"
            );
            var wrong = SelectedLobbyDisplay.Create(
                selected,
                advert with
                {
                    Listing = advert.Listing with { Generation = 999 },
                },
                _ => throw new Exception("Mixed generations"),
                new(),
                "",
                DateTimeOffset.UtcNow
            );
            Check(wrong.Details.Contains("unavailable"), "display rejects independently captured mixed generations");
            int beforeMissing = Volatile.Read(ref clearedEvents);
            reader.ReturnMissing = true;
            await Until(() => observer.Selected == null);
            Check(observer.SelectedAdvertisement == null, "failed selection read clears current advertised result");
            Check(
                Volatile.Read(ref clearedEvents) > beforeMissing,
                "a cleared selection notifies the display before its refresh tick"
            );
            reader.ReturnMissing = false;
            await Until(() => observer.Selected != null);
            transport.List(false);
            Check(
                observer.Selected == null && observer.SelectedAdvertisement == null,
                "list removal clears selection synchronously"
            );
            transport.List();
            await Until(() => observer.Selected != null);
            Check(
                observer.Selected!.Listing.Generation > selected.Listing.Generation,
                "reappearing ID gets a new listing generation"
            );
            string previousConnection = observer.Selected.Listing.ConnectionId;
            transport.Connection(false);
            Check(observer.Selected == null, "disconnect immediately clears selected evidence");
            transport.Connection(true);
            transport.List();
            await Until(() => observer.Selected != null);
            Check(
                observer.Selected!.Listing.ConnectionId != previousConnection,
                "reconnect binds selection only to the new connection"
            );
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            reader.Block = (request, token) =>
            {
                using var registered = token.Register(() => cancelled.TrySetResult());
                entered.TrySetResult();
                if (!release.Wait(4000))
                    throw new TimeoutException();
                return Reader.Result(request);
            };
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            transport.Event("SetGlueScreen", new { screen = "LOADING_SCREEN" });
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Check(observer.Selected == null, "loading cancels in-flight selection and clears display immediately");
            release.Set();
            reader.Block = null;
            transport.Event("SetGlueScreen", new { screen = "DISABLED_SCREEN" });
            await Task.Delay(100);
            int steps = reader.Steps;
            await Task.Delay(1200);
            Check(
                reader.Steps == steps && observer.Selected == null,
                "gameplay performs no selection reads and rejects late result"
            );
            transport.Event("ExitedGame", new { });
            transport.List();
            await Until(() => observer.Selected != null);
            Check(created == 1, "resume reuses only logical reader caches, not process handles");
            transport.List(false);
            Check(reader.LocalSteps == 0, "browser alone never requests the selected local map");
            transport.Event("MapList", new { mapList = new { maps = Array.Empty<object>() } });
            await Until(() => observer.SelectionView.LocalMap != null);
            long revision = observer.SelectionView.LocalMapRevision;
            int localSteps = reader.LocalSteps;
            await Until(() => reader.LocalSteps > localSteps);
            Check(
                Volatile.Read(ref pollDelay) == 500,
                "Create Game checks the selected file every 500 ms even with a 250 ms lobby interval"
            );
            Check(
                observer.SelectionView.LocalMapRevision == revision && observer.Selected == null,
                "idle Create Game sample preserves the file revision without a lobby listing"
            );
            reader.File = reader.File with { Index = 0, Listed = 1 };
            await Until(() => observer.SelectionView.LocalMap?.Listed == 1);
            Check(
                observer.SelectionView.LocalMapRevision == revision,
                "filtering keeps the revision when the selected file stays the same"
            );
            reader.File = reader.File with { Folder = "D:/Fixture/Maps/Other/" };
            await Until(() => observer.SelectionView.LocalMap?.Folder == reader.File.Folder);
            Check(
                observer.SelectionView.LocalMapRevision == ++revision,
                "another folder with the same file name is a new selection"
            );
            var visits = new LobbyVisits();
            visits.Observe(observer.GetActivityView(true), true, DateTimeOffset.UtcNow);
            Check(
                visits.All.Count == 0 && observer.Snapshot.LobbyStay == 0,
                "selected local file creates no visit or stay"
            );
            transport.Event("GameListClear", new { });
            Check(
                observer.SelectionView is { CreateGameOpen: false, LocalMap: null }
                    && observer.SelectionView.LocalMapRevision == revision + 1,
                "Cancel clears the selection synchronously"
            );
            localSteps = reader.LocalSteps;
            await Task.Delay(1100);
            Check(reader.LocalSteps == localSteps, "closed Create Game window never requests a local read");
            transport.Event("MapList", new { });
            await Until(() => observer.SelectionView.LocalMap != null);
            using var releaseLocal = new ManualResetEventSlim();
            var localStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var localCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            reader.LocalBlock = token =>
            {
                using var registration = token.Register(() => localCancelled.TrySetResult());
                localStarted.TrySetResult();
                if (!releaseLocal.Wait(4000))
                    throw new TimeoutException();
            };
            await localStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            transport.Event("MultiplayerGameListFilters", new { });
            await localCancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
            releaseLocal.Set();
            reader.LocalBlock = null;
            await Task.Delay(100);
            Check(
                observer.SelectionView is { CreateGameOpen: false, LocalMap: null },
                "returning to the list rejects an in-flight local read"
            );
            transport.Event("MapList", new { });
            await Until(() => observer.SelectionView.LocalMap != null);
            transport.Connection(false);
            Check(
                observer.SelectionView is { CreateGameOpen: false, LocalMap: null },
                "disconnect clears Create Game permission"
            );
            transport.Connection(true);
            transport.List(false);
            transport.Event("MapList", new { });
            await Until(() => observer.SelectionView.LocalMap != null);
            transport.Event("GameLobbySetup", new { lobbyName = "Fixture lobby" });
            Check(
                observer.SelectionView is { CreateGameOpen: false, LocalMap: null },
                "a joined lobby closes the Create Game window"
            );
            localSteps = reader.LocalSteps;
            await Task.Delay(1100);
            Check(reader.LocalSteps == localSteps, "no local selection reads in a lobby");
            observer.FollowSelectionEnabled = false;
            Check(observer.Selected == null, "configuration disable clears selection immediately");
            await Task.Delay(1100);
            steps = reader.Steps;
            await Task.Delay(1100);
            Check(reader.Steps == steps, "disabled following stops all selection reads");
            Check(
                observer.SelectionAttemptedBytes == reader.AttemptedBytes,
                "selection read counters accumulate exactly"
            );
        }
        Check(reader.Disposed, "observer disposal drains and disposes selection provider");
        await CheckViewport(Check);
        await CheckCreateViewport(Check);
        await CheckRoomViewport(Check);
        var settings = new ObservationSettings { FollowHighlightedLobby = false };
        Check(!settings.DeepClone().FollowHighlightedLobby, "selection preference survives settings cloning");
        string scratch = Path.Combine(Path.GetTempPath(), "selection-fixture-" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(scratch, "Maps"),
            folder = Path.Combine(root, "Fixture");
        Directory.CreateDirectory(folder);
        try
        {
            const string file = "Fixture.w3x";
            File.WriteAllText(Path.Combine(folder, file), "fixture");
            File.WriteAllText(Path.Combine(scratch, file), "outside fixture");
            File.WriteAllText(Path.Combine(folder, "Fixture.txt"), "non-map fixture");
            string? Resolve(string dir, string name) => LocalMapPaths.ResolveSelectedFile(dir, name, root);
            Check(
                Resolve(folder.Replace('\\', '/') + "/", file) == Path.Combine(folder, file),
                "selected file resolves inside maps root"
            );
            Check(Resolve(folder, "../Fixture/" + file) == null, "traversal in file name rejected");
            Check(
                Resolve(scratch, file) == null && Resolve(folder, Path.Combine(scratch, file)) == null,
                "outside absolute path rejected"
            );
            Check(Resolve(folder, "Fixture.txt") == null, "non-map selected file rejected");
            Check(Resolve(folder, "Missing.w3m") == null, "missing selected file rejected");
        }
        finally
        {
            Directory.Delete(scratch, true);
        }
        Console.WriteLine($"{checks} selection integration checks passed.");
    }

    static async Task CheckViewport(Action<bool, string> check)
    {
        var transport = new Transport();
        var reader = new Reader();
        // As in production, the highlight poller must not share counters with
        // the viewport reader that was already opened while following was off.
        var highlight = new Reader();
        int readers = 0;
        await using var observer = new MenuObserver(
            (p, t, e, n) => new(p, t, e, "fixture"),
            transport,
            _ => new Identity(),
            TimeSpan.FromMilliseconds(20),
            createSelectionReader: _ => Interlocked.Increment(ref readers) == 1 ? reader : highlight
        );
        observer.FollowSelectionEnabled = false;
        observer.IdentityEnabled = true;
        observer.Observe(1, 1, "fixture.exe", "fixture");
        await Until(() => transport.Started && observer.Listings.Any(x => x.NativeBindingVerified));
        string? name = "Fixture lobby";
        SelectionReadResult Sample(SelectionReadRequest r, CancellationToken token)
        {
            var listing = r.Listings.Single();
            return new(null, "viewport fixture")
            {
                Viewport = new(800, 600, 50, -1, [new(listing.Id, name, listing.MapName, 105, 620, 150)]),
            };
        }
        reader.Block = Sample;
        var result = await observer.ReadLobbyViewportAsync(1, default);
        check(
            result?.Listings.GetValueOrDefault(7)?.NativeBindingVerified == true && result.Viewport.SelectedId == -1,
            "visible rows receive hash proof without selecting a lobby or enabling highlight following"
        );
        var shown = result!;
        reader.Block = (_, _) => new(null, "row updating");
        check(
            await observer.ReadLobbyViewportAsync(1, default) == null
                && observer.IsViewportCurrent(1, shown.Connection, shown.Activation),
            "a transient failure does not retire the list"
        );
        SelectionReadResult Absent(SelectionReadRequest _, CancellationToken token) =>
            new(null, "list unavailable") { ListScreenMissing = true };
        reader.Block = Absent;
        for (int i = 0; i < 2; ++i)
            check(
                await observer.ReadLobbyViewportAsync(1, default) == null
                    && !observer.IsViewportCurrent(1, shown.Connection, shown.Activation)
                    && observer.IsBrowserRedrawPossible(1, shown.Connection, shown.Activation),
                "a missing component permits only existing pixels during a browser refresh"
            );
        check(
            !observer.IsBrowserRedrawPossible(2, shown.Connection, shown.Activation)
                && !observer.IsBrowserRedrawPossible(1, shown.Connection + 1, shown.Activation)
                && !observer.IsBrowserRedrawPossible(1, shown.Connection, shown.Activation + 1),
            "a renderer gap cannot bridge process, connection or activation changes"
        );
        reader.Block = (_, _) =>
            new(null, "another screen") { Viewport = new(800, 600, 50, -1, []) { CreateGame = true } };
        check(
            await observer.ReadLobbyViewportAsync(1, default) == null
                && !observer.IsViewportCurrent(1, shown.Connection, shown.Activation)
                && !observer.IsBrowserRedrawPossible(1, shown.Connection, shown.Activation),
            "a different measured screen immediately retires the browser strip"
        );
        reader.Block = Absent;
        check(
            await observer.ReadLobbyViewportAsync(1, default) == null
                && !observer.IsBrowserRedrawPossible(1, shown.Connection, shown.Activation),
            "a subsequent missing component cannot undo an observed screen change"
        );
        foreach (string screen in new[] { "MAIN_MENU", "GAME_LOBBY" })
        {
            reader.Block = Sample;
            var reopened = await observer.ReadLobbyViewportAsync(1, default);
            check(
                reopened != null && observer.IsViewportCurrent(1, reopened.Connection, reopened.Activation),
                "the list can return after its component disappeared"
            );
            reader.Block = Absent;
            check(
                await observer.ReadLobbyViewportAsync(1, default) == null
                    && observer.IsBrowserRedrawPossible(1, reopened!.Connection, reopened.Activation),
                "the browser can redraw before a screen transition"
            );
            transport.Event("SetGlueScreen", new { screen });
            check(
                !observer.IsViewportCurrent(1, reopened!.Connection, reopened.Activation)
                    && !observer.IsBrowserRedrawPossible(1, reopened.Connection, reopened.Activation),
                $"switching to {screen} immediately retires list geometry"
            );
            transport.Event("SetGlueScreen", new { screen = "CUSTOM_LOBBIES" });
            transport.List();
        }
        reader.Block = Sample;
        bool requested = false,
            changeHost = false,
            scrollAway = false;
        reader.Block = (r, token) =>
        {
            if (!r.ReadViewport)
                return Reader.Result(r);
            requested = r.ReadHostField;
            var selection = Reader.Result(r).Observation!;
            if (changeHost)
                selection = selection with { Host = "Other fixture host" };
            var view = Sample(r, token).Viewport!;
            return new(null, "host pane")
            {
                Viewport = view with
                {
                    SelectedId = 7,
                    Rows = scrollAway ? [] : view.Rows,
                    HostField = new(selection, new(670, 100, 60, 16), new(630, 60, 170, 200)),
                },
            };
        };
        result = await observer.ReadLobbyViewportAsync(1, default);
        check(
            !requested && result is { Viewport.HostField: null },
            "highlight following off suppresses host requests and results"
        );
        observer.FollowSelectionEnabled = true;
        result = await observer.ReadLobbyViewportAsync(1, default);
        check(
            requested && result?.Viewport.HostField?.Selection.Host == "fixture-host",
            "the right pane belongs to the selected listing"
        );
        changeHost = true;
        result = await observer.ReadLobbyViewportAsync(1, default);
        check(
            result is { Viewport.HostField: null, Listings.Count: 1 },
            "a mismatched pane host cannot take the visible row's identity"
        );
        changeHost = false;
        scrollAway = true;
        result = await observer.ReadLobbyViewportAsync(1, default);
        check(
            result is { Viewport.HostField: not null, Listings.Count: 0 },
            "a selected listing can scroll off the left without losing its host field"
        );
        observer.FollowSelectionEnabled = false;
        reader.Block = Sample;
        name = "Same ID, different lobby";
        result = await observer.ReadLobbyViewportAsync(1, default);
        check(
            result is { Listings.Count: 0, Viewport.Rows.Count: 1 },
            "a racing socket name leaves the rendered row pending"
        );
        name = null;
        result = await observer.ReadLobbyViewportAsync(1, default);
        check(
            result is { Listings.Count: 0, Viewport.Rows.Count: 1 },
            "undecodable text retains row geometry without accepting a hash"
        );
        check(
            observer.BrowserViewportDetail.Contains("1 visible row"),
            "browser diagnostics report measured geometry even without a bound hash"
        );
        // Keep another game active while the renderer finishes removing 7.
        var neighbor = new
        {
            id = 8,
            name = "Neighbor",
            mapFile = "Maps/Download/other.w3x",
            mapProperties = new { playerHost = "another-host", mapName = "Other map" },
        };
        var game = new
        {
            id = 7,
            name = "Fixture lobby",
            mapFile = "Maps/Download/not-present.w3x",
            mapProperties = new { playerHost = "fixture-host", mapName = "Missing local map" },
        };
        void BroadcastBoth() => transport.Event("GameList", new { games = new[] { game, neighbor } });
        BroadcastBoth();
        var old = observer.Listings.Single(a => a.Listing.Id == 7).Listing;
        reader.Block = (_, _) =>
            new(null, "closing row")
            {
                Viewport = new(800, 600, 50, -1, [new(7, game.name, game.mapProperties.mapName, 105, 620, 150)]),
            };
        result = await observer.ReadLobbyViewportAsync(1, default);
        check(result?.Listings.GetValueOrDefault(7)?.Listing == old, "the game is visible before removal");
        transport.Event("GameListRemove", new { game = new { id = 7 } });
        result = await observer.ReadLobbyViewportAsync(1, default);
        check(
            result is { Listings.Count: 0 }
                && result.Departed?.GetValueOrDefault(7) == old
                && observer.Listings.All(a => a.Listing.Id != 7),
            "a closing row retains only its retired identity outside live listings"
        );
        await Task.Delay(1100);
        transport.Event("GameList", new { games = new[] { neighbor } });
        result = await observer.ReadLobbyViewportAsync(1, default);
        check(
            result is { Listings.Count: 0 } && result.Departed?.GetValueOrDefault(7) == old,
            "a game that remains on screen after a second and another full refresh keeps its closing identity"
        );
        var closing = reader.Block;
        reader.Block = (_, _) => new(null, "row gone") { Viewport = new(800, 600, 50, -1, []) };
        await observer.ReadLobbyViewportAsync(1, default);
        reader.Block = closing;
        result = await observer.ReadLobbyViewportAsync(1, default);
        check(
            result is { Listings.Count: 0, Departed: null },
            "a vanished row cannot return with its retired identity"
        );
        BroadcastBoth();
        result = await observer.ReadLobbyViewportAsync(1, default);
        check(
            result != null
                && result.Listings[7].Listing.Generation != old.Generation
                && result.Departed?.ContainsKey(7) != true,
            "a new lifetime of an identical row must replace its retired identity"
        );
        reader.Block = (_, _) =>
        {
            transport.Event("GameList", new { games = new[] { neighbor } });
            return new(null, "removal during read")
            {
                Viewport = new(800, 600, 50, -1, [new(7, game.name, game.mapProperties.mapName, 105, 620, 150)]),
            };
        };
        var removed = await observer.ReadLobbyViewportAsync(1, default);
        check(
            removed is { Listings.Count: 0 } && removed.Departed?.GetValueOrDefault(7) == result!.Listings[7].Listing,
            "a full broadcast dropping a game mid-read keeps the correct closing generation"
        );
        reader.Block = (_, _) =>
            new(null, "recycled row")
            {
                Viewport = new(800, 600, 50, -1, [new(7, "Another lobby", game.mapProperties.mapName, 105, 620, 150)]),
            };
        result = await observer.ReadLobbyViewportAsync(1, default);
        check(result is { Listings.Count: 0, Departed: null }, "recycled renderer text cannot use a removed listing");
        transport.List();
        reader.Block = (_, _) => new(null, "fixture layout unavailable");
        check(
            await observer.ReadLobbyViewportAsync(1, default) == null
                && observer.BrowserViewportDetail.Contains("fixture layout unavailable"),
            "a failed browser sample retains the reader's reason for inspection after leaving"
        );
        string lastCheck = observer.BrowserViewportDetail;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        reader.Block = (r, token) =>
        {
            entered.SetResult();
            if (!release.Wait(4000))
                throw new TimeoutException();
            return Sample(r, token);
        };
        var pending = observer.ReadLobbyViewportAsync(1, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
        check(await observer.ReadLobbyViewportAsync(1, default) == null, "only one viewport read can run at a time");
        transport.Connection(false);
        release.Set();
        check(
            await pending == null && !observer.IsViewportCurrent(1, result!.Connection, result.Activation),
            "disconnect invalidates an in-flight viewport and its previously published rows"
        );
        check(
            observer.BrowserViewportDetail == lastCheck,
            "a late retired read cannot overwrite the last browser diagnostic"
        );
        check(
            observer.SelectionAttemptedBytes == reader.AttemptedBytes + highlight.AttemptedBytes,
            "viewport and highlight counters include rejected and cancelled results"
        );
    }

    static async Task CheckRoomViewport(Action<bool, string> check)
    {
        var transport = new Transport();
        const string lobby = "Fixture room",
            tag = "별구름#1001",
            neighbor = "Север#1003";
        var fields = new RoomViewport(
            new(1920, 1080),
            lobby,
            new(72, 104, 612, 35),
            [new(3, tag, new(200, 264, 215, 27), 286, 92), new(4, neighbor, new(200, 300, 215, 27), 286, 92)]
        );
        var reader = new Reader
        {
            Block = (request, _) =>
                request.JoinedRoom && !request.IsBrowsing
                    ? new(null, "fixture room") { Room = fields }
                    : throw new Exception("Unexpected browser read in room"),
        };
        await using var observer = new MenuObserver(
            (p, t, e, n) => new(p, t, e, "fixture"),
            transport,
            _ => new Identity(),
            TimeSpan.FromMilliseconds(20),
            createSelectionReader: _ => reader
        );
        observer.Observe(1, 1, "fixture.exe", "fixture");
        await Until(() => transport.Started);
        check(observer.CurrentRoom(1) == null, "browser has no joined-room viewport");
        void Setup(string name) =>
            transport.Event(
                "GameLobbySetup",
                new
                {
                    isHost = false,
                    lobbyName = lobby,
                    mapData = new { mapName = "Fixture", mapPath = "Maps/Download/Fixture.w3x" },
                    teamData = new { filledPlayableSlots = 2, playableSlots = 4 },
                    players = new[]
                    {
                        new
                        {
                            name,
                            slot = 3,
                            id = 4,
                            slotStatus = 2,
                            slotType = 0,
                            team = 0,
                            gatewayId = 20,
                        },
                        new
                        {
                            name = neighbor.ToLowerInvariant(),
                            slot = 4,
                            id = 5,
                            slotStatus = 2,
                            slotType = 0,
                            team = 0,
                            gatewayId = 20,
                        },
                    },
                }
            );
        transport.Event("SetGlueScreen", new { screen = "GAME_LOBBY" });
        Setup(tag);
        var key = observer.CurrentRoom(1) ?? throw new Exception("Missing fixture lobby");
        check(
            await observer.ReadRoomViewportAsync(key, default) == fields,
            "joined room supplies the drawn player fields and game-name header"
        );
        Setup(tag);
        check(observer.CurrentRoom(1) == key, "repeated setup preserves the visible room and note target");
        reader.Block = (_, _) => new(null, "previous room") { Room = fields with { LobbyName = "Another room" } };
        check(
            await observer.ReadRoomViewportAsync(key, default) == null,
            "a previous room's header cannot accept the new room verdict"
        );
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        reader.Block = (_, _) =>
        {
            entered.SetResult();
            if (!release.Wait(4000))
                throw new TimeoutException("Fixture room read stalled");
            return new(null, "old fields") { Room = fields };
        };
        var pending = observer.ReadRoomViewportAsync(key, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Setup("별구름#1002");
        var replacementKey = observer.CurrentRoom(1) ?? throw new Exception("Missing replacement room");
        check(
            await observer.ReadRoomViewportAsync(replacementKey, default) == null,
            "a roster change cannot start an overlapping room read"
        );
        release.Set();
        check(
            await pending is { Players: [{ Slot: 4, Name: neighbor }] },
            "a slot replacement preserves only the unaffected in-flight field"
        );
        check(
            observer.CurrentRoom(1) != key && await observer.ReadRoomViewportAsync(key, default) == null,
            "slot replacement retires the old note target"
        );
        var disconnecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        release.Reset();
        reader.Block = (_, _) =>
        {
            disconnecting.SetResult();
            if (!release.Wait(4000))
                throw new TimeoutException("Fixture disconnect stalled");
            return new(null, "retired room") { Room = fields };
        };
        pending = observer.ReadRoomViewportAsync(replacementKey, default);
        await disconnecting.Task.WaitAsync(TimeSpan.FromSeconds(4));
        transport.Connection(false);
        release.Set();
        check(await pending == null, "disconnect discards all fields from the in-flight room");
        check(observer.CurrentRoom(1) == null, "disconnect retires joined-room fields");
    }

    static async Task CheckCreateViewport(Action<bool, string> check)
    {
        var transport = new Transport();
        bool componentMissing = false;
        var file = new SelectedLocalMap("D:/Fixture/Maps/", "Crossing~1.w3x", 4, 8);
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        SelectionReadResult View(SelectionReadRequest request, CancellationToken token)
        {
            if (!request.ReadViewport)
                return Reader.Result(request);
            if (componentMissing)
                return new(null, "picker unavailable") { ListScreenMissing = true };
            entered.TrySetResult(token);
            if (!release.Wait(4000))
                throw new TimeoutException("Picker viewport did not finish");
            if (!request.CreateGame || request.Listings.Count != 0)
                throw new InvalidOperationException("Picker requested lobby data");
            return new(null, "fixture")
            {
                Viewport = new(
                    800,
                    600,
                    48,
                    4,
                    [new(4, null, null, 110, 610, 140) { LocalFile = file, IconSpace = 15 }]
                )
                {
                    CreateGame = true,
                },
            };
        }
        await using var observer = new MenuObserver(
            (p, t, e, n) => new(p, t, e, "fixture"),
            transport,
            _ => new Identity(),
            TimeSpan.FromMilliseconds(20),
            createSelectionReader: _ => new Reader { Block = View }
        );
        observer.IdentityEnabled = false;
        observer.FollowSelectionEnabled = true;
        observer.Observe(1, 1, "fixture.exe", "fixture");
        await Until(() => transport.Started);
        transport.Event("MapList", new { });
        await Until(() => observer.SelectionView.CreateGameOpen);
        var pending = observer.ReadLobbyViewportAsync(1, default);
        var viewportToken = await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
        transport.Event("FixtureActivity", new { });
        check(
            !viewportToken.IsCancellationRequested,
            "unrelated menu activity leaves the in-flight Create Game viewport intact"
        );
        release.Set();
        var sample = await pending;
        check(
            sample is { Listings.Count: 0, Viewport.CreateGame: true }
                && sample.Viewport.Rows.Single().LocalFile == file,
            "Create Game supplies exact visible files with listing hashes disabled"
        );
        componentMissing = true;
        check(
            await observer.ReadLobbyViewportAsync(1, default) == null
                && !observer.IsViewportCurrent(1, sample!.Connection, sample.Activation)
                && !observer.IsBrowserRedrawPossible(1, sample.Connection, sample.Activation),
            "a missing Create Game component still clears the picker immediately"
        );
        componentMissing = false;
        transport.Event("GameListClear", new { });
        check(
            !observer.IsViewportCurrent(1, sample!.Connection, sample.Activation)
                && await observer.ReadLobbyViewportAsync(1, default) == null,
            "Leaving Create Game clears the file viewport"
        );
        transport.Event("MapList", new { });
        observer.FollowSelectionEnabled = false;
        check(
            await observer.ReadLobbyViewportAsync(1, default) == null,
            "Disabling highlight following stops Create Game viewport reads"
        );
    }

    sealed class Reader : ISelectedListingReader
    {
        public SelectedLocalMap File = new("D:/Fixture/Maps/", "Fixture.w3x", 1, 2);
        public Action<CancellationToken>? LocalBlock;
        public int Steps,
            LocalSteps;
        public bool ReturnMissing,
            Disposed;
        public Func<SelectionReadRequest, CancellationToken, SelectionReadResult>? Block;
        public long BytesRead => Steps * 32;
        public long AttemptedBytes => Steps * 40;

        public SelectionReadResult Read(SelectionReadRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Steps);
            if (request.ReadViewport && Block != null)
                return Block(request, token);
            if (request.CreateGame)
            {
                Interlocked.Increment(ref LocalSteps);
                LocalBlock?.Invoke(token);
                return new(null, "fixture") { LocalMap = File };
            }
            return Block?.Invoke(request, token)
                ?? (ReturnMissing ? new(null, "fixture unavailable") : Result(request));
        }

        public static SelectionReadResult Result(SelectionReadRequest request)
        {
            var r = request.Listings.Single();
            return new(new(r.Id, r.Name, r.MapFile, r.Host, DateTimeOffset.UtcNow), "fixture");
        }

        public void Dispose() => Disposed = true;
    }

    sealed class Identity : IIdentityObservationReader
    {
        public long BytesRead => 0;
        public long AttemptedBytes => 0;

        public IdentityReadSnapshot Step(CancellationToken token) => throw new Exception("Needs listing rows");

        public IdentityReadSnapshot Step(IReadOnlyList<GameListing> rows, CancellationToken token)
        {
            var now = DateTimeOffset.UtcNow;
            return new(
                rows.Select(r =>
                    {
                        var c = new MapCandidate(r.MapFile, r.Host, new string('a', 40), "");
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

    sealed class Transport : IMenuTransport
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
            Connection(true);
            List();
            Started = true;
            await Task.Delay(Timeout.Infinite, token);
        }

        public void Connection(bool connected) => status!(new(connected, "fixture"));

        public void Event(string type, object payload) =>
            message!(new(DateTimeOffset.UtcNow, JsonSerializer.Serialize(new { messageType = type, payload })));

        public void List(bool present = true) =>
            Event(
                "GameList",
                new
                {
                    games = present
                        ? new[]
                        {
                            new
                            {
                                id = 7,
                                name = "Fixture lobby",
                                mapFile = "Maps/Download/not-present.w3x",
                                mapProperties = new { playerHost = "fixture-host", mapName = "Missing local map" },
                            },
                        }
                        : [],
                }
            );
    }
}
