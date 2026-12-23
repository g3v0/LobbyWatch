namespace LobbyWatch;

public sealed partial class MapFolderReview
{
    // Keep the original relative path for recovery. The extra extension keeps a
    // quarantined file out of Warcraft and subsequent recursive map inventories.
    public static string QuarantinePath(MapReviewResult review, MapReviewItem item)
    {
        if (!item.CanQuarantine || LocalMapPaths.Resolve(item.Map.Path, review.Root) == null)
            throw new IOException("Only a checked fake map or known cheat can be quarantined.");
        string path = Path.Combine(review.Root, "Quarantine", Path.GetRelativePath(review.Root, item.Map.Path));
        ValidateRoot(review.Root);
        if (LocalMapPaths.Resolve(path, review.Root) == null || !ArchiveFolder(review.Root, path, create: false))
            throw new IOException("This map cannot be moved to Quarantine.");
        return path + ".disabled";
    }

    // Called only for a confirmed suggestion. Keep the other copy read-locked until the
    // shell completes. Rehash both paths because the review may have been open for hours.
    public async Task ApplyAsync(
        MapReviewResult review,
        MapReviewItem item,
        Action<string> recycle,
        CancellationToken token,
        bool moveToOlder = false,
        string? quarantineTo = null
    )
    {
        if (
            !review.Files.Contains(item)
            || item.Map.File is not { } file
            || !file.Path.Equals(item.Map.Path, StringComparison.OrdinalIgnoreCase)
        )
            throw new InvalidOperationException("Select a checked file in this review.");
        string root = review.Root;
        if (quarantineTo != null && (moveToOlder || quarantineTo != QuarantinePath(review, item)))
            throw new IOException("The quarantine destination changed. Check the folder again.");

        void MoveToSubfolder(string destination)
        {
            token.ThrowIfCancellationRequested();
            ValidateRoot(root);
            if (!ArchiveFolder(root, destination, create: true))
                throw new IOException("The destination contains a link or a file in place of a folder.");
            ValidateRoot(Path.GetDirectoryName(destination)!);
            if (!Fingerprints.IsCurrent(file, root))
                throw new IOException("The file changed. Check the folder again.");
            token.ThrowIfCancellationRequested();
            File.Move(file.Path, destination, overwrite: false);
        }

        async Task Verify(FileFingerprint expected)
        {
            if (
                LocalMapPaths.ResolveSelectedFile(
                    Path.GetDirectoryName(expected.Path)!,
                    Path.GetFileName(expected.Path),
                    root
                ) == null
                || await Task.Run(() => Fingerprints.Hash(expected.Path, token, root, requireExactPath: true), token)
                    != expected
            )
                throw new IOException("A file changed or moved. Review the folder again.");
        }

        await Verify(file);
        var keep = moveToOlder ? null : item.Keep;
        if (!moveToOlder && keep == null && item.Replacement is { LocalPath.Length: > 0 } official)
            keep = review.Files.FirstOrDefault(f => f.Map.Path == official.LocalPath)?.Map.File
                ?? throw new IOException("The official copy is missing. Check the folder again.");
        using var retained =
            keep == null ? null : new FileStream(keep.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (keep != null)
            await Verify(keep);
        token.ThrowIfCancellationRequested();
        var known = new MapReputationLookup(catalog, ScanService.EngineVersion, rulesVersion, sources).LookupSha256(
            file.Sha256
        );
        if (!Fingerprints.IsCurrent(file, root))
            throw new IOException("The file changed. Review the folder again.");
        if (moveToOlder)
        {
            var snapshot = sources.Snapshot;
            if (
                item.Older is not { } older
                || older != SuggestMove(OlderReleases(snapshot), root, item.Map, known)
                || MapFlagText.Fraud(
                    MapIdentityReport
                        .OfficialName(
                            catalog,
                            snapshot,
                            DateTime.UtcNow,
                            file.Path,
                            "",
                            [file.Sha256],
                            "This file",
                            item.Map.Title
                        )
                        .Flag
                )
            )
                throw new IOException("The release or its destination changed. Review the folder again.");
            MoveToSubfolder(older.Destination);
        }
        else if (item.CanRecycle)
        {
            if (
                item.Finding == MapReviewFinding.Duplicate
                && (item.Keep == null || !DistinctCopies(file, item.Keep) || !Fingerprints.IsCurrent(item.Keep, root))
            )
                throw new IOException("The other copy changed. Check the folder again.");
            if (item.Finding == MapReviewFinding.KnownCheat && known.Kind != MapReputationKind.KnownCheat)
                throw new IOException("The cheat finding changed. Check the folder again.");
            if (item.Finding != MapReviewFinding.KnownCheat && item.CanQuarantine && item.Mismatch is { } warning)
            {
                // A name warning can expire or disappear when the publisher updates its list.
                var current = MapIdentityReport.OfficialName(
                    catalog,
                    sources.Snapshot,
                    DateTime.UtcNow,
                    file.Path,
                    "",
                    [file.Sha256],
                    "This file",
                    item.Map.Title
                );
                if (
                    !MapFlagText.Fraud(current.Flag)
                    || current.Result != warning.Result
                    || current.Name != warning.Name
                    || current.Version != warning.Version
                    || current.Expected != warning.Expected
                    || known.Kind != item.Reputation?.Kind
                    || !Fingerprints.IsCurrent(file, root)
                )
                    throw new IOException("The file or publisher warning changed. Check the folder again.");
            }
            token.ThrowIfCancellationRequested();
            if (quarantineTo != null)
                MoveToSubfolder(quarantineTo);
            else
                recycle(file.Path);
        }
        else if (
            item.Finding == MapReviewFinding.Rename
            && known.VerifiedPublisher
            && known.OfficialSource?.Release is { Superseded: false, Name: var name }
            && MapFileNames.IsCopyOf(file.Path, name)
            && item.Destination == Path.Combine(Path.GetDirectoryName(file.Path)!, name)
            && LocalMapPaths.Resolve(item.Destination, root) != null
            && !MapFlagText.Fraud(
                MapIdentityReport
                    .OfficialName(
                        catalog,
                        sources.Snapshot,
                        DateTime.UtcNow,
                        file.Path,
                        "",
                        [file.Sha256],
                        "This file",
                        item.Map.Title
                    )
                    .Flag
            )
        )
        {
            token.ThrowIfCancellationRequested();
            File.Move(file.Path, item.Destination, overwrite: false);
        }
        else
            throw new IOException("This suggestion is no longer valid. Review the folder again.");
        catalog.ForgetLocation(file);
        if (item.Map.Metadata != null)
            catalog.ForgetInventory(item.Map.Metadata);
    }
}
