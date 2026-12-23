using System.Text.Json;

namespace Wc3.SimpleApi;

// Counts include the host. Positive deltas are arrivals, not distinct identities.
public readonly record struct ListingActivity(int ObservedSeconds, int PeakPlayers, int Joins)
{
    public const int MinimumPlayers = 2;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Attended => PeakPlayers >= MinimumPlayers;

    public ListingActivity Merge(ListingActivity other) =>
        new(
            Math.Max(ObservedSeconds, other.ObservedSeconds),
            Math.Max(PeakPlayers, other.PeakPlayers),
            Math.Max(Joins, other.Joins)
        );
}

public sealed record GameListing(
    int Id,
    string Name,
    string MapName,
    string MapFile,
    string Host,
    int? Players,
    int? Slots,
    int? Ping,
    DateTimeOffset FirstSeenUtc,
    DateTimeOffset LastSeenUtc,
    string ConnectionId = "",
    long Generation = 0
)
{
    ListingActivity prior;
    int previousCount;
    int Count => Players is >= 1 and <= 32 && (Slots == null || Players <= Slots) ? Players.Value : 0;

    [System.Text.Json.Serialization.JsonIgnore]
    public ListingActivity Activity =>
        new(
            (int)Math.Clamp((LastSeenUtc - FirstSeenUtc).TotalSeconds, 0, int.MaxValue),
            Math.Max(prior.PeakPlayers, Count),
            prior.Joins + Math.Max(0, Count - Math.Max(1, previousCount))
        );

    // Preserve changes between browser polls, even through a full refresh.
    internal GameListing ContinueFrom(GameListing? old)
    {
        if (old == null || old.Generation != Generation)
            return this with { prior = default, previousCount = 0 };
        return this with { prior = old.Activity, previousCount = old.Count > 0 ? old.Count : old.previousCount };
    }
}

/// <summary>Created only by a validated native collection reader, never by host/path matching.</summary>
public sealed record NativeListingProof
{
    public int ListingId { get; }
    public string ConnectionId { get; }
    public long Generation { get; }
    public string Profile { get; }
    public ulong CollectionAddress { get; }
    public ulong EntryAddress { get; }
    public MapCandidate Candidate { get; }
    public DateTimeOffset ObservedUtc { get; }

    internal NativeListingProof(
        int listingId,
        string connectionId,
        long generation,
        string profile,
        ulong collectionAddress,
        ulong entryAddress,
        MapCandidate candidate,
        DateTimeOffset observedUtc
    )
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ListingId = listingId;
        ConnectionId = connectionId;
        Generation = generation;
        Profile = profile;
        CollectionAddress = collectionAddress;
        EntryAddress = entryAddress;
        Candidate = candidate;
        ObservedUtc = observedUtc;
    }
}

public sealed record MapEvidence(
    MapCandidate Candidate,
    DateTimeOffset ObservedUtc,
    NativeListingProof? NativeBinding = null,
    DateTimeOffset? FirstObservedUtc = null
);

public enum AssociationStatus
{
    Missing,
    Candidate,
    Ambiguous,
    Stale,
    ListingIdBound,
}

public sealed record ListingAssociation(
    GameListing Listing,
    AssociationStatus Status,
    string? Sha1,
    string Detail,
    DateTimeOffset? EvidenceUtc
)
{
    public NativeListingProof? NativeBinding { get; init; }

    public bool HasFreshNativeBinding(DateTimeOffset now) =>
        NativeBindingVerified
        && SelectionBinding.Fresh(Listing, now)
        && EvidenceUtc is { } seen
        && seen <= now
        && now - seen <= TimeSpan.FromSeconds(15);

    public bool NativeBindingVerified =>
        Status == AssociationStatus.ListingIdBound
        && NativeBinding is { } proof
        && proof.ListingId == Listing.Id
        && proof.ConnectionId == Listing.ConnectionId
        && proof.Generation == Listing.Generation
        && string.Equals(proof.Candidate.Sha1, Sha1, StringComparison.OrdinalIgnoreCase)
        && ListingTracker.Key(proof.Candidate.Path, proof.Candidate.Host)
            == ListingTracker.Key(Listing.MapFile, Listing.Host)
        && proof.ObservedUtc == EvidenceUtc;
}

/// <summary>Serial caller required. IDs are scoped to this connection, never global map identities.</summary>
public sealed class ListingTracker
{
    const int MaximumListings = 4096;
    readonly Dictionary<int, GameListing> listings = [];
    readonly HashSet<int> visible = [];
    readonly Dictionary<int, GameListing> removed = [];
    long nextGeneration;
    long snapshotRevision = -1;
    IReadOnlyList<GameListing> snapshot = Array.Empty<GameListing>();
    public string ConnectionId { get; private set; } = Guid.NewGuid().ToString("N");
    public long Revision { get; private set; }

