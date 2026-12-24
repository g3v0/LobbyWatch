using System.Runtime.CompilerServices;
using LobbyWatch;
using static LobbyWatch.MapReviewFinding;

internal sealed partial class MapReviewForm
{
    // Cache projected Entry rows per immutable MapReviewResult so searching and sorting
    // large folders never recompute Path.GetRelativePath and verdict badges per keystroke.
    static readonly ConditionalWeakTable<
        MapReviewResult,
        Dictionary<(bool ShowingOlder, MapReviewItem Item), Entry>
    > entryCache = new();

    static Entry CachedFileEntry(MapReviewResult review, MapReviewItem item, bool showingOlder, string? failure)
    {
        if (failure != null)
            return FileEntry(item, review.Root, showingOlder, failure);
        var map = entryCache.GetOrCreateValue(review);
        var key = (showingOlder, item);
        if (!map.TryGetValue(key, out var entry))
            map[key] = entry = FileEntry(item, review.Root, showingOlder, null);
        return entry;
    }

    static Entry FileEntry(MapReviewItem item, string root, bool showingOlder, string? failure)
    {
        var (label, priority, icon, ink) = item.Finding switch
        {
            _ when showingOlder => (item.Older!.Version, 0, WardIcon.Shield, AppTheme.Info),
            KnownCheat => ("Known cheat", 0, WardIcon.Warning, AppTheme.Danger),
            _ when item.Mismatch?.Result == OfficialNameResult.UnrecognizedFile => (
                "Unlisted file",
                1,
                WardIcon.Warning,
                AppTheme.Warning
            ),
            _ when item.Mismatch != null => (
                MapFlagText.Fraudulent + (item.Finding == Duplicate ? " · copy" : ""),
                1,
                WardIcon.Warning,
                AppTheme.FakeMap
            ),
            Unreadable => ("Could not check", 2, WardIcon.Warning, AppTheme.Warning),
            _ when item.PendingVersion != null && item.Finding == Other => (
                "Hash pending",
                3,
                WardIcon.Clock,
                AppTheme.Warning
            ),
            Review => (item.Reputation!.Label, 3, WardIcon.Review, AppTheme.Warning),
            Duplicate => ("Duplicate", 4, WardIcon.File, AppTheme.Warning),
            Rename => ("Official · rename", 5, WardIcon.Shield, AppTheme.Good),
            NameTaken => ("Name taken", 5, WardIcon.Review, AppTheme.Warning),
            Official when item.VersionStatus?.Flag == MapFlags.OlderRelease => (
                CompactMapStatus.OlderVerified,
                6,
                WardIcon.Shield,
                WardChip.ReleaseColor(AppTheme.Good, MapFlags.OlderRelease)
            ),
            Official => ("Official release", 6, WardIcon.Shield, AppTheme.Good),
            Other when item.Reputation?.TrustedFromHive == true => (
                MapReputationLookup.HiveLabel,
                6,
                WardIcon.Check,
                AppTheme.Info
            ),
            Other when item.VersionStatus is { } status => (
                MapFlagText.Label(status.Flag),
                7,
                WardFlagIcons.For(status.Flag),
                AppTheme.Info
            ),
            _ => (item.Reputation!.Label, 7, WardIcon.Question, AppTheme.Muted),
        };
        return new(
            label,
            item.Map.Title.Length > 0 ? item.Map.Title : "Name unavailable",
            Path.GetRelativePath(root, item.Map.Path),
            priority,
            icon,
            ink,
            item
        );
    }

    static string Publisher(MapReleaseOffer offer)
    {
        string host = new Uri(offer.Url).Host;
        string name = offer.Release.Publisher;
        return name.Length == 0 ? host : $"{name}   ·   {host}";
    }

    internal static bool IsReleaseList(Category category) =>
        category is Category.Downloads or Category.Catalog or Category.Missing;

