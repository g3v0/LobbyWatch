using LobbyWatch.Replays;

namespace LobbyWatch;

/// <summary>
/// Things worth a warning about a map's identity. They sit beside the verdict
/// (what the scan and the catalog found) and never replace it.
/// </summary>
[Flags]
public enum MapFlags
{
    None = 0,

    /// <summary>The file name or map title identifies a supported series or release, but its hash is unrecognized.</summary>
    OfficialNameDifferentHash = 1,

    /// <summary>A file on this computer has the advertised name but is not the advertised file.</summary>
    SameNameDifferentFile = 2,

    /// <summary>The file Warcraft III is using is not the file the host advertised.</summary>
    NotTheAdvertisedFile = 4,
    UnpublishedVersion = 8,
    OlderRelease = 16,
    OlderUnsupported = 32,
    NewerUnconfirmed = 64,
    AnnouncedVersion = 128,
}

public static class MapFlagText
{
    public const string Fraudulent = "Fake map";

    public static bool Fraud(MapFlags flags) =>
        (flags & (MapFlags.OfficialNameDifferentHash | MapFlags.UnpublishedVersion)) != 0;

    public const string HashFailure = "Hash verification failed!";
    public const string OfficialName = HashFailure + " · No matching official release";
    public const string SameName = "Same name, different file";
    public const string NotAdvertised = "Not the advertised file";
    public const MapFlags VersionInfo =
        MapFlags.OlderRelease | MapFlags.OlderUnsupported | MapFlags.NewerUnconfirmed | MapFlags.AnnouncedVersion;

    public static MapFlags Primary(MapFlags flags)
    {
        if (flags.HasFlag(MapFlags.NotTheAdvertisedFile))
            return MapFlags.NotTheAdvertisedFile;
        if (flags.HasFlag(MapFlags.OfficialNameDifferentHash))
            return MapFlags.OfficialNameDifferentHash;
        if (flags.HasFlag(MapFlags.UnpublishedVersion))
            return MapFlags.UnpublishedVersion;
        if (flags.HasFlag(MapFlags.SameNameDifferentFile))
            return MapFlags.SameNameDifferentFile;
        return flags & VersionInfo;
    }

    /// <summary>Warnings first, then release information. A file has at most one version status.</summary>
    public static IReadOnlyList<MapFlags> Each(MapFlags flags) =>
        new[]
        {
            MapFlags.NotTheAdvertisedFile,
            MapFlags.OfficialNameDifferentHash,
            MapFlags.UnpublishedVersion,
            MapFlags.SameNameDifferentFile,
            MapFlags.OlderRelease,
            MapFlags.OlderUnsupported,
            MapFlags.NewerUnconfirmed,
            MapFlags.AnnouncedVersion,
        }
            .Where(flag => flags.HasFlag(flag))
            .ToArray();

    public static string Label(MapFlags flag) =>
        flag switch
        {
            MapFlags.NotTheAdvertisedFile => NotAdvertised,
            MapFlags.OfficialNameDifferentHash => OfficialName,
            MapFlags.UnpublishedVersion => "Publisher has no such version",
            MapFlags.SameNameDifferentFile => SameName,
            MapFlags.OlderRelease => "Older release",
            MapFlags.OlderUnsupported => "Older version (Unverified)",
            MapFlags.NewerUnconfirmed => "Newer, unconfirmed",
            MapFlags.AnnouncedVersion => "Listed, hash pending",
            _ => "",
        };

    public static string Headline(MapFlags flag) =>
        flag switch
        {
            MapFlags.NotTheAdvertisedFile => "Wrong file in use",
            MapFlags.OfficialNameDifferentHash => HashFailure,
            MapFlags.UnpublishedVersion => "Unpublished version",
            MapFlags.SameNameDifferentFile => SameName,
            _ when (flag & VersionInfo) != 0 => Label(flag),
            _ => "",
        };

    public static string Qualifier(MapFlags flag) =>
        flag switch
        {
            MapFlags.NotTheAdvertisedFile => "not the lobby's advertised map",
            MapFlags.OfficialNameDifferentHash => "no matching official release",
            MapFlags.UnpublishedVersion => "version absent at the last publisher check",
            MapFlags.SameNameDifferentFile => "another copy is on this PC",
            MapFlags.OlderRelease => "a newer release is on file",
            MapFlags.OlderUnsupported => "no hash on file for this version",
            MapFlags.NewerUnconfirmed => "waiting for publisher evidence",
            MapFlags.AnnouncedVersion => "publisher lists this version without a verified file here",
            _ => "",
        };

    /// <summary>What one warning means, in a sentence. A warning is about which file a map is, never a cheat finding.</summary>
    public static string Explain(MapFlags flag) =>
        flag switch
        {
            MapFlags.NotTheAdvertisedFile => "Warcraft opened a different file from the one this lobby advertised.",
            MapFlags.OfficialNameDifferentHash =>
                "The hash does not match any recorded official release for this name.",
            MapFlags.UnpublishedVersion =>
                "The claimed version is newer than the latest release on a publisher source checked within 30 minutes.",
            MapFlags.SameNameDifferentFile => "A local file has the lobby map's name but a different hash.",
            MapFlags.OlderRelease => "The hash matches a release older than the newest one on file.",
            MapFlags.OlderUnsupported => "The claimed version is older. There is no release hash on file for it.",
            MapFlags.NewerUnconfirmed => "The claimed version is ahead of the catalog. Its origin is unconfirmed.",
            MapFlags.AnnouncedVersion => "The publisher lists this version. Its file hash is still unverified.",
            _ => "",
        };