    // Reuse an immutable snapshot until a message changes the collection. The
    // wrapper prevents consumers from mutating the backing array by casting it.
    public IReadOnlyList<GameListing> Listings
    {
        get
        {
            if (snapshotRevision != Revision)
            {
                snapshot = Array.AsReadOnly(listings.Values.ToArray());
                snapshotRevision = Revision;
            }
            return snapshot;
        }
    }

    public void Reset()
    {
        listings.Clear();
        visible.Clear();
        removed.Clear();
        ConnectionId = Guid.NewGuid().ToString("N");
        nextGeneration = 0;
        Revision++;
    }

    // Only rows in the last measured viewport can have pixels to preserve.
    // Keep their identities outside the live listing and hash lookups.
    public void SetVisibleRows(IReadOnlySet<int> ids)
    {
        visible.Clear();
        if (ids.Count <= MaximumListings)
            visible.UnionWith(ids);
        foreach (int id in removed.Keys)
            if (!visible.Contains(id))
                removed.Remove(id);
    }

    public GameListing? RemovedRow(int id) => removed.GetValueOrDefault(id);

    static JsonElement Get(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var child) ? child : default;

    static string Text(JsonElement value, string key, int limit = 512)
    {
        var child = Get(value, key);
        string text = child.ValueKind == JsonValueKind.String ? child.GetString() ?? "" : "";
        return text.Length <= limit && !text.Any(char.IsControl) ? text : "";
    }

    static int? Number(JsonElement value, string key, int maximum = 10000) =>
        Get(value, key) is { ValueKind: JsonValueKind.Number } child
        && child.TryGetInt32(out int n)
        && n >= 0
        && n <= maximum
            ? n
            : null;

    public bool Apply(string json, DateTimeOffset now)
    {
        if (json.Length > 2 * 1024 * 1024)
            return false;
        try
        {
            using var document = JsonDocument.Parse(json, new() { MaxDepth = 32 });
            var root = document.RootElement;
            string type = Text(root, "messageType");
            var data = Get(root, "payload");
            if (type == "GameList")
            {
                var games = Get(data, "games");
                if (games.ValueKind != JsonValueKind.Array || games.GetArrayLength() > MaximumListings)
                {
                    Reset();
                    return false;
                }
                var next = new Dictionary<int, GameListing>();
                foreach (var item in games.EnumerateArray())
                {
                    var row = Parse(item, now);
                    if (row == null || !next.TryAdd(row.Id, row))
                    {
                        Reset();
                        return false;
                    }
                }
                foreach (int id in removed.Keys)
                    if (next.ContainsKey(id))
                        removed.Remove(id);
                foreach (var row in listings.Values)
                    if (visible.Contains(row.Id) && !next.ContainsKey(row.Id))
                        removed[row.Id] = row;
                listings.Clear();
                foreach (var item in next)
                    listings.Add(item.Key, item.Value);
                Revision++;
                return true;
            }
            if (type is "GameListUpdate" or "GameListRemove")
            {
                var item = Get(data, "game");
                int? id = Number(item, "id", int.MaxValue);
                if (!id.HasValue)
                    return false;
                if (type == "GameListRemove")
                {
                    if (listings.Remove(id.Value, out var departed))
                    {
                        if (visible.Contains(departed.Id))
                            removed[departed.Id] = departed;
                        Revision++;
                    }
                    return true;
                }
                if (listings.TryGetValue(id.Value, out var previous))
                {
                    var properties = Get(item, "mapProperties");
                    string path =
                        Get(item, "mapFile").ValueKind == JsonValueKind.Undefined
                            ? previous.MapFile
                            : Text(item, "mapFile");
                    string host =
                        Get(properties, "playerHost").ValueKind == JsonValueKind.Undefined
                            ? previous.Host
                            : Text(properties, "playerHost", 63);
                    if (path.Length == 0 || host.Length == 0)
                        listings.Remove(id.Value);
                    else
                    {
                        bool changed = Key(path, host) != Key(previous.MapFile, previous.Host);
                        listings[id.Value] = (
                            previous with
                            {
                                MapFile = path,
                                Host = host,
                                Name =
                                    Get(item, "name").ValueKind == JsonValueKind.Undefined
                                        ? previous.Name
                                        : Text(item, "name"),
                                MapName =
                                    Get(properties, "mapName").ValueKind == JsonValueKind.Undefined
                                        ? previous.MapName
                                        : Text(properties, "mapName"),
                                Players = Number(item, "currentPlayers") ?? (changed ? null : previous.Players),
                                Slots = Number(item, "maxPlayers") ?? (changed ? null : previous.Slots),
                                Ping = Number(item, "ping") ?? previous.Ping,
                                LastSeenUtc = now,
                                FirstSeenUtc = changed ? now : previous.FirstSeenUtc,
                                Generation = changed ? ++nextGeneration : previous.Generation,
                            }
                        ).ContinueFrom(previous);
                    }
                    Revision++;
                }
                return true;
            }
        }
        catch (JsonException) { }
        return false;
    }

