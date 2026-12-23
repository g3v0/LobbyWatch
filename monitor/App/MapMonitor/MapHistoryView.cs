// History presentation only. Every file retains its own observation, identity,
// verification state and catalog record; grouping never changes live-map evidence.
internal sealed record MapHistoryEntry(string Key, MapRow Primary, IReadOnlyList<MapRow> Locations)
{
    public string Name { get; init; } = Primary.Name;

    // The history column describes the last completed check. Actions and the
    // current-map panel still use the live row, never this display snapshot.
    public MapRow Result { get; init; } = Primary;
    public bool ShowLocationCount { get; init; }
    public string Status => Result.Status;
    public string Seen => Locations.Max(row => row.Seen) ?? "";
    public string LocationLabel => ShowLocationCount && Locations.Count > 1 ? $"{Locations.Count} locations" : "";

    public bool ContainsPath(string path) => Locations.Any(row => MapHistoryView.SamePath(row.Path, path));

    public bool Matches(string query) => Locations.Any(row => MapHistoryFilter.Matches(row, query));

    public string LocationDetails()
    {
        if (Locations.Count < 2)
            return "";
        return $"File locations ({Locations.Count})\r\n"
            + "These paths had identical SHA-256s at their completed checks. Each file keeps its own verification record.\r\n"
            + $"File used for actions: {Primary.Path}\r\n\r\n"
            + string.Join(
                "\r\n",
                Locations.Select(row =>
                    row.Path
                    + "\r\n  "
                    + row.Observation
                    + " · "
                    + row.Status
                    + "\r\n  Last verified: "
                    + (
                        row.LastVerified?.VerifiedUtc is { } at
                            ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz")
                            : "Time not recorded"
                    )
                    + "\r\n"
                )
            )
            + "\r\n";
    }
}

internal static class MapHistoryView
{
    static string NormalizePath(string path) => path.Replace(@"\\?\", "").Replace('/', '\\').ToUpperInvariant();

    public static bool SamePath(string first, string second) => NormalizePath(first) == NormalizePath(second);

    static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    static bool RoutineRecheck(MapRow row) =>
        row.VerificationPending
        && Digest(row.LastVerified?.Sha256)
        && !row.RequiresFullHash
        && row.VerificationError.Length == 0
        && row.AdvertisementMismatch.Length == 0
        && MapVerificationReason.IsRoutineRecheck(row.VerificationReason);

    static bool Publish(MapRow row) =>
        Digest(row.DetailsHash)
        || !row.VerificationPending
        || row.AdvertisementMismatch.Length > 0
        || (row.VerificationError.Length > 0 && row.Identity.Length > 0);

    static string Key(MapRow row)
    {
        bool completed =
            Digest(row.Hash)
            && !row.VerificationPending
            && !row.RequiresFullHash
            && row.VerificationError.Length == 0
            && row.AdvertisementMismatch.Length == 0;
        // Conflicting saved verdicts and file-specific problems remain visible.
        // Routine lobby rebinding does not change the last completed history.
        // File invalidations, failures and conflicts still split immediately.
        if (completed)
            return "sha256:" + row.Hash.ToLowerInvariant() + "\n" + row.Status;
        if (RoutineRecheck(row))
            return "sha256:" + row.LastVerified!.Sha256.ToLowerInvariant() + "\n" + row.LastVerified.Status;
        return "path:" + NormalizePath(row.Path);
    }

    public static IReadOnlyList<MapHistoryEntry> Build(
        IEnumerable<MapRow> rows,
        IReadOnlyList<MapHistoryEntry>? previous = null,
        bool showLocationCount = false
    )
    {
        var names = (previous ?? []).ToDictionary(entry => entry.Key, entry => entry.Name, StringComparer.Ordinal);
        return rows.Where(Publish)
            .GroupBy(Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var locations = group
                    .OrderByDescending(row => row.ActivityKey.Length > 0)
                    .ThenByDescending(row => row.Observation == MapFileObservation.HeldOpen)
                    .ThenByDescending(row => row.Seen, StringComparer.Ordinal)
                    .ThenByDescending(row => row.LastVerified?.VerifiedUtc)
                    .ThenBy(row => row.Path, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(row => row.Path, StringComparer.Ordinal)
                    .ToArray();
                var primary = locations[0];
                var result = RoutineRecheck(primary)
                    ? new MapRow
                    {
                        Path = primary.Path,
                        Hash = primary.LastVerified!.Sha256,
                        Status = primary.LastVerified.Status,
                        Observation = MapFileObservation.PreviouslyObserved,
                    }
                    : primary;
                string name =
                    names.TryGetValue(group.Key, out var prior) && locations.Any(row => row.Name == prior)
                        ? prior
                        : locations
                            .Select(row => row.Name)
                            .Order(StringComparer.OrdinalIgnoreCase)
                            .ThenBy(name => name, StringComparer.Ordinal)
                            .First();
                return new MapHistoryEntry(group.Key, primary, locations)
                {
                    Name = name,
                    Result = result,
                    ShowLocationCount = showLocationCount,
                };
            })
            .OrderByDescending(entry => entry.Primary.ActivityKey.Length > 0)
            .ThenByDescending(entry => entry.Seen, StringComparer.Ordinal)
            .ThenBy(entry => entry.Primary.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
