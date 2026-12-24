using System.Diagnostics;
using LobbyWatch.Replays;

namespace LobbyWatch;

public enum MapReviewFinding
{
    KnownCheat,
    Duplicate,
    Rename,
    NameTaken,
    Official,
    Review,
    Other,
    Unreadable,
}

public sealed record ReviewedFile(string Path, LocalMapMetadata? Metadata, FileFingerprint? File, string Error = "")
{
    public string Title => GameText.Plain(Metadata?.Title ?? "");
}

public sealed record MapReviewItem(
    ReviewedFile Map,
    MapReviewFinding Finding,
    KnownMapReputation? Reputation,
    FileFingerprint? Keep = null,
    string Destination = "",
    OfficialNameCheck? Mismatch = null
)
{
    // Available only in the optional older-releases view. Never replace a normal finding.
    public OlderRelease? Older { get; init; }
    public MapReplacement? Replacement { get; init; }
    public bool Flagged => Finding == MapReviewFinding.KnownCheat || Mismatch != null;

    // A missing catalog entry cannot justify removing a file on its own.
    public bool CanQuarantine =>
        Finding == MapReviewFinding.KnownCheat
        || Finding is MapReviewFinding.Review or MapReviewFinding.Duplicate
            && Mismatch?.Result is OfficialNameResult.DifferentHash or OfficialNameResult.UnpublishedVersion;
    public bool CanRecycle => Finding == MapReviewFinding.Duplicate || CanQuarantine;

    public string? PendingVersion { get; init; }
    public ReleaseStatus? VersionStatus { get; init; }
}

public sealed record MapReplacement(string Url, bool Direct, OfficialRelease? Release, string LocalPath)
{
    internal string? ClaimedHash { get; init; }
}

public sealed record OlderRelease(string Family, string Version, string NewestThree, string Destination);

public sealed record MapReviewResult(
    string Root,
    IReadOnlyList<MapReviewItem> Files,
    IReadOnlyList<MapReleaseOffer> Offers
);

public sealed record MapFolderListing(string Root, bool IncludeSubfolders, IReadOnlyList<string> Paths, long Bytes);

