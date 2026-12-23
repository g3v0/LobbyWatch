using System.Diagnostics;
using System.Text.Json;
using Wc3.SimpleApi;

internal static class ListingLifetimeTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool condition, string name)
        {
            if (!condition)
                throw new Exception(name);
            checks++;
            Console.WriteLine("PASS " + name);
        }
        var now = DateTimeOffset.UtcNow;
        var tracker = new ListingTracker();
        const string path = "Maps/Download/Fixture.w3x",
            host = "FixtureHost";
        string Message(string type, object payload) => JsonSerializer.Serialize(new { messageType = type, payload });
        var activity = new ListingTracker();
        string Counts(int count) =>
            Message(
                "GameList",
                new
                {
                    games = new[]
                    {
                        new
                        {
                            id = 3,
                            mapFile = path,
                            mapProperties = new { playerHost = host },
                            currentPlayers = count,
                            maxPlayers = 8,
                        },
                    },
                }
            );
        void CountUpdate(int count, int seconds) =>
            activity.Apply(
                Message("GameListUpdate", new { game = new { id = 3, currentPlayers = count } }),
                now.AddSeconds(seconds)
            );
        activity.Apply(Counts(1), now);
        CountUpdate(3, 2);
        CountUpdate(2, 4);
        activity.Apply(Counts(4), now.AddSeconds(7));
        CountUpdate(4, 8);
        CountUpdate(1, 21);
        Check(
            activity.Listings.Single().Activity is { ObservedSeconds: 21, PeakPlayers: 4, Joins: 4, Attended: true },
            "full and partial refreshes preserve peak and positive changes without double counting the host"
        );
        activity.Apply(
            Message("GameListUpdate", new { game = new { id = 3, mapFile = "Next.w3x" } }),
            now.AddSeconds(26)
        );
        Check(
            activity.Listings.Single().Activity == default,
            "a different listing cannot inherit the previous player count or time"
        );
        activity.Apply(Counts(9), now.AddSeconds(28));
        Check(!activity.Listings.Single().Activity.Attended, "impossible occupancy cannot grant attendance");
        string full = Message(
            "GameList",
            new
            {
                games = new[]
                {
                    new
                    {
                        id = 7,
                        name = "Fixture",
                        mapFile = path,
                        mapProperties = new { mapName = "Test", playerHost = host },
                    },
                },
            }
        );
        tracker.Apply(full, now);
        var row = tracker.Listings.Single();
        var originalSnapshot = tracker.Listings;
        Check(ReferenceEquals(originalSnapshot, tracker.Listings), "unchanged listings reuse their snapshot");
        try
        {
            ((IList<GameListing>)originalSnapshot)[0] = row with { Id = 99 };
            throw new Exception("Mutable snapshot exposed");
        }
        catch (NotSupportedException)
        {
            Check(tracker.Listings.Single().Id == 7, "snapshot cannot be modified through a mutable interface");
        }
        Check(row.ConnectionId.Length == 32 && row.Generation > 0, "listing has explicit connection and incarnation");
        tracker.Apply(
            Message(
                "GameListUpdate",
                new
                {
                    game = new
                    {
                        id = 7,
                        mapFile = path,
                        currentPlayers = 3,
                    },
                }
            ),
            now.AddSeconds(1)
        );
        Check(
            !ReferenceEquals(originalSnapshot, tracker.Listings) && originalSnapshot.Single().Players == null,
            "updates replace the snapshot without changing a prior snapshot"
        );
        Check(
            tracker.Listings.Single() is { Host: host, Players: 3 }
                && tracker.Listings.Single().Generation == row.Generation,
            "partial map-path update preserves absent host and generation"
        );
        tracker.Apply(
            Message(
                "GameListUpdate",
                new { game = new { id = 7, mapProperties = new { mapName = "New display name" } } }
            ),
            now.AddSeconds(2)
        );
        Check(
            tracker.Listings.Single().MapName == "New display name" && tracker.Listings.Single().MapFile == path,
            "partial map-properties update merges absent path and host"
        );
        var candidate = new MapCandidate(path, host, new string('a', 40), "00000000000000000000000000");
        var proof = new NativeListingProof(
            7,
            row.ConnectionId,
            row.Generation,
            "synthetic-fixture-only",
            0x10000,
            0x20000,
            candidate,
            now.AddSeconds(3)
        );
        var evidence = new MapEvidence(candidate, now.AddSeconds(3), proof);
        Check(
            tracker.Associate([evidence], now.AddSeconds(3)).Single().NativeBindingVerified,
            "only a matching native proof can mark an ID binding"
        );
        var associated = tracker.Associate([evidence], now.AddSeconds(3)).Single();
        Check(
            associated.NativeBinding == proof && !(associated with { NativeBinding = null }).NativeBindingVerified,
            "exported association retains its native profile and cannot claim binding without proof"
        );
        Check(
            !tracker.Associate([new(candidate, now.AddSeconds(3))], now.AddSeconds(3)).Single().NativeBindingVerified,
            "matching host/path alone never produces an ID binding"
        );
        var wrongId = new NativeListingProof(
            8,
            row.ConnectionId,
            row.Generation,
            "fixture",
            0x10000,
            0x20000,
            candidate,
            now.AddSeconds(3)
        );
        Check(
            tracker.Associate([evidence with { NativeBinding = wrongId }], now.AddSeconds(3)).Single().Sha1 == null,
            "proof from another listing ID is rejected"
        );
        var otherConnection = new NativeListingProof(
            7,
            Guid.NewGuid().ToString("N"),
            row.Generation,
            "fixture",
            0x10000,
            0x20000,
            candidate,
            now.AddSeconds(3)
        );
        Check(
            tracker.Associate([evidence with { NativeBinding = otherConnection }], now.AddSeconds(3)).Single().Sha1
                == null,
            "proof from another socket connection is rejected"
        );
        Check(
            tracker
                .Associate(
                    [evidence with { Candidate = candidate with { Sha1 = new string('b', 40) } }],
                    now.AddSeconds(3)
                )
                .Single()
                .Sha1 == null,
            "native proof cannot certify a substituted digest"
        );
        Check(
            tracker
                .Associate(
                    [evidence with { Candidate = candidate with { Path = path.Replace('/', '\\') } }],
                    now.AddSeconds(3)
                )
                .Single()
                .Sha1 == null,
            "native evidence cannot substitute even a normalized-equivalent path while retaining the old proof"
        );
        Check(
            tracker
                .Associate([evidence with { Candidate = candidate with { Host = "OtherHost" } }], now.AddSeconds(3))
                .Single()
                .Sha1 == null,
            "native proof cannot certify a substituted host"
        );
        Check(
            tracker.Associate([evidence with { ObservedUtc = now.AddSeconds(4) }], now.AddSeconds(4)).Single().Sha1
                == null,
            "native evidence cannot refresh its timestamp without a new proof"
        );
        Check(
            !(associated with { Sha1 = new string('b', 40) }).NativeBindingVerified,
            "public association digest replacement cannot preserve verified binding"
        );
        Check(
            !(
                associated with
                {
                    Listing = associated.Listing with { MapFile = "Maps/Download/Other.w3x" },
                }
            ).NativeBindingVerified,
            "public association path replacement cannot preserve verified binding"
        );
        Check(
            !(associated with { Listing = associated.Listing with { Host = "OtherHost" } }).NativeBindingVerified,
            "public association host replacement cannot preserve verified binding"
        );
        Check(
            !(associated with { EvidenceUtc = now.AddSeconds(4) }).NativeBindingVerified,
            "public association time replacement cannot preserve verified binding"
        );
        Check(
            !new ListingAssociation(
                row,
                AssociationStatus.ListingIdBound,
                candidate.Sha1,
                "claimed",
                now.AddSeconds(3)
            ).NativeBindingVerified,
            "a bare ID-bound status without a native proof cannot certify an association"
        );
        Check(
            (
                associated with
                {
                    Listing = associated.Listing with { MapFile = path.Replace('/', '\\') },
                }
            ).NativeBindingVerified,
            "association presentation permits normalized path spelling without changing the proof's captured candidate"
        );
        var mixed = tracker.Associate([evidence, new(candidate, now.AddSeconds(4))], now.AddSeconds(4)).Single();
        Check(
            mixed.NativeBindingVerified && mixed.EvidenceUtc == proof.ObservedUtc,
            "a newer heuristic read cannot refresh the timestamp attached to a native binding"
        );
        var remove = Message("GameListRemove", new { game = new { id = 7 } });
        var closed = now.AddSeconds(4);
        tracker.SetVisibleRows(new HashSet<int> { 7 });
        tracker.Apply(remove, closed);
        Check(
            tracker.Listings.Count == 0
                && tracker.Associate([evidence], closed).Length == 0
                && tracker.RemovedRow(7) == associated.Listing,
            "only the last updated identity survives outside live listings and hash matches"
        );
        tracker.Apply(remove, closed.AddMilliseconds(750));
        tracker.Apply(Message("GameList", new { games = Array.Empty<object>() }), closed.AddSeconds(60));
        Check(
            tracker.RemovedRow(7) == associated.Listing,
            "repeat removals and full lists cannot age out a visible row"
        );
        tracker.SetVisibleRows(new HashSet<int>());
        Check(tracker.RemovedRow(7) == null, "a measured disappearance clears a closing identity");
        tracker.SetVisibleRows(new HashSet<int> { 7 });
        tracker.Apply(full, now.AddSeconds(5));
        Check(tracker.Listings.Single().Generation != row.Generation, "reused ID gets a new generation");
        Check(
            tracker.Associate([evidence with { ObservedUtc = now.AddSeconds(6) }], now.AddSeconds(6)).Single().Sha1
                == null,
            "fresh timestamp cannot rescue proof from previous ID generation"
        );
        Check(
            tracker
                .Associate([new(candidate, now.AddSeconds(6), null, now.AddSeconds(3))], now.AddSeconds(6))
                .Single()
                .Sha1 == null,
            "unchanged reread cannot re-age old heuristic evidence for new listing"
        );
        row = tracker.Listings.Single();
        tracker.Apply(
            Message(
                "GameListUpdate",
                new { game = new { id = 7, mapProperties = new { playerHost = "ReplacementHost" } } }
            ),
            now.AddSeconds(7)
        );
        Check(
            tracker.Listings.Single().Generation != row.Generation && tracker.Listings.Single().MapFile == path,
            "changed host invalidates incarnation without losing omitted map path"
        );
        tracker.Apply(remove, now.AddSeconds(7));
        tracker.Apply(full, now.AddSeconds(7));
        Check(tracker.RemovedRow(7) == null, "immediate reuse clears the old closing identity");
        tracker.Apply(remove, now.AddSeconds(7));
        tracker.Reset();
        Check(tracker.RemovedRow(7) == null, "a reset clears closing identities");
        tracker.Apply(full, now.AddSeconds(8));
        Check(
            tracker.Listings.Single().ConnectionId != row.ConnectionId,
            "disconnect invalidates connection identity even when native IDs repeat"
        );
        using var process = Process.GetCurrentProcess();
        var self = GameProcess.Capture(process.Id, process.StartTime.ToUniversalTime().Ticks, Environment.ProcessPath!);
        using (var reader = new MapIdentityReader(self))
        {
            var snapshot = reader.Step(CancellationToken.None);
            Check(
                snapshot.Evidence.Count == 0 && reader.AttemptedBytes == 0,
                "unsupported native mapping performs zero process-memory reads by default"
            );
        }
        using (var reader = new MapIdentityReader(self, false))
        {
            var noListing = reader.Step(CancellationToken.None);
            var emptyListings = reader.Step([], CancellationToken.None);
            Check(
                noListing.Evidence.Count == 0
                    && emptyListings.Evidence.Count == 0
                    && reader.AttemptedBytes == 0
                    && reader.BytesRead == 0,
                "legacy false constructor uses the supported reader without attempting any memory reads for absent listings"
            );
        }
        using (var memory = new Wc3.SimpleApi.ReadOnlyMemory(self))
        {
            Check(
                memory.Read(0, 128).Length == 0 && memory.AttemptedBytes == 128 && memory.BytesRead == 0,
                "failed reads consume attempted-byte budget"
            );
            long before = memory.AttemptedBytes;
            memory.Slice((_, _) => false, true, CancellationToken.None, 32, 100, privateOnly: true);
            Check(memory.AttemptedBytes - before is > 0 and <= 32, "slice strictly respects remaining byte budget");
            before = memory.AttemptedBytes;
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try
            {
                memory.Slice((_, _) => false, true, cancelled.Token, 32, 100);
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException) { }
            Check(memory.AttemptedBytes == before, "cancelled slice performs no further reads");
        }
        HostHistoryTests.Run(Check);
        Console.WriteLine($"{checks} listing lifetime and memory-budget checks passed.");
    }
}
