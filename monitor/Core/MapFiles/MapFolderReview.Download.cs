namespace LobbyWatch;

public sealed class CheckedDownload
{
    public FileFingerprint File { get; }
    public string Name => Path.GetFileName(Destination);
    public string Destination { get; }
    public bool TrustedFromHive => Receipt != null;
    internal CatalogEntry? Receipt { get; }

    internal CheckedDownload(FileFingerprint file, string destination, CatalogEntry? receipt = null) =>
        (File, Destination, Receipt) = (file, destination, receipt);
}

public sealed class MissingPublisherHashException(string sha256)
    : IOException(
        "No matching publisher hash is available. The download stays where it is."
            + Environment.NewLine
            + "File SHA-256  "
            + sha256
    )
{
    public string Sha256 { get; } = sha256;
}

public sealed partial class MapFolderReview
{
    // Keep the claimed hash for evidence, including after quarantine. Only the
    // suggestion list may advance it. A confirmed download always stays exact.
    internal IReadOnlyList<MapReleaseOffer> MissingCopies(
        MapReviewResult review,
        IEnumerable<string> removed,
        bool suggestLatest = false
    )
    {
        var wanted = removed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in review.Files)
            if (item.Flagged && item.Replacement?.Release is { } release)
                wanted.Add(release.Sha256);
        if (wanted.Count == 0)
            return [];
        foreach (var item in review.Files)
            if (item.Map.File is { } file)
                wanted.Remove(file.Sha256);
        if (wanted.Count == 0)
            return [];

        var snapshot = sources.Snapshot;
        if (suggestLatest)
        {
            // Never restore an obsolete version just because a flagged file
            // borrowed its name. Do not guess between editions or reuploads.
            var releases = snapshot.AllReleases.Where(r => !r.Superseded && Digests.IsSha256(r.Sha256)).ToArray();
            foreach (string hash in wanted.ToArray())
            {
                wanted.Remove(hash);
                var claimed = releases.FirstOrDefault(r => r.Sha256.Equals(hash, StringComparison.OrdinalIgnoreCase));
                if (
                    claimed != null
                    && PublisherVersionClaim.LatestStable(snapshot, claimed.Family, claimed) is { } latest
                )
                    wanted.Add(latest.Sha256);
            }
            foreach (var item in review.Files)
                if (item.Map.File is { } file)
                    wanted.Remove(file.Sha256);
        }
        if (wanted.Count == 0)
            return [];

