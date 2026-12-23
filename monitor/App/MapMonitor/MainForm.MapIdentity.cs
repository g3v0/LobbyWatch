using LobbyWatch;

internal sealed partial class MainForm
{
    EvidencePresentation LocalFileVerdict(MapRow row, string hash, KnownMapReputation? known = null)
    {
        if (known == null && hash.Length == 64)
            known = reputation.Value.LookupSha256(hash);
        if (row.AdvertisementMismatch.Length > 0 && known?.Kind != MapReputationKind.KnownCheat)
            known = new(
                hash,
                MapReputationKind.ReviewRequired,
                MapFlagText.NotAdvertised,
                row.AdvertisementMismatch,
                null,
                null,
                null,
                null,
                []
            );
        var evidence = PresentationPolicy.ForLocal(known, hash, settings.Presentation);
        return row.HistoricalEvidence && hash.Length == 64
            ? PresentationPolicy.ForClaim(
                evidence,
                MapIdentityReport.OfficialName(
                    catalog,
                    official.Snapshot,
                    DateTime.UtcNow,
                    row.Name,
                    "",
                    [hash],
                    "The last checked file"
                ),
                settings.Presentation
            )
            : evidence;
    }

    EvidencePresentation ResolveDisplay(MapRow row)
    {
        row.TitleRevision = InventoryForDisplay;
        // A warning about this filename can stand beside a verdict for the bytes.
        var claim =
            row.Hash.Length == 64
                ? MapIdentityReport.OfficialName(
                    catalog,
                    official.Snapshot,
                    DateTime.UtcNow,
                    row.Name,
                    "",
                    [row.Hash],
                    "This file",
                    catalog.InventoryAt(row.Path) is { } meta
                    && fingerprints.TryGetValue(row.Path, out var fp)
                    && fp.Sha256 == row.Hash
                    && LocalMapInventory.MatchesReader(meta)
                    && Fingerprints.Matches(fp, meta.Stamp)
                        ? meta.Title
                        : ""
                )
                : OfficialNameCheck.None;
        row.Flags = claim.Flag;
        row.VersionCheckEpoch = official.Snapshot.VersionCheckEpoch(DateTime.UtcNow);
        return PresentationPolicy.ForClaim(LocalFileVerdict(row, row.Hash), claim, settings.Presentation);
    }

    EvidencePresentation DisplayFor(MapRow row)
    {
        string? hash = row.Hash.Length == 64 ? row.Hash : null;
        if (
            row.Display is { } display
            && (row.TitleRevision == null || row.TitleRevision == InventoryForDisplay)
            && row.VersionCheckEpoch == official.Snapshot.VersionCheckEpoch(DateTime.UtcNow)
            && string.Equals(display.Sha256, hash, StringComparison.OrdinalIgnoreCase)
        )
            return display;
        return row.Display = ResolveDisplay(row);
    }

    string Standing(string sha256, MapFlags flags)
    {
        if (sha256.Length != 64)
            return "";
        var verdict = PresentationPolicy.ForLocal(reputation.Value.LookupSha256(sha256), sha256, settings.Presentation);
        return CompactMapStatus.From(verdict, flags: flags).Caption;
    }

    bool VerifiedPublisher(string hash) => reputation.Value.LookupSha256(hash).VerifiedPublisher;

    // These inputs affect verdicts and the labels of individual copies in a report.
    readonly record struct IdentityRevision(
        string Folder,
        long Catalog,
        long Inventory,
        OfficialSnapshot Sources,
        bool Fresh,
        long VersionCheckEpoch,
        long Styles
    );

    IdentityRevision IdentityRevisionAt(DateTime now)
    {
        var sources = official.Snapshot;
        return new(
            settings.MapsFolder,
            catalog.Revision,
            InventoryForDisplay,
            sources,
            OfficialSources.Fresh(sources, now),
            sources.VersionCheckEpoch(now),
            mapStyleRevision
        );
    }

    // The card and file details can request the same local file on every refresh.
    (FileFingerprint File, IdentityRevision Revision)? localIdentityKey;
    MapIdentityReport localIdentity = MapIdentityReport.Empty;

