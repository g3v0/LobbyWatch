using System.Diagnostics;
using System.Text.Json;
using LobbyWatch;
using Wc3.SimpleApi;

internal static class ObserverLifecycleTests
{
    static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    static GameProcess Capture(int pid, long started, string executable, string name) =>
        new(pid, started, executable, "fixture-" + pid);

    static async Task WaitUntil(Func<bool> condition)
    {
        var timeout = Stopwatch.StartNew();
        while (!condition())
        {
            if (timeout.Elapsed > TimeSpan.FromSeconds(5))
                throw new TimeoutException("Observer fixture did not reach expected state");
            await Task.Delay(10);
        }
    }

    public static async Task Run()
    {
        int checks = 0;
        void Check(bool condition, string detail)
        {
            if (!condition)
                throw new Exception(detail);
            checks++;
            Console.WriteLine("PASS " + detail);
        }

        var folder = Directory.CreateTempSubdirectory("overlay-timing-");
        try
        {
            var path = Path.Combine(folder.FullName, "overlay-timings.log");
            using (var full = File.Create(path))
                full.SetLength(OverlayTimings.RotateAt);
            var log = new OverlayTimings(folder.FullName);
            log.Record(OverlayEvent.FocusBurst, changed: 12, duration: TimeSpan.FromMilliseconds(735));
            log.Record(OverlayEvent.ListFrame, rows: 12, changed: 3, pending: 1, omitted: 2);
            log.Record(OverlayEvent.RoomFirstPaint, duration: TimeSpan.FromMilliseconds(25.5));
            await log.Complete();
            var output = File.ReadAllText(path);
            Check(
                output.Contains("FocusBurst ms=735.00 rows=0 changed=12 pending=0 omitted=0"),
                "one focus burst records its duration and suppressed changes without any window identity"
            );
            Check(
                output.Contains("ListFrame ms=0.00 rows=12 changed=3 pending=1 omitted=2")
                    && output.Contains("RoomFirstPaint ms=25.50")
                    && !output.Contains(folder.Name),
                "timing batches drain with fixed labels, invariant durations and counts"
            );
            Check(
                new FileInfo(path + ".previous").Length == OverlayTimings.RotateAt,
                "a full overlay timing log rotates before the next batch"
            );
            using var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            var busy = new OverlayTimings(folder.FullName);
            busy.Record(OverlayEvent.JoinPending);
            await busy.Complete();
            Check(held.Length == output.Length, "a locked trace cannot interrupt observation");
        }
        finally
        {
            folder.Delete(true);
        }

        var concurrency = new Concurrency();
        var first = new Session(concurrency, 100, 200, holdCleanup: true);
        var second = new Session(concurrency, 50, 60);
        await using (
            var observer = new MenuObserver(
                Capture,
                (game, status, message, token) => (game.Pid == 1 ? first : second).Run(status, message, token),
                _ => throw new Exception("Reader must stay off"),
                TimeSpan.FromMilliseconds(10)
            )
        )
        {
            observer.Observe(1, 1, "fixture-1.exe", "fixture");
            await first.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            observer.Observe(1, 1, "fixture-1.exe", "fixture");
            Check(
                concurrency.Starts == 1,
                "repeated observation of the same active process does not start another worker"
            );
            first.Event(
                "GameLobbySetup",
                new { mapData = new { mapPath = "Maps/Fixture.w3x" }, players = new[] { LobbyPlayerTests.Human() } }
            );
            Check(observer.Players.Players is [{ Name: "Fixture#1234" }], "socket setup updates dedicated roster");
            Check(
                !JsonSerializer.Serialize(observer.Messages).Contains("Fixture#1234"),
                "ordinary debug history still omits player identity"
            );
            first.Screen("LOADING_SCREEN");
            first.Screen("DISABLED_SCREEN");
            Check(
                observer.Players.Frozen && observer.Players.Players.Count == 1,
                "gameplay freezes socket roster without a native read"
            );
            var stopping = observer.StopAsync();
            await first.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(
                !stopping.IsCompleted && observer.Snapshot.Phase == MenuPhase.Unknown,
                "StopAsync clears presentation immediately and awaits worker cleanup"
            );
            Check(observer.Players.Players.Count == 0, "observer stop clears all transient players");
            Check(
                first.Token.WaitHandle.WaitOne(0),
                "cancelled worker retains a usable token source until cleanup completes"
            );
            observer.Observe(2, 2, "fixture-2.exe", "fixture");
            Check(
                await Task.WhenAny(second.Started.Task, Task.Delay(60)) != second.Started.Task,
                "replacement waits for the old worker instead of overlapping it"
            );
            first.Status(true);
            first.Screen("LOADING_SCREEN");
            first.Event("GameLobbySetup", new { players = new[] { LobbyPlayerTests.Human("Late#9999") } });
            Check(
                observer.Players.Players.Count == 0,
                "old worker cannot publish players into replacement observation"
            );
            Check(
                !observer.Connected && observer.Snapshot.Phase == MenuPhase.Unknown,
                "late old-worker callbacks cannot change the replacement observation"
            );
            first.ReleaseCleanup.TrySetResult();
            await stopping.WaitAsync(TimeSpan.FromSeconds(5));
            await second.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(
                concurrency.Maximum == 1 && observer.GameVersion == "fixture-2",
                "only one client runs across process replacement"
            );
            Check(
                observer.DiscoveryBytes == 150 && observer.DiscoveryAttemptedBytes == 260,
                "discovery metrics accumulate across workers without double-counting repeated reports"
            );

            second.Screen("LOADING_SCREEN");
            second.Screen("DISABLED_SCREEN");
            second.Status(false);
            second.List();
            Check(
                observer.Snapshot.Phase == MenuPhase.Playing && observer.Snapshot.SuspendAutomatic,
                "disconnect does not resume known gameplay checks"
            );
            second.Status(true);
            second.List();
            Check(
                observer.Snapshot.Phase == MenuPhase.Playing && observer.Snapshot.SuspendAutomatic,
                "reconnect and background list retain known gameplay pause"
            );
            second.Event("ExitedGame", new { });
            second.List();
            Check(
                observer.Snapshot.Phase == MenuPhase.Browser && !observer.Snapshot.SuspendAutomatic,
                "positive game exit and list resume automatic checks"
            );
            first.Screen("LOADING_SCREEN");
            Check(
                observer.Snapshot.Phase == MenuPhase.Browser,
                "finished observation cannot publish state into a later generation"
            );
            await observer.DisposeAsync();
            Check(concurrency.Active == 0 && second.Cancelled.Task.IsCompleted, "async disposal awaits client cleanup");
            try
            {
                observer.Observe(3, 3, "fixture-3.exe", "fixture");
                throw new Exception("Disposed observer reopened");
            }
            catch (ObjectDisposedException)
            {
                Check(true, "disposed observer rejects new observation");
            }
        }

        int failures = 0;
        await using (
            var observer = new MenuObserver(
                Capture,
                (_, _, _, _) =>
                {
                    Interlocked.Increment(ref failures);
                    return Task.FromException(new IOException("fixture terminal failure"));
                },
                _ => throw new Exception("Reader must stay off"),
                TimeSpan.FromMilliseconds(10)
            )
        )
        {
            observer.Observe(1, 1, "fixture.exe", "fixture");
            await WaitUntil(() => failures == 1 && observer.Snapshot.Detail.Contains("unavailable"));
            for (int i = 0; i < 10; i++)
                observer.Observe(1, 1, "fixture.exe", "fixture");
            await Task.Delay(60);
            Check(failures == 1, "terminal worker failure cannot bypass discovery budget through repeated UI polls");
            await observer.StopAsync();
            observer.Observe(1, 1, "fixture.exe", "fixture");
            await WaitUntil(() => failures == 2);
            Check(failures == 2, "explicit stop permits a deliberate retry of the same process");
        }

        // A sleeping worker must receive the first list even when the synthetic
        // polling delay exceeds the fixture timeout. No timer should be needed.
        var parked = new Session(new Concurrency(), 0, 0);
        var woken = new Reader();
        await using (
            var observer = new MenuObserver(
                Capture,
                (_, status, message, token) => parked.Run(status, message, token),
                _ => woken,
                TimeSpan.FromMinutes(1)
            )
        )
        {
            observer.IdentityEnabled = true;
            observer.Observe(1, 1, "fixture-1.exe", "fixture");
            await WaitUntil(() => observer.Listings.Any(row => row.Sha1 != null));
            Check(woken.Steps == 1, "fresh listings immediately wake a sleeping identity reader");
            observer.ListingHashPollMilliseconds = int.MinValue;
            Check(observer.ListingHashPollMilliseconds == 125, "listing hash reads have a lower interval bound");
            observer.ListingHashPollMilliseconds = int.MaxValue;
            Check(
                observer.ListingHashPollMilliseconds == 1000,
                "a slow listing hash interval still allows regular batches"
            );
        }

        var firstReader = new Reader();
        var secondReader = new Reader();
        int readerCreations = 0;
        var identityFirst = new Session(new Concurrency(), 0, 0);
        var identitySecond = new Session(new Concurrency(), 0, 0);
        using var releaseOldStep = new ManualResetEventSlim(false);
        using var blockFurtherSteps = new ManualResetEventSlim(false);
        var oldStepStarted = Signal();
        var furtherStepStarted = Signal();
        await using (
            var observer = new MenuObserver(
                Capture,
                (game, status, message, token) =>
                    (game.Pid == 1 ? identityFirst : identitySecond).Run(status, message, token),
                game =>
                {
                    Interlocked.Increment(ref readerCreations);
                    return game.Pid == 1 ? firstReader : secondReader;
                },
                TimeSpan.FromMilliseconds(10)
            )
        )
        {
            observer.IdentityEnabled = true;
            observer.Observe(1, 1, "fixture-1.exe", "fixture");
            await WaitUntil(() => observer.Listings.Any(row => row.Sha1 != null));
            Check(
                firstReader.Rows is [{ Id: 1 } supplied]
                    && supplied.ConnectionId == observer.Listings.Single().Listing.ConnectionId
                    && supplied.Generation > 0,
                "identity lookup receives the current connection-scoped listing IDs"
            );
            observer.IdentityEnabled = false;
            await Task.Delay(30);
            int pausedSteps = firstReader.Steps;
            await Task.Delay(40);
            Check(
                firstReader.Steps == pausedSteps && observer.Listings.All(row => row.Sha1 == null),
                "inactive identity observation performs no reads and clears evidence"
            );
            Check(
                readerCreations == 1 && firstReader.Disposals == 0,
                "closing the identity view retains its reader and discovery cache"
            );
            observer.IdentityEnabled = true;
            await WaitUntil(() => firstReader.Steps > pausedSteps && observer.Listings.Any(row => row.Sha1 != null));
            Check(readerCreations == 1, "reopening reuses the existing identity reader");
            observer.IdentityEnabled = false;
            await Task.Delay(30);
            int blockedStep = firstReader.Steps + 1;
            firstReader.StepBody = (step, token) =>
            {
                if (step == blockedStep)
                {
                    oldStepStarted.TrySetResult();
                    releaseOldStep.Wait(token);
                }
                else if (step > blockedStep)
                {
                    furtherStepStarted.TrySetResult();
                    blockFurtherSteps.Wait(token);
                }
                return firstReader.Snapshot();
            };
            observer.IdentityEnabled = true;
            await oldStepStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            string oldConnection = observer.Listings.Single().Listing.ConnectionId;
            identityFirst.Status(false);
            identityFirst.Status(true);
            identityFirst.List();
            Check(
                observer.Listings.Single().Listing.ConnectionId != oldConnection,
                "reconnect assigns a distinct listing connection identity"
            );
            releaseOldStep.Set();
            await furtherStepStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(
                observer.Listings.All(row => row.Sha1 == null),
                "identity result started on the old connection cannot enter the new listing set"
            );
            await observer.StopAsync();
            Check(firstReader.Disposals == 1, "stopping awaits cancellation and disposes the retained reader once");
            Check(
                observer.IdentityBytes == firstReader.BytesRead
                    && observer.IdentityAttemptedBytes == firstReader.AttemptedBytes,
                "cancelled identity reads are included in cumulative metrics"
            );
            observer.Observe(2, 2, "fixture-2.exe", "fixture");
            await WaitUntil(() => secondReader.Steps > 0);
            await observer.StopAsync();
            Check(
                readerCreations == 2
                    && secondReader.Disposals == 1
                    && observer.IdentityBytes == firstReader.BytesRead + secondReader.BytesRead
                    && observer.IdentityAttemptedBytes == firstReader.AttemptedBytes + secondReader.AttemptedBytes,
                "identity metrics survive process replacement and fresh reader creation"
            );
        }
        await VerifyActivationCancellation(Check);
        await VerifyMenuConfirmation(Check);
        await VerifyAutomaticBootstrap(Check);
        Console.WriteLine($"{checks} observer lifecycle checks passed.");
    }

