using LobbyWatch;

internal sealed record MapDiscoveryCandidate(
    string Key,
    string Path,
    string Root,
    bool ExactPath,
    string Sha1,
    string[] KnownSha256
)
{
    /// <summary>The lobby has settled on a game-reported path. Only the exact candidate uses that path.</summary>
    public bool JoinedLobby { get; init; }
    public bool SelectedFile { get; init; }

    public bool Matches(FileFingerprint fingerprint)
    {
        // A settled lobby or an explicit Create Game selection can identify an exact path on its own.
        if (Sha1.Length == 0)
            return ExactPath && (JoinedLobby || SelectedFile);
        return string.Equals(fingerprint.Sha1, Sha1, StringComparison.OrdinalIgnoreCase)
            && (KnownSha256.Length == 0 || KnownSha256.Contains(fingerprint.Sha256, StringComparer.OrdinalIgnoreCase));
    }
}

/// <summary>Bounded, UI-thread-owned discovery policy. No directory enumeration,
/// file reads, process access or timers. Work goes through the shared hash queue.</summary>
internal sealed class MapDiscovery
{
    public const int MaximumCandidates = 64;
    const int MaximumChangedPaths = 1024;
    const int MaximumKnownDigests = 128;
    public static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(5);
    readonly Dictionary<string, MapDiscoveryCandidate> candidates = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DateTimeOffset> probed = new(StringComparer.OrdinalIgnoreCase);
    string scope = "";
    public int Count => candidates.Count;

    string Scope(MapActivity activity, string root) =>
        activity.Key + "\n" + root + "\n" + activity.AdvertisedSha1 + "\n" + activity.HostNamed;

    public void Sync(MapActivity activity, string root)
    {
        string next = Scope(activity, root);
        if (scope == next)
            return;
        scope = next;
        candidates.Clear();
        probed.Clear();
    }

    public MapDiscoveryCandidate? Get(string path, MapActivity activity, string root) =>
        scope == Scope(activity, root) && candidates.TryGetValue(path, out var value) && value.Key == activity.Key
            ? value
            : null;

    public bool CanVerify(MapRow row, MapActivity activity, string root) =>
        row.LocalDiscovery
            ? row.ActivityKey == activity.Key && Get(row.Path, activity, root) != null
            : activity.Contains(row, root);

    public static void Bind(MapRow row, MapDiscoveryCandidate candidate, FileFingerprint fingerprint, string seen)
    {
        if (
            row.ActivityKey != candidate.Key
            || !string.Equals(row.Path, candidate.Path, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(fingerprint.Path, candidate.Path, StringComparison.OrdinalIgnoreCase)
        )
            throw new InvalidOperationException("The file result belongs to another map observation");
        bool matched = candidate.Matches(fingerprint);
        row.BoundSha1 = matched ? candidate.Sha1 : "";
        row.BoundSha256 = matched ? fingerprint.Sha256 : "";
        row.Identity = fingerprint.Identity;
        row.Seen = seen;
        row.Observation = MapFileObservation.LocalFile;
        row.VerifiedActivityKey = candidate.Key;
        // Only the file the game itself named can contradict the advertisement. A file
        // that merely has the advertised name and another hash is somebody else's map.
        row.AdvertisementMismatch =
            !matched && candidate.ExactPath && candidate.JoinedLobby
                ? "The file Warcraft III named for this lobby does not have the advertised hash"
                : "";
        if (!matched && !candidate.ExactPath)
            row.EndActivity();
    }

    public IReadOnlyList<(MapDiscoveryCandidate Candidate, bool Force)> Plan(
        MapActivity activity,
        string root,
        IEnumerable<string> changed,
        IEnumerable<string> knownPaths,
        IReadOnlyList<string> knownSha256,
        DateTimeOffset now
    )
    {
        Sync(activity, root);
        List<(MapDiscoveryCandidate Candidate, bool Force)> work = [];
        if (
            !activity.CanObserve
            || activity.Kind is not (MapActivityKind.Highlight or MapActivityKind.Lobby or MapActivityKind.CreateGame)
        )
            return work;
        bool hasAdvertisedSha1 = activity.AdvertisedSha1.Length == 40;
        bool joinedLobby = activity.Kind == MapActivityKind.Lobby && !activity.HostNamed;
        bool selectedFile = activity.Kind == MapActivityKind.CreateGame;
        string? exactPath = LocalMapPaths.Resolve(activity.MapFile, root);
        var changedPaths = changed.Take(MaximumChangedPaths).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Consider the exact path first, then known content locations, then watcher paths.
        // Only an advertised digest lets a candidate bind under another name.
        IEnumerable<string> paths =
            exactPath != null && (hasAdvertisedSha1 || joinedLobby || selectedFile) ? [exactPath] : [];
        if (hasAdvertisedSha1)
            paths = paths.Concat(knownPaths.Take(MaximumCandidates)).Concat(changedPaths);
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!LocalMapPaths.IsCandidate(path, root))
                continue;
            if (!candidates.TryGetValue(path, out var candidate))
            {
                if (candidates.Count >= MaximumCandidates)
                    continue;
                bool isExact = string.Equals(path, exactPath, StringComparison.OrdinalIgnoreCase);
                candidate = new(
                    activity.Key,
                    path,
                    root,
                    isExact,
                    activity.AdvertisedSha1,
                    knownSha256.Take(MaximumKnownDigests).ToArray()
                )
                {
                    JoinedLobby = joinedLobby,
                    SelectedFile = selectedFile,
                };
                candidates.Add(path, candidate);
            }
            bool force = changedPaths.Contains(path);
            if (!force && probed.TryGetValue(path, out var last) && now - last < ProbeInterval)
                continue;
            probed[path] = now;
            work.Add((candidate, force));
        }
        return work;
    }
}
