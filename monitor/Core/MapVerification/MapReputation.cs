namespace LobbyWatch;

public enum MapReputationKind
{
    KnownLocalFile,
    KnownCheat,
    ReviewRequired,
    ScanIncomplete,
    TrustedRelease,
    PersonalTrust,
    OfficialRelease,
    NoKnownSignatureMatch,

    /// <summary>A scan read part of the map and found nothing known in that part.</summary>
    PartlyScanned,
    UnofficialVariant,
    FraudulentClaim,
}

public sealed record KnownMapReputation(
    string Sha256,
    MapReputationKind Kind,
    string Label,
    string Detail,
    string? ScanVerdict,
    string? ScanCoverage,
    DateTime? ScannedUtc,
    SourceMatch? OfficialSource,
    IReadOnlyList<CatalogEntry> CatalogEntries
)
{
    public bool Trusted =>
        Kind
            is MapReputationKind.OfficialRelease
                or MapReputationKind.TrustedRelease
                or MapReputationKind.PersonalTrust;
    public bool VerifiedPublisher => Trusted && OfficialSource?.Kind == SourceKind.Exact;
    public bool TrustedFromHive => Kind == MapReputationKind.PersonalTrust && CatalogEntries.Any(e => e.FromHive);
}

public sealed record AdvertisedMapReputation(string Sha1, IReadOnlyList<KnownMapReputation> Matches)
{
    public bool IsAmbiguous => Matches.Count > 1;

    /// <summary>
    /// A file on this computer that has the advertised hash, when exactly one
    /// identity shares it. Its bytes have been hashed here, so the verdict is
    /// for a checked file and no longer rests on the advertisement alone.
    /// </summary>
    public FileFingerprint? Held { get; init; }
    public string Scope => "This lookup uses the host’s hash. It does not verify the listing or the downloaded file.";
    public string Summary =>
        Matches.Count switch
        {
            0 => "No previously hashed local file",
            1
                when Held == null
                    && Matches[0].OfficialSource?.Kind
                        is SourceKind.Exact
                            or SourceKind.ReviewedCheat
                            or SourceKind.UnofficialVariant => "Known hash: "
                + Matches[0].Label
                + " · advertised match only",
            1 => "Prior local file: " + Matches[0].Label + " · advertised match only",
            _ => $"Ambiguous SHA-1: {Matches.Count} SHA-256 identities; no file selected",
        };
}

/// <summary>
/// Local, bounded reputation cache. Call from one owner thread. A digest lookup
/// never establishes how an advertised digest was obtained or verifies a listing.
/// </summary>
public sealed class MapReputationLookup
{
    public const string UnknownReason = "Nothing is known about this file. It is on no list and has not been scanned.";
    public const string MissingHash = "The map's hash was not recorded, so its file cannot be identified.";
    public const string HiveLabel = "Trusted from Hive";
    public const string AdvertisedOnly = "This is for the hash the host advertises. The file is not on this PC yet.";
    const int CacheLimit = 4096;
    readonly Catalog catalog;
    readonly string engineVersion,
        rulesVersion;
    readonly OfficialSources? official;
    readonly Func<DateTime> utcNow;
    readonly Dictionary<string, AdvertisedMapReputation> bySha1 = new(StringComparer.Ordinal);
    readonly Dictionary<string, KnownMapReputation> bySha256 = new(StringComparer.Ordinal);
    long catalogRevision = -1;
    OfficialSnapshot? sourceSnapshot;
    bool sourceFresh;

    readonly Func<string>? mapsRoot;
    string root = "";