    /// <summary>
    /// True for the one warning that contradicts what the app otherwise assumes: that the
    /// advertised hash is the hash of the map the lobby uses. It is drawn in red; the others
    /// only say which files share a name.
    /// </summary>
    public static bool Serious(MapFlags flag) => flag == MapFlags.NotTheAdvertisedFile;

    /// <summary>
    /// True for an unsupported release claim, independently of any scan findings.
    /// </summary>
    public static bool Suspicious(MapFlags flag) => Fraud(flag);

    public static IReadOnlyList<string> Labels(MapFlags flags) => Each(flags).Select(Label).ToArray();

    public static string Joined(MapFlags flags) => string.Join(" · ", Labels(flags));
}

public enum OfficialNameResult
{
    /// <summary>No publisher lists this file name.</summary>
    None,

    /// <summary>The file is one the publisher lists.</summary>
    Match,

    /// <summary>The publisher lists the name with other hashes only.</summary>
    DifferentHash,

    /// <summary>As <see cref="DifferentHash"/>, but the local catalog trusts this file.</summary>
    Accepted,

    /// <summary>The publisher lists the name; the hashes cannot be compared yet.</summary>
    CannotCompare,
    UnpublishedVersion,

    /// <summary>A recognized series with a file hash outside its known releases. No specific upload was claimed.</summary>
    UnrecognizedFile,
}

/// <summary>One file the publisher lists, with both of its hashes when both are known here.</summary>
/// <param name="Sha1">Empty when no copy of the publisher's file has been hashed here and LobbyWatch records none.</param>
/// <param name="Sha1From">Where <paramref name="Sha1"/> comes from: the publisher gives SHA-256 only.</param>
public sealed record PublisherFile(string Name, string Version, string Sha256, string Sha1, string Sha1From)
{
    public bool Superseded { get; init; }
}

public sealed record ReleaseStatus(MapFlags Flag, string Version, string Latest)
{
    public string Detail =>
        Flag switch
        {
            MapFlags.OlderRelease => $"The hash matches {Version}. The newest comparable release on file is {Latest}.",
            MapFlags.OlderUnsupported =>
                $"The map claims {Version}. There is no hash on file for that version. The newest release on file is {Latest}.",
            MapFlags.AnnouncedVersion => $"The publisher lists {Version}. No release hash is on file for it.",
            _ =>
                $"The map claims {Version}. The newest release on file is {Latest}. Check the publisher before trusting this file.",
        };
}

public sealed record OfficialNameCheck(
    OfficialNameResult Result,
    string Name = "",
    string Version = "",
    string Expected = "",
    string Conclusion = "",
    string Source = ""
)
{
    public MapFlags Flag =>
        Result switch
        {
            OfficialNameResult.UnrecognizedFile when Status != null => Status.Flag,
            OfficialNameResult.DifferentHash or OfficialNameResult.UnrecognizedFile =>
                MapFlags.OfficialNameDifferentHash,
            OfficialNameResult.UnpublishedVersion => MapFlags.UnpublishedVersion,
            _ => Status?.Flag ?? MapFlags.None,
        };
    public ReleaseStatus? Status { get; init; }
    internal string? ClaimedFamily { get; init; }
    public bool Withdrawn { get; init; }
    public static readonly OfficialNameCheck None = new(OfficialNameResult.None);

    /// <summary>Which name led to the publisher's release: "file name", "map name" or both.</summary>
    public string By { get; init; } = "";

    /// <summary>For <see cref="OfficialNameResult.DifferentHash"/>: which hashes were compared. <see cref="Conclusion"/> says the same in a sentence.</summary>
    public string Basis { get; init; } = "";

    /// <summary>The publisher's files of that name, each with the hashes known for it.</summary>
    public IReadOnlyList<PublisherFile> Files { get; init; } = [];

    /// <summary>When the publisher's list was last read.</summary>
    public DateTime ListReadUtc { get; init; }
    public long DefinitionsRevision { get; init; }

    /// <summary>The list is more than a day old: a newer upload may not be in it yet.</summary>
    public bool Stale { get; init; }
}

/// <summary>A map file on this computer, with the short verdict the app gives it.</summary>
public sealed record LocalCopy(string Path, string Sha1, string Sha256, string Standing)
{
    public MapFlags Flags { get; init; }
    public bool SameMapTitle { get; init; }
    public bool SameFileName { get; init; }
    public string Title { get; init; } = "";
    public string NameMatch
    {
        get
        {
            string reason =
                !SameMapTitle ? "File name matches."
                : SameFileName ? "In-game title and file name match."
                : "In-game title matches.";
            return SameFileName && MapFileNames.Leaf(Path) != MapFileNames.Released(Path)
                ? reason + " The numbered suffix is ignored."
                : reason;
        }
    }
}

/// <summary>
/// Everything known about which file a map is: what the host advertised, which
/// files on this computer have that hash or that name, and what the publisher
/// lists under the name. Every screen draws its badges and its details from one
/// of these, so they cannot disagree.
/// </summary>
public sealed class MapIdentityReport
{
    public static readonly MapIdentityReport Empty = new();

    /// <summary>The advertised file name, or the file itself for a plain local file.</summary>
    public string File { get; private init; } = "";

    /// <summary>The map's own name as the game shows it, without colour codes. Empty when not known.</summary>
    public string MapName { get; private init; } = "";
    public string AdvertisedSha1 { get; private init; } = "";
    public bool HashFromReplay { get; private init; }
    public string Root { get; private init; } = "";
    public bool Advertised { get; private init; }

    /// <summary>Every indexed file with the advertised hash (for a local file: its other copies).</summary>
    public IReadOnlyList<LocalCopy> SameHash { get; private init; } = [];