    MapIdentityReport FileIdentity(FileFingerprint file)
    {
        var now = DateTime.UtcNow;
        var revision = IdentityRevisionAt(now);
        var key = (file, revision);
        if (localIdentityKey != key)
        {
            localIdentity = MapIdentityReport.ForFile(
                catalog,
                revision.Folder,
                file,
                revision.Sources,
                now,
                flaggedStanding: Standing
            );
            localIdentityKey = key;
        }
        return localIdentity;
    }

    MapIdentityReport ResolveLobbyIdentity(
        IdentityRevision revision,
        DateTime now,
        string mapFile,
        string sha1,
        FileFingerprint? inUse,
        string mapName,
        bool hashFromReplay = false
    ) =>
        MapIdentityReport.Resolve(
            catalog,
            revision.Folder,
            mapFile,
            sha1,
            revision.Sources,
            now,
            inUse: inUse,
            mapName: mapName,
            flaggedStanding: Standing,
            verifiedPublisher: VerifiedPublisher,
            hashFromReplay: hashFromReplay
        );

    // The dashboard and listings window each reuse the last report for their own selection.
    sealed class IdentityCache
    {
        (string Map, string Sha1, string Name, FileFingerprint? InUse, IdentityRevision Revision, bool FromReplay)? key;
        MapIdentityReport report = MapIdentityReport.Empty;

        public MapIdentityReport Get(
            MainForm form,
            string map,
            string sha1,
            FileFingerprint? inUse,
            string mapName,
            bool fromReplay = false
        )
        {
            var now = DateTime.UtcNow;
            var revision = form.IdentityRevisionAt(now);
            var next = (map, sha1, mapName, inUse, revision, fromReplay);
            if (key != next)
            {
                report = form.ResolveLobbyIdentity(revision, now, map, sha1, inUse, mapName, fromReplay);
                key = next;
            }
            return report;
        }
    }

    readonly IdentityCache currentFiles = new(),
        listingFiles = new();

    MapIdentityReport CurrentFiles(string map, string sha1, FileFingerprint? inUse, string mapName) =>
        currentFiles.Get(this, map, sha1, inUse, mapName);

    FileFingerprint? CheckedLobbyFile(MapActivity activity)
    {
        var handles = lobbyHandles is { } sample && sample.Key == activity.Key ? sample.Maps : [];
        return ObservedLobbyFile(activity, settings.MapsFolder, VerifiedFiles(), handles);

        IEnumerable<FileFingerprint> VerifiedFiles()
        {
            foreach (var row in maps.Values)
                if (
                    row.VerifiedForActivity(activity.Key)
                    && fingerprints.TryGetValue(row.Path, out var file)
                    && file.Sha256 == row.Hash
                )
                    yield return file;
        }
    }

    internal static FileFingerprint? ObservedLobbyFile(
        MapActivity activity,
        string root,
        IEnumerable<FileFingerprint> verifiedFiles,
        IReadOnlyList<OpenMap> handles
    )
    {
        bool SettledPath(string path) =>
            !activity.HostNamed && MapActivity.MapPathMatches(path, activity.MapFile, root);
        if (handles.Count == 0)
        {
            if (activity.HostNamed)
                return null;
            var named = verifiedFiles.Where(file => SettledPath(file.Path)).Distinct().Take(2).ToArray();
            return named is [var unique] ? unique : null;
        }

        // Choose from the complete sample first. Filtering to verified files first could
        // silently discard an unchecked handle and turn an ambiguous sample into a match.
        var candidates =
            handles.Count == 1 ? handles : handles.Where(handle => SettledPath(handle.Path)).Take(2).ToArray();
        if (candidates is not [var held] || held.Identity.Length == 0)
            return null;
        var observed = verifiedFiles.FirstOrDefault(file =>
            SamePath(file.Path, held.Path) && file.Identity == held.Identity
        );
        if (observed == null || SettledPath(observed.Path))
            return observed;
        if (activity.AdvertisedSha1.Length != 40)
            return null;
        return observed.Sha1.Equals(activity.AdvertisedSha1, StringComparison.OrdinalIgnoreCase) ? observed : null;
    }
}