    internal static Entry[] ResultRows(
        MapReviewResult review,
        MapReviewProgress progress,
        Category category,
        int sortColumn,
        bool descending,
        string query,
        Func<MapReviewItem, string?>? failure = null
    )
    {
        bool downloads = IsReleaseList(category);
        bool showingOlder = category == Category.Older;
        bool ShowOffer(MapReleaseOffer offer) => category == Category.Catalog || offer.ForInstalledMap;
        var offers = category == Category.Missing ? progress.Missing : review.Offers.Where(ShowOffer);
        var entries = downloads
            ? offers
                .Select(offer => new Entry(
                    category == Category.Missing ? "Missing copy"
                        : offer.Update ? "Update available"
                        : offer.ForInstalledMap ? "Newer release"
                        : offer.Current ? "Latest release"
                        : "Listed release",
                    offer.Family + " " + offer.Release.Version,
                    offer.Release.Name,
                    offer.ForInstalledMap ? 0
                        : offer.Current ? 1
                        : 2,
                    WardIcon.Source,
                    AppTheme.Info,
                    Offer: offer
                ))
                .ToArray()
            : review
                .Files.Where(item => Includes(item, category, failure?.Invoke(item)))
                .Select(item => CachedFileEntry(review, item, showingOlder, failure?.Invoke(item)))
                .ToArray();
        if (query.Length > 0)
        {
            bool Match(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
            entries = entries
                .Where(e =>
                    Match(e.Title)
                    || Match(e.Name)
                    || Match(e.Result)
                    || e.Offer is { } release && (Match(release.Family) || Match(Publisher(release)))
                )
                .ToArray();
        }
        var text = StringComparer.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering
        );
        IOrderedEnumerable<Entry> sorted = sortColumn switch
        {
            0 when !showingOlder => descending
                ? entries.OrderByDescending(e => e.Priority)
                : entries.OrderBy(e => e.Priority),
            0 => descending ? entries.OrderByDescending(e => e.Result, text) : entries.OrderBy(e => e.Result, text),
            1 => descending ? entries.OrderByDescending(e => e.Title, text) : entries.OrderBy(e => e.Title, text),
            _ => descending ? entries.OrderByDescending(e => e.Name, text) : entries.OrderBy(e => e.Name, text),
        };
        return sorted.ThenBy(e => e.Name, text).ToArray();
    }