    static async Task VerifyMenuConfirmation(Action<bool, string> check)
    {
        long milliseconds = 1000;
        var transport = new PermissionTransport();
        await using var observer = new MenuObserver(
            Capture,
            transport,
            _ => throw new Exception("No listing reader expected"),
            TimeSpan.FromMilliseconds(10),
            () => milliseconds
        );
        observer.ConfigureNativeDiscovery(true);
        check(!observer.ConfirmMenus(), "menu confirmation cannot authorize a future or unidentified game process");
        observer.Observe(1, 1, "fixture-1.exe", "fixture");
        await WaitUntil(() => transport.Starts == 1);
        check(
            !transport.Permission!() && !observer.AutomaticChecksAllowed,
            "strict unknown startup permits neither native discovery nor automatic map checks"
        );
        check(
            observer.ConfirmMenus() && transport.Permission!() && !observer.AutomaticChecksAllowed,
            "explicit menu confirmation permits discovery but waits for fresh events before map checks"
        );
        milliseconds += 30_000;
        check(!transport.Permission!(), "menu confirmation expires at its monotonic 30-second deadline");
        observer.ConfirmMenus();
        observer.ConfigureNativeDiscovery(true);
        check(!transport.Permission!(), "applying observation settings revokes previous menu confirmation");
        observer.ConfirmMenus();
        transport.Status!(new(true, "Fixture connected"));
        check(
            !transport.Permission!() && !observer.CanConfirmMenus && !observer.AutomaticChecksAllowed,
            "successful connection consumes confirmation and waits for fresh state events"
        );
        transport.Screen("CUSTOM_LOBBIES");
        check(
            transport.Permission!() && observer.AutomaticChecksAllowed,
            "fresh connected browser state permits bounded reads and automatic map checks"
        );
        transport.Screen("GAME_LOBBY");
        check(observer.AutomaticChecksAllowed, "fresh lobby state permits automatic checks");
        transport.Event("LobbyCountdown", new { details = new { countdownActive = true } });
        check(
            !transport.Permission!() && !observer.AutomaticChecksAllowed,
            "lobby countdown pauses discovery and automatic checks before loading"
        );
        transport.Screen("LOADING_SCREEN");
        transport.Screen("DISABLED_SCREEN");
        check(
            !transport.Permission!() && !observer.AutomaticChecksAllowed && !observer.ConfirmMenus(),
            "connected gameplay cannot be overridden by menu confirmation"
        );
        transport.Status!(new(false, "Fixture disconnected"));
        check(
            !transport.Permission!() && !observer.AutomaticChecksAllowed,
            "gameplay disconnect retains pause and cannot authorize new native discovery"
        );
        transport.Status!(new(true, "Fixture cached reconnect"));
        check(
            !transport.Permission!() && !observer.AutomaticChecksAllowed,
            "a cached reconnect remains possible without granting fresh discovery or resuming gameplay checks"
        );
        transport.Status!(new(false, "Fixture disconnected"));
        check(
            observer.ConfirmMenus() && transport.Permission!() && observer.Snapshot.Phase == MenuPhase.Unknown,
            "explicit current-menu confirmation replaces disconnected historical state without resuming map checks"
        );
        var oldPermission = transport.Permission!;
        var oldStatus = transport.Status!;
        observer.Observe(2, 2, "fixture-2.exe", "fixture");
        await WaitUntil(() => transport.Starts == 2);
        oldStatus(new(true, "Late old status"));
        check(
            !oldPermission() && !transport.Permission!() && !observer.Connected,
            "process replacement revokes the old grant and rejects late old-generation callbacks"
        );
        observer.ConfigureNativeDiscovery(false);
        check(transport.Permission!(), "explicit automatic-discovery setting permits unknown-state bootstrap");
        transport.Status!(new(true, "Fixture connected"));
        transport.Screen("LOADING_SCREEN");
        check(!transport.Permission!(), "automatic bootstrap preference still cannot bypass a known loading pause");
        observer.ConfigureNativeDiscovery(true);
        transport.Status!(new(false, "Fixture disconnected"));
        observer.ConfirmMenus();
        var replacement = new PermissionTransport();
        await observer.SetTransportAsync(replacement);
        observer.Observe(2, 2, "fixture-2.exe", "fixture");
        await WaitUntil(() => replacement.Starts == 1);
        check(!replacement.Permission!(), "provider replacement cannot inherit menu confirmation");
        replacement.Status!(
            new(false, "Unsupported fixture build")
            {
                State = LocalApiConnectionState.Unavailable,
                FailureReason = ObservationFailureReason.UnsupportedBuild,
                Retryable = false,
            }
        );
        check(
            !observer.ConfirmMenus() && !observer.CanConfirmMenus,
            "terminal unsupported discovery cannot be hidden by a new menu confirmation"
        );
        replacement.Status!(
            new(false, "Fixture retry") { State = LocalApiConnectionState.Unavailable, Retryable = true }
        );
        observer.ConfirmMenus();
        await observer.StopAsync();
        check(
            !replacement.Permission!() && !observer.CanConfirmMenus && !observer.AutomaticChecksAllowed,
            "stopping observation revokes confirmation and prevents later reads"
        );
    }

