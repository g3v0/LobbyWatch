using System.Globalization;
using System.Text.RegularExpressions;

namespace LobbyWatch;

public sealed record CatalogMap(
    string CatalogId,
    string Name,
    string Version,
    string Classification,
    string Sha256,
    string Sha1 = "",
    string Source = "",
    string Download = "",
    string Notes = "",
    string Family = "",
    string Publisher = "",
    DateTime? PublishedUtc = null
)
{
    public CatalogSeries? Metadata { get; init; }
    public bool Prerelease { get; init; }
    public string? Edition { get; init; }
    public string? Tileset { get; init; }
    public string SeriesKey => Metadata?.SeriesId ?? Series;
    public bool ObservedName =>
        CatalogId == MapCatalogs.Signed && Classification is "known_cheat" or "unofficial_variant";
    public string PublicSource =>
        Source.Length > 0 ? Source
        : Classification == "trusted_release" ? Metadata?.Contact ?? ""
        : "";
    public string Title => GameText.Plain(Name);
    public string Series => string.IsNullOrWhiteSpace(Family) ? "Uncategorized" : Family.Trim();
    public string Decision =>
        Classification switch
        {
            "known_cheat" => "Known cheat",
            "trusted_release" or "Official release" => "Trusted release",
            "personal_trust" => "Personal trust",
            "No digest" => "Awaiting hash",
            "unofficial_variant" => "Unofficial variant",
            _ => Classification,
        };
}

public sealed record CatalogListing(CatalogMap Map, string Sources, bool Community);

/// <summary>Read-only projections. A link can describe a file but cannot grant it publisher status.</summary>
public sealed partial class MapCatalogs
{
    public static string NewestListed(IEnumerable<CatalogMap> ordered, bool announcements = false) =>
        PublisherVersionClaim.NewestListed(ordered, announcements);

    public IEnumerable<CatalogMap> Maps(string id)
    {
        static CatalogMap Local(string id, CatalogEntry e) =>
            new(id, e.Name, e.Version, e.Classification, e.Sha256, Source: e.Source, Notes: e.Notes, Family: e.Family);
        switch (id)
        {
            case Personal:
                return catalog.Entries().Select(e => Local(id, e));
            case BuiltIn:
                return catalog
                    .Bundled.Select(e => Local(id, e))
                    .Concat(OfficialSources.RecordedLegion.Select(MapRelease));
            case Signed:
                var signed = official.Available.Definitions!;
                return signed.Entries.Select(e => new CatalogMap(
                    id,
                    e.Name,
                    e.Version,
                    e.Classification,
                    e.Sha256,
                    e.Sha1,
                    e.Source,
                    e.DownloadUrl ?? "",
                    e.Notes,
                    e.Family,
                    e.Publisher,
                    e.PublishedUtc
                )
                {
                    Metadata = signed.SeriesFor(e),
                    Edition = e.Edition,
                    Tileset = e.Tileset,
                });
            case DirectStrike:
                return [StrikeListing()];
            default:
                if (official.Publishers.FirstOrDefault(f => f.Repo.Id == id) is { } feed)
                    return feed.List.Releases.Select(MapRelease);
                return caches[id].Entries.Select(e => CommunityMap(id, e));
        }

        CatalogMap MapRelease(OfficialRelease r)
        {
            var pinned = Replays.LegionReplayMaps.Supported.FirstOrDefault(p =>
                p.Sha256.Equals(r.Sha256, StringComparison.OrdinalIgnoreCase)
            );
            var series = r.SeriesRelease ? official.Available.Definitions?.SeriesFor(r.Family) : null;
            return new CatalogMap(
                id,
                r.Name,
                r.Version,
                r.Sha256.Length == 0 ? "No digest"
                    : r.Superseded ? "Replaced upload"
                    : "Official release",
                r.Sha256,
                pinned?.Sha1 ?? "",
                r.Source,
                r.Superseded ? "" : r.AssetUrl,
                r.UpdatedUtc == default
                    ? ""
                    : $"Asset {r.AssetId} · updated {r.UpdatedUtc:u}" + (r.Prerelease ? " · pre-release" : ""),
                r.SeriesRelease ? r.Family : "",
                series?.Publisher ?? r.Publisher,
                r.PublishedUtc
            )
            {
                Metadata = series,
                Prerelease = r.Prerelease,
            };
        }
    }

