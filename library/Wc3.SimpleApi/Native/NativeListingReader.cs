using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace Wc3.SimpleApi;

/// <summary>
/// Reads only the build-pinned active listing table and exact ID buckets. It
/// never enumerates memory regions or searches for strings. Serial caller only.
/// </summary>
internal sealed class NativeListingReader
{
    internal const int MaximumAttemptedBytesPerStep = 64 * 1024;
    internal const int MaximumRowsPerStep = 32;
    internal const int MaximumChainLength = 32;
    internal const int MaximumElapsedMillisecondsPerStep = 50;
    const int MaximumListings = 4096,
        MaximumBuckets = 65536;
    const int FinalReadReserve = 64;
    static readonly UTF8Encoding Utf8 = new(false, true);
    readonly NativeBuildProfile profile;
    readonly NativeListingLayout layout;
    readonly Func<ulong, int, byte[]> read;
    readonly Action validate;
    readonly Func<DateTimeOffset> clock;
    readonly Func<long> elapsedMilliseconds;
    readonly Dictionary<RowKey, MapEvidence> cache = [];
    readonly Dictionary<RowKey, DateTimeOffset> negativeAttempts = [];
    Collection? lastCollection;
    int cursor,
        stepAttempted;
    long stepStarted;
    bool finalRead;
    public long BytesRead { get; private set; }
    public long AttemptedBytes { get; private set; }
    public int ReadFailures { get; private set; }

    // The delegate seam permits byte-exact, offline tests without a process.
    internal NativeListingReader(
        NativeBuildProfile profile,
        Func<ulong, int, byte[]> read,
        Action? validate = null,
        Func<DateTimeOffset>? clock = null,
        Func<long>? elapsedMilliseconds = null
    )
    {
        this.profile = profile;
        layout = profile.Layouts.Listings;
        this.read = read;
        this.validate = validate ?? (() => { });
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        this.elapsedMilliseconds = elapsedMilliseconds
            ?? (() => (long)Stopwatch.GetElapsedTime(stepStarted).TotalMilliseconds);
    }

    readonly record struct RowKey(string Connection, long Generation, int Id, string Path, string Host);

    sealed record Collection(ulong Root, ulong Manager, ulong Buckets, ulong BucketCount, ulong Count, byte[] Header);

    sealed class ReadRejected(string message) : IOException(message) { }

    sealed class BudgetReached() : IOException("Native listing read budget reached") { }

    static RowKey Key(GameListing row) => new(row.ConnectionId, row.Generation, row.Id, row.MapFile, row.Host);