    static async Task VerifyAutomaticBootstrap(Action<bool, string> check)
    {
        var transport = new PermissionTransport();
        await using var observer = new MenuObserver(
            Capture,
            transport,
            _ => throw new Exception("No listing reader expected"),
            TimeSpan.FromMilliseconds(10)
        );
        observer.Observe(1, 1, "fixture-1.exe", "fixture");
        await WaitUntil(() => transport.Starts == 1);
        check(
            transport.Permission!() && !observer.AutomaticChecksAllowed,
            "default startup permits initial discovery without permitting unknown-state map checks"
        );
        transport.Status!(new(true, "Fixture connected"));
        check(
            !transport.Permission!() && !observer.AutomaticChecksAllowed,
            "first connection consumes automatic bootstrap before any state events arrive"
        );
        transport.Screen("CUSTOM_LOBBIES");
        check(observer.AutomaticChecksAllowed, "automatic bootstrap still waits for fresh browsing before map checks");
        transport.Status!(new(false, "Fixture disconnected"));
        check(
            !transport.Permission!() && !observer.AutomaticChecksAllowed,
            "a later unknown-state disconnect cannot reuse initial automatic permission"
        );
        observer.ConfigureNativeDiscovery(false);
        check(!transport.Permission!(), "reapplying automatic settings cannot rearm a used bootstrap");
        await observer.StopAsync();
        observer.Observe(1, 1, "fixture-1.exe", "fixture");
        await WaitUntil(() => transport.Starts == 2);
        check(
            !transport.Permission!(),
            "stopping and restarting observation does not rearm bootstrap for the same process"
        );
        var replacement = new PermissionTransport();
        await observer.SetTransportAsync(replacement);
        observer.Observe(1, 1, "fixture-1.exe", "fixture");
        await WaitUntil(() => replacement.Starts == 1);
        check(
            !replacement.Permission!(),
            "changing providers does not rearm bootstrap for an already connected process"
        );
        observer.Observe(1, 1, "fixture-1-alias.exe", "fixture");
        await WaitUntil(() => replacement.Starts == 2);
        check(
            !replacement.Permission!(),
            "changing the configured path cannot rearm bootstrap for the same PID and start time"
        );
        var oldPermission = replacement.Permission!;
        observer.Observe(1, 2, "fixture-1.exe", "fixture");
        await WaitUntil(() => replacement.Starts == 3);
        check(
            !oldPermission() && replacement.Permission!(),
            "a fresh process identity permits its initial discovery while rejecting the old generation"
        );
        replacement.Status!(new(true, "Fixture connected"));
        replacement.Screen("LOADING_SCREEN");
        replacement.Screen("DISABLED_SCREEN");
        check(
            !replacement.Permission!() && !observer.AutomaticChecksAllowed,
            "automatic startup preference preserves the confirmed gameplay pause"
        );
    }