    // Merge publisher/reference agreement for display only. Personal decisions, community
    // claims, replaced uploads and different files at the same version remain independent.
    public IEnumerable<CatalogListing> Browse(string source = "", bool combine = false)
    {
        var rows = new List<CatalogListing>();
        var seen = new Dictionary<(string Hash, string Decision), (int Row, string LastSource)>();
        bool merged = source == "" || combine && source == Signed;
        bool Include(CatalogSource s) =>
            source == ""
                ? s.Enabled && s.Id != DirectStrike
                : source == s.Id || merged && s.PublisherFileList && s.Enabled;
        foreach (var list in Sources().Where(Include))
        foreach (var map in Maps(list.Id))
        {
            if (
                merged
                && list.GitHub
                && map.Sha256.Length == 0
                && (source == Signed || preferences.SignedEnabled)
                && official.Available.Definitions?.Releases.Any(r =>
                    r.Name == map.Name && r.AssetUrl == map.Download && r.Source == map.Source
                ) == true
            )
                continue;
            if (
                merged
                && list.PublisherFileList
                && map.Sha256.Length == 64
                && map.Decision is ("Trusted release" or "Known cheat")
            )
            {
                var key = (map.Sha256.ToLowerInvariant(), map.Decision);
                if (!seen.TryAdd(key, (rows.Count, list.Id)))
                {
                    // Each feed is visited once and may list identical bytes under several names.
                    var (i, lastSource) = seen[key];
                    seen[key] = (i, list.Id);
                    var prior = rows[i];
                    var first = prior.Map;
                    rows[i] = prior with
                    {
                        Sources = lastSource == list.Id ? prior.Sources : prior.Sources + " · " + list.Name,
                        Map = first with
                        {
                            // A signed calendar date can be refined by the matching GitHub timestamp.
                            PublishedUtc =
                                first.CatalogId == Signed
                                && list.GitHub
                                && map.PublishedUtc is DateTime stamp
                                && stamp.Date == first.PublishedUtc?.Date
                                    ? stamp
                                    : first.PublishedUtc ?? map.PublishedUtc,
                            Download = first.Download.Length > 0 ? first.Download : map.Download,
                            Source = first.Source.Length > 0 ? first.Source : map.Source,
                            Sha1 = first.Sha1.Length > 0 ? first.Sha1 : map.Sha1,
                        },
                    };
                    continue;
                }
            }
            rows.Add(new(map, list.Name, list.Community));
        }
        return rows.OrderBy(row => row.Map.Series, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(row => VersionKey(row.Map.Version), Natural)
            .ThenByDescending(row => row.Map.PublishedUtc)
            .ThenBy(row => row.Map.Decision == "Trusted release" ? 0 : 1)
            .ThenBy(row => row.Map.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Map.Sha256, StringComparer.Ordinal);
    }

    static readonly IComparer<string> Natural = Comparer<string>.Create(
        (a, b) =>
            CultureInfo.InvariantCulture.CompareInfo.Compare(
                a,
                b,
                CompareOptions.IgnoreCase | CompareOptions.NumericOrdering
            )
    );

    // Sort numeric parts as numbers. Keep a stable release ahead of its own beta/RC,
    // and a hotfix ahead of the stable version. Ignore mode names when comparing versions.
    static string VersionKey(string version)
    {
        // Reforged builds use "1.2 R2 (Icecrown)" and share a version across tilesets.
        var build = Regex.Match(
            version,
            @"^(\d+(?:\.\d+)*) R(\d+) \([a-z]+\)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
        if (build.Success)
            return build.Groups[1].Value + " 2 " + build.Groups[2].Value;
        var parts = Regex.Match(
            version,
            @"^\s*v?(\d+(?:\.\d+)*)(?:[-_ ]?(alpha|beta|rc)[-_ ]?(\d*)|([a-z]*?)(?:[-_ ]?hf(\d+))?(?:rando)?(?=\s|$))?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
        if (!parts.Success)
            return "";
        var g = parts.Groups;
        return g[1].Value + (g[2].Success ? " 0 " + g[2].Value + g[3].Value : " 1 " + g[4].Value + " " + g[5].Value);
    }

    static CatalogMap CommunityMap(string id, Claim e) =>
        new(
            id,
            e.Name,
            e.Version,
            e.Classification,
            e.Sha256.ToLowerInvariant(),
            e.Sha1.ToLowerInvariant(),
            e.Source,
            e.DownloadUrl ?? "",
            e.Notes,
            e.Family,
            e.Publisher
        );

    public IEnumerable<(string Catalog, CatalogMap Entry)> CommunityMatches(string sha256)
    {
        foreach (var link in preferences.Links.Where(l => l.Enabled))
        foreach (var entry in caches[link.Id].Matches(sha256))
            yield return (link.Name, CommunityMap(link.Id, entry));
    }

    // The existing index supplies candidate paths. A stale file stamp, a filename match,
    // or a hash alias with no file on disk cannot establish a local copy.
    public Dictionary<string, FileFingerprint[]> LocalCopies(
        string root,
        IEnumerable<string> hashes,
        CancellationToken token
    )
    {
        var wanted = hashes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (root.Length == 0 || wanted.Count == 0)
            return [];
        return catalog
            .FolderFingerprints(root, true)
            .Where(file =>
            {
                token.ThrowIfCancellationRequested();
                return wanted.Contains(file.Sha256)
                    && LocalMapPaths.IsCandidate(file.Path, root)
                    && Fingerprints.IsCurrent(file, root);
            })
            .GroupBy(f => f.Sha256, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
    }
}
