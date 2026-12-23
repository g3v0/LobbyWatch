using System.Buffers.Binary;
using System.Text;
using Wc3.SimpleApi;

// All memory in this suite is synthetic. No process enumeration, native reads,
// game attachment, or real Warcraft files are needed.
internal static class NativeListingTests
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
        static IdentityReadSnapshot Step(Fixture fixture, params GameListing[] rows) =>
            fixture.Reader.Step(rows, CancellationToken.None);
        var f = new Fixture();
        var row = f.Row(7);
        f.Add(7);
        var snapshot = Step(f, row);
        var first = snapshot.Evidence.Single();
        Check(
            first.NativeBinding is { ListingId: 7, ConnectionId: "fixture-session", Generation: 1 }
                && first.NativeBinding.EntryAddress == f.Address(7),
            "exact active bucket member receives listing ID and incarnation proof"
        );
        Check(
            first.NativeBinding!.Candidate == first.Candidate
                && first.NativeBinding.ObservedUtc == first.ObservedUtc
                && first.Candidate.Sha1 == new string('a', 40),
            "native proof binds exact digest and observation time"
        );
        Check(
            snapshot.AttemptedBytes == f.Requests.Sum(r => r.Length)
                && snapshot.AttemptedBytes < 4096
                && f.Requests.All(r => r.Length is 8 or 16 or 24 or 0x300),
            "native lookup uses only bounded pointer, header and record reads"
        );
        int calls = f.Requests.Count;
        f.Now = f.Now.AddSeconds(1);
        f.Digest(7, 0xbb);
        var cached = Step(f, f.Row(7)).Evidence.Single();
        var updated = Step(f, f.Row(7) with { Players = 5, Ping = 201, LastSeenUtc = f.Now }).Evidence.Single();
        Check(
            f.Requests.Count == calls
                && updated.ObservedUtc == first.ObservedUtc
                && updated.NativeBinding == first.NativeBinding,
            "A population or ping update reuses the same listing proof without scheduling another read"
        );
        Check(
            f.Requests.Count == calls
                && cached.ObservedUtc == first.ObservedUtc
                && cached.FirstObservedUtc == first.FirstObservedUtc
                && cached.Candidate == first.Candidate,
            "five-second cache does not reread or silently refresh evidence timestamps"
        );
        f.Now = f.Now.AddSeconds(4);
        var reread = Step(f, f.Row(7)).Evidence.Single();
        Check(
            f.Requests.Count > calls && reread.ObservedUtc == f.Now && reread.Candidate.Sha1 == new string('b', 40),
            "cache expiration requires a fresh native read before changing digest or timestamp"
        );

        f = new();
        f.Add(7);
        row = f.Row(7);
        first = Step(f, row).Evidence.Single();
        calls = f.Requests.Count;
        f.Now = f.Now.AddSeconds(1);
        var newConnection = Step(f, f.Row(7) with { ConnectionId = "replacement-session" }).Evidence.Single();
        Check(
            f.Requests.Count > calls
                && newConnection.NativeBinding!.ConnectionId == "replacement-session"
                && newConnection.ObservedUtc > first.ObservedUtc,
            "new connection never inherits a prior connection proof"
        );
        calls = f.Requests.Count;
        f.Digest(7, 0xbb);
        f.Now = f.Now.AddSeconds(1);
        var newGeneration = Step(f, f.Row(7) with { ConnectionId = "replacement-session", Generation = 2 })
            .Evidence.Single();
        Check(
            f.Requests.Count > calls
                && newGeneration.NativeBinding!.Generation == 2
                && newGeneration.Candidate.Sha1 == new string('b', 40),
            "reused ID and allocation receive a fresh proof for the new generation"
        );
        Check(Step(f).Evidence.Count == 0, "removed listings immediately lose cached identity evidence");
        calls = f.Requests.Count;
        Step(f, f.Row(7));
        Check(f.Requests.Count > calls, "reappearing row cannot resurrect a removed cache entry");

        f = new();
        f.Add(7);
        row = f.Row(8);
        f.SetBucket(8, f.Address(7));
        Check(Step(f, row).Evidence.Count == 0, "same path and host with a different native listing ID is rejected");
        f = new();
        f.Add(7);
        f.Write32(f.Address(7), 0x10, 8);
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "native key and serialized listing ID must both match");
        f = new();
        f.Add(7);
        Check(
            Step(f, f.Row(7) with { MapFile = "Maps/Download/Other.w3x" }).Evidence.Count == 0,
            "same native ID with different UI path is rejected"
        );
        Check(
            Step(f, f.Row(7) with { Host = "OtherHost" }).Evidence.Count == 0,
            "same native ID with different UI host is rejected"
        );

        f = new();
        f.Add(7);
        f.Write32(f.Address(7), 0x1fc, 0);
        Array.Clear(f.Blocks[f.Address(7)], 0x1fc, 20);
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "all-zero advertised digest is rejected");
        f = new();
        f.Add(7);
        f.Digest(7, 255);
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "all-FF advertised digest is rejected");
        f = new();
        f.Add(7);
        Array.Fill(f.Blocks[f.Address(7)], (byte)'x', 0x210, 0xae);
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "unterminated fixed native path is rejected");
        f = new();
        f.Add(7);
        f.Blocks[f.Address(7)][0x210] = 0xc0;
        f.Blocks[f.Address(7)][0x211] = 0xaf;
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "invalid UTF-8 native path is rejected");
        f = new();
        f.Add(7);
        f.Blocks[f.Address(7)][0x2be] = (byte)'\n';
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "control characters in native host are rejected");

        f = new();
        f.Add(7);
        int headers = 0;
        f.BeforeRead = (memory, address, length) =>
        {
            if (address == memory.Manager + 0x218 && ++headers == 2)
                memory.Write64(memory.Manager, 0x228, 2);
        };
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "collection mutation during a lookup invalidates all results");
        f = new();
        f.Add(7);
        int buckets = 0;
        f.BeforeRead = (memory, address, length) =>
        {
            if (address == memory.BucketAddress(7) && ++buckets == 2)
                memory.SetBucket(7, 0);
        };
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "bucket unlink during a lookup invalidates the result");
        f = new();
        f.Add(7);
        int nodes = 0;
        f.BeforeRead = (memory, address, length) =>
        {
            if (address == memory.Address(7) && length == 0x300 && ++nodes == 2)
                memory.Digest(7, 0xbb);
        };
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "record reuse or digest mutation between reads fails closed");
        f = new(1);
        f.Add(7);
        f.Add(8);
        f.Link(8, 7);
        f.SetBucket(7, f.Address(8));
        nodes = 0;
        f.BeforeRead = (memory, address, length) =>
        {
            if (address == memory.Address(7) && length == 0x300 && ++nodes == 2)
                memory.Link(8, null);
        };
        Check(
            Step(f, f.Row(7)).Evidence.Count == 0,
            "intermediate predecessor unlink is detected even when bucket head stays unchanged"
        );

        f = new(1);
        f.Add(8);
        f.Link(8, 8);
        f.SetBucket(7, f.Address(8));
        Check(
            Step(f, f.Row(7)).Evidence.Count == 0 && f.Requests.Count < 12,
            "cycle before matching ID terminates with no proof"
        );
        f = new();
        f.Add(7);
        f.Link(7, 7);
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "self-linked matched record is rejected");
        f = new();
        f.Add(7);
        f.PartialRead = (address, length) => address == f.Address(7) && length == 0x300;
        snapshot = Step(f, f.Row(7));
        Check(
            snapshot.Evidence.Count == 0 && snapshot.ReadFailures == 1 && snapshot.AttemptedBytes > snapshot.BytesRead,
            "partial record read consumes its full attempted budget and cannot yield proof"
        );

        f = new();
        f.Add(7);
        f.Write64(f.Manager, 0x218, 3);
        Check(
            Step(f, f.Row(7)).Evidence.Count == 0 && f.Requests.All(r => r.Address != f.BucketAddress(7)),
            "non-power-of-two bucket count is rejected before bucket access"
        );
        f = new();
        f.Add(7);
        f.Write64(f.Manager, 0x228, 4097);
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "oversized entry count is rejected");
        f = new();
        f.Add(7);
        f.Write64(f.Manager, 0, 123);
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "wrong native manager vtable is rejected");
        f = new();
        f.Add(7);
        f.Write64(f.Manager, 0x18, 0x20010000);
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "manager owned by another root is rejected");
        f = new();
        f.Add(7);
        f.Write64(f.RootPointer, 0, 1);
        Check(
            Step(f, f.Row(7)).Evidence.Count == 0 && f.Requests.Count == 1,
            "invalid root pointer cannot trigger arbitrary follow-up reads"
        );
        f = new();
        f.Add(7);
        f.Write64(f.Manager, 0x220, 0xfffffffffffffff8);
        Check(
            Step(f, f.Row(7)).Evidence.Count == 0 && f.Requests.Count == 4,
            "overflowing or kernel-space bucket array is rejected"
        );

        f = new();
        f.Add(7);
        Check(
            Step(f, f.Row(7) with { LastSeenUtc = f.Now.AddSeconds(-31) }).Evidence.Count == 0 && f.Requests.Count == 0,
            "stale UI listings perform zero native reads"
        );
        Check(
            Step(f, f.Row(7) with { LastSeenUtc = f.Now.AddSeconds(1) }).Evidence.Count == 0 && f.Requests.Count == 0,
            "future UI listings perform zero native reads"
        );
        Check(
            Step(f, f.Row(7), f.Row(7)).Evidence.Count == 0 && f.Requests.Count == 0,
            "duplicate UI listing IDs fail closed before native reads"
        );
        Check(
            Step(f, f.Row(7), f.Row(8) with { ConnectionId = "another-session" }).Evidence.Count == 0
                && f.Requests.Count == 0,
            "mixed connection rows fail closed before native reads"
        );

        f = new();
        f.Add(8);
        Step(f, f.Row(7));
        calls = f.Requests.Count;
        f.Now = f.Now.AddSeconds(1);
        Check(
            Step(f, f.Row(7)).Evidence.Count == 0 && f.Requests.Count == calls,
            "missing ID receives a five-second negative cache instead of repeated polling"
        );
        f.Add(7);
        f.Now = f.Now.AddSeconds(4);
        Check(
            Step(f, f.Row(7)).Evidence.Count == 1 && f.Requests.Count > calls,
            "negative cache expiration permits an exact fresh lookup"
        );
        f = new();
        f.Add(8);
        Step(f, f.Row(7));
        calls = f.Requests.Count;
        f.Add(7);
        Check(
            Step(f, f.Row(7) with { Generation = 2 }).Evidence.Count == 1 && f.Requests.Count > calls,
            "new listing incarnation bypasses old negative cache"
        );
        f = new();
        f.Add(7);
        Step(f, f.Row(7));
        f.Add(8);
        f.Digest(7, 0xbb);
        snapshot = Step(f, f.Row(7), f.Row(8));
        Check(
            snapshot.Evidence.Single(e => e.NativeBinding!.ListingId == 7).Candidate.Sha1 == new string('a', 40),
            "unrelated lobby count change preserves an unexpired ID-bound observation without refreshing its timestamp"
        );
        f.Now = f.Now.AddSeconds(3);
        snapshot = Step(f, f.Row(7), f.Row(8));
        Check(
            snapshot.Evidence.Single(e => e.NativeBinding!.ListingId == 7).Candidate.Sha1 == new string('b', 40),
            "background refresh sees changed bytes before the five-second expiry"
        );

        f = new(1);
        var rows = Enumerable.Range(1, 32).Select(f.Row).ToArray();
        foreach (var item in rows)
            f.Add(item.Id);
        for (int id = 1; id < 32; id++)
            f.Link(id, id + 1);
        f.Link(32, null);
        f.SetBucket(1, f.Address(1));
        snapshot = Step(f, rows);
        Check(
            snapshot.AttemptedBytes <= NativeListingReader.MaximumAttemptedBytesPerStep
                && snapshot.Detail.Contains("budget"),
            "collision-heavy lookup respects the 64 KiB attempted-byte step cap"
        );
        long before = f.Reader.AttemptedBytes;
        snapshot = Step(f, rows);
        Check(
            snapshot.Evidence.Count == 32
                && f.Reader.AttemptedBytes - before <= NativeListingReader.MaximumAttemptedBytesPerStep,
            "bounded lookup resumes remaining rows without losing fresh proofs"
        );
        f = new();
        rows = Enumerable.Range(1, 40).Select(f.Row).ToArray();
        foreach (var item in rows)
            f.Add(item.Id);
        snapshot = Step(f, rows);
        Check(snapshot.Evidence.Count == 32, "at most 32 fresh listing rows are read in a step");
        Check(Step(f, rows).Evidence.Count == 40, "round-robin scheduling reaches rows beyond the first 32");
        f.Now = f.Now.AddSeconds(3);
        snapshot = Step(f, rows.Select(r => r with { LastSeenUtc = f.Now }).ToArray());
        Check(
            snapshot.Evidence.Count == 40 && snapshot.Evidence.Count(e => e.ObservedUtc == f.Now) == 32,
            "refreshing a batch retains the remaining fresh hashes instead of blanking eight rows"
        );
        snapshot = Step(f, rows.Select(r => r with { LastSeenUtc = f.Now }).ToArray());
        Check(
            snapshot.Evidence.Count == 40 && snapshot.Evidence.All(e => e.ObservedUtc == f.Now),
            "remaining hashes refresh before expiry without a visible gap"
        );
        f.Now = f.Now.AddSeconds(3);
        f.Digest(1, 0);
        snapshot = Step(f, rows.Select(r => r with { LastSeenUtc = f.Now }).ToArray());
        snapshot = Step(f, rows.Select(r => r with { LastSeenUtc = f.Now }).ToArray());
        Check(
            snapshot.Evidence.All(e => e.NativeBinding!.ListingId != 1),
            "a rejected refreshed row immediately loses its old proof"
        );

        f = new();
        f.Add(7);
        headers = 0;
        f.BeforeRead = (memory, address, length) =>
        {
            if (address == memory.Manager + 0x218 && ++headers == 2)
                memory.Write64(memory.Manager, 0x228, 2);
        };
        Check(Step(f, f.Row(7)).Evidence.Count == 0, "racing collection still rejects the incomplete snapshot");
        f.BeforeRead = null;
        f.Write64(f.Manager, 0x228, 1);
        Check(
            Step(f, f.Row(7)).Evidence.Count == 1,
            "a transient collection refresh recovers on the next step without negative-caching every row"
        );

        f = new();
        f.Add(7);
        f.Add(8);
        buckets = 0;
        f.BeforeRead = (memory, address, length) =>
        {
            if (address == memory.BucketAddress(7) && ++buckets == 2)
                memory.ElapsedMilliseconds = 51;
        };
        snapshot = Step(f, f.Row(7), f.Row(8));
        Check(
            snapshot.Evidence.Count == 1 && snapshot.Detail.Contains("budget"),
            "elapsed lookup budget stops new rows while reserving final collection validation"
        );
        calls = f.Requests.Count;
        f.BeforeRead = null;
        f.ElapsedMilliseconds = 0;
        Check(
            Step(f, f.Row(7), f.Row(8)).Evidence.Count == 2 && f.Requests.Count > calls,
            "elapsed-budget interruption leaves remaining rows available for a later step"
        );
        f = new();
        f.Add(7);
        Step(f, f.Row(7));
        calls = f.Requests.Count;
        f.ValidateHook = () => throw new IOException("fixture process exited");
        Check(
            Step(f, f.Row(7)).Evidence.Count == 0 && f.Requests.Count == calls,
            "cached proof is withheld when process identity validation fails without another memory read"
        );

        f = new();
        f.Add(7);
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try
            {
                f.Reader.Step([f.Row(7)], cancelled.Token);
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException)
            {
                Check(f.Requests.Count == 0, "pre-cancelled lookup performs no memory reads");
            }
        }
        f = new();
        f.Add(7);
        using (var cancelled = new CancellationTokenSource())
        {
            f.BeforeRead = (_, _, _) => cancelled.Cancel();
            try
            {
                f.Reader.Step([f.Row(7)], cancelled.Token);
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException)
            {
                Check(f.Requests.Count == 1, "cancellation is checked before every individual native read");
            }
        }
        f = new();
        f.Add(7);
        buckets = 0;
        using (var cancelled = new CancellationTokenSource())
        {
            f.BeforeRead = (memory, address, length) =>
            {
                if (address == memory.BucketAddress(7) && ++buckets == 2)
                    cancelled.Cancel();
            };
            try
            {
                f.Reader.Step([f.Row(7)], cancelled.Token);
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException)
            {
                Check(true, "cancellation after a valid row prevents incomplete step publication");
            }
        }
        calls = f.Requests.Count;
        f.BeforeRead = null;
        f.Now = f.Now.AddSeconds(1);
        Check(
            Step(f, f.Row(7)).Evidence.Single().ObservedUtc == f.Now && f.Requests.Count > calls,
            "cancelled step cannot retain a row cached before final collection validation"
        );
        using (var reader = new MapIdentityReader(new(0, 0, "nonexistent-fixture.exe", "unsupported-fixture-build")))
        {
            snapshot = reader.Step(
                [
                    new Fixture().Row(7) with
                    {
                        FirstSeenUtc = DateTimeOffset.UtcNow.AddSeconds(-1),
                        LastSeenUtc = DateTimeOffset.UtcNow,
                    },
                ],
                CancellationToken.None
            );
            Check(
                snapshot.Evidence.Count == 0 && reader.AttemptedBytes == 0,
                "unsupported production profile performs zero game memory reads"
            );
            Check(
                reader.Step(CancellationToken.None).Evidence.Count == 0 && reader.AttemptedBytes == 0,
                "compatibility Step without IDs cannot initiate a memory search"
            );
        }
        Console.WriteLine($"{checks} offline native listing checks passed.");
    }

    sealed class Fixture
    {
        public readonly NativeBuildProfile Profile = new("synthetic-only", 0x140000000, Warcraft24371Layouts.Instance);
        public const string Path = "Maps/Download/Fixture.w3x",
            Host = "FixtureHost";
        public readonly Dictionary<ulong, byte[]> Blocks = [];
        public readonly List<(ulong Address, int Length)> Requests = [];
        public readonly NativeListingReader Reader;
        public DateTimeOffset Now = new(2026, 11, 13, 0, 0, 0, TimeSpan.Zero);
        public Action<Fixture, ulong, int>? BeforeRead;
        public Action? ValidateHook;
        public long ElapsedMilliseconds;
        public Func<ulong, int, bool>? PartialRead;

        // Encode the known fixture bytes independently of the production offsets.
        public ulong RootPointer => Profile.ModuleBase + 0xdd4b300;
        public ulong Manager => 0x20000000 + 0x6f0;
        const ulong Buckets = 0x21000000;
        readonly int bucketCount;
        readonly HashSet<int> entries = [];

        public Fixture(int bucketCount = 128)
        {
            this.bucketCount = bucketCount;
            Blocks[RootPointer] = new byte[8];
            Write64(RootPointer, 0, 0x20000000);
            Blocks[Manager] = new byte[0x230];
            Write64(Manager, 0, Profile.ModuleBase + 0x2814cb8);
            Write64(Manager, 0x18, 0x20000000);
            Write64(Manager, 0x218, (ulong)bucketCount);
            Write64(Manager, 0x220, Buckets);
            Blocks[Buckets] = new byte[bucketCount * 8];
            Reader = new(Profile, Read, () => ValidateHook?.Invoke(), () => Now, () => ElapsedMilliseconds);
        }

        public GameListing Row(int id) =>
            new(id, "Fixture", "Fixture", Path, Host, 1, 8, 10, Now.AddSeconds(-1), Now, "fixture-session", 1);

        public ulong Address(int id) => 0x22000000 + (ulong)id * 0x1000;

        public ulong BucketAddress(int id) => Buckets + NativeListingReader.BucketIndex(id, (ulong)bucketCount) * 8;

        public void Add(int id)
        {
            byte[] node = new byte[0x300];
            Blocks[Address(id)] = node;
            Write32(Address(id), 8, (uint)id);
            Write32(Address(id), 0x10, (uint)id);
            Digest(id, 0xaa);
            Encoding.UTF8.GetBytes(Path).CopyTo(node, 0x210);
            Encoding.UTF8.GetBytes(Host).CopyTo(node, 0x2be);
            int slot = (int)(BucketAddress(id) - Buckets);
            Write64(Address(id), 0, BinaryPrimitives.ReadUInt64LittleEndian(Blocks[Buckets].AsSpan(slot, 8)));
            SetBucket(id, Address(id));
            entries.Add(id);
            Write64(Manager, 0x228, (ulong)entries.Count);
        }

        public void Digest(int id, byte value) => Array.Fill(Blocks[Address(id)], value, 0x1fc, 20);

        public void Link(int from, int? to) => Write64(Address(from), 0, to.HasValue ? Address(to.Value) : 0);

        public void SetBucket(int id, ulong pointer) => Write64(Buckets, (int)(BucketAddress(id) - Buckets), pointer);

        public void Write32(ulong block, int offset, uint value) =>
            BinaryPrimitives.WriteUInt32LittleEndian(Blocks[block].AsSpan(offset, 4), value);

        public void Write64(ulong block, int offset, ulong value) =>
            BinaryPrimitives.WriteUInt64LittleEndian(Blocks[block].AsSpan(offset, 8), value);

        byte[] Read(ulong address, int length)
        {
            Requests.Add((address, length));
            BeforeRead?.Invoke(this, address, length);
            foreach (var block in Blocks)
                if (
                    address >= block.Key
                    && address - block.Key <= (ulong)block.Value.Length
                    && (ulong)length <= (ulong)block.Value.Length - (address - block.Key)
                )
                {
                    int size = PartialRead?.Invoke(address, length) == true ? length - 1 : length;
                    return block.Value.AsSpan((int)(address - block.Key), size).ToArray();
                }
            return [];
        }
    }
}