    sealed class PermissionTransport : IMenuTransport
    {
        public MenuTransportKind Kind => MenuTransportKind.DirectSocket;
        public string Label => "Synthetic gated transport";
        int starts;
        public int Starts => Volatile.Read(ref starts);
        public Func<bool>? Permission;
        public Action<ConnectionUpdate>? Status;
        Action<SocketMessage>? message;

        public Task RunAsync(
            GameProcess game,
            Action<ConnectionUpdate> status,
            Action<SocketMessage> message,
            CancellationToken token
        ) => throw new Exception("Observer omitted discovery permission");

        public async Task RunAsync(
            GameProcess game,
            Action<ConnectionUpdate> status,
            Action<SocketMessage> message,
            Func<bool> canDiscoverSession,
            CancellationToken token
        )
        {
            Permission = canDiscoverSession;
            Status = status;
            this.message = message;
            Interlocked.Increment(ref starts);
            await Task.Delay(Timeout.Infinite, token);
        }

        public void Event(string type, object payload) =>
            message!(new(DateTimeOffset.UtcNow, JsonSerializer.Serialize(new { messageType = type, payload })));

        public void Screen(string screen) => Event("SetGlueScreen", new { screen });
    }

    static async Task VerifyActivationCancellation(Action<bool, string> check)
    {
        foreach (string change in new[] { "disable", "leave browser", "disconnect" })
        {
            var session = new Session(new Concurrency(), 0, 0);
            var reader = new Reader();
            int creations = 0;
            var firstStarted = Signal();
            var firstCancelled = Signal();
            var callbackStarted = Signal();
            var secondStarted = Signal();
            using var releaseCleanup = new ManualResetEventSlim(false);
            using var releaseCallback = new ManualResetEventSlim(false);
            using var blockSecond = new ManualResetEventSlim(false);
            CancellationTokenRegistration registration = default;
            int callbackAcquiredGate = 0,
                cleanupTokenUsable = 0,
                callbackTokenUsable = 0;
            Task transition = Task.CompletedTask;
            await using var observer = new MenuObserver(
                Capture,
                (_, status, message, token) => session.Run(status, message, token),
                _ =>
                {
                    Interlocked.Increment(ref creations);
                    return reader;
                },
                TimeSpan.FromMilliseconds(10)
            );
            reader.StepBody = (step, token) =>
            {
                if (step != 1)
                {
                    secondStarted.TrySetResult();
                    blockSecond.Wait(token);
                    return reader.Snapshot();
                }
                // The callback deliberately survives Step. Cancellation must
                // neither hold the observer gate nor dispose its source until
                // this callback and the read's own cleanup have both finished.
                registration = token.Register(() =>
                {
                    bool acquired = Task.Run(() => observer.Snapshot).Wait(TimeSpan.FromSeconds(5));
                    Volatile.Write(ref callbackAcquiredGate, acquired ? 1 : 0);
                    callbackStarted.TrySetResult();
                    if (!releaseCallback.Wait(TimeSpan.FromSeconds(5)))
                        throw new TimeoutException("Cancellation callback cleanup timed out");
                    Volatile.Write(ref callbackTokenUsable, token.WaitHandle.WaitOne(0) ? 1 : 0);
                });
                firstStarted.TrySetResult();
                try
                {
                    if (!token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)))
                        throw new TimeoutException("In-flight identity read was not cancelled");
                    token.ThrowIfCancellationRequested();
                    throw new Exception("Cancelled wait did not cancel its token");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    firstCancelled.TrySetResult();
                    if (!releaseCleanup.Wait(TimeSpan.FromSeconds(5)))
                        throw new TimeoutException("Identity read cleanup timed out");
                    Volatile.Write(ref cleanupTokenUsable, token.WaitHandle.WaitOne(0) ? 1 : 0);
                    throw;
                }
            };
            try
            {
                observer.IdentityEnabled = true;
                observer.Observe(1, 1, "fixture.exe", "fixture");
                await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                transition = Task.Run(() =>
                {
                    switch (change)
                    {
                        case "disable":
                            observer.IdentityEnabled = false;
                            break;
                        case "leave browser":
                            session.Screen("LOADING_SCREEN");
                            break;
                        case "disconnect":
                            session.Status(false);
                            break;
                    }
                });
                await firstCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                check(
                    callbackAcquiredGate == 1
                        && reader.Reads.Active == 1
                        && observer.Listings.All(row => row.Sha1 == null),
                    $"{change} cancels the in-flight read and clears evidence without holding the observer gate during callbacks"
                );
                switch (change)
                {
                    case "disable":
                        observer.IdentityEnabled = true;
                        break;
                    case "leave browser":
                        session.Event("ExitedGame", new { });
                        session.List();
                        break;
                    case "disconnect":
                        session.Status(true);
                        session.List();
                        break;
                }
                check(
                    await Task.WhenAny(secondStarted.Task, Task.Delay(60)) != secondStarted.Task
                        && reader.Disposals == 0,
                    $"{change} followed by immediate reactivation waits for the previous read's cleanup"
                );
                releaseCleanup.Set();
                await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                check(
                    cleanupTokenUsable == 1 && reader.Reads.Maximum == 1 && creations == 1 && reader.Disposals == 0,
                    $"{change} preserves the token through read cleanup and resumes the cached reader without overlap or fault backoff"
                );
                releaseCallback.Set();
                await transition.WaitAsync(TimeSpan.FromSeconds(5));
                registration.Dispose();
                check(
                    callbackTokenUsable == 1,
                    $"{change} retains the old cancellation source until callbacks finish after the next activation starts"
                );
                await observer.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
                check(
                    reader.Disposals == 1
                        && reader.Reads.Active == 0
                        && reader.Steps == 2
                        && observer.IdentityBytes == 20
                        && observer.IdentityAttemptedBytes == 32,
                    $"{change} preserves cancelled-read byte totals and StopAsync disposes the serial reader once"
                );
            }
            finally
            {
                releaseCleanup.Set();
                releaseCallback.Set();
                blockSecond.Set();
                await transition.WaitAsync(TimeSpan.FromSeconds(5));
                registration.Dispose();
            }
        }
    }

    sealed class Concurrency
    {
        public int Active,
            Maximum,
            Starts;

        public void Enter()
        {
            int active = Interlocked.Increment(ref Active);
            Interlocked.Increment(ref Starts);
            int prior;
            do
            {
                prior = Volatile.Read(ref Maximum);
                if (active <= prior)
                    return;
            } while (Interlocked.CompareExchange(ref Maximum, active, prior) != prior);
        }
    }

    sealed class Session
    {
        readonly Concurrency concurrency;
        readonly long bytes,
            attempted;
        Action<ConnectionUpdate>? status;
        Action<SocketMessage>? message;
        public readonly TaskCompletionSource Started = Signal(),
            Cancelled = Signal(),
            ReleaseCleanup = Signal();
        public CancellationToken Token;

        public Session(Concurrency concurrency, long bytes, long attempted, bool holdCleanup = false)
        {
            this.concurrency = concurrency;
            this.bytes = bytes;
            this.attempted = attempted;
            if (!holdCleanup)
                ReleaseCleanup.TrySetResult();
        }

        public async Task Run(Action<ConnectionUpdate> status, Action<SocketMessage> message, CancellationToken token)
        {
            this.status = status;
            this.message = message;
            Token = token;
            concurrency.Enter();
            try
            {
                Status(true);
                List();
                Started.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                Cancelled.TrySetResult();
                await ReleaseCleanup.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                Interlocked.Decrement(ref concurrency.Active);
            }
        }

        public void Status(bool connected) =>
            status!(new(connected, "Fixture transport", DiscoveryBytes: bytes, DiscoveryAttemptedBytes: attempted));

        public void Event(string type, object payload) =>
            message!(new(DateTimeOffset.UtcNow, JsonSerializer.Serialize(new { messageType = type, payload })));

        public void Screen(string screen) => Event("SetGlueScreen", new { screen });

        public void List() =>
            Event(
                "GameList",
                new
                {
                    games = new[]
                    {
                        new
                        {
                            id = 1,
                            name = "Fixture lobby",
                            mapFile = "Maps/Fixture.w3x",
                            mapProperties = new { playerHost = "FixtureHost", mapName = "Fixture map" },
                        },
                    },
                }
            );
    }

    sealed class Reader : IIdentityObservationReader
    {
        public readonly Concurrency Reads = new();
        int steps,
            disposals;
        long bytes,
            attempted;
        public int Steps => Volatile.Read(ref steps);
        public int Disposals => Volatile.Read(ref disposals);
        public long BytesRead => Interlocked.Read(ref bytes);
        public long AttemptedBytes => Interlocked.Read(ref attempted);
        public Func<int, CancellationToken, IdentityReadSnapshot>? StepBody;
        GameListing[] rows = [];
        public GameListing[] Rows => Volatile.Read(ref rows);

        public IdentityReadSnapshot Step(IReadOnlyList<GameListing> listings, CancellationToken token)
        {
            Volatile.Write(ref rows, listings.ToArray());
            return Step(token);
        }

        public IdentityReadSnapshot Step(CancellationToken token)
        {
            Reads.Enter();
            try
            {
                int step = Interlocked.Increment(ref steps);
                Interlocked.Add(ref bytes, 10);
                Interlocked.Add(ref attempted, 16);
                return StepBody?.Invoke(step, token) ?? Snapshot();
            }
            finally
            {
                Interlocked.Decrement(ref Reads.Active);
            }
        }

        public IdentityReadSnapshot Snapshot() =>
            new(
                [new(new("Maps/Fixture.w3x", "FixtureHost", new string('a', 40), ""), DateTimeOffset.UtcNow)],
                BytesRead,
                0,
                "Fixture identity",
                AttemptedBytes
            );

        public void Dispose() => Interlocked.Increment(ref disposals);
    }
}