    /// <summary>Indexed files sharing a title or released filename, including copies awaiting verification.</summary>
    public IReadOnlyList<LocalCopy> SameName { get; private init; } = [];
    public OfficialNameCheck Official { get; private init; } = OfficialNameCheck.None;

    /// <summary>The advertised SHA-1 belongs to more than one local SHA-256 identity.</summary>
    public bool Ambiguous { get; private init; }

    /// <summary>The one local file that is the advertised map, when exactly one identity has its hash.</summary>
    public FileFingerprint? Match { get; private init; }

    /// <summary>A local file that has the advertised name but another hash.</summary>
    public FileFingerprint? ConflictingFile { get; private init; }

    /// <summary>The checked file observed in use for this lobby, regardless of whether the hashes agree.</summary>
    public FileFingerprint? FileInUse { get; private init; }

    /// <summary>Local evidence for the verdict when no advertised digest was recorded.</summary>
    public FileFingerprint? ObservedWithoutAdvertisement => AdvertisedSha1.Length == 0 ? FileInUse : null;

    /// <summary>The observed file agrees with the lobby's hash and does not share that hash with a distinct identity.</summary>
    public FileFingerprint? MatchingFileInUse =>
        !Ambiguous && AdvertisedSha1.Length == 40 && FileInUse is { } used && Same(used.Sha1, AdvertisedSha1)
            ? used
            : null;

    /// <summary>Evidence for the lobby's SHA-256, including a recorded matching file that is no longer indexed.</summary>
    public FileFingerprint? AdvertisedFingerprint => Match ?? MatchingFileInUse;

    /// <summary>The reviewed SHA-256 paired with the advertised SHA-1 when it identifies one file.</summary>
    public string ReviewedSha256 { get; private init; } = "";

    /// <summary>The file Warcraft III holds open, when it is not the advertised file.</summary>
    public FileFingerprint? WrongFileInUse { get; private init; }

    /// <summary>The short verdict for the observed file's own bytes.</summary>
    public string InUseStanding { get; private init; } = "";
    public bool Collision => ConflictingFile != null;
    public bool AllCopiesOfficial { get; private init; }

    /// <summary>The advertised map is on this computer under another name.</summary>
    public bool Renamed { get; private init; }

    public MapFlags Flags =>
        Official.Flag
        | (Collision && !AllCopiesOfficial ? MapFlags.SameNameDifferentFile : 0)
        | (WrongFileInUse != null ? MapFlags.NotTheAdvertisedFile : 0);

    static bool Sha1(string value) => value.Length == 40 && value.All(char.IsAsciiHexDigit);

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    static LocalCopy Copy(
        FileFingerprint fp,
        Catalog catalog,
        OfficialSnapshot? official,
        DateTime? now,
        Func<string, string>? standing,
        Func<string, MapFlags, string>? flaggedStanding,
        MapFlags claimFlag = MapFlags.None,
        string title = ""
    )
    {
        MapFlags flags = claimFlag;
        if (flags == MapFlags.None && flaggedStanding != null)
            flags = OfficialName(
                catalog,
                official,
                now ?? DateTime.UtcNow,
                fp.Path,
                fp.Sha1,
                [fp.Sha256],
                "This file",
                title
            ).Flag;
        return new(
            fp.Path,
            fp.Sha1,
            fp.Sha256,
            flaggedStanding?.Invoke(fp.Sha256, flags) ?? standing?.Invoke(fp.Sha256) ?? ""
        )
        {
            Flags = flags,
        };
    }

    static List<LocalCopy> Namesakes(
        Catalog catalog,
        string root,
        string file,
        string title,
        Func<FileFingerprint, bool> exclude,
        Func<FileFingerprint, string, LocalCopy> copy,
        string? excludePath = null,
        string embeddedTitle = ""
    )
    {
        var result = new List<LocalCopy>();
        var matches = catalog.LocalNamesakes(file, title).ToDictionary(h => h.Path, StringComparer.OrdinalIgnoreCase);
        if (
            embeddedTitle.Length > 0
            && !Same(LocalMapInventory.TitleKey(embeddedTitle), LocalMapInventory.TitleKey(title))
        )
            foreach (var alt in catalog.LocalNamesakes("", embeddedTitle))
                matches[alt.Path] = alt with { SameFileName = MapFileNames.SameRelease(file, alt.Path) };
        foreach (var hit in matches.Values)
        {
            if (Same(hit.Path, excludePath ?? ""))
                continue;
            var metadata = hit.Metadata;
            string? itemRoot = root;
            if (!LocalMapPaths.IsCandidate(hit.Path, root))
                itemRoot = metadata == null ? null : Path.GetDirectoryName(hit.Path);
            if (itemRoot == null || !System.IO.File.Exists(hit.Path))
                continue;
            bool currentTitle = metadata != null && LocalMapInventory.IsCurrent(metadata, itemRoot);
            if (!hit.SameFileName && !(hit.SameMapTitle && currentTitle))
                continue;
            var fingerprint = hit.Fingerprint;
            if (
                fingerprint != null
                && !(currentTitle && Fingerprints.Matches(fingerprint, metadata!.Stamp))
                && !Fingerprints.IsCurrent(fingerprint, itemRoot)
            )
                fingerprint = null;
            if (fingerprint != null && exclude(fingerprint))
                continue;
            var item =
                fingerprint != null
                    ? copy(fingerprint, currentTitle ? hit.Title : "")
                    : new LocalCopy(hit.Path, "", "", "");
            result.Add(
                item with
                {
                    SameFileName = hit.SameFileName,
                    SameMapTitle = currentTitle && hit.SameMapTitle,
                    Title = currentTitle ? hit.Title : "",
                }
            );
        }
        return result;
    }

