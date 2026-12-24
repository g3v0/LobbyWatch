using LobbyWatch.Replays;

namespace LobbyWatch;

/// <summary>Only publisher assets and signed definitions may supply a link. A listed version
/// without a recent publisher check is useful for manual retrieval, never a startup prompt.</summary>
public sealed record MapReleaseOffer(
    string Family,
    OfficialRelease Release,
    string Url,
    bool Direct,
    bool Current,
    string Installed
)
{
    // Manual checks can show a known upgrade even if an unrelated file is
    // unreadable or the last refresh aged out. Startup prompts remain stricter.
    public bool ForInstalledMap => Installed.Length > 0;
    public bool Update => Current && ForInstalledMap;

    static bool Beta(OfficialRelease release) =>
        release.Prerelease || PublisherVersionClaim.Order(release.Version) is { Stage: < 0 };

    internal static IReadOnlyList<MapReleaseOffer> Missing(
        OfficialSnapshot snapshot,
        IReadOnlyList<MapReviewItem> files,
        DateTime now
    )
    {
        var held = files
            .Where(f => f.Map.File != null)
            .Select(f => f.Map.File!.Sha256)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool complete = files.All(f => f.Map.File != null);
        var offers = new List<MapReleaseOffer>();
        var releases = snapshot.AllReleases.Where(r => r.Comparable);
        foreach (var family in releases.GroupBy(r => r.Family, StringComparer.OrdinalIgnoreCase))
        {
            var available = family.Where(r => !r.Superseded).ToArray();
            var check = snapshot
                .VersionChecks.Where(c => c.Family.Equals(family.Key, StringComparison.OrdinalIgnoreCase))
                .MaxBy(c => c.CheckedUtc);
            var installed = family.Where(r => held.Contains(r.Sha256)).ToArray();
            var versions = installed.Select(r => r.Version);
            if (family.Key == LegionReplayMaps.Family)
                versions = versions.Concat(
                    LegionReplayMaps.Supported.Where(r => held.Contains(r.Sha256)).Select(r => r.Version)
                );
            var previous = versions
                .Where(v => PublisherVersionClaim.Order(v) != null)
                .MaxBy(PublisherVersionClaim.Order);
            // Independent editions with non-comparable tags (e.g. YouTD tilesets) remain separate.
            foreach (var channel in available.GroupBy(Beta))
            {
                var highest = channel.Max(r => PublisherVersionClaim.Order(r.Version));
                foreach (var r in channel.DistinctBy(r => r.Sha256, StringComparer.OrdinalIgnoreCase))
                {
                    var order = PublisherVersionClaim.Order(r.Version);
                    if (
                        r.Sha256.Length != 64
                        || held.Contains(r.Sha256)
                        || order != null && order != highest
                        || snapshot.OlderRelease(r.Sha256) != null
                    )
                        continue;
                    string? link = ReviewedDefinitions.Https(r.AssetUrl) ? r.AssetUrl : r.Source;
                    if (!ReviewedDefinitions.Https(link))
                        continue;
                    bool current =
                        complete
                        && check != null
                        && (
                            check.Latest == r.Version
                            || order != null && PublisherVersionClaim.Order(check.Latest) == order
                        )
                        && PublisherVersionClaim.Recent(check.CheckedUtc, now);
                    bool newer =
                        previous != null
                        && order != null
                        && order.Value.CompareTo(PublisherVersionClaim.Order(previous)!.Value) > 0;
                    bool replacement = installed.Any(old =>
                        old.Superseded
                        && old.Version == r.Version
                        && string.Equals(r.Name, old.Name, StringComparison.OrdinalIgnoreCase)
                    );
                    bool follow = !channel.Key || installed.Any(Beta);
                    offers.Add(
                        new(
                            family.Key,
                            r,
                            link,
                            link == r.AssetUrl,
                            current,
                            follow && (newer || replacement) ? previous ?? r.Version : ""
                        )
                    );
                }
            }
        }
        return offers
            .OrderByDescending(o => o.ForInstalledMap)
            .ThenBy(o => o.Family)
            .ThenBy(o => o.Release.Name)
            .ToArray();
    }
}