    static uint U32(byte[] bytes, int offset = 0) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4));

    static ulong U64(byte[] bytes, int offset = 0) => BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(offset, 8));

    static bool Pointer(ulong address, int length = 1) =>
        (address & 7) == 0 && NativeBuildProfile.IsUserPointer(address, length);

    internal static ulong BucketIndex(int id, ulong bucketCount)
    {
        unchecked
        {
            ulong value = (ulong)(long)id;
            value ^= value >> 33;
            value *= 0xff51afd7ed558ccd;
            value ^= value >> 33;
            value *= 0xc4ceb9fe1a85ec53;
            value ^= value >> 33;
            return value & (bucketCount - 1);
        }
    }

    byte[] Read(ulong address, int length, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!finalRead && elapsedMilliseconds() >= MaximumElapsedMillisecondsPerStep)
            throw new BudgetReached();
        if (!NativeBuildProfile.IsUserPointer(address, length))
            throw new ReadRejected("Invalid native address");
        int limit = MaximumAttemptedBytesPerStep - (finalRead ? 0 : FinalReadReserve);
        if (length < 1 || length > limit - stepAttempted)
            throw new BudgetReached();
        stepAttempted += length;
        AttemptedBytes += length;
        byte[] bytes;
        try
        {
            bytes = read(address, length);
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception)
        {
            ReadFailures++;
            throw new ReadRejected("Native memory read failed");
        }
        BytesRead += Math.Min(bytes.Length, length);
        if (bytes.Length != length)
        {
            ReadFailures++;
            throw new ReadRejected("Incomplete native memory read");
        }
        return bytes;
    }

    Collection ReadCollection(CancellationToken token)
    {
        var menu = profile.Layouts.Menu;
        if (!profile.ContainsRva(menu.RootRva, 8) || !profile.ContainsRva(menu.VTableRva, 8))
            throw new ReadRejected("Native build profile is outside its module");
        ulong root = U64(Read(profile.ModuleBase + menu.RootRva, 8, token));
        if (!Pointer(root, checked((int)(menu.ManagerOffset + layout.Collection) + layout.CollectionSize)))
            throw new ReadRejected("Native listing root is unavailable");
        ulong manager = root + menu.ManagerOffset;
        if (U64(Read(manager, 8, token)) != profile.ModuleBase + menu.VTableRva)
            throw new ReadRejected("Native listing manager does not match the pinned layout");
        if (U64(Read(manager + (uint)menu.Owner, 8, token)) != root)
            throw new ReadRejected("Native listing manager owner does not match its root");
        byte[] header = Read(manager + layout.Collection, layout.CollectionSize, token);
        ulong buckets = U64(header, layout.BucketArray),
            bucketCount = U64(header),
            count = U64(header, layout.EntryCount);
        if (
            bucketCount is < 1 or > MaximumBuckets
            || (bucketCount & (bucketCount - 1)) != 0
            || count > MaximumListings
            || !Pointer(buckets, checked((int)bucketCount * 8))
        )
            throw new ReadRejected("Native listing collection bounds are invalid");
        return new(root, manager, buckets, bucketCount, count, header);
    }

    static bool SameCollection(Collection a, Collection b) =>
        a.Root == b.Root && a.Manager == b.Manager && a.Header.AsSpan().SequenceEqual(b.Header);

    // A different row joining/leaving does not invalidate an unexpired proof
    // for this listing lifetime. Storage changes still invalidate the cache.
    static bool SameStorage(Collection a, Collection b) =>
        a.Root == b.Root && a.Manager == b.Manager && a.Buckets == b.Buckets && a.BucketCount == b.BucketCount;

    MapEvidence? ReadRow(Collection collection, GameListing row, DateTimeOffset now, CancellationToken token)
    {
        ulong bucketAddress = collection.Buckets + BucketIndex(row.Id, collection.BucketCount) * 8;
        byte[] bucket = Read(bucketAddress, 8, token);
        ulong current = U64(bucket);
        var chain = new List<(ulong Address, byte[] Header)>();
        var visited = new HashSet<ulong>();
        byte[]? node = null;
        ulong matchedAddress = 0;
        while (current != 0)
        {
            if (
                !Pointer(current, layout.NodeSize)
                || chain.Count >= MaximumChainLength
                || (ulong)chain.Count >= collection.Count
                || !visited.Add(current)
            )
                return null;
            byte[] header = Read(current, layout.LinkSize, token);
            chain.Add((current, header));
            if (U32(header, layout.Key) == (uint)row.Id)
            {
                matchedAddress = current;
                node = Read(current, layout.NodeSize, token);
                if (
                    !node.AsSpan(0, layout.LinkSize).SequenceEqual(header)
                    || U32(node, layout.ListingId) != (uint)row.Id
                )
                    return null;
                break;
            }
            current = U64(header);
        }
        if (node is null)
            return null;
        // All bucket entries must agree with the bucket hash; matching integers
        // outside the active chain can never produce an identity proof.
        foreach (var link in chain)
            if (
                BucketIndex(unchecked((int)U32(link.Header, layout.Key)), collection.BucketCount)
                != BucketIndex(row.Id, collection.BucketCount)
            )
                return null;
        if (
            U64(node) != 0
            && (
                !Pointer(U64(node), layout.NodeSize)
                || visited.Contains(U64(node))
                || (ulong)chain.Count >= collection.Count
            )
        )
            return null;
        string? path = Text(node.AsSpan(layout.MapPath, layout.MapPathSize)),
            host = Text(node.AsSpan(layout.Host, layout.HostSize));
        if (path is null || host is null || path != row.MapFile || host != row.Host || !MapPath(path))
            return null;
        var digest = node.AsSpan(layout.AdvertisedSha1, 20);
        if (digest.IndexOfAnyExcept((byte)0) < 0 || digest.IndexOfAnyExcept((byte)255) < 0)
            return null;

        // Re-read the complete record and every link used to reach it. Checking
        // only the bucket head would miss an unlink through an intermediate node.
        if (!node.AsSpan().SequenceEqual(Read(matchedAddress, layout.NodeSize, token)))
            return null;
        foreach (var link in chain)
            if (!link.Header.AsSpan().SequenceEqual(Read(link.Address, layout.LinkSize, token)))
                return null;
        if (!bucket.AsSpan().SequenceEqual(Read(bucketAddress, 8, token)))
            return null;
        var candidate = new MapCandidate(
            path,
            host,
            Convert.ToHexString(digest).ToLowerInvariant(),
            Convert.ToHexString(node.AsSpan(layout.MapProperties, layout.MapPropertiesSize))
        );
        var proof = new NativeListingProof(
            row.Id,
            row.ConnectionId,
            row.Generation,
            profile.Id,
            collection.Manager,
            matchedAddress,
            candidate,
            now
        );
        return new(candidate, now, proof, now);
    }

    static string? Text(ReadOnlySpan<byte> buffer)
    {
        int end = buffer.IndexOf((byte)0);
        if (end <= 0)
            return null;
        try
        {
            string text = Utf8.GetString(buffer[..end]);
            return text.Any(char.IsControl) ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    static bool MapPath(string path) =>
        (
            path.StartsWith("Maps/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("Maps\\", StringComparison.OrdinalIgnoreCase)
        )
        && (
            path.EndsWith(".w3x", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".w3m", StringComparison.OrdinalIgnoreCase)
        );

    internal static bool ValidRow(GameListing row, DateTimeOffset now) =>
        row.Id >= 0
        && row.Generation > 0
        && row.ConnectionId.Length is > 0 and <= 128
        && row.MapFile.Length is > 0 and <= 512
        && row.Host.Length is > 0 and <= 63
        && row.LastSeenUtc <= now
        && now - row.LastSeenUtc <= TimeSpan.FromSeconds(30)
        && row.FirstSeenUtc <= now;

    public IdentityReadSnapshot Step(IReadOnlyList<GameListing> rows, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        stepAttempted = 0;
        finalRead = false;
        stepStarted = Stopwatch.GetTimestamp();
        DateTimeOffset now = clock();
        if (rows.Count > MaximumListings)
        {
            cache.Clear();
            negativeAttempts.Clear();
            return Snapshot([], "Too many listing rows; native association withheld");
        }
        var active = rows.Where(row => ValidRow(row, now)).ToArray();
        if (
            active.Select(row => row.ConnectionId).Distinct().Take(2).Count() > 1
            || active.Select(row => row.Id).Distinct().Count() != active.Length
        )
        {
            cache.Clear();
            negativeAttempts.Clear();
            return Snapshot([], "Conflicting listing IDs or connections; native association withheld");
        }
        var keys = active.Select(Key).ToHashSet();
        foreach (var key in cache.Keys.ToArray())
            if (
                !keys.Contains(key)
                || cache[key].ObservedUtc > now
                || now - cache[key].ObservedUtc >= TimeSpan.FromSeconds(5)
            )
                cache.Remove(key);
        foreach (var key in negativeAttempts.Keys.ToArray())
            if (
                !keys.Contains(key)
                || negativeAttempts[key] > now
                || now - negativeAttempts[key] >= TimeSpan.FromSeconds(5)
            )
                negativeAttempts.Remove(key);
        if (active.Length == 0)
        {
            cursor = 0;
            return Snapshot([], "No fresh active listings to resolve");
        }
        bool budgetReached = false;
        bool NeedsRead(GameListing row)
        {
            var key = Key(row);
            return !negativeAttempts.ContainsKey(key)
                && (!cache.TryGetValue(key, out var value) || now - value.ObservedUtc >= TimeSpan.FromSeconds(3));
        }
        try
        {
            token.ThrowIfCancellationRequested();
            validate();
            token.ThrowIfCancellationRequested();
            if (!active.Any(NeedsRead))
                return Snapshot(
                    cache.Values.ToArray(),
                    "Native listing lookup results cached for up to 5 seconds; observation times unchanged"
                );
            Collection collection = ReadCollection(token);
            if (lastCollection is not null && !SameStorage(lastCollection, collection))
            {
                cache.Clear();
                negativeAttempts.Clear();
            }
            lastCollection = collection;
            if (collection.Count == 0)
            {
                cache.Clear();
                foreach (var row in active)
                    negativeAttempts[Key(row)] = now;
                return Snapshot([], "Native listing collection is empty");
            }
            int start = cursor % active.Length,
                attempted = 0,
                visited = 0;
            for (; visited < active.Length && attempted < MaximumRowsPerStep; visited++)
            {
                var row = active[(start + visited) % active.Length];
                var key = Key(row);
                if (!NeedsRead(row))
                    continue;
                attempted++;
                try
                {
                    MapEvidence? evidence = ReadRow(collection, row, now, token);
                    if (evidence is not null)
                        cache[key] = evidence;
                    else
                    {
                        cache.Remove(key);
                        negativeAttempts[key] = now;
                    }
                }
                catch (BudgetReached)
                {
                    budgetReached = true;
                    break;
                }
                catch (ReadRejected)
                {
                    cache.Remove(key);
                    negativeAttempts[key] = now;
                }
            }
            cursor = (start + Math.Max(1, visited)) % active.Length;
            finalRead = true;
            if (!SameCollection(collection, ReadCollection(token)))
            {
                cache.Clear();
                negativeAttempts.Clear();
                lastCollection = null;
                // A concurrent refresh is retryable on the next scheduled step;
                // it is not evidence that every row is missing for five seconds.
                return Snapshot([], "Native collection changed during reads; identity withheld");
            }
            token.ThrowIfCancellationRequested();
            validate();
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            cache.Clear();
            negativeAttempts.Clear();
            lastCollection = null;
            throw;
        }
        catch (Exception error)
            when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            cache.Clear();
            negativeAttempts.Clear();
            lastCollection = null;
            foreach (var row in active)
                negativeAttempts[Key(row)] = now;
            return Snapshot([], "Native listing read unavailable: " + error.Message);
        }
        return Snapshot(
            cache.Values.ToArray(),
            budgetReached
                ? "Native listing read budget reached; remaining rows stay unknown"
                : "Exact listing IDs resolved from the pinned active native collection; advertised digest, downloaded bytes unverified"
        );
    }

    IdentityReadSnapshot Snapshot(IReadOnlyList<MapEvidence> evidence, string detail) =>
        new(evidence, BytesRead, ReadFailures, detail, AttemptedBytes);
}