    GameListing? Parse(JsonElement item, DateTimeOffset now)
    {
        int? id = Number(item, "id", int.MaxValue);
        var properties = Get(item, "mapProperties");
        string path = Text(item, "mapFile"),
            host = Text(properties, "playerHost", 63);
        if (!id.HasValue || path.Length == 0 || host.Length == 0)
            return null;
        DateTimeOffset first = now;
        long generation;
        if (listings.TryGetValue(id.Value, out var prior) && Key(prior.MapFile, prior.Host) == Key(path, host))
        {
            first = prior.FirstSeenUtc;
            generation = prior.Generation;
        }
        else
            generation = ++nextGeneration;
        return new GameListing(
            id.Value,
            Text(item, "name"),
            Text(properties, "mapName"),
            path,
            host,
            Number(item, "currentPlayers"),
            Number(item, "maxPlayers"),
            Number(item, "ping"),
            first,
            now,
            ConnectionId,
            generation
        ).ContinueFrom(prior);
    }

    internal static (string, string) Key(string path, string host) =>
        (path.Replace('\\', '/').ToUpperInvariant(), host);

    public ListingAssociation[] Associate(IEnumerable<MapEvidence> evidence, DateTimeOffset now) =>
        AssociateRows(listings.Values, evidence, now);

    public ListingAssociation[] Associate(
        IEnumerable<MapEvidence> evidence,
        DateTimeOffset now,
        IReadOnlySet<int> visibleIds
    ) => AssociateRows(visibleIds.Select(id => listings.GetValueOrDefault(id)).OfType<GameListing>(), evidence, now);

    static ListingAssociation[] AssociateRows(
        IEnumerable<GameListing> rows,
        IEnumerable<MapEvidence> evidence,
        DateTimeOffset now
    )
    {
        var index = evidence
            .Where(e => e.Candidate.Sha1 is { Length: 40 } hash && hash.All(char.IsAsciiHexDigit))
            .GroupBy(e => Key(e.Candidate.Path, e.Candidate.Host))
            .ToDictionary(g => g.Key, g => g.ToArray());
        return rows.Select(row =>
            {
                if (now - row.LastSeenUtc > TimeSpan.FromSeconds(30))
                    return new ListingAssociation(
                        row,
                        AssociationStatus.Stale,
                        null,
                        "Listing has not been refreshed in 30 seconds",
                        null
                    );
                var matches = index.GetValueOrDefault(Key(row.MapFile, row.Host)) ?? [];
                var fresh = matches
                    .Where(e =>
                        (e.NativeBinding != null ? e.ObservedUtc : e.FirstObservedUtc ?? e.ObservedUtc)
                            >= row.FirstSeenUtc
                        && e.ObservedUtc <= now
                        && now - e.ObservedUtc <= TimeSpan.FromSeconds(15)
                        && (
                            e.NativeBinding is not { } binding
                            || (
                                binding.ConnectionId == row.ConnectionId
                                && binding.ListingId == row.Id
                                && binding.Generation == row.Generation
                                && binding.Candidate == e.Candidate
                                && binding.ObservedUtc == e.ObservedUtc
                            )
                        )
                    )
                    .ToArray();
                var hashes = fresh.Select(e => e.Candidate.Sha1).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (hashes.Length == 1 && fresh.Any(e => e.NativeBinding != null))
                {
                    var bound = fresh.Where(e => e.NativeBinding != null).MaxBy(e => e.ObservedUtc)!;
                    return new(
                        row,
                        AssociationStatus.ListingIdBound,
                        hashes[0],
                        "Digest read from the validated active native record for this listing ID; downloaded file bytes remain unverified",
                        bound.ObservedUtc
                    )
                    {
                        NativeBinding = bound.NativeBinding,
                    };
                }
                return hashes.Length switch
                {
                    1 => new(
                        row,
                        AssociationStatus.Candidate,
                        hashes[0],
                        "Experimental: path/host association; native listing-ID binding and file bytes unverified",
                        fresh.Max(e => e.ObservedUtc)
                    ),
                    > 1 => new(
                        row,
                        AssociationStatus.Ambiguous,
                        null,
                        "Conflicting advertised hashes; no identity selected",
                        fresh.Max(e => e.ObservedUtc)
                    ),
                    _ => new(
                        row,
                        matches.Length > 0 ? AssociationStatus.Stale : AssociationStatus.Missing,
                        null,
                        matches.Length > 0
                            ? "Hash evidence expired; waiting for a fresh read"
                            : "No advertised hash candidate observed",
                        null
                    ),
                };
            })
            .ToArray();
    }
}