        var lookup = new MapReputationLookup(catalog, ScanService.EngineVersion, rulesVersion, sources);
        var offers = new List<MapReleaseOffer>();
        foreach (
            var release in snapshot
                .AllReleases.Where(r => !r.Superseded && wanted.Contains(r.Sha256))
                .OrderByDescending(r => ReviewedDefinitions.Https(r.AssetUrl))
                .DistinctBy(r => r.Sha256, StringComparer.OrdinalIgnoreCase)
        )
        {
            bool direct = ReviewedDefinitions.Https(release.AssetUrl);
            if (
                !direct && !ReviewedDefinitions.Https(release.Source)
                || lookup.LookupSha256(release.Sha256).Kind == MapReputationKind.KnownCheat
            )
                continue;
            offers.Add(new(release.Family, release, direct ? release.AssetUrl : release.Source, direct, false, ""));
        }
        return offers;
    }

    public void CheckOffer(MapReviewResult review, MapReleaseOffer offer)
    {
        if (!MissingCopies(review, [offer.Release.Sha256]).Contains(offer))
            throw new IOException("This publisher offer changed. Check the folder again.");
    }

    // The confirmed offer binds the URL, destination name and digest. Re-check it
    // at both ends of the transfer and never expose partial files as maps.
    public async Task DownloadOfficialAsync(MapReviewResult review, MapReleaseOffer offer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!offer.Direct)
            throw new IOException("Open the publisher page to get this map.");
        CheckOffer(review, offer);
        string target = Target(review.Root, offer.Release.Name);
        if (Path.Exists(target))
            throw new IOException("The official filename is already in use.");
        string temp = Path.Combine(review.Root, $".LobbyWatch-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            await using (
                var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true)
            )
            {
                created = true;
                Fingerprints.CheckExactPath(output);
                await sources.DownloadMap(offer.Release, output, token).ConfigureAwait(false);
                CheckOffer(review, offer);
                if (Target(review.Root, offer.Release.Name) != target)
                    throw new IOException("The download destination changed.");
                Fingerprints.CheckExactPath(output);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, target, overwrite: false);
            created = false;
        }
        finally
        {
            if (created)
                File.Delete(temp);
        }
    }

    KnownMapReputation DownloadReputation(string hash, string? expected)
    {
        if (expected != null && !hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new IOException("This file doesn’t match the selected publisher release. Nothing was copied.");
        var lookup = new MapReputationLookup(catalog, ScanService.EngineVersion, rulesVersion, sources);
        var known = lookup.LookupSha256(hash);
        if (known.Kind == MapReputationKind.KnownCheat)
            throw new IOException("This file matches a known cheat. Nothing was copied.");
        return known;
    }

    OfficialRelease? PublisherRelease(string hash) =>
        sources.Snapshot.AllReleases.FirstOrDefault(r =>
            !r.Superseded && r.Sha256.Equals(hash, StringComparison.OrdinalIgnoreCase)
        );

    static bool Eligible(KnownMapReputation known) =>
        known.Kind
            is MapReputationKind.KnownLocalFile
                or MapReputationKind.PersonalTrust
                or MapReputationKind.NoKnownSignatureMatch
                or MapReputationKind.PartlyScanned;

    bool StillTrusted(CheckedDownload download)
    {
        var known = DownloadReputation(download.File.Sha256, null);
        if (PublisherRelease(download.File.Sha256) is { } release)
            return release.Name == download.Name;
        return download.Receipt is { } receipt
            && known.TrustedFromHive
            && known.CatalogEntries.Contains(receipt)
            && receipt.Name == download.Name
            && !HiveMapPage.Conflicts(sources.Available, receipt);
    }

    static string Target(string root, string name)
    {
        ValidateRoot(root);
        if (
            !Path.IsPathFullyQualified(root)
            || name.Length == 0
            || name != Path.GetFileName(name)
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !LocalMapPaths.IsCandidate(Path.Combine(root, name), root)
        )
            throw new IOException("The publisher filename cannot be used in this map folder.");
        return Path.Combine(root, name);
    }

    // A manually selected file can match a publisher entry but cannot establish Hive provenance.
    public async Task<CheckedDownload> CheckDownloadAsync(
        MapReviewResult review,
        string path,
        string? expected,
        CancellationToken token,
        HiveDownload? hive = null
    )
    {
        string folder = Path.GetDirectoryName(path) ?? "";
        if (LocalMapPaths.ResolveSelectedFile(folder, Path.GetFileName(path), folder) == null)
            throw new IOException("Choose a completed .w3x or .w3m file in a regular local folder.");
        var file = await Fingerprints.Hash(path, token, folder, requireExactPath: true).ConfigureAwait(false);
        var known = DownloadReputation(file.Sha256, expected);
        token.ThrowIfCancellationRequested();
        if (PublisherRelease(file.Sha256) is { } release)
        {
            if (
                hive?.Page.Family == HiveMapPage.Xnd
                && (
                    release.Definition?.Family != HiveMapPage.Xnd
                    || release.Name != hive.Name
                    || hive.Name != Path.GetFileName(path)
                )
            )
                throw new IOException("The selected Xnd version does not match the signed release.");
            if (
                hive != null
                && release.Definition?.Family == hive.Page.Family
                && release.Name.Equals(hive.Name, StringComparison.OrdinalIgnoreCase)
                && hive.Name == Path.GetFileName(path)
            )
                catalog.RememberHiveDownload(hive.Entry(file.Sha256, release.Version), file.Sha1);
            return new(file, Target(review.Root, release.Name));
        }
        if (hive == null || expected != null || !Eligible(known) || hive.Name != Path.GetFileName(path))
            throw new MissingPublisherHashException(file.Sha256);

        var receipt = HiveReceipt(hive, file, folder, token);
        token.ThrowIfCancellationRequested();
        if (!catalog.RememberHiveDownload(receipt, file.Sha1))
            throw new IOException(
                "Check My catalog. Personal trust is off or there’s an existing decision for this file."
            );
        return new(file, Target(review.Root, hive.Name), receipt);
    }

    CatalogEntry HiveReceipt(HiveDownload hive, FileFingerprint file, string folder, CancellationToken token)
    {
        string family = hive.Page.Family;
        string? version = PublisherVersionClaim.Claimed(family, Path.GetFileNameWithoutExtension(hive.Name));
        if (version == null || PublisherVersionClaim.Order(version) == null)
            throw new MissingPublisherHashException(file.Sha256);
        var entry = hive.Entry(file.Sha256, version);
        // Even if the user turned a feed off, never use a download to bypass a reviewed
        // warning, a disabled signed identity or a different hash for this same version.
        var available = sources.Available;
        if (available.Definitions?.Find(file.Sha256) != null || HiveMapPage.Conflicts(available, entry))
            throw new IOException("This file conflicts with an existing definition. It wasn’t added to My catalog.");

        using var stream = File.Open(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!Fingerprints.Matches(file, Fingerprints.StampMapStream(stream, folder)))
            throw new IOException("The download changed during verification.");
        using var reader = new MapReaderSession();
        var (title, _, _) = reader.Titles(stream, 0, token, download: true);
        string? claimed = PublisherVersionClaim.Claimed(family, title);
        if (family == HiveMapPage.Xnd && (claimed == null || !hive.Page.Advertises(version)))
            throw new IOException("A new Xnd version needs a matching Hive page, filename and map title.");
        var identity = MapIdentityReport.OfficialName(
            catalog,
            available,
            DateTime.UtcNow,
            hive.Name,
            file.Sha1,
            [file.Sha256],
            "This download",
            title
        );
        if (
            claimed != null && PublisherVersionClaim.Order(claimed) != PublisherVersionClaim.Order(version)
            || identity.Result is not (OfficialNameResult.None or OfficialNameResult.UnrecognizedFile)
            || identity.Result == OfficialNameResult.UnrecognizedFile && identity.Name != family
        )
            throw new IOException("The map identity conflicts with the selected Hive release. Nothing was added.");
        return entry;
    }

    // Confirmation binds the source, exact bytes, release and destination. Keep partial
    // downloads out of the map inventory and publish the verified copy without replacing files.
    public async Task CopyDownloadAsync(MapReviewResult review, CheckedDownload download, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = download.File.Path;
        string folder = Path.GetDirectoryName(path)!;
        string target = Target(review.Root, download.Name);
        if (download.Destination != target || Path.Exists(target))
            throw new IOException("The destination changed or is already occupied. No file was replaced.");
        if (LocalMapPaths.ResolveSelectedFile(folder, Path.GetFileName(path), folder) == null)
            throw new IOException("The download path changed. Choose the file again.");
        string temp = Path.Combine(review.Root, $".LobbyWatch-{Guid.NewGuid():N}.tmp");
        try
        {
            var copy = await Fingerprints.Snapshot(path, temp, token, folder).ConfigureAwait(false);
            if (copy != download.File || !StillTrusted(download) || Target(review.Root, download.Name) != target)
                throw new IOException("The download or publisher record changed. Check the file again.");
            token.ThrowIfCancellationRequested();
            File.Move(temp, target, overwrite: false);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
