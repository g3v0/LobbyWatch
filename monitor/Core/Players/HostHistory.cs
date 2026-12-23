using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed record HostProfile(
    BattleTag Tag,
    HostRecord Record,
    DateTimeOffset FirstListingUtc,
    DateTimeOffset? LastFakeUtc,
    DateTimeOffset? LastLegitUtc
)
{
    public DateTimeOffset LatestListingUtc =>
        LastFakeUtc is { } fake && (LastLegitUtc == null || fake > LastLegitUtc)
            ? fake
            : LastLegitUtc ?? FirstListingUtc;
}

public readonly record struct HostRecord(int Legit, int Fake, int Sessions, int FakeSessions, int RecentFake)
{
    public int Uncredited { get; init; }
    public const int MinimumSessions = 3;
    public const int SessionMinutes = 10;
    public const int RecentWindow = 5;
    public int Total => Legit + Fake;
    public bool OverallMajority => Sessions >= MinimumSessions && FakeSessions * 2 > Sessions;
    public bool RecentMajority => Sessions >= RecentWindow && RecentFake * 2 > RecentWindow;
    public bool Cheater => OverallMajority || RecentMajority;

    // Preserve every classified listing. Only the warning groups them, using
    // the first listing's timestamp, never the clock hour or the last rehost.
    // Replaying in time order also handles corrections to older listings.
    internal static HostRecord FromListings(IEnumerable<(long FirstSeen, bool Fake, bool Attended)> ordered)
    {
        int legit = 0,
            fake = 0,
            sessions = 0,
            fakeSessions = 0,
            uncredited = 0;
        long start = 0;
        Span<bool> recent = stackalloc bool[RecentWindow];
        recent.Clear();
        foreach (var row in ordered)
        {
            // Empty legit rehosts cannot start a window or push a fake out
            // of the last five. A fake advertisement is evidence on its own.
            if (!row.Fake)
            {
                legit++;
                if (!row.Attended)
                {
                    uncredited++;
                    continue;
                }
            }
            if (sessions == 0 || row.FirstSeen - start >= SessionMinutes * TimeSpan.TicksPerMinute)
            {
                start = row.FirstSeen;
                recent[sessions % RecentWindow] = false;
                sessions++;
            }
            if (!row.Fake)
                continue;
            fake++;
            int slot = (sessions - 1) % RecentWindow;
            if (recent[slot])
                continue;
            recent[slot] = true;
            fakeSessions++;
        }
        return new(legit, fake, sessions, fakeSessions, recent.Count(true)) { Uncredited = uncredited };
    }
}

/// <summary>Collect full browser samples independently of the highlight, visible rows and history filter.
/// The observer only queues evidence. Map lookups and the SQLite transaction run on the owner thread.</summary>
public sealed class HostHistory(Catalog catalog)
{
    // The game list is capped at 4096. Leave room for a whole replacement
    // between UI ticks. Only classified observations go to disk.
    const int BufferLimit = 8192;

    internal readonly record struct Key(string Connection, int Id, long Generation);

    internal sealed record Vote(
        Key Lobby,
        string Host,
        string Display,
        long FirstSeen,
        bool? Fake,
        ListingActivity Activity,
        string Evidence
    );

    internal sealed record Evidence(string Hash, string File, string Title, MapReputationKind Reason);

    (OfficialSnapshot? Sources, long Revision) reviewed;
    long? reviewAfter;