    /// <param name="mapsRoot">The maps folder. Only files inside it count as held; without it any indexed file does.</param>
    public MapReputationLookup(
        Catalog catalog,
        string engineVersion,
        string rulesVersion,
        OfficialSources? official = null,
        Func<DateTime>? utcNow = null,
        Func<string>? mapsRoot = null
    )
    {
        this.mapsRoot = mapsRoot;
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentException.ThrowIfNullOrWhiteSpace(engineVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(rulesVersion);
        this.catalog = catalog;
        this.engineVersion = engineVersion;
        this.rulesVersion = rulesVersion;
        this.official = official;
        this.utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    static string Hash(string value, int length)
    {
        if (!Digests.IsHex(value, length))
            throw new ArgumentException($"Expected a {length}-character hexadecimal digest", nameof(value));
        return value.ToLowerInvariant();
    }

    DateTime RefreshContext()
    {
        DateTime now = utcNow();
        long revision = catalog.Revision; // Also fails promptly after disposal.
        var snapshot = official?.Snapshot;
        bool fresh =
            snapshot != null && now >= snapshot.CheckedUtc && now - snapshot.CheckedUtc < TimeSpan.FromHours(24);
        string folder = mapsRoot?.Invoke() ?? "";
        if (
            revision != catalogRevision
            || !ReferenceEquals(snapshot, sourceSnapshot)
            || fresh != sourceFresh
            || folder != root
        )
        {
            root = folder;
            bySha1.Clear();
            bySha256.Clear();
            catalogRevision = revision;
            sourceSnapshot = snapshot;
            sourceFresh = fresh;
        }
        return now;
    }

    public AdvertisedMapReputation LookupSha1(string sha1) => LookupSha1(sha1, true);

    public AdvertisedMapReputation LookupSha1(string sha1, bool checkPresence)
    {
        sha1 = Hash(sha1, 40);
        return catalog.ReadLocked(() =>
        {
            DateTime now = RefreshContext();
            if (bySha1.TryGetValue(sha1, out var cached))
                return cached;
            // The map is identified by its hash alone: by the files hashed here that share
            // it, or by a build recorded in this version of LobbyWatch. A file name plays no part.
            var hashes = catalog.LookupSha1(sha1);
            if (sourceSnapshot != null)
                hashes = sourceSnapshot.Identities(hashes, sha1);
            var matches = hashes.Select(hash => ResolveSha256(hash, now)).ToArray();
            if (!checkPresence)
                return new AdvertisedMapReputation(sha1, Array.AsReadOnly(matches));
            var held =
                matches.Length != 1
                    ? null
                    : catalog
                        .Locations(sha1)
                        .FirstOrDefault(file =>
                            string.Equals(file.Sha256, matches[0].Sha256, StringComparison.OrdinalIgnoreCase)
                            && (root.Length == 0 || LocalMapPaths.IsCandidate(file.Path, root))
                            && Fingerprints.IsCurrent(file, root)
                        );
            var result = new AdvertisedMapReputation(sha1, Array.AsReadOnly(matches)) { Held = held };
            if (bySha1.Count >= CacheLimit)
                bySha1.Clear();
            bySha1.Add(sha1, result);
            return result;
        });
    }

    public KnownMapReputation LookupSha256(string sha256)
    {
        sha256 = Hash(sha256, 64);
        return catalog.ReadLocked(() => ResolveSha256(sha256, RefreshContext()));
    }

    KnownMapReputation ResolveSha256(string sha256, DateTime now)
    {
        if (bySha256.TryGetValue(sha256, out var cached))
            return cached;
        var entries = catalog.Lookup(sha256);
        // A subsequent signed release takes precedence over a local download of that version.
        if (sourceSnapshot != null)
            entries.RemoveAll(e => e.FromHive && HiveMapPage.Conflicts(sourceSnapshot, e));
        var scan =
            rulesVersion == ScanService.DefinitionsOnly
                ? null
                : catalog.FindScanSummary(sha256, engineVersion, rulesVersion);
        // No filename is supplied: a publisher match must be an exact SHA-256 match.
        SourceMatch? source = sourceSnapshot == null ? null : OfficialSources.Match(sourceSnapshot, "", sha256, now);
        var kinds = entries.Select(e => e.Classification).ToHashSet(StringComparer.Ordinal);
        bool reviewedCheat = source?.Kind == SourceKind.ReviewedCheat;
        string cheatDetail = reviewedCheat ? source!.Detail : "This exact file is on the known-cheat list.";
        (MapReputationKind kind, string label, string detail) =
            reviewedCheat || kinds.Contains("known_cheat")
                ? (MapReputationKind.KnownCheat, "Known cheat", cheatDetail)
                : scan?.Verdict switch
                {
                    ScanVerdict.KnownPackMatch => (
                        MapReputationKind.KnownCheat,
                        "Known cheat pack",
                        "A scan found a known cheat pack in this file."
                    ),
                    ScanVerdict.SlotDamageModifier => (
                        MapReputationKind.ReviewRequired,
                        ScanVerdict.SlotDamageCaption,
                        "The script changes damage dealt by units belonging to a specific player slot. Open the report for the multiplier and owner check."
                    ),
                    ScanVerdict.CheatLikeCommands => (
                        MapReputationKind.ReviewRequired,
                        "Cheat-like commands",
                        "A scan found player commands that change the game, such as resources, vision or units. No known cheat pack matched. A map's own admin commands can look the same."
                    ),
                    ScanVerdict.ReviewMarkers or ScanVerdict.ProbablePackVariant => (
                        MapReputationKind.ReviewRequired,
                        "Possible cheat pack",
                        "A scan found parts that resemble a known cheat pack. Open the report to see them."
                    ),
                    _ when source?.Kind == SourceKind.UnofficialVariant => (
                        MapReputationKind.UnofficialVariant,
                        source.Status,
                        source.Detail
                    ),
                    ScanVerdict.ScanError => (
                        MapReputationKind.ScanIncomplete,
                        "Scan incomplete",
                        "The scan did not finish, so it says nothing either way."
                    ),
                    _ when kinds.Contains("trusted_release") => (
                        MapReputationKind.TrustedRelease,
                        "Trusted release",
                        "This exact file matches a trusted release in your catalog."
                    ),
                    _ when entries.Any(e => e.FromHive) && source?.Kind == SourceKind.Exact => (
                        MapReputationKind.OfficialRelease,
                        "Official release",
                        source.Detail
                    ),
                    _ when entries.FirstOrDefault(e => e.FromHive) is { } receipt => (
                        MapReputationKind.PersonalTrust,
                        HiveLabel,
                        receipt.Notes
                    ),
                    _ when kinds.Contains("personal_trust") => (
                        MapReputationKind.PersonalTrust,
                        "Personally trusted",
                        "You marked this exact file as trusted."
                    ),
                    _ when source?.Kind == SourceKind.Exact => (
                        MapReputationKind.OfficialRelease,
                        "Official release",
                        source.Release?.Definition == null
                            ? "This exact file is on the publisher's list."
                            : source.Detail
                    ),
                    ScanVerdict.NoKnownSignatureMatch => (
                        MapReputationKind.NoKnownSignatureMatch,
                        ScanVerdict.NoMatchCaption,
                        "The scan found no matching signature or supported behavior in the readable data."
                    ),
                    // Part of the map could not be read. It ranks with a no-match (a publisher's exact
                    // release is still that release) but is never worded as one.
                    ScanVerdict.PartialNoKnownSignatureMatch => (
                        MapReputationKind.PartlyScanned,
                        "Partly scanned",
                        "Part of the map could not be read. Nothing known was found in the rest."
                    ),
                    null => (MapReputationKind.KnownLocalFile, "Unknown map", UnknownReason),
                    _ => (
                        MapReputationKind.ReviewRequired,
                        "Review scan report",
                        "Open the report to see what the scanner returned."
                    ),
                };
        var result = new KnownMapReputation(
            sha256,
            kind,
            label,
            detail,
            scan?.Verdict,
            scan?.Coverage,
            scan?.UpdatedUtc,
            source,
            Array.AsReadOnly(entries.ToArray())
        );
        if (bySha256.Count >= CacheLimit)
            bySha256.Clear();
        bySha256.Add(sha256, result);
        return result;
    }
}