    IEnumerable<EvidenceBlock> Describe(Entry? row)
    {
        if (row == null)
        {
            yield return new EvidenceText(
                View switch
                {
                    Category.All => "No Warcraft III maps found in this folder.",
                    Category.Older => "No files to move. Only verified maps with three newer stable releases qualify.",
                    Category.Attention => "No files need attention. Choose All to see every result.",
                    Category.Downloads =>
                        "No confirmed updates for maps in this folder. Use More views to browse the catalog.",
                    Category.Missing =>
                        "No missing official copies identified from flagged files. Choose More views → Browse catalog for other releases.",
                    Category.Catalog when catalogFilter.Text.Trim().Length > 0 =>
                        "No catalog releases match your search. Clear the filter to see all releases.",
                    Category.Catalog => "No other catalog downloads available for this folder.",
                    Category.Flagged => "No flagged files in this folder. Choose All to see every result.",
                    Category.Errors => "No check errors in this folder. Choose Flagged to review map warnings.",
                    _ => "No files in this category. Choose All to see every result.",
                }
            );
            yield return new EvidenceField("Folder", review.Root, true);
            yield break;
        }
        if (batchErrors.TryGetValue(EntryKey(row), out string? reason))
            yield return new EvidenceField("Last batch", reason, Tone: AppTheme.Warning.ToArgb());
        if (row.Offer is { } offer)
        {
            yield return new EvidenceTitle(offer.Release.Name);
            if (View == Category.Missing)
            {
                bool occupied = review.Files.Any(f =>
                    f.Map.Path.Equals(Path.Combine(review.Root, offer.Release.Name), StringComparison.OrdinalIgnoreCase)
                );
                yield return new EvidenceField(
                    "Why listed",
                    "A flagged file belongs to this series. No checked file matches the suggested official release.",
                    Note: occupied
                            ? "The filename is in use. Move the conflicting file before adding the official copy."
                        : marked.Count > 0
                            ? "Get maps uses the checked releases. Check downloads matches saved files by SHA-256."
                        : "Choose Check download… to verify the saved file against this exact release."
                );
            }
            if (offer.ForInstalledMap)
                yield return new EvidenceField("Installed", offer.Installed);
            yield return new EvidenceField(
                "Official release",
                offer.Release.Version + (offer.Release.Prerelease ? " (pre-release)" : ""),
                Note: offer.Current
                    ? "The publisher listed this version at the last check."
                    : "This is a recorded release. A newer version may exist."
            );
            yield return new EvidenceField("Source", Publisher(offer));
            if (!expanded)
                yield break;
            yield return new EvidenceField(offer.Direct ? "Direct file" : "Release page", offer.Url, true);
            yield return new EvidenceField("Publisher SHA-256", offer.Release.Sha256, true);
            yield return new EvidenceField(recursive ? "With subfolders" : "This folder only", review.Root, true);
            yield break;
        }
        var item = row.Item!;
        yield return new EvidenceTitle(
            MapFileNames.Leaf(item.Map.Path),
            simple && !expanded ? ""
                : item.Map.Title.Length > 0
                    ? $"In-game name   ·   {item.Map.Title}" + (expanded ? $"   ({item.Map.Metadata!.Source})" : "")
                : "In-game name unavailable."
        );
        if (item.PendingVersion is { } versionClaim)
        {
            yield return new EvidenceField(
                "Name suggests",
                $"Direct Strike {versionClaim}",
                Note: "No verified release hash for this version. The name alone can’t confirm its origin. Check the publisher’s page."
            );
        }
        if (item.Finding == KnownCheat)
            yield return new EvidenceBadge(
                "Known cheat",
                AppTheme.Danger.ToArgb(),
                WardIcon.Warning,
                item.Reputation!.Detail
            );
        var mismatch = item.Mismatch == null ? null : WarningBadge(item.Mismatch);
        if (mismatch != null || item is { Finding: KnownCheat, Replacement.Release: not null })
        {
            if (mismatch != null && (item.Finding != KnownCheat || expanded))
                yield return mismatch;
            if (item.Replacement is { LocalPath.Length: > 0 } copy)
                yield return new EvidenceField(
                    "Official copy",
                    expanded ? copy.LocalPath : Path.GetRelativePath(review.Root, copy.LocalPath),
                    Mono: expanded,
                    Tone: AppTheme.Good.ToArgb(),
                    Note: expanded ? "" : "Already in this folder."
                );
            else if (item.Replacement?.Release is { } version)
                yield return new EvidenceField(
                    "Suggested release",
                    $"{version.Name} · Newest stable release on file.",
                    Note: guiding ? "You can get the verified release in step 3."
                        : SameFilename(item) ? CollisionHint
                        : "Use Re-check folder after saving the download."
                );
            else if (VersionConflict(item) is { } conflict)
                yield return new EvidenceField(
                    "Versions",
                    conflict,
                    Note: "Check the publisher’s releases before choosing a version."
                );
            else
                yield return new EvidenceText(
                    "No single official download could be identified. Check the publisher’s releases."
                );
        }
        else if (item.Finding != KnownCheat && !ShowingOlder)
            yield return new EvidenceBadge(row.Result, row.Ink.ToArgb(), row.Icon);
        if (item.VersionStatus is { } status && !ShowingOlder && item.PendingVersion == null)
            yield return new EvidenceField("Release", status.Detail);
        if (ShowingOlder && item.Older is { } older)
        {
            yield return new EvidenceField("Official release", older.Family + " " + older.Version);
            yield return new EvidenceField(
                "Newest stable",
                older.NewestThree,
                Note: "Betas don’t count. Hotfixes count once per version number."
            );
            yield return new EvidenceField("From", item.Map.Path, true);
            yield return new EvidenceField("Move to", older.Destination, true);
        }
        else if (item.Finding == Duplicate)
        {
            string keep = item.Keep!.Path;
            yield return new EvidenceField("Comparison", CompareNames(keep, item.Map.Path));
            foreach (var field in FilePair(keep, item.Map.Path))
                yield return field;
        }
        else
        {
            if (item.Finding is Rename or NameTaken)
                yield return new EvidenceField(
                    "Official name",
                    Path.GetFileName(item.Destination),
                    Note: item.Finding == NameTaken
                        ? "Another file already has this name. Nothing will be overwritten."
                        : "The file matches the publisher’s SHA-256."
                );
            else if (item.Mismatch == null && item.Finding != KnownCheat && item.PendingVersion == null)
                yield return new EvidenceText(item.Reputation?.Detail ?? item.Map.Error);
            if (expanded || item.Map.File == null)
                yield return new EvidenceField(item.Mismatch != null ? "Selected file" : "Path", item.Map.Path, true);
        }
        if (!expanded && item.PendingVersion == null)
            yield break;
        if (advancedMode && item.Finding != Duplicate && LocalMapsForm.HeaderField(item.Map.Metadata) is { } header)
            yield return header;
        foreach (var hash in LocalMapsForm.Digests(item.Map.File))
            yield return new EvidenceField(hash.Label, hash.Value, true);
    }

