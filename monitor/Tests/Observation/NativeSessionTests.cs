using System.Buffers.Binary;
using System.ComponentModel;
using Wc3.SimpleApi;

internal static class NativeSessionTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool value, string description)
        {
            if (!value)
                throw new Exception(description);
            checks++;
            Console.WriteLine("PASS " + description);
        }
        const ulong module = 0x140000000,
            root = 0x200000000,
            session = 1234567890123456789;
        var profile = new NativeBuildProfile("synthetic", module, Warcraft24371Layouts.Instance);
        var game = new GameProcess(123, 456, @"C:\Synthetic\Warcraft III.exe", NativeBuildProfile.SupportedVersion);
        bool Identity(
            string version = NativeBuildProfile.SupportedVersion,
            long length = NativeBuildProfile.SupportedFileSize,
            string hash = NativeBuildProfile.SupportedSha256,
            ulong address = module,
            int size = (int)NativeBuildProfile.SupportedImageSize
        ) => NativeBuildProfile.MatchesBuildIdentity(version, length, hash, address, size);
        Check(Identity(), "native profile accepts the exact version, SHA-256, file length and module bounds");
        Check(!Identity(version: "3.0.1.24372"), "native profile refuses an unknown version");
        Check(!Identity(hash: new string('a', 64)), "matching version cannot bypass the executable SHA-256 pin");
        Check(
            !Identity(length: NativeBuildProfile.SupportedFileSize - 1),
            "native profile refuses an unexpected executable length"
        );
        Check(
            !Identity(size: (int)NativeBuildProfile.SupportedImageSize - 4096),
            "native profile refuses unexpected loaded-image bounds"
        );
        Check(!Identity(address: module + 1), "native profile requires an aligned module base");
        Check(
            !Identity(address: 0x7fffffff0000),
            "native profile rejects a module that crosses the user-address limit"
        );
        Check(
            profile.ContainsRva(profile.Layouts.Menu.RootRva, 8)
                && !profile.ContainsRva(NativeBuildProfile.SupportedImageSize - 4, 8),
            "profile-relative reads must fit wholly inside the module"
        );
        Check(
            !NativeBuildProfile.IsUserPointer(0)
                && !NativeBuildProfile.IsUserPointer(ulong.MaxValue)
                && !NativeBuildProfile.IsUserPointer(0x7fffffffffff, 2),
            "null, sentinel and overflowing native pointers are rejected"
        );

        using (var cef = new CefSelectedListingReader(game))
        {
            var denied = cef.Read(new(false, []) { CreateGame = true }, default);
            Check(
                denied.LocalMap == null && cef.Samples == 0 && cef.AttemptedBytes == 0,
                "Create Game request without browser permission stops before process discovery"
            );
        }

        var valid = new FakeMemory(profile, root, session);
        int resolves = 0,
            opens = 0;
        long clock = 0;
        var sessionLeases = new List<FakeMemory>();
        using (
            var discovery = new NativeSessionDiscovery(
                game,
                _ =>
                {
                    resolves++;
                    return NativeProfileResolution.Ready(profile, "synthetic profile");
                },
                _ =>
                {
                    var lease = ++opens == 1 ? valid : new FakeMemory(profile, root, valid.Token);
                    sessionLeases.Add(lease);
                    return lease;
                },
                _ => { },
                () => clock
            )
        )
        {
            Check(
                discovery.Advance(CancellationToken.None).Single()
                    == session.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "native session comes from the verified root and scalar token"
            );
            Check(
                discovery.AttemptedBytes == 96 && discovery.BytesRead == 96 && valid.Requests.All(r => r.Length <= 32),
                "native discovery makes only six exact reads totaling 96 bytes"
            );
            Check(
                valid.Disposals == 1,
                "successful discovery releases its memory handle before returning the cached token"
            );
            bool cached = true;
            for (int i = 0; i < 10; i++)
                cached &= discovery.Cached.Count == 1;
            Check(
                cached && discovery.AttemptedBytes == 96 && resolves == 1 && opens == 1,
                "cached reconnects do not scan, reread memory or rehash the executable"
            );
            Check(
                !discovery.Detail.Contains(session.ToString(), StringComparison.Ordinal),
                "native discovery status never exposes the session token"
            );
            discovery.Reject("unrelated");
            Check(discovery.Cached.Count == 1, "rejecting an unrelated candidate preserves the current session");
            discovery.Reject(session.ToString());
            valid.Token++;
            Check(
                discovery.Advance(CancellationToken.None).Length == 0
                    && discovery.AttemptedBytes == 96
                    && discovery.FailureReason == ObservationFailureReason.SessionRejected,
                "rejected session respects its retry cooldown"
            );
            clock += NativeRetryGate.DelayMilliseconds;
            Check(
                discovery.Cached.Count == 0
                    && discovery.Advance(CancellationToken.None).Single() == valid.Token.ToString()
                    && resolves == 1
                    && opens == 2
                    && discovery.AttemptedBytes == 192,
                "rejected session rechecks the native chain within a fresh 96 byte budget"
            );
            Check(
                sessionLeases.All(lease => lease.Disposals == 1),
                "retry closes its fresh memory handle while preserving cumulative counters"
            );
        }
        Check(
            sessionLeases.All(lease => lease.Disposals == 1),
            "disposing discovery never re-disposes completed memory leases"
        );

        int unknownResolves = 0,
            unknownOpens = 0;
        using (
            var unknown = new NativeSessionDiscovery(
                game,
                _ =>
                {
                    unknownResolves++;
                    return new NativeProfileResolution(
                        null,
                        ObservationFailureReason.UnsupportedBuild,
                        "Unsupported exact build"
                    );
                },
                _ =>
                {
                    unknownOpens++;
                    throw new Exception("No read allowed");
                },
                _ => { }
            )
        )
        {
            for (int i = 0; i < 5; i++)
                unknown.Advance(CancellationToken.None);
            Check(
                unknownResolves == 1
                    && unknownOpens == 0
                    && unknown.IsExhausted
                    && unknown.IsTerminal
                    && unknown.FailureReason == ObservationFailureReason.UnsupportedBuild
                    && unknown.Detail == "Unsupported exact build",
                "unsupported builds fail closed without a browser or game-memory scan"
            );
        }
        using (
            var outside = new NativeSessionDiscovery(
                game,
                _ =>
                    NativeProfileResolution.Ready(
                        new NativeBuildProfile("synthetic", ulong.MaxValue, Warcraft24371Layouts.Instance),
                        "synthetic"
                    ),
                _ => throw new Exception("No read allowed"),
                _ => { }
            )
        )
            Check(
                outside.Advance(CancellationToken.None).Length == 0
                    && outside.AttemptedBytes == 0
                    && outside.IsTerminal
                    && outside.FailureReason == ObservationFailureReason.BuildMismatch,
                "invalid profile module range is terminal before a memory reader opens"
            );

        Check(
            NativeProfileResolution.Failure(new IOException("private path")).FailureReason
                == ObservationFailureReason.IoUnavailable
                && !NativeProfileResolution.Failure(new IOException("private path")).Detail.Contains("private path"),
            "temporary I/O failure is classified without leaking exception details"
        );
        Check(
            NativeProfileResolution.Failure(new Win32Exception(5)).FailureReason
                == ObservationFailureReason.AccessDenied
                && !NativeProfileResolution.Failure(new Win32Exception(5)).IsTerminal,
            "access denial is a retryable structured failure without elevation"
        );
        Check(
            NativeProfileResolution.Failure(new GameProcessChangedException()).IsTerminal
                && NativeProfileResolution.Failure(new NativeBuildMismatchException()).IsTerminal,
            "process replacement and build mismatch remain terminal"
        );
        var invalidState = NativeProfileResolution.Failure(new InvalidDataException("private native detail"));
        Check(
            NativeProfileResolution.IsExpectedFailure(new InvalidDataException())
                && invalidState.FailureReason == ObservationFailureReason.NativeStateUnavailable
                && !invalidState.IsTerminal
                && !invalidState.Detail.Contains("private native detail"),
            "invalid native data is a handled retryable failure with a redacted structured reason"
        );

        long nativeStateClock = 0;
        int nativeStateResolves = 0,
            nativeStateOpens = 0;
        var changingNative = new FakeMemory(profile, root, session) { BadVTable = 0 };
        using (
            var recovering = new NativeSessionDiscovery(
                game,
                _ =>
                {
                    nativeStateResolves++;
                    return NativeProfileResolution.Ready(profile);
                },
                _ => ++nativeStateOpens == 1 ? changingNative : new FakeMemory(profile, root, session),
                _ => { },
                () => nativeStateClock
            )
        )
        {
            Check(
                recovering.Advance(CancellationToken.None).Length == 0
                    && recovering.FailureReason == ObservationFailureReason.NativeStateUnavailable
                    && !recovering.IsTerminal
                    && recovering.AttemptedBytes == 40,
                "invalid native ownership is withheld as a retryable state instead of escaping discovery"
            );
            Check(
                changingNative.Disposals == 1,
                "invalid native ownership releases the read handle during retry cooldown"
            );
            changingNative.BadVTable = -1;
            for (int i = 0; i < 25; i++)
                recovering.Advance(CancellationToken.None);
            nativeStateClock = NativeRetryGate.DelayMilliseconds - 1;
            recovering.Advance(CancellationToken.None);
            Check(
                recovering.AttemptedBytes == 40 && nativeStateResolves == 1 && nativeStateOpens == 1,
                "restored native ownership cannot bypass the invalid-state cooldown"
            );
            nativeStateClock++;
            Check(
                recovering.Advance(CancellationToken.None).Single() == session.ToString()
                    && recovering.AttemptedBytes == 136
                    && recovering.FailureReason == ObservationFailureReason.None
                    && nativeStateResolves == 1
                    && nativeStateOpens == 2,
                "invalid native ownership recovers with a fresh handle after cooldown without rehashing"
            );
        }

        long retryClock = 0;
        int retryResolves = 0,
            retryOpens = 0;
        using (
            var recovering = new NativeSessionDiscovery(
                game,
                _ =>
                    ++retryResolves == 1
                        ? new(null, ObservationFailureReason.IoUnavailable, "Synthetic temporary failure")
                        : NativeProfileResolution.Ready(profile),
                _ =>
                {
                    retryOpens++;
                    return new FakeMemory(profile, root, session);
                },
                _ => { },
                () => retryClock
            )
        )
        {
            Check(
                recovering.Advance(CancellationToken.None).Length == 0
                    && !recovering.IsTerminal
                    && recovering.FailureReason == ObservationFailureReason.IoUnavailable,
                "temporary profile failure remains recoverable"
            );
            for (int i = 0; i < 25; i++)
                recovering.Advance(CancellationToken.None);
            retryClock = NativeRetryGate.DelayMilliseconds - 1;
            recovering.Advance(CancellationToken.None);
            Check(
                retryResolves == 1 && retryOpens == 0 && recovering.AttemptedBytes == 0,
                "rapid polls cannot bypass profile recovery cooldown or open native memory"
            );
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                try
                {
                    recovering.Advance(cancellation.Token);
                    throw new Exception("Cancellation ignored");
                }
                catch (OperationCanceledException)
                {
                    Check(
                        retryResolves == 1 && retryOpens == 0,
                        "cancellation during retry cooldown does no resolution or memory work"
                    );
                }
            }
            retryClock++;
            Check(
                recovering.Advance(CancellationToken.None).Single() == session.ToString()
                    && retryResolves == 2
                    && retryOpens == 1
                    && recovering.AttemptedBytes == 96
                    && recovering.FailureReason == ObservationFailureReason.None,
                "temporary profile failure recovers on the same observation after the monotonic cooldown"
            );
        }
        retryClock = 0;
        int openAttempts = 0;
        using (
            var recovering = new NativeSessionDiscovery(
                game,
                _ => NativeProfileResolution.Ready(profile),
                _ => ++openAttempts == 1 ? throw new Win32Exception(5) : new FakeMemory(profile, root, session),
                _ => { },
                () => retryClock
            )
        )
        {
            recovering.Advance(CancellationToken.None);
            for (int i = 0; i < 10; i++)
                recovering.Advance(CancellationToken.None);
            Check(
                openAttempts == 1 && recovering.FailureReason == ObservationFailureReason.AccessDenied,
                "failed memory opens are also rate limited"
            );
            retryClock = NativeRetryGate.DelayMilliseconds;
            Check(
                recovering.Advance(CancellationToken.None).Length == 1 && openAttempts == 2,
                "temporary memory access denial can recover without recreating discovery"
            );
        }

        // Exercise MapIdentityReader's real setup state machine using an empty
        // synthetic native collection. No Windows process or file is accessed.
        var listingNow = DateTimeOffset.UtcNow;
        GameListing[] activeRows =
        [
            new(
                7,
                "Fixture",
                "Fixture",
                "Maps/Fixture.w3x",
                "FixtureHost",
                1,
                8,
                1,
                listingNow.AddSeconds(-1),
                listingNow,
                "fixture-connection",
                1
            ),
        ];
        retryClock = 0;
        int mapResolves = 0,
            mapOpens = 0;
        using (
            var reader = new MapIdentityReader(
                game,
                _ =>
                    ++mapResolves == 1
                        ? new(null, ObservationFailureReason.AccessDenied, "Synthetic denial")
                        : NativeProfileResolution.Ready(profile),
                _ =>
                {
                    mapOpens++;
                    return new EmptyListingMemory(profile, root);
                },
                _ => { },
                () => retryClock
            )
        )
        {
            var first = reader.Step(activeRows, CancellationToken.None);
            for (int i = 0; i < 25; i++)
                reader.Step(activeRows, CancellationToken.None);
            Check(
                first.FailureReason == ObservationFailureReason.AccessDenied
                    && first.Retryable
                    && mapResolves == 1
                    && mapOpens == 0,
                "map profile failure stays retryable and frequent steps cannot bypass cooldown"
            );
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                try
                {
                    reader.Step(activeRows, cancellation.Token);
                    throw new Exception("Cancellation ignored");
                }
                catch (OperationCanceledException)
                {
                    Check(mapResolves == 1 && mapOpens == 0, "map retry cooldown honors cancellation before setup");
                }
            }
            retryClock = NativeRetryGate.DelayMilliseconds;
            var recovered = reader.Step(activeRows, CancellationToken.None);
            Check(
                mapResolves == 2
                    && mapOpens == 1
                    && recovered.FailureReason == ObservationFailureReason.None
                    && recovered.AttemptedBytes == 48,
                "map identity setup recovers through the same reader and reaches only its synthetic collection"
            );
        }
        mapResolves = mapOpens = 0;
        using (
            var reader = new MapIdentityReader(
                game,
                _ =>
                {
                    mapResolves++;
                    return new(null, ObservationFailureReason.BuildMismatch, "Synthetic mismatch");
                },
                _ =>
                {
                    mapOpens++;
                    throw new Exception("No memory allowed");
                },
                _ => { },
                () => retryClock
            )
        )
        {
            for (int i = 0; i < 5; i++)
            {
                reader.Step(activeRows, CancellationToken.None);
                retryClock += NativeRetryGate.DelayMilliseconds;
            }
            Check(
                mapResolves == 1 && mapOpens == 0 && !reader.Step(activeRows, CancellationToken.None).Retryable,
                "map build mismatch remains terminal after multiple cooldown intervals"
            );
        }
        retryClock = 0;
        mapResolves = mapOpens = 0;
        using (
            var reader = new MapIdentityReader(
                game,
                _ =>
                {
                    mapResolves++;
                    return NativeProfileResolution.Ready(profile);
                },
                _ => ++mapOpens == 1 ? throw new Win32Exception(5) : new EmptyListingMemory(profile, root),
                _ => { },
                () => retryClock
            )
        )
        {
            reader.Step(activeRows, CancellationToken.None);
            for (int i = 0; i < 10; i++)
                reader.Step(activeRows, CancellationToken.None);
            Check(
                mapResolves == 1 && mapOpens == 1,
                "map memory-open failure does not repeat resolution or access during cooldown"
            );
            retryClock = NativeRetryGate.DelayMilliseconds;
            Check(
                reader.Step(activeRows, CancellationToken.None).AttemptedBytes == 48
                    && mapResolves == 1
                    && mapOpens == 2,
                "map memory-open recovery retains its already verified profile"
            );
        }
        bool mapChanged = false;
        using (
            var reader = new MapIdentityReader(
                game,
                _ => NativeProfileResolution.Ready(profile),
                _ => new EmptyListingMemory(profile, root),
                _ =>
                {
                    if (mapChanged)
                        throw new GameProcessChangedException();
                },
                () => retryClock
            )
        )
        {
            reader.Step(activeRows, CancellationToken.None);
            mapChanged = true;
            var changed = reader.Step(activeRows, CancellationToken.None);
            retryClock += NativeRetryGate.DelayMilliseconds;
            var repeated = reader.Step(activeRows, CancellationToken.None);
            Check(
                changed.FailureReason == ObservationFailureReason.ProcessChanged
                    && !changed.Retryable
                    && repeated.Evidence.Count == 0
                    && repeated.AttemptedBytes == 48,
                "map process replacement invalidates evidence and stops future reads permanently for the pinned reader"
            );
        }
        var mapLeases = new List<EmptyListingMemory>();
        int leaseResolves = 0;
        using (
            var reader = new MapIdentityReader(
                game,
                _ =>
                {
                    leaseResolves++;
                    return NativeProfileResolution.Ready(profile);
                },
                _ =>
                {
                    var lease = new EmptyListingMemory(profile, root);
                    mapLeases.Add(lease);
                    return lease;
                },
                _ => { }
            )
        )
        {
            reader.Step(activeRows, CancellationToken.None);
            Check(
                mapLeases.Count == 1 && mapLeases[0].Disposals == 1,
                "listing step releases its memory handle while keeping the logical reader alive"
            );
            long bytes = reader.AttemptedBytes;
            reader.Step(activeRows, CancellationToken.None);
            Check(
                mapLeases.Count == 1 && reader.AttemptedBytes == bytes,
                "cached listing lookup does not reopen a memory handle or repeat native reads"
            );
            reader.Step([], CancellationToken.None);
            Check(mapLeases.Count == 1, "inactive empty listing step opens no handle");
            reader.Step(activeRows, CancellationToken.None);
            Check(
                mapLeases.Count == 2
                    && mapLeases.All(lease => lease.Disposals == 1)
                    && leaseResolves == 1
                    && reader.AttemptedBytes == bytes * 2,
                "resumed listing lookup opens a fresh short-lived handle and retains profile and byte accounting"
            );
        }
        Check(
            mapLeases.All(lease => lease.Disposals == 1),
            "listing reader disposal cannot double-close a completed handle"
        );
        using (var cancellation = new CancellationTokenSource())
        {
            var lease = new EmptyListingMemory(profile, root) { AfterRead = cancellation.Cancel };
            using var reader = new MapIdentityReader(
                game,
                _ => NativeProfileResolution.Ready(profile),
                _ => lease,
                _ => { }
            );
            try
            {
                reader.Step(activeRows, cancellation.Token);
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException)
            {
                Check(lease.Disposals == 1, "cancelled listing read closes its handle before cancellation escapes");
            }
        }
        {
            var lease = new EmptyListingMemory(profile, root)
            {
                AfterRead = () => throw new IOException("Synthetic read failure"),
            };
            using var reader = new MapIdentityReader(
                game,
                _ => NativeProfileResolution.Ready(profile),
                _ => lease,
                _ => { }
            );
            Check(
                reader.Step(activeRows, CancellationToken.None).Evidence.Count == 0 && lease.Disposals == 1,
                "failed listing read withholds evidence and releases its handle"
            );
        }
        using (var cancellation = new CancellationTokenSource())
        using (
            var interrupted = new NativeSessionDiscovery(
                game,
                _ =>
                {
                    cancellation.Cancel();
                    return NativeProfileResolution.Ready(profile);
                },
                _ => throw new Exception("Cancelled resolution opened memory"),
                _ => { }
            )
        )
        {
            try
            {
                interrupted.Advance(cancellation.Token);
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException)
            {
                Check(interrupted.AttemptedBytes == 0, "cancellation after profile resolution prevents memory access");
            }
        }

        void Reject(FakeMemory fake, string description, long maximum = NativeSessionDiscovery.MaximumBytesPerAdvance)
        {
            using var discovery = new NativeSessionDiscovery(
                game,
                _ => NativeProfileResolution.Ready(profile, "synthetic"),
                _ => fake,
                _ => { }
            );
            Check(
                discovery.Advance(CancellationToken.None).Length == 0
                    && discovery.Cached.Count == 0
                    && discovery.AttemptedBytes <= maximum,
                description
            );
        }
        foreach (ulong badRoot in new ulong[] { 0, ulong.MaxValue, root + 1, 0x7ffffffffff8 })
            Reject(
                new FakeMemory(profile, badRoot, session),
                $"invalid root {badRoot:x} fails before a pointee read",
                8
            );
        for (int index = 0; index < 3; index++)
            Reject(
                new FakeMemory(profile, root, session) { BadVTable = index },
                $"manager vtable {index + 1} must match the pinned module",
                40
            );
        Reject(
            new FakeMemory(profile, root, session) { BadBackPointer = true },
            "manager back-reference must identify the same root",
            40
        );
        foreach (ulong badToken in new ulong[] { 0, ulong.MaxValue, 42 })
            Reject(
                new FakeMemory(profile, root, badToken),
                "zero, sentinel and undersized session values are rejected",
                48
            );
        Reject(
            new FakeMemory(profile, root, session) { SecondRoot = root + 0x10000 },
            "root replacement between snapshots cannot yield a session"
        );
        Reject(
            new FakeMemory(profile, root, session) { SecondToken = session + 1 },
            "token rotation between snapshots cannot yield a mixed session"
        );
        var partial = new FakeMemory(profile, root, session) { FirstReadLength = 7 };
        Reject(partial, "partial native reads cannot form pointers", 8);
        Check(
            partial.BytesRead == 7 && partial.AttemptedBytes == 8,
            "partial native reads report requested and actual bytes separately"
        );
        var failed = new FakeMemory(profile, root, session) { FirstReadLength = 0 };
        Reject(failed, "failed native reads cannot form pointers", 8);
        Check(
            failed.BytesRead == 0 && failed.AttemptedBytes == 8,
            "failed native reads still consume the requested-byte budget"
        );

        using (var cancelled = new CancellationTokenSource())
        using (
            var discovery = new NativeSessionDiscovery(
                game,
                _ => throw new Exception("No resolution allowed"),
                _ => throw new Exception("No read allowed"),
                _ => throw new Exception("No process check allowed")
            )
        )
        {
            cancelled.Cancel();
            try
            {
                discovery.Advance(cancelled.Token);
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException)
            {
                Check(true, "pre-cancelled discovery performs no process, disk or memory work");
            }
        }
        using (var cancelled = new CancellationTokenSource())
        {
            var interruptible = new FakeMemory(profile, root, session) { AfterFirstRead = cancelled.Cancel };
            using var discovery = new NativeSessionDiscovery(
                game,
                _ => NativeProfileResolution.Ready(profile, "synthetic"),
                _ => interruptible,
                _ => { }
            );
            try
            {
                discovery.Advance(cancelled.Token);
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException)
            {
                Check(
                    interruptible.AttemptedBytes == 8 && interruptible.Disposals == 1,
                    "cancellation stops the pointer chain after its current exact read and closes the handle"
                );
            }
        }
        int validations = 0;
        using (
            var changed = new NativeSessionDiscovery(
                game,
                _ => NativeProfileResolution.Ready(profile, "synthetic"),
                _ => new FakeMemory(profile, root, session),
                _ =>
                {
                    if (++validations == 2)
                        throw new IOException("Changed");
                }
            )
        )
            Check(
                changed.Advance(CancellationToken.None).Length == 0 && changed.Cached.Count == 0,
                "process identity is revalidated before exposing the captured token"
            );
        using (
            var denied = new NativeSessionDiscovery(
                game,
                _ => NativeProfileResolution.Ready(profile, "synthetic"),
                _ => throw new Win32Exception(5),
                _ => { }
            )
        )
            Check(
                denied.Advance(CancellationToken.None).Length == 0
                    && denied.AttemptedBytes == 0
                    && denied.Detail.Contains("denied"),
                "native memory access denial stays explicit and requests no elevation"
            );
        bool changedIdentity = false;
        using (
            var cached = new NativeSessionDiscovery(
                game,
                _ => NativeProfileResolution.Ready(profile, "synthetic"),
                _ => new FakeMemory(profile, root, session),
                _ =>
                {
                    if (changedIdentity)
                        throw new IOException("Changed");
                }
            )
        )
        {
            cached.Advance(CancellationToken.None);
            changedIdentity = true;
            Check(
                cached.Cached.Count == 0
                    && cached.AttemptedBytes == 96
                    && cached.Advance(CancellationToken.None).Length == 0,
                "cached token is discarded when its process identity changes"
            );
        }
        bool temporarilyDenied = false;
        retryClock = 0;
        using (
            var cached = new NativeSessionDiscovery(
                game,
                _ => NativeProfileResolution.Ready(profile),
                _ => new FakeMemory(profile, root, session),
                _ =>
                {
                    if (temporarilyDenied)
                        throw new Win32Exception(5);
                },
                () => retryClock
            )
        )
        {
            cached.Advance(CancellationToken.None);
            temporarilyDenied = true;
            Check(
                cached.Cached.Count == 0
                    && !cached.IsTerminal
                    && cached.FailureReason == ObservationFailureReason.AccessDenied,
                "temporary cached-process validation denial invalidates the token without making discovery terminal"
            );
            temporarilyDenied = false;
            cached.Advance(CancellationToken.None);
            Check(cached.AttemptedBytes == 96, "restored access cannot bypass a cached-validation failure cooldown");
            retryClock = NativeRetryGate.DelayMilliseconds;
            Check(
                cached.Advance(CancellationToken.None).Length == 1 && cached.AttemptedBytes == 192,
                "cached-validation access recovery rereads a fresh native session after cooldown"
            );
        }
        var disposableMemory = new FakeMemory(profile, root, session);
        var disposed = new NativeSessionDiscovery(
            game,
            _ => NativeProfileResolution.Ready(profile, "synthetic"),
            _ => disposableMemory,
            _ => { }
        );
        disposed.Advance(CancellationToken.None);
        disposed.Dispose();
        disposed.Dispose();
        try
        {
            disposed.Advance(CancellationToken.None);
            throw new Exception("Disposed reader used");
        }
        catch (ObjectDisposedException)
        {
            Check(disposableMemory.Disposals == 1, "disposed discovery cannot reopen or reuse native memory");
        }
        Console.WriteLine(
            $"{checks} native session checks passed. All sources were synthetic; no game process was accessed."
        );
    }

    // These byte fixtures encode the supported build independently of the reader layouts.
    sealed class EmptyListingMemory(NativeBuildProfile profile, ulong root) : INativeSessionMemory
    {
        public int Disposals;
        public Action? AfterRead;
        public long AttemptedBytes { get; private set; }
        public long BytesRead { get; private set; }

        public byte[] Read(ulong address, int length)
        {
            if (Disposals != 0)
                throw new ObjectDisposedException(nameof(EmptyListingMemory));
            byte[] bytes = new byte[length];
            ulong manager = root + 0x6f0;
            if (address == profile.ModuleBase + 0xdd4b300 && length == 8)
                BinaryPrimitives.WriteUInt64LittleEndian(bytes, root);
            else if (address == manager && length == 8)
                BinaryPrimitives.WriteUInt64LittleEndian(bytes, profile.ModuleBase + 0x2814cb8);
            else if (address == manager + 0x18 && length == 8)
                BinaryPrimitives.WriteUInt64LittleEndian(bytes, root);
            else if (address == manager + 0x218 && length == 24)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(bytes, 128);
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8), root + 0x10000);
            }
            else
                throw new Exception("Unexpected synthetic listing read");
            AttemptedBytes += length;
            BytesRead += length;
            AfterRead?.Invoke();
            return bytes;
        }

        public void Dispose() => Disposals++;
    }

    sealed class FakeMemory(NativeBuildProfile profile, ulong root, ulong token) : INativeSessionMemory
    {
        public ulong Token = token;
        public ulong? SecondRoot,
            SecondToken;
        public int BadVTable = -1,
            FirstReadLength = -1,
            Disposals;
        public bool BadBackPointer;
        public Action? AfterFirstRead;
        public List<(ulong Address, int Length)> Requests = [];
        public long AttemptedBytes { get; private set; }
        public long BytesRead { get; private set; }

        public byte[] Read(ulong address, int length)
        {
            if (Disposals != 0)
                throw new ObjectDisposedException(nameof(FakeMemory));
            Requests.Add((address, length));
            AttemptedBytes += length;
            int ordinal = (Requests.Count - 1) % 6;
            ulong currentRoot = ordinal >= 3 ? SecondRoot ?? root : root;
            byte[] bytes = new byte[length];
            if (address == profile.ModuleBase + 0xdd4b300 && length == 8)
                BinaryPrimitives.WriteUInt64LittleEndian(bytes, currentRoot);
            else if (address == currentRoot + 0x6f0 && length == 32)
            {
                ulong[] tables = [0x2814cb8, 0x2814cd8, 0x2814d78];
                for (int i = 0; i < 3; i++)
                    BinaryPrimitives.WriteUInt64LittleEndian(
                        bytes.AsSpan(i * 8),
                        profile.ModuleBase + tables[i] + (BadVTable == i ? 8ul : 0)
                    );
                BinaryPrimitives.WriteUInt64LittleEndian(
                    bytes.AsSpan(24),
                    BadBackPointer ? currentRoot + 0x1000 : currentRoot
                );
            }
            else if (address == currentRoot + 0x48 && length == 8)
                BinaryPrimitives.WriteUInt64LittleEndian(bytes, ordinal >= 3 ? SecondToken ?? Token : Token);
            else
                throw new Exception("Unexpected synthetic memory read");
            if (Requests.Count == 1 && FirstReadLength >= 0)
                bytes = bytes[..FirstReadLength];
            BytesRead += bytes.Length;
            if (Requests.Count == 1)
                AfterFirstRead?.Invoke();
            return bytes;
        }

        public void Dispose() => Disposals++;
    }
}