    /// <summary>The report for a map a host advertised by file name and SHA-1.</summary>
    /// <param name="standing">The short verdict for a SHA-256, shown beside each local file.</param>
    /// <param name="inUse">The file Warcraft III holds open for this lobby, if known.</param>
    /// <param name="mapName">The map's own name as the game shows it. A map that calls itself a publisher's release is compared with that release.</param>
    public static MapIdentityReport Resolve(
        Catalog catalog,
        string root,
        string mapFile,
        string sha1,
        OfficialSnapshot? official = null,
        DateTime? now = null,
        Func<string, string>? standing = null,
        FileFingerprint? inUse = null,
        string mapName = "",
        Func<string, MapFlags, string>? flaggedStanding = null,
        Func<string, bool>? verifiedPublisher = null,
        bool hashFromReplay = false
    )
    {
        mapName = GameText.Plain(mapName ?? "").Trim();
        bool hasAdvertisedHash = Sha1(sha1);
        string leaf = MapFileNames.Leaf(mapFile),
            released = MapFileNames.Released(mapFile);

        var used = HasBothHashes(inUse) ? inUse : null;
        if (leaf.Length == 0 && !hasAdvertisedHash && mapName.Length == 0 && used == null)
            return Empty;
        LocalCopy DescribeCopy(FileFingerprint fp, string title) =>
            Copy(fp, catalog, official, now, standing, flaggedStanding, title: title);

        var localIdentities = hasAdvertisedHash ? catalog.LookupSha1(sha1) : [];
        var identities =
            hasAdvertisedHash && official != null ? official.Identities(localIdentities, sha1) : localIdentities;
        if (
            hasAdvertisedHash
            && used != null
            && Same(used.Sha1, sha1)
            && !identities.Contains(used.Sha256, StringComparer.OrdinalIgnoreCase)
        )
            identities.Add(used.Sha256);

        var sameHash = hasAdvertisedHash ? FindLocalFiles(catalog, root, mapFile, sha1) : [];
        var match = identities.Count == 1 ? sameHash.FirstOrDefault(f => Same(f.Sha256, identities[0])) : null;
        var subject = match ?? (!hasAdvertisedHash ? used : null);

        string embeddedTitle = subject == null ? "" : CurrentTitle(catalog, root, subject);
        var sameName = Namesakes(
            catalog,
            root,
            leaf,
            mapName,
            fp => hasAdvertisedHash && Same(fp.Sha1, sha1),
            DescribeCopy,
            embeddedTitle: embeddedTitle
        );
        // Without an advertised hash a file of the same name is not known to be a different one.
        var conflict = hasAdvertisedHash
            ? sameName.FirstOrDefault(f =>
                f.Sha1.Length == 40 && (f.SameMapTitle || Same(MapFileNames.Leaf(f.Path), released))
            )
            : null;

        bool recordedPair =
            identities.Count == 1
            && !localIdentities.Contains(identities[0], StringComparer.OrdinalIgnoreCase)
            && (used == null || !Same(used.Sha1, sha1));
        var publisher =
            !hasAdvertisedHash && used != null
                ? Check(
                    catalog,
                    official,
                    now ?? DateTime.UtcNow,
                    leaf.Length > 0 ? leaf : MapFileNames.Leaf(used.Path),
                    "",
                    [used.Sha256],
                    "The file Warcraft used",
                    mapName
                )
                : Check(
                    catalog,
                    official,
                    now ?? DateTime.UtcNow,
                    leaf,
                    hasAdvertisedHash ? sha1 : "",
                    identities,
                    hashFromReplay ? "The replay's map" : "The advertised file",
                    mapName,
                    recordedPair
                );

        if (subject != null && embeddedTitle.Length > 0 && !Same(embeddedTitle, mapName))
            publisher = CheckEmbeddedTitle(catalog, official, now, publisher, subject, embeddedTitle);
        var wrong = hasAdvertisedHash && used != null && !Same(used.Sha1, sha1) ? used : null;
        string? digest = identities.Count switch
        {
            0 => LegionReplayMaps.Find(sha1)?.Sha256,
            1 => identities[0],
            _ => null,
        };
        return new()
        {
            File = released,
            MapName = mapName,
            AdvertisedSha1 = hasAdvertisedHash ? sha1.ToLowerInvariant() : "",
            HashFromReplay = hasAdvertisedHash && hashFromReplay,
            Root = root,
            Advertised = true,

            SameHash = sameHash
                .Select(fp =>
                    Copy(
                        fp,
                        catalog,
                        official,
                        now,
                        standing,
                        flaggedStanding,
                        match != null ? publisher.Flag : MapFlags.None
                    )
                )
                .ToArray(),
            SameName = sameName,
            Ambiguous = identities.Count > 1,
            ReviewedSha256 =
                identities.Count == 1
                && official?.Definitions?.Find(identities[0]) is { } reviewed
                && Same(reviewed.Sha1, sha1)
                    ? reviewed.Sha256
                    : "",
            Match = match,
            ConflictingFile = conflict != null ? catalog.Location(conflict.Path) : null,
            AllCopiesOfficial =
                conflict != null
                && digest != null
                && verifiedPublisher != null
                && verifiedPublisher(digest)
                && sameName.Where(f => f.Sha256.Length == 64).All(f => verifiedPublisher(f.Sha256)),
            // Also when the lobby reports the saved path itself: "name~1.w3x" is not the name the host advertised.
            Renamed = match != null && !Same(MapFileNames.Leaf(match.Path), released),
            FileInUse = used,
            WrongFileInUse = wrong,
            InUseStanding =
                used != null ? DescribeCopy(used, subject?.Sha256 == used.Sha256 ? embeddedTitle : "").Standing : "",
            Official = publisher,
        };
    }