    // Retain old votes when evidence merely expires or is disabled. Only an affirmative
    // correction can change an earlier classification. Legacy rows lack this evidence.
    public void Reassess(OfficialSnapshot snapshot, MapReputationLookup lookup)
    {
        const int batchSize = 32;
        if (reviewAfter == null)
        {
            var key = (snapshot, catalog.Revision);
            if (reviewed == key)
                return;
            reviewed = key;
            reviewAfter = 0;
        }
        var rows = catalog.HostEvidence(reviewAfter.Value, batchSize);
        foreach (var row in rows)
        {
            Evidence evidence;
            try
            {
                evidence = Json.Read<Evidence>(row.Evidence);
            }
            catch (Exception error) when (error is System.Text.Json.JsonException or InvalidDataException)
            {
                continue;
            }
            if (!Digests.IsSha1(evidence.Hash) || evidence.File == null || evidence.Title == null)
                continue;
            var matches = lookup.LookupSha1(evidence.Hash, checkPresence: false).Matches;
            bool? corrected = row.Fake;
            if (matches is [{ Kind: MapReputationKind.KnownCheat }])
                corrected = true;
            else if (row.Fake && matches.Count <= 1)
            {
                var claim = MapIdentityReport.OfficialName(
                    catalog,
                    snapshot,
                    DateTime.UtcNow,
                    evidence.File,
                    evidence.Hash,
                    matches.Select(m => m.Sha256).ToArray(),
                    "Host listing",
                    evidence.Title
                );
                if (matches is [var match] && match.VerifiedPublisher && !MapFlagText.Fraud(claim.Flag))
                    corrected = false;
                else if (evidence.Reason == MapReputationKind.FraudulentClaim && claim.Withdrawn)
                    corrected = null;
            }
            if (corrected == row.Fake)
                continue;
            catalog.CorrectHostVote(row.Row, row.Evidence, corrected);
            records.Remove(row.Host);
            if (directory != null)
                staleProfiles.Add(row.Host);
            historical = null;
            Revision++;
        }
        reviewAfter = rows.Count < batchSize ? null : rows[^1].Row;
    }

    sealed record Observation(GameListing Listing, string? Sha1, ListingActivity Activity);

    readonly object gate = new();
    Dictionary<Key, Observation> pending = [];
    ListingAssociation[] latest = [];
    readonly Dictionary<Key, (string? Sha1, Vote Vote)> previous = [];
    readonly Dictionary<string, HostRecord> records = [];
    Dictionary<string, HostProfile>? directory;
    readonly HashSet<string> staleProfiles = [];
    (Key Key, ListingActivity Activity)? historical;
    public long Revision { get; private set; }

    public ListingActivity ActivityFor(ObservedListing listing)
    {
        var key = new Key(listing.Connection, listing.Id, listing.Generation);
        if (previous.TryGetValue(key, out var item))
            return listing.Activity.Merge(item.Vote.Activity);
        // Details is polled even for an old selection. Only look it up on selection change.
        if (historical?.Key != key)
            historical = (key, catalog.ReadListingActivity(key));
        return listing.Activity.Merge(historical.Value.Activity);
    }

    public HostRecord For(BattleTag tag)
    {
        if (records.TryGetValue(tag.Key, out var record))
            return record;
        if (records.Count >= BufferLimit)
            records.Clear();
        return records[tag.Key] = catalog.ReadHostRecord(tag.Key);
    }

    // Only opening Players → Hosts needs the full index. Read it once, then
    // revisit just the affected accounts when the page next refreshes.
    public IReadOnlyCollection<HostProfile> All()
    {
        directory ??= catalog.ReadHostProfiles();
        foreach (var key in staleProfiles)
        {
            if (catalog.ReadHostProfiles(key).TryGetValue(key, out var profile))
                directory[key] = profile;
            else
                directory.Remove(key);
        }
        staleProfiles.Clear();
        return directory.Values;
    }

    public void Collect(ListingAssociation[] rows, DateTimeOffset now)
    {
        lock (gate)
        {
            latest = rows;
            foreach (var item in rows)
            {
                var row = item.Listing;
                bool conflict = item.Status == AssociationStatus.Ambiguous;
                if (
                    conflict
                        ? !SelectionBinding.Fresh(row, now)
                        : !item.HasFreshNativeBinding(now)
                            || !Digests.IsSha1(item.Sha1)
                            || item.EvidenceUtc < row.FirstSeenUtc
                )
                    continue;
                var key = new Key(row.ConnectionId, row.Id, row.Generation);
                string? hash = conflict ? null : item.Sha1!.ToLowerInvariant();
                if (pending.TryGetValue(key, out var prior))
                {
                    if (prior.Sha1 != hash)
                        hash = null;
                }
                else if (pending.Count >= BufferLimit)
                    continue;
                var activity = row.Activity;
                if (prior != null)
                    activity = activity.Merge(prior.Activity);
                pending[key] = new(row, hash, activity);
            }
        }
    }