/// <summary>Folder checks and suggestions are local. Only an explicitly approved download contacts a publisher.</summary>
public sealed partial class MapFolderReview(Catalog catalog, OfficialSources sources, string rulesVersion)
{
    public static void ValidateRoot(string root)
    {
        for (DirectoryInfo? dir = new(root); dir != null; dir = dir.Parent)
            if ((File.GetAttributes(dir.FullName) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose a regular map folder. This path contains a link or junction.");
    }

    // Collect sizes from the directory entries. No map is opened before the user
    // confirms a large folder, and the check and the read use the same file list.
    public static MapFolderListing ListFiles(
        string folder,
        bool recursive,
        CancellationToken token,
        bool skipUnreadableFolders = false
    )
    {
        token.ThrowIfCancellationRequested();
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        ValidateRoot(root);
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        if (recursive)
        {
            using (var first = Directory.EnumerateFileSystemEntries(root, "*", options).GetEnumerator())
                first.MoveNext();
            options.RecurseSubdirectories = true;
            options.IgnoreInaccessible = skipUnreadableFolders;
        }
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
        {
            token.ThrowIfCancellationRequested();
            if (PathPolicy.IsMap(file.Name) && paths.Add(file.FullName))
                bytes = checked(bytes + file.Length);
        }
        token.ThrowIfCancellationRequested();
        return new(root, recursive, paths.Order(StringComparer.OrdinalIgnoreCase).ToArray(), bytes);
    }

    public Task<MapReviewResult> ScanAsync(
        string folder,
        bool recursive,
        CancellationToken token,
        IProgress<(int Done, int Total)>? progress = null
    ) => ScanAsync(ListFiles(folder, recursive, token), token, progress);

    public async Task<MapReviewResult> ScanAsync(
        MapFolderListing listing,
        CancellationToken token,
        IProgress<(int Done, int Total)>? progress = null
    )
    {
        var (root, _, paths, _) = listing;
        var maps = new List<ReviewedFile>(paths.Count);
        using var reader = new MapReaderSession();
        var clock = Stopwatch.StartNew();
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            LocalMapMetadata? metadata = null;
            try
            {
                metadata = LocalMapInventory.Read(catalog, path, root, token, reader, change =>
                    catalog.RecordInventory([change])
                );
                var file = await LocalMapInventory.VerifyAsync(catalog, metadata, root, token).ConfigureAwait(false);
                maps.Add(new(path, metadata, file));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                maps.Add(new(path, metadata, null, e.Message));
            }
            if (maps.Count == 1 || maps.Count == paths.Count || clock.ElapsedMilliseconds >= 100)
            {
                progress?.Report((maps.Count, paths.Count));
                clock.Restart();
            }
        }
        token.ThrowIfCancellationRequested();
        return Classify(root, maps, token);
    }

    // A scheduled or manual publisher refresh may finish after a folder check.
    // Recompute download suggestions from the checked hashes without rescanning.
    public MapReviewResult RefreshOffers(MapReviewResult review)
    {
        var offers = MapReleaseOffer.Missing(sources.Snapshot, review.Files, DateTime.UtcNow);
        return offers.SequenceEqual(review.Offers) ? review : review with { Offers = offers };
    }

    internal MapReviewResult Classify(string root, List<ReviewedFile> maps, CancellationToken token)
    {
        var lookup = new MapReputationLookup(catalog, ScanService.EngineVersion, rulesVersion, sources);
        var snapshot = sources.Snapshot;
        var older = OlderReleases(snapshot);
        var releases = snapshot
            .AllReleases.Where(r => !r.Superseded && Digests.IsSha256(r.Sha256))
            .ToLookup(r => r.Sha256, StringComparer.OrdinalIgnoreCase);
        var copies = maps.Where(m => m.File != null).ToLookup(m => m.File!.Sha256, StringComparer.OrdinalIgnoreCase);
        var strikeVersions = snapshot
            .AllReleases.Where(r => r.Definition?.Family == "Direct Strike" && !r.Superseded)
            .Select(r => r.Version)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var files = new List<MapReviewItem>(maps.Count);
        foreach (var map in maps.Where(m => m.File == null))
            files.Add(new(map, MapReviewFinding.Unreadable, null));

        foreach (var group in copies)
        {
            token.ThrowIfCancellationRequested();
            var known = lookup.LookupSha256(group.Key);
            // Prefer the publisher's name, then a copy we can rename back to it.
            string? original =
                known.VerifiedPublisher && known.OfficialSource?.Release is { Superseded: false } upload
                    ? upload.Name
                    : null;

            var ordered = OrderCopies(group, original);
            var preferred = ordered[0].File!;
            var warning = snapshot.Definitions?.Find(group.Key);
            string? warnedFamily = warning?.Classification == "known_cheat" ? warning.Family : null;
            foreach (var map in ordered)
            {
                var claim = MapIdentityReport.OfficialName(
                    catalog,
                    snapshot,
                    DateTime.UtcNow,
                    map.Path,
                    "",
                    [group.Key],
                    "This file",
                    map.Title
                );

                string? pending = PendingStrikeVersion(map, known, claim, strikeVersions);
                var mismatch = pending == null && MapFlagText.Fraud(claim.Flag) ? claim : null;
                var (finding, keep, destination) = ClassifyCopy(map, preferred, original, known, mismatch);
                files.Add(
                    new(map, finding, known, keep, destination, mismatch)
                    {
                        PendingVersion = pending,
                        VersionStatus = known.Kind == MapReputationKind.KnownCheat ? null : claim.Status,
                        Replacement =
                            pending != null ? new MapReplacement(MapCatalogs.StrikePage, false, null, "")
                            : mismatch == null && warnedFamily == null ? null
                            : FindReplacement(
                                snapshot,
                                mismatch ?? OfficialNameCheck.None,
                                warnedFamily,
                                lookup,
                                releases,
                                copies
                            ),
                        Older = mismatch == null ? SuggestMove(older, root, map, known) : null,
                    }
                );
            }
        }
        var offers = MapReleaseOffer.Missing(snapshot, files, DateTime.UtcNow);
        return new(
            root,
            files.OrderBy(f => f.Finding).ThenBy(f => f.Map.Path, StringComparer.OrdinalIgnoreCase).ToArray(),
            offers
        );
    }

    static ReviewedFile[] OrderCopies(IEnumerable<ReviewedFile> group, string? original)
    {
        return group
            .OrderByDescending(m =>
                string.Equals(MapFileNames.Leaf(m.Path), original, StringComparison.OrdinalIgnoreCase)
            )
            .ThenByDescending(m => original != null && MapFileNames.IsCopyOf(m.Path, original))
            .ThenBy(m => MapFileNames.Leaf(m.Path) != MapFileNames.Released(m.Path))
            .ThenBy(m => m.Path.Length)
            .ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    // A name can suggest a pending release, but never grants trust or a recycle action.
    static string? PendingStrikeVersion(
        ReviewedFile map,
        KnownMapReputation known,
        OfficialNameCheck claim,
        HashSet<string> strikeVersions
    )
    {
        if (known.Kind != MapReputationKind.KnownLocalFile)
            return null;
        if (
            claim.Result != OfficialNameResult.None
            && claim is not { Result: OfficialNameResult.UnrecognizedFile, Name: "Direct Strike" }
        )
            return null;
        string? name = PublisherVersionClaim.Claimed(
            "Direct Strike",
            Path.GetFileNameWithoutExtension(MapFileNames.Released(map.Path))
        );
        string? title = PublisherVersionClaim.Claimed("Direct Strike", map.Title);

        if (name != null && title != null && !name.Equals(title, StringComparison.OrdinalIgnoreCase))
            return null;

        string? version = name ?? title;
        return version != null && !strikeVersions.Contains(version) ? version : null;
    }

    static (MapReviewFinding Finding, FileFingerprint? Keep, string Destination) ClassifyCopy(
        ReviewedFile map,
        FileFingerprint preferred,
        string? original,
        KnownMapReputation known,
        OfficialNameCheck? mismatch
    )
    {
        if (known.Kind == MapReputationKind.KnownCheat)
            return (MapReviewFinding.KnownCheat, null, "");
        if (DistinctCopies(map.File!, preferred))
            return (MapReviewFinding.Duplicate, preferred, "");
        if (mismatch != null)
            return (MapReviewFinding.Review, null, "");
        if (original != null && MapFileNames.IsCopyOf(map.Path, original))
        {
            string destination = Path.Combine(Path.GetDirectoryName(map.Path)!, original);
            var finding = Path.Exists(destination) ? MapReviewFinding.NameTaken : MapReviewFinding.Rename;
            return (finding, null, destination);
        }
        if (known.VerifiedPublisher)
            return (MapReviewFinding.Official, null, "");
        if (known.Kind is MapReputationKind.ReviewRequired or MapReputationKind.ScanIncomplete)
            return (MapReviewFinding.Review, null, "");
        return (MapReviewFinding.Other, null, "");
    }

    static MapReplacement? FindReplacement(
        OfficialSnapshot snapshot,
        OfficialNameCheck claim,
        string? warnedFamily,
        MapReputationLookup lookup,
        ILookup<string, OfficialRelease> releases,
        ILookup<string, ReviewedFile> copies
    )
    {
        // A title and filename can claim different releases. Never guess between them.
        var hashes = claim
            .Files.Where(f => !f.Superseded && Digests.IsSha256(f.Sha256))
            .Select(f => f.Sha256)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (hashes.Length > 1 && warnedFamily == null)
        {
            // A shared releases index is useful here. Never send a player to a
            // version-specific link, or derive a URL from the map's own text.
            if (hashes.Any(h => !releases[h].Any()))
                return null;
            var pages = hashes.SelectMany(h => releases[h]).Select(r => r.Repository?.Page).Distinct().ToArray();
            return pages is [string page] ? new(page, false, null, "") : null;
        }

        var exact =
            hashes.Length == 1
                ? releases[hashes[0]].FirstOrDefault(r => warnedFamily == null || r.Family == warnedFamily)
                : null;
        string? family = warnedFamily ?? exact?.Family ?? claim.ClaimedFamily;
        // A verified local comparison stays available without recommending
        // the download of an obsolete file. Newer installs have their own Updates row.
        var release =
            exact != null && copies.Contains(exact.Sha256) ? exact
            : family == null ? null
            : PublisherVersionClaim.LatestStable(snapshot, family, exact);
        if (release == null)
            return warnedFamily == null && exact == null ? PublisherPage(claim) : null;
        if (lookup.LookupSha256(release.Sha256).Kind == MapReputationKind.KnownCheat)
            return null;
        string local = copies[release.Sha256].Select(m => m.Path).FirstOrDefault() ?? "";
        bool direct = ReviewedDefinitions.Https(release.AssetUrl);
        string link =
            direct ? release.AssetUrl
            : ReviewedDefinitions.Https(release.Source) ? release.Source
            : "";
        if (local.Length > 0 || link.Length > 0)
            return new(link, direct, release, local) { ClaimedHash = exact?.Sha256 };

        return PublisherPage(claim);
    }

    // An unlisted version may have a publisher page, but has no verified file to download.
    static MapReplacement? PublisherPage(OfficialNameCheck claim) =>
        ReviewedDefinitions.Https(claim.Source) ? new(claim.Source, false, null, "") : null;

    // Different directory entries can be hard links to a single file. Never recommend
    // recycling one of these as if it were a separate, space-consuming copy.
    static bool DistinctCopies(FileFingerprint file, FileFingerprint keep) =>
        !file.Path.Equals(keep.Path, StringComparison.OrdinalIgnoreCase)
        && !file.Identity.Equals(keep.Identity, StringComparison.OrdinalIgnoreCase)
        && file.Sha256.Equals(keep.Sha256, StringComparison.OrdinalIgnoreCase);

    // Preserve the three newest stable releases. Recorded beta tags can lack
    // the publisher's prerelease flag, so check both the metadata and the tag.
    static Dictionary<string, OlderRelease> OlderReleases(OfficialSnapshot snapshot)
    {
        var result = new Dictionary<string, OlderRelease>(StringComparer.OrdinalIgnoreCase);
        var releases = snapshot
            .AllReleases.Concat(OfficialSources.RecordedLegion)
            .Where(r => !r.Prerelease && !r.Superseded && Digests.IsSha256(r.Sha256) && r.Comparable)
            .Select(r => (Release: r, Order: PublisherVersionClaim.Order(r.Version)))
            .Where(r => r.Order is { Stage: >= 0 })
            .OrderByDescending(r => r.Order)
            .DistinctBy(r => r.Release.Sha256, StringComparer.OrdinalIgnoreCase);
        foreach (var series in releases.GroupBy(r => r.Release.Family, StringComparer.OrdinalIgnoreCase))
        {
            // Several hotfixes or letter revisions of one release (11.4c-hf8,
            // 11.4c-hf9) must not push the whole 11.4 line into the archive.
            var versions = series.GroupBy(r => r.Order!.Value.Number).ToArray();
            if (versions.Length <= 3)
                continue;
            string newest = string.Join(
                ", ",
                versions.Take(3).Select(v => v.First().Release.Version.TrimStart('v', 'V'))
            );
            foreach (var (release, _) in versions.Skip(3).SelectMany(v => v))
                result.Add(release.Sha256, new(series.Key, release.Version.TrimStart('v', 'V'), newest, ""));
        }
        return result;
    }

    static OlderRelease? SuggestMove(
        Dictionary<string, OlderRelease> older,
        string root,
        ReviewedFile map,
        KnownMapReputation known
    )
    {
        if (!known.VerifiedPublisher || !older.TryGetValue(known.Sha256, out var release))
            return null;
        string relative = Path.GetRelativePath(root, map.Path);
        if (
            Path.GetFileName(root).Equals("older", StringComparison.OrdinalIgnoreCase)
            || relative.Split(Path.DirectorySeparatorChar).Contains("older", StringComparer.OrdinalIgnoreCase)
        )
            return null;
        string destination = Path.Combine(root, "older", relative);
        if (
            LocalMapPaths.Resolve(destination, root) == null
            || !ArchiveFolder(root, destination, create: false)
            || Path.Exists(destination)
        )
            return null;
        return release with { Destination = destination };
    }

    // Preserve subfolders, checking every existing component before descending into
    // it. Do not create anything while building suggestions.
    static bool ArchiveFolder(string root, string destination, bool create)
    {
        string folder = root;
        foreach (
            var part in Path.GetRelativePath(root, Path.GetDirectoryName(destination)!)
                .Split(Path.DirectorySeparatorChar)
        )
        {
            folder = Path.Combine(folder, part);
            if (!Path.Exists(folder))
            {
                if (!create)
                    return true;
                Directory.CreateDirectory(folder);
            }
            var attributes = new DirectoryInfo(folder).Attributes;
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                return false;
        }
        return true;
    }
}