    static bool HasBothHashes(FileFingerprint? file) =>
        file is { Path.Length: > 0, Identity.Length: > 0, Length: >= 0, Sha256.Length: 64 }
        && file.Sha256.All(char.IsAsciiHexDigit)
        && Sha1(file.Sha1);

    static FileFingerprint[] FindLocalFiles(Catalog catalog, string root, string mapFile, string sha1)
    {
        string? expected = LocalMapPaths.Resolve(mapFile, root);
        string leaf = MapFileNames.Leaf(mapFile);
        string released = MapFileNames.Released(mapFile);
        return catalog
            .Locations(sha1)
            .Where(fp => IsAvailable(fp, root))
            .OrderByDescending(fp => string.Equals(fp.Path, expected, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(fp => Same(MapFileNames.Leaf(fp.Path), leaf))
            .ThenByDescending(f => released.Length > 0 && Same(MapFileNames.Released(f.Path), released))
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    static bool IsAvailable(FileFingerprint file, string root) =>
        LocalMapPaths.IsCandidate(file.Path, root) && Fingerprints.IsCurrent(file, root);

    static string CurrentTitle(Catalog catalog, string root, FileFingerprint file)
    {
        var meta = catalog.InventoryAt(file.Path);
        return meta != null && Fingerprints.Matches(file, meta.Stamp) && LocalMapInventory.IsCurrent(meta, root)
            ? GameText.Plain(meta.Title).Trim()
            : "";
    }

    static OfficialNameCheck CheckEmbeddedTitle(
        Catalog catalog,
        OfficialSnapshot? official,
        DateTime? now,
        OfficialNameCheck publisher,
        FileFingerprint subject,
        string embeddedTitle
    )
    {
        if (MapFlagText.Fraud(publisher.Flag))
            return publisher;
        var titleClaim = Check(
            catalog,
            official,
            now ?? DateTime.UtcNow,
            "",
            subject.Sha1,
            [subject.Sha256],
            "This file",
            embeddedTitle
        );

        bool addsStatus = publisher.Result == OfficialNameResult.None && titleClaim.Status != null;
        return MapFlagText.Fraud(titleClaim.Flag) || addsStatus ? titleClaim : publisher;
    }

    /// <summary>The report for one file on this computer: its copies, its namesakes and the publisher's list.</summary>
    public static MapIdentityReport ForFile(
        Catalog catalog,
        string root,
        FileFingerprint file,
        OfficialSnapshot? official = null,
        DateTime? now = null,
        Func<string, string>? standing = null,
        Func<string, MapFlags, string>? flaggedStanding = null
    )
    {
        LocalCopy DescribeCopy(FileFingerprint fp, string mapTitle) =>
            Copy(fp, catalog, official, now, standing, flaggedStanding, title: mapTitle);
        IEnumerable<string> aliases = Sha1(file.Sha1) ? [file.Sha1] : catalog.Sha1For(file.Sha256);
        var (title, publisher) = PublisherForFile(catalog, root, file, official, now ?? DateTime.UtcNow);
        return new()
        {
            File = file.Path,
            MapName = title,
            Root = root,
            SameHash = aliases
                .SelectMany(catalog.Locations)
                .Where(f => Same(f.Sha256, file.Sha256) && !Same(f.Path, file.Path) && IsAvailable(f, root))
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => f.Path, StringComparer.Ordinal)
                .Select(fp => DescribeCopy(fp, title))
                .ToArray(),
            SameName = Namesakes(
                catalog,
                root,
                file.Path,
                title,
                fp => Same(fp.Sha256, file.Sha256),
                DescribeCopy,
                file.Path
            ),
            Official = publisher,
        };
    }

    public static (string Title, OfficialNameCheck Publisher) PublisherForFile(
        Catalog catalog,
        string root,
        FileFingerprint file,
        OfficialSnapshot? official,
        DateTime now
    )
    {
        string title = CurrentTitle(catalog, root, file);
        return (
            title,
            Check(catalog, official, now, MapFileNames.Leaf(file.Path), file.Sha1, [file.Sha256], "This file", title)
        );
    }

    /// <summary>
    /// Whether a publisher lists this file name, and whether the file is one it lists.
    /// <paramref name="sha256s"/> are the identities known for the file (its own hash,
    /// or the local copies of an advertised SHA-1); <paramref name="sha1"/> is used when there are none.
    /// </summary>
    public static OfficialNameCheck OfficialName(
        Catalog catalog,
        OfficialSnapshot? snapshot,
        DateTime now,
        string name,
        string sha1,
        IReadOnlyList<string> sha256s,
        string subject,
        string mapName = ""
    ) =>
        Check(
            catalog,
            snapshot,
            now,
            MapFileNames.Leaf(name),
            sha1,
            sha256s,
            subject,
            GameText.Plain(mapName ?? "").Trim()
        );

    static OfficialNameCheck Check(
        Catalog catalog,
        OfficialSnapshot? snapshot,
        DateTime now,
        string leaf,
        string sha1,
        IReadOnlyList<string> sha256s,
        string subject,
        string mapName = "",
        bool recordedPair = false
    )
    {
        var check = CompareName(catalog, snapshot, now, leaf, sha1, sha256s, subject, mapName, recordedPair);
        // Release age follows the bytes, even if the map was renamed or the host only supplied a hash.
        if (
            snapshot == null
            || check.Result is not (OfficialNameResult.None or OfficialNameResult.Match)
            || sha256s.Count > 1
        )
            return check;
        string? digest = sha256s.FirstOrDefault();
        if (digest == null && Sha1(sha1) && snapshot.Identities([], sha1) is [var unique])
            digest = unique;
        return digest != null && PublisherVersionClaim.Older(snapshot, digest) is { } age
            ? check with
            {
                Status = age,
            }
            : check;
    }

    static OfficialNameCheck CompareName(
        Catalog catalog,
        OfficialSnapshot? snapshot,
        DateTime now,
        string leaf,
        string sha1,
        IReadOnlyList<string> sha256s,
        string subject,
        string mapName,
        bool recordedPair
    )
    {
        if (snapshot == null || leaf.Length == 0 && mapName.Length == 0)
            return OfficialNameCheck.None;

        var byFile = leaf.Length == 0 ? [] : OfficialSources.Named(snapshot, leaf);
        var byMap = ReleasesForTitle(snapshot, mapName);
        var named = byFile.Concat(byMap.Where(release => !byFile.Contains(release))).ToArray();
        if (named.Length == 0)
            return CheckUnlisted(catalog, snapshot, now, leaf, mapName, sha1, sha256s);

        // Each claim must match independently. A good filename cannot excuse
        // a conflicting version in the map title, or vice versa.
        var evidence = ReleaseEvidence(catalog, snapshot, now, named, byFile.Length > 0, byMap.Length > 0);
        if (sha256s.Any(hash => !Digests.IsHex(hash, 64)))
            return CannotCompare(evidence, "The file hash is incomplete.");
        if (sha256s.Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
            return CannotCompare(
                evidence,
                "Several file identities share this SHA-1. A matching file has not been established."
            );

        string? candidate = sha256s.FirstOrDefault() ?? LegionReplayMaps.Find(sha1)?.Sha256;
        if (candidate != null && MatchesClaim(byFile, candidate) && MatchesClaim(byMap, candidate))
            return PublisherMatch(evidence, subject);
        if (PublisherVersionClaim.PriorUpload(snapshot, candidate, byFile, byMap) is { } previous)
            return previous;
        if (named.Any(release => release.Sha256.Length != 64))
            return CannotCompare(evidence, "The publisher gives no hash for this file, so it cannot be compared.");
        if (sha256s.Count > 0)
            return DifferentFile(evidence, subject, recordedPair);
        if (!Sha1(sha1))
            return CannotCompare(evidence, "The publisher lists this name. There is no advertised hash to compare.");

        // Reuse the hash pairs shown in the report. Each claim can cover several uploads.
        bool MatchesAdvertisedHash(OfficialRelease[] claims) =>
            claims.Length == 0
            || evidence.Files.Any(file =>
                Same(file.Sha1, sha1) && claims.Any(claim => Same(claim.Sha256, file.Sha256))
            );

        if (MatchesAdvertisedHash(byFile) && MatchesAdvertisedHash(byMap))
            return PublisherMatch(evidence, subject);
        if (evidence.Files.Any(file => file.Sha1.Length != 40))
            return CannotCompare(
                evidence,
                "The publisher lists this name. The advertised hash can be compared once the map is downloaded."
            );
        return DifferentAdvertisement(evidence, subject, named.Any(r => r.Definition != null));
    }

    static OfficialRelease[] ReleasesForTitle(OfficialSnapshot snapshot, string mapName)
    {
        var matches = OfficialSources.NamedLike(snapshot, mapName);
        if (matches.Length > 0 || mapName.Length == 0)
            return matches;
        var version = PublisherVersionClaim.Claimed("Legion TD", mapName);
        return OfficialSources
            .RecordedLegion.Where(r => string.Equals(version, r.Version[1..], StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    static OfficialNameCheck CheckUnlisted(
        Catalog catalog,
        OfficialSnapshot snapshot,
        DateTime now,
        string leaf,
        string mapName,
        string sha1,
        IReadOnlyList<string> sha256s
    )
    {
        bool hasIdentity = sha256s.Count switch
        {
            0 => Sha1(sha1),
            1 => Digests.IsSha256(sha256s[0]),
            _ => false,
        };
        if (!hasIdentity)
            return OfficialNameCheck.None;
        var unlisted = PublisherVersionClaim.Unlisted(
            snapshot,
            now,
            leaf,
            mapName,
            sha256s.FirstOrDefault(),
            sha1,
            catalog
        );
        // A local receipt resolves a gap in this series only. A conflicting named
        // upload or an unpublished version still goes through the normal warnings.
        if (
            unlisted is { Result: OfficialNameResult.UnrecognizedFile }
            && sha256s.Count == 1
            && catalog
                .Lookup(sha256s[0])
                .Any(e => e.FromHive && e.Family == unlisted.Name && !HiveMapPage.Conflicts(snapshot, e))
        )
            return OfficialNameCheck.None;
        return unlisted ?? OfficialNameCheck.None;
    }

    static OfficialNameCheck ReleaseEvidence(
        Catalog catalog,
        OfficialSnapshot snapshot,
        DateTime now,
        OfficialRelease[] named,
        bool claimedByFile,
        bool claimedByTitle
    )
    {
        string by = (claimedByFile, claimedByTitle) switch
        {
            (true, true) => "file name and map name",
            (true, false) => "file name",
            _ => "map name",
        };
        string source = named[0].Source.Length > 0 ? named[0].Source : OfficialSources.LegionPage;
        var digests = named
            .Where(r => r.Sha256.Length == 64)
            .Select(r => r.Sha256.ToLowerInvariant())
            .Distinct()
            .ToArray();
        // GitHub tags often start with v while the signed record omits it. Coalesce the
        // same upload, keeping distinct release files and the publisher's replacement status.
        static string VersionKey(string version) =>
            version.Length >= 2 && version[0] is 'v' or 'V' && char.IsAsciiDigit(version[1]) ? version[1..] : version;
        var versions = named
            .DistinctBy(r => VersionKey(r.Version), StringComparer.OrdinalIgnoreCase)
            .Select(r => r.Version);
        var files = named
            .Select(release => PublisherHashes(catalog, snapshot, release) with { Superseded = release.Superseded })
            .DistinctBy(f => (f.Sha256.Length > 0 ? f.Sha256 : f.Name, VersionKey(f.Version).ToUpperInvariant()))
            .ToArray();

        return new OfficialNameCheck(
            OfficialNameResult.None,
            MapFileNames.Released(named[0].Name),
            string.Join(", ", versions),
            string.Join(", ", digests),
            "",
            source
        )
        {
            By = by,
            Files = files,
            ListReadUtc = snapshot.CheckedFor(named[0].Family),
            Stale = !OfficialSources.Fresh(snapshot, now, named[0].Family),
            DefinitionsRevision = named.All(r => r.Definition != null) ? snapshot.Definitions!.Revision : 0,
        };
    }

    // Only a recorded pair of hashes can relate the publisher's SHA-256
    // to the SHA-1 advertised by the game.
    static PublisherFile PublisherHashes(Catalog catalog, OfficialSnapshot snapshot, OfficialRelease release)
    {
        string digest = release.Sha256.ToLowerInvariant();
        if (digest.Length != 64)
            return new(MapFileNames.Released(release.Name), release.Version, "", "", "");
        if (snapshot.Definitions?.Find(digest) is { Classification: "trusted_release" } definition)
            return new(
                release.Name,
                release.Version,
                digest,
                definition.Sha1.ToLowerInvariant(),
                "signed LobbyWatch definitions"
            );
        if (LegionReplayMaps.Supported.FirstOrDefault(p => Same(p.Sha256, digest)) is { } pinned)
            return new(
                MapFileNames.Released(release.Name),
                release.Version,
                digest,
                pinned.Sha1.ToLowerInvariant(),
                "recorded in LobbyWatch"
            );
        string? local = catalog.Sha1For(digest).FirstOrDefault();
        return new(
            MapFileNames.Released(release.Name),
            release.Version,
            digest,
            local?.ToLowerInvariant() ?? "",
            local == null ? "" : "from the publisher's file hashed on this computer"
        );
    }

    // A renamed Team OZE upload can match a pinned build. A signed
    // definition, however, applies only to its specific file hash.
    static bool MatchesClaim(OfficialRelease[] claims, string hash) =>
        claims.Length == 0
        || claims.Any(claim => Same(claim.Sha256, hash) || claim.Definition == null && IsRecordedUpload(claim, hash));

    static bool IsRecordedUpload(OfficialRelease claim, string hash)
    {
        var version = claim.Version.TrimStart('v', 'V');
        if (!LegionReplayMaps.Supported.Any(p => Same(p.Sha256, hash) && Same(p.Version, version)))
            return false;
        return LegionReplayMaps.VersionFromFileName(claim.Name) is { } inName && Same(inName, version);
    }

    static OfficialNameCheck CannotCompare(OfficialNameCheck evidence, string reason) =>
        evidence with
        {
            Result = OfficialNameResult.CannotCompare,
            Conclusion = reason,
        };

    static OfficialNameCheck PublisherMatch(OfficialNameCheck evidence, string subject) =>
        evidence with
        {
            Result = OfficialNameResult.Match,
            Conclusion = subject + " is one the publisher lists.",
        };

    const string HashWarning = " This alone does not show cheat content.";

    static OfficialNameCheck DifferentFile(OfficialNameCheck evidence, string subject, bool recordedPair)
    {
        string reason = recordedPair
            ? " differs from the named publisher release. Its advertised SHA-1 identifies another recorded file."
            : " is not one the publisher lists under this name (compared by SHA-256 of the copy on this computer).";
        return evidence with
        {
            Result = OfficialNameResult.DifferentHash,
            Conclusion = subject + reason + HashWarning,
            Basis = recordedPair
                ? "the advertised SHA-1 and recorded file hashes"
                : "the SHA-256 of the copy on this computer",
        };
    }

    static OfficialNameCheck DifferentAdvertisement(OfficialNameCheck evidence, string subject, bool reviewed)
    {
        string reason = reviewed
            ? " advertises a SHA-1 that differs from the recorded publisher release."
            : " is not the publisher's file of this name (compared by SHA-1 with the publisher's file, which is known on this computer).";
        return evidence with
        {
            Result = OfficialNameResult.DifferentHash,
            Conclusion = subject + reason + HashWarning,
            Basis = reviewed
                ? "SHA-1, against recorded publisher release hashes"
                : "SHA-1, against the publisher's file, which is known on this computer",
        };
    }

    /// <summary>
    /// The details every screen shows: what was advertised, what is on this computer,
    /// what the publisher lists. Each hash says whose it is.
    /// </summary>
    /// <param name="copies">For a local file: also list its other copies.</param>
    /// <param name="advertised">False when the caller has already printed the advertised name and hash.</param>
    /// <param name="alreadyShown">Local locations already listed by the caller with the selected file.</param>
    public string Describe(
        string newline = "\n",
        bool copies = true,
        bool advertised = true,
        Func<string, bool>? alreadyShown = null,
        bool history = false
    )
    {
        if (ReferenceEquals(this, Empty))
            return "";
        var lines = new List<string>();
        // Every file is given with both hashes: the game advertises SHA-1, the publisher lists SHA-256.
        void file(string path, string sha1, string sha256, string standing)
        {
            lines.Add("    " + path);
            lines.Add("      SHA-1 " + (sha1.Length == 40 ? sha1 : "not recorded"));
            lines.Add("      SHA-256 " + (sha256.Length == 64 ? sha256 : "not recorded"));
            if (standing.Length > 0)
                lines.Add("      Verdict: " + standing);
        }
        void files(string heading, IReadOnlyList<LocalCopy> copies)
        {
            lines.Add("  " + heading);
            foreach (var copy in copies)
            {
                file(copy.Path, copy.Sha1, copy.Sha256, copy.Standing);
                if (copy.SameMapTitle || copy.SameFileName)
                    lines.Add("      Why listed: " + copy.NameMatch);
            }
        }
        if (Advertised)
        {
            if (advertised)
            {
                lines.Add(HashFromReplay ? "Recorded in the replay" : "Advertised by the host");
                if (MapName.Length > 0)
                    lines.Add("  Map name: " + MapName);
                lines.Add("  File name: " + (File.Length > 0 ? File : "not available"));
                lines.Add("  SHA-1: " + (AdvertisedSha1.Length > 0 ? AdvertisedSha1 : "not available"));
                lines.Add("  SHA-256: " + AdvertisedSha256Text);
            }
            lines.Add("On this computer");
            if (AdvertisedSha1.Length == 0)
            {
                if (advertised)
                    lines.Add(
                        FileInUse == null
                            ? "  No confirmed listing hash is available to look up a local file."
                            : "  The verdict uses the file observed in use."
                    );
            }
            else if (SameHash.Count == 0)
                lines.Add(
                    "  No file with the "
                        + (HashFromReplay ? "replay" : "advertised")
                        + " hash is indexed in "
                        + Root
                        + "."
                );
            else
            {
                string heading;
                if (Ambiguous)
                    heading = "Same SHA-1, but more than one file identity shares it; none was selected:";
                else
                    heading = HashFromReplay
                        ? "Same hash as the replay map:"
                        : "Same hash as advertised (this is the lobby's map):";
                files(heading, SameHash);
            }
            if (SameName.Count > 0)
            {
                string heading;
                if (AdvertisedSha1.Length == 0 || SameName.Any(f => f.Sha256.Length == 0))
                    heading = "Files with this name:";
                else
                    heading = HashFromReplay
                        ? "Same name, different hash from the replay map:"
                        : "Same name, different hash (not the advertised file):";
                files(heading, SameName);
            }
            else if (File.Length > 0)
                lines.Add("  No other file has this name.");
            if (FileInUse is { } used)
            {
                if (history)
                    lines.Add("  File observed in use during this visit:");
                else if (WrongFileInUse != null)
                    lines.Add("  In use by Warcraft III, and not the advertised file:");
                else
                    lines.Add("  File observed in use by Warcraft III:");
                file(used.Path, used.Sha1, used.Sha256, InUseStanding);
            }
        }
        else
        {
            if (copies && SameHash.Count > 0)
            {
                var other = alreadyShown == null ? SameHash : SameHash.Where(f => !alreadyShown(f.Path)).ToArray();
                if (other.Count > 0)
                    files("Other copies of this file (same hash):", other);
            }
            if (SameName.Count > 0)
                files(
                    SameName.Any(f => f.Sha256.Length == 0) ? "Files with this name:" : "Same name, different hash:",
                    SameName
                );
            if (lines.Count > 0)
                lines.Insert(0, "On this computer");
        }
        if (Official.Status is { } status)
            lines.Add(MapFlagText.Label(status.Flag) + " — " + status.Detail);
        if (Official.Result != OfficialNameResult.None)
        {
            lines.Add("Publisher (" + Official.Source + ")");
            lines.Add("  Found by: " + Official.By);
            foreach (var listed in Official.Files)
            {
                lines.Add(
                    (listed.Superseded ? "  Earlier upload: " : "  Lists ") + listed.Name + " as " + listed.Version
                );
                lines.Add("    SHA-256 " + (listed.Sha256.Length == 64 ? listed.Sha256 : "not published"));
                lines.Add(
                    "    SHA-1 "
                        + (
                            listed.Sha1.Length == 40
                                ? listed.Sha1 + " (" + listed.Sha1From + ")"
                                : "not known here: the publisher gives SHA-256 only"
                        )
                );
            }
            lines.Add("  " + ListAge);
            if (Official.Status == null || Official.Conclusion != Official.Status.Detail)
                lines.Add("  " + Official.Conclusion);
        }
        return string.Join(newline, lines);
    }

    /// <summary>The advertised map's SHA-256, or why there is none: the game advertises SHA-1 only.</summary>
    public string AdvertisedSha256Text
    {
        get
        {
            if (AdvertisedSha1.Length == 0)
                return "not available";
            if (Ambiguous)
                return "not selected: multiple file identities share the advertised SHA-1";
            if (AdvertisedFingerprint is { } file)
                return file.Sha256
                    + (Match != null ? " (from the copy on this computer)" : " (from the recorded file in use)");
            if (ReviewedSha256.Length != 0)
                return ReviewedSha256 + " (paired with the advertised SHA-1 in signed LobbyWatch definitions)";
            return "not known: Warcraft advertises SHA-1 only, and no file with it is on this computer";
        }
    }

    /// <summary>When the publisher's list was read, and what happens when it is old.</summary>
    public string ListAge =>
        Official.DefinitionsRevision > 0 ? $"LobbyWatch reviewed definitions, revision {Official.DefinitionsRevision}."
        : Official.ListReadUtc == default ? "Built-in publisher records."
        : "Publisher list read "
            + Official.ListReadUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            + (Official.Stale ? ". It is over a day old. LobbyWatch checks while monitoring is on." : ".");
}