    public void Save(PlayerOwner owner, Func<GameListing, string, MapReputationKind?> resolve)
    {
        Dictionary<Key, Observation> batch;
        ListingAssociation[] current;
        lock (gate)
        {
            if (pending.Count == 0)
                return;
            batch = pending;
            current = latest;
            pending = [];
        }
        if (previous.Count > BufferLimit)
        {
            // Drop retired generations, never the conflict latch for a live lobby.
            var keep = current
                .Select(a => new Key(a.Listing.ConnectionId, a.Listing.Id, a.Listing.Generation))
                .ToHashSet();
            foreach (var key in previous.Keys)
                if (!keep.Contains(key) && !batch.ContainsKey(key))
                    previous.Remove(key);
        }
        try
        {
            Apply(batch, owner, resolve);
        }
        catch (IOException)
        {
            // Keep unsaved observations for the next tick without overwriting newer evidence.
            lock (gate)
                foreach (var (key, item) in batch)
                {
                    if (pending.TryGetValue(key, out var newer))
                    {
                        pending[key] = newer with
                        {
                            Sha1 = newer.Sha1 == item.Sha1 ? newer.Sha1 : null,
                            Activity = newer.Activity.Merge(item.Activity),
                        };
                    }
                    else if (pending.Count < BufferLimit)
                        pending[key] = item;
                }
            throw;
        }
    }

    void Apply(
        Dictionary<Key, Observation> batch,
        PlayerOwner owner,
        Func<GameListing, string, MapReputationKind?> resolve
    )
    {
        var changes = new List<Vote>();
        var changedHosts = new HashSet<string>();
        var next = new Dictionary<Key, (string? Sha1, Vote Vote)>();
        foreach (var (key, observation) in batch)
        {
            var listing = observation.Listing;
            if (!BattleTag.TryParse(GameText.Plain(listing.Host), out var tag) || tag == null || owner.IsOwner(tag))
                continue;
            var hash = observation.Sha1;
            bool seen = previous.TryGetValue(key, out var prior);
            // A conflict withdraws the vote for this incarnation, even after the
            // contradictory hash ages out. A blank or expired refresh does nothing.
            if (seen && prior.Sha1 != hash)
                hash = null;
            var reason = hash == null ? null : resolve(listing, hash);
            bool? fake = reason switch
            {
                MapReputationKind.FraudulentClaim or MapReputationKind.KnownCheat => true,
                MapReputationKind.OfficialRelease
                or MapReputationKind.TrustedRelease
                or MapReputationKind.PersonalTrust => false,
                _ => null,
            };
            var activity = seen ? observation.Activity.Merge(prior.Vote.Activity) : observation.Activity;
            string evidence =
                fake.HasValue && hash != null && reason.HasValue
                    ? Json.Write(
                        new Evidence(
                            hash,
                            MapFileNames.Leaf(listing.MapFile),
                            GameText.Plain(listing.MapName),
                            reason.Value
                        )
                    )
                    : "";
            var vote = new Vote(key, tag.Key, tag.Display, listing.FirstSeenUtc.UtcTicks, fake, activity, evidence);
            next[key] = (hash, vote);
            if (seen && prior.Vote == vote || !fake.HasValue && (!seen || prior.Vote.Fake == null))
                continue;
            changes.Add(vote);
            // Timing and player churn should not invalidate every history card.
            if (
                !seen
                || prior.Vote.Fake != fake
                || prior.Vote.Display != vote.Display
                || prior.Vote.FirstSeen != vote.FirstSeen
                || fake == false && prior.Vote.Activity.Attended != activity.Attended
            )
            {
                changedHosts.Add(vote.Host);
                if (seen)
                    changedHosts.Add(prior.Vote.Host);
            }
        }
        if (changes.Count != 0)
        {
            catalog.UpdateHostRecords(changes);
            if (historical is { } cached && next.ContainsKey(cached.Key))
                historical = null;
            foreach (var host in changedHosts)
                records.Remove(host);
            if (directory != null)
                staleProfiles.UnionWith(changedHosts);
            if (changedHosts.Count > 0)
                Revision++;
        }
        foreach (var pair in next)
            previous[pair.Key] = pair.Value;
    }
}