    const string CollisionHint = "Same filename. Move this copy first or save the download in another folder.";

    static bool SameFilename(MapReviewItem item) =>
        item.Replacement?.Release is { } release
        && MapFileNames.Leaf(item.Map.Path).Equals(release.Name, StringComparison.OrdinalIgnoreCase);

    static string? VersionConflict(MapReviewItem item)
    {
        if (item.Mismatch is not { By: "file name and map name" } warning)
            return null;
        var names = warning
            .Files.Where(f => !f.Superseded)
            .GroupBy(f => f.Name.Equals(MapFileNames.Released(item.Map.Path), StringComparison.OrdinalIgnoreCase));
        string[] Versions(bool filename) =>
            names
                .Where(g => g.Key == filename)
                .SelectMany(g => g)
                .Select(f => f.Version.TrimStart('v', 'V'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        return Versions(true) is [var file] && Versions(false) is [var title] && file != title
            ? $"The filename says {file}. The in-game name says {title}."
            : null;
    }

    static IEnumerable<EvidenceField> FilePair(string keep, string recycle)
    {
        string folder = Path.GetDirectoryName(keep)!;
        bool shared = folder.Equals(Path.GetDirectoryName(recycle), StringComparison.Ordinal);
        string a = shared ? MapFileNames.Leaf(keep) : keep;
        string b = shared ? MapFileNames.Leaf(recycle) : recycle;
        yield return new EvidenceField("Keep", a, Runs: Difference(a, b, TextRole.Good));
        yield return new EvidenceField("Recycle", b, Runs: Difference(b, a, TextRole.Alarm));
        if (shared)
            yield return new EvidenceField("Folder", folder, true);
    }

    // Split at text element boundaries so an accented letter or emoji stays intact.
    static TextRun[] Difference(string value, string other, TextRole emphasis)
    {
        var offsets = System.Globalization.StringInfo.ParseCombiningCharacters(value);
        int prefix = value.AsSpan().CommonPrefixLength(other.AsSpan());
        int start = prefix == value.Length ? prefix : offsets.LastOrDefault(i => i <= prefix);
        int end = value.Length;
        foreach (int i in offsets.Reverse())
        {
            if (
                i < start
                || other.Length - (value.Length - i) < start
                || !other.AsSpan().EndsWith(value.AsSpan(i), StringComparison.Ordinal)
            )
                break;
            end = i;
        }
        return
        [
            new(value[..start], TextRole.Strong),
            new(value[start..end], emphasis),
            new(value[end..], TextRole.Strong),
        ];
    }

    static string CompareNames(string keep, string recycle)
    {
        const string same = "Both files have the same SHA-256.";
        string a = MapFileNames.Leaf(keep),
            b = MapFileNames.Leaf(recycle);
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase))
            return same + " The names match in different folders.";
        if (a.Length != b.Length)
            return same;
        int i = a.AsSpan().CommonPrefixLength(b.AsSpan());
        if (
            i == a.Length
            || !a.AsSpan(i + 1).SequenceEqual(b.AsSpan(i + 1))
            || char.IsSurrogate(a[i])
            || char.IsSurrogate(b[i])
        )
            return same;
        static string Describe(char c) =>
            c switch
            {
                '.' => "a period",
                '_' => "an underscore",
                '-' => "a hyphen",
                ' ' => "a space",
                _ => $"“{c}”",
            };
        int position = System.Globalization.StringInfo.ParseCombiningCharacters(a[..i]).Length + 1;
        return $"Same SHA-256. At character {position}, Keep has {Describe(a[i])} and Recycle has {Describe(b[i])}.";
    }

    static EvidenceBadge WarningBadge(OfficialNameCheck warning) =>
        warning.Result == OfficialNameResult.UnrecognizedFile
            ? new(
                "Unlisted file",
                AppTheme.Warning.ToArgb(),
                WardIcon.Warning,
                warning.Conclusion + " The release list may be incomplete."
            )
            : new(MapFlagText.Fraudulent, AppTheme.FakeMap.ToArgb(), WardIcon.Warning, WarningText(warning));

    static string WarningText(OfficialNameCheck warning) =>
        warning.Result == OfficialNameResult.DifferentHash
            ? "The contents differ from the publisher’s release. This alone doesn’t prove cheating."
            : warning.Conclusion;
}
