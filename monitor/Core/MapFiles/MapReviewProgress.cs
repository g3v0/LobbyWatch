namespace LobbyWatch;

/// <summary>One folder review. Skips follow checked files or an exact publisher download.</summary>
public sealed class MapReviewProgress
{
    readonly Dictionary<
        string,
        (string Hash, MapReviewFinding Finding, OfficialNameResult? Reason, string Destination)
    > skipped = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> removedClaims = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> skippedDownloads = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<MapReleaseOffer> Missing { get; private set; } = [];
    public int Skipped => skipped.Count - SkippedNames;
    public int SkippedNames =>
        skipped.Values.Count(s => s.Finding is MapReviewFinding.Rename or MapReviewFinding.NameTaken);
    public int SkippedDownloads => skippedDownloads.Count;
    public int Recycled { get; private set; }
    public int Quarantined { get; private set; }
    public int Renamed { get; private set; }
    public int Archived { get; private set; }
    public int Imported { get; private set; }
    public int Changed => Recycled + Quarantined + Renamed + Archived + Imported;

    static (string, MapReviewFinding, OfficialNameResult?, string) Key(MapReviewItem item) =>
        (item.Map.File!.Sha256, item.Finding, item.Mismatch?.Result, item.Destination);

    public bool WasSkipped(MapReviewItem item) =>
        item.Map.File != null && skipped.TryGetValue(item.Map.Path, out var saved) && saved == Key(item);

    public void Skip(MapReviewItem item)
    {
        if (
            item.Map.File != null
            && (item.Flagged || item.Finding is MapReviewFinding.Rename or MapReviewFinding.NameTaken)
        )
            skipped[item.Map.Path] = Key(item);
    }

    public bool WasSkipped(MapReleaseOffer offer) => skippedDownloads.Contains(offer.Release.Sha256);

    public void Skip(MapReleaseOffer offer) => skippedDownloads.Add(offer.Release.Sha256);

    public void ReviewAgain()
    {
        skipped.Clear();
        skippedDownloads.Clear();
    }

    public void Refresh(MapReviewResult review, MapFolderReview service)
    {
        Missing = service.MissingCopies(review, removedClaims, suggestLatest: true);
        skippedDownloads.IntersectWith(Missing.Select(o => o.Release.Sha256));
        if (skipped.Count == 0)
            return;
        var stillSkipped = review.Files.Where(WasSkipped).ToList();
        skipped.Clear();
        foreach (var file in stillSkipped)
            Skip(file);
    }

    public void FileChanged(MapReviewItem item, bool archive, bool quarantine = false)
    {
        if (archive)
            Archived++;
        else if (item.Finding == MapReviewFinding.Rename)
            Renamed++;
        else if (item.CanRecycle)
        {
            if (quarantine)
                Quarantined++;
            else
                Recycled++;
            if (item.Flagged && item.Replacement?.Release is { } release)
                removedClaims.Add(item.Replacement.ClaimedHash ?? release.Sha256);
        }
    }

    public void FileImported() => Imported++;
}
