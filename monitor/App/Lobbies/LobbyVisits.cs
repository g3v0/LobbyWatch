using LobbyWatch;
using Wc3.SimpleApi;

/// <summary>
/// The "Recent lobbies" list keeps one entry per highlighted, joined or played lobby. It only records what the observer reported; it reads
/// nothing from the game or the disk. Called on the UI thread.
///
/// One lobby is one entry. Which lobby an observation belongs to comes from
/// the listing's ID while browsing and from <see cref="MenuSnapshot.LobbyStay"/>
/// once inside, never from a field the game may send again with another value
/// (such as player counts or map paths that change while settling).
/// </summary>
internal sealed partial class LobbyVisits(Action<LobbyVisit?, IReadOnlyList<string>>? persist = null)
{
    public const int Limit = 500;
    readonly string run = Guid.NewGuid().ToString("N");
    readonly Dictionary<string, LobbyVisit> visits = new();
    readonly Dictionary<string, string> activeListingVisits = new();
    readonly HashSet<string> savedJoined = [];
    string lastHighlight = "",
        joinedId = "",
        joinedKey = "",
        seenKey = "",
        focus = "";
    DateTimeOffset lastObservation,
        seenSince;
    ObservedListing? highlighted;
    (long Observation, long Connection)? playingConnection;

    /// <summary>Changes only when an entry does; the list redraws on it.</summary>
    public long Revision { get; private set; }
    public long PlayedRevision { get; private set; }
    public IReadOnlyCollection<LobbyVisit> All => visits.Values;
    public string CurrentId => joinedId;

    public bool Contains(string id) => visits.ContainsKey(id);

    public LobbyVisit? Find(string id) => visits.GetValueOrDefault(id);

    /// <summary>The lobby the game has just moved to, reported once so the list can select it.</summary>
    public string TakeFocus()
    {
        string id = focus;
        focus = "";
        return id;
    }

    // Keep updating the selected listing even without a classified map or a hash reader.
    // Commit the final sample once, so each update doesn't redraw the history grid.
    public ObservedListing? ListingFor(LobbyVisit visit) =>
        visit.Id == lastHighlight && highlighted != null ? highlighted : visit.BrowserListing;

    void FinishHighlight()
    {
        if (
            highlighted != null
            && visits.GetValueOrDefault(lastHighlight) is { Stage: LobbyVisitStage.Selected } prior
            && prior.BrowserListing != highlighted
        )
            Save(prior with { BrowserListing = highlighted });
        highlighted = null;
    }

    public void SaveBeforeClose(MenuActivityView view, DateTimeOffset now)
    {
        FinishHighlight();
        if (
            view.Connected
            && view.Menu.Phase == MenuPhase.Lobby
            && joinedKey == StayKey(view)
            && visits.GetValueOrDefault(joinedId) is { Stage: LobbyVisitStage.Joined, Recovery: { } recovery } visit
        )
            Save(visit with { Recovery = recovery with { LastSeenInLobbyUtc = now } });
    }

    /// <summary>
    /// Drops legacy entries recorded while a lobby was still settling:
    /// an entry with neither a lobby name nor a map, and an entry replaced
    /// seconds later by another for the same lobby when its map path changed.
    /// </summary>
    public void Load(IEnumerable<LobbyVisit> saved)
    {
        LobbyVisit? last = null;
        foreach (var visit in saved.Where(v => v.LobbyName.Length > 0 || v.MapFile.Length > 0).OrderBy(v => v.SeenUtc))
        {
            if (
                last
                    is {
                        Stage: LobbyVisitStage.Joined,
                        Host: "",
                        Sha1: "",
                        SessionId: "",
                        ReplayId: "",
                        LobbyName.Length: > 0,
                        BeforeJoin: null,
                        CheckedFileInUse: null,
                        WrongFileInUse: null,
                        Recovery: null
                    }
                && visit.Stage == LobbyVisitStage.Joined
                && visit.LobbyName == last.LobbyName
                && visit.SeenUtc - last.SeenUtc <= MenuSnapshot.SettleLimit
            )
                visits.Remove(last.Id);
            visits[visit.Id] = last = visit;
            if (visit is { Stage: LobbyVisitStage.Joined, Recovery: not null })
                savedJoined.Add(visit.Id);
        }
        if (latestOnly)
            KeepLatestSelected();
    }

    bool latestOnly = true;
    public bool OnlyLatestSelected
    {
        get => latestOnly;
        set
        {
            if (value)
                KeepLatestSelected();
            latestOnly = value;
        }
    }

    void KeepLatestSelected()
    {
        string[] removed = visits
            .Values.Where(v => v.Stage == LobbyVisitStage.Selected)
            .OrderByDescending(v => v.SeenUtc)
            .Skip(1)
            .Select(v => v.Id)
            .ToArray();
        if (removed.Length > 0)
            Apply(null, removed);
    }

    void Apply(LobbyVisit? visit, IReadOnlyList<string> removed)
    {
        persist?.Invoke(visit, removed);
        if (
            visit?.Stage == LobbyVisitStage.Played
            || removed.Any(id => visits.GetValueOrDefault(id)?.Stage == LobbyVisitStage.Played)
        )
            PlayedRevision++;
        foreach (string id in removed)
            visits.Remove(id);
        if (removed.Count > 0)
            foreach (
                string key in activeListingVisits
                    .Where(pair => removed.Contains(pair.Value))
                    .Select(pair => pair.Key)
                    .ToArray()
            )
                activeListingVisits.Remove(key);
        if (visit != null)
            visits[visit.Id] = visit;
        Revision++;
    }

    string ListingKey(long connection, GameListing row) =>
        $"{run}:listing:{connection}:{row.ConnectionId}:{row.Generation}:{row.Id}";

    static bool CompatibleMap(LobbyVisit visit, string file, string map) =>
        MapFileNames.SameRelease(visit.MapFile, file)
        && (visit.MapName.Length == 0 || map.Length == 0 || visit.MapName == map);

    static bool MatchesListing(LobbyVisit visit, GameListing listing) =>
        visit.LobbyName == listing.Name
        && visit.Host == listing.Host
        && CompatibleMap(visit, listing.MapFile, listing.MapName);

    static bool RetainsSelectionHash(LobbyVisit prior, MenuSnapshot menu) =>
        prior.Sha1.Length == 0
        || prior.Sha1.Equals(menu.LobbySha1, StringComparison.OrdinalIgnoreCase)
        || menu.LobbySha1.Length == 0
            && menu.BeforeJoin is { } earlier
            && earlier.LobbyName == prior.LobbyName
            && MapFileNames.SameRelease(earlier.MapFile, prior.MapFile)
            && earlier.Sha1.Equals(prior.Sha1, StringComparison.OrdinalIgnoreCase);

    static SelectedListingEvidence? RetainBeforeJoin(
        MenuSnapshot menu,
        LobbyVisit? sameStay,
        LobbyVisit? selected = null
    ) => menu.BeforeJoinWithdrawn ? null : menu.BeforeJoin ?? sameStay?.BeforeJoin ?? selected?.BeforeJoin;

    public void Save(LobbyVisit visit, bool focus = false, string? replaces = null)
    {
        if (visits.TryGetValue(visit.Id, out var old) && old == visit && replaces == null)
            return;
        var removed = new List<string>();
        if (replaces != null)
            removed.Add(replaces);
        if (latestOnly && visit.Stage == LobbyVisitStage.Selected)
        {
            foreach (var prior in visits.Values.Where(v => v.Stage == LobbyVisitStage.Selected && v.Id != visit.Id))
            {
                if (prior.SeenUtc > visit.SeenUtc)
                    return;
                removed.Add(prior.Id);
            }
        }
        if (visits.Count - removed.Count >= Limit && old == null)
        {
            var oldest = visits.Values.MinBy(v => v.SeenUtc)!;
            if (oldest.SeenUtc > visit.SeenUtc)
                return;
            removed.Add(oldest.Id);
        }
        Apply(visit, removed);
        if (focus)
            this.focus = visit.Id;
    }

    internal static string Prefer(string current, string prior) => current.Length > 0 ? current : prior;

    static string StayKey(MenuActivityView view) =>
        $"{view.ObservationGeneration}:{view.ConnectionGeneration}:{view.Menu.LobbyStay}";

    public void RecordCheckedFile(MenuActivityView view, MapIdentityReport report) =>
        RecordCheckedFile(view, report.AdvertisedSha1, report.FileInUse);

    public void RecordCheckedFile(MenuActivityView view, string lobbySha1, FileFingerprint? used)
    {
        if (
            !view.Connected
            || view.Menu.Phase is not (MenuPhase.Lobby or MenuPhase.Loading or MenuPhase.Playing)
            || view.Menu.LobbyPending
            || joinedKey != StayKey(view)
            || !visits.TryGetValue(joinedId, out var visit)
            || !string.Equals(visit.Sha1, lobbySha1, StringComparison.OrdinalIgnoreCase)
            || used == null
        )
            return;
        bool wrong = lobbySha1.Length > 0 && !used.Sha1.Equals(lobbySha1, StringComparison.OrdinalIgnoreCase);
        Save(visit with { CheckedFileInUse = wrong ? null : used, WrongFileInUse = wrong ? used : null });
    }

    internal static (FileFingerprint? Checked, FileFingerprint? Wrong) RetainCheckedFile(
        LobbyVisit? previous,
        string sha,
        bool allowFirstHash
    )
    {
        if (previous == null)
            return default;
        if (string.Equals(previous.Sha1, sha, StringComparison.OrdinalIgnoreCase))
            return (previous.CheckedFileInUse, previous.WrongFileInUse);
        if (
            !allowFirstHash
            || previous.Sha1.Length != 0
            || sha.Length != 40
            || !sha.All(char.IsAsciiHexDigit)
            || previous.CheckedFileInUse is not { Sha1.Length: 40, Sha256.Length: 64 } used
            || !used.Sha1.All(char.IsAsciiHexDigit)
            || !used.Sha256.All(char.IsAsciiHexDigit)
        )
            return default;
        // The checked file already belonged to this stay. A first advertisement
        // allows comparing it, while a changed known advertisement retires the check.
        return string.Equals(used.Sha1, sha, StringComparison.OrdinalIgnoreCase) ? (used, null) : (null, used);
    }

    public void Observe(MenuActivityView view, bool followHighlight, DateTimeOffset now, string mapsRoot = "")
    {
        var menu = view.Menu;
        if (now < lastObservation)
            return;
        lastObservation = now;
        if (
            !view.Connected
            && visits.GetValueOrDefault(joinedId) is { Stage: LobbyVisitStage.Joined, Recovery: not null }
        )
            savedJoined.Add(joinedId);
        if (
            view.Connected
            && (
                menu.GameExited
                || menu.LobbyLeft
                || menu.Phase is MenuPhase.Results or MenuPhase.Menus or MenuPhase.Browser
            )
        )
        {
            foreach (string id in savedJoined)
                if (visits.GetValueOrDefault(id) is { Stage: LobbyVisitStage.Joined, Recovery: not null } saved)
                    Save(saved with { Recovery = null });
            savedJoined.Clear();
            if (visits.GetValueOrDefault(joinedId) is { Stage: LobbyVisitStage.Joined, Recovery: not null } left)
                Save(left with { Recovery = null });
        }
        if (
            playingConnection is { } connection
            && (!view.Connected || menu.Phase is not (MenuPhase.Loading or MenuPhase.Playing))
        )
        {
            playingConnection = null;
            if (
                view.Connected
                && connection == (view.ObservationGeneration, view.ConnectionGeneration)
                && (
                    menu.GameExited
                    || menu.Phase is MenuPhase.Results or MenuPhase.Menus or MenuPhase.Browser or MenuPhase.Lobby
                )
                && visits.GetValueOrDefault(joinedId)
                    is { Stage: LobbyVisitStage.Played, ObservedEndUtc: null } finished
            )
                Save(finished with { ObservedEndUtc = now });
        }
        var selected =
            view.Connected && menu.Phase == MenuPhase.Browser && followHighlight && view.Highlight.Selection is { } pick
                ? SelectionBinding.Current(pick, [pick.Listing], now)
                : null;
        if (highlighted != null && (selected == null || !highlighted.Matches(selected.Listing)))
            FinishHighlight();
        if (selected != null)
            ObserveHighlight(view, selected, now);
        else if (view.Connected && menu.Phase == MenuPhase.Lobby)
            ObserveJoinedLobby(view, now, mapsRoot);
        else if (
            view.Connected
            && menu.Phase == MenuPhase.Playing
            && menu.AttachedDuringPlay
            && view.Recovery is { RecordingKey.Length: > 0 }
            && joinedKey != StayKey(view)
        )
        {
            var prior = visits.GetValueOrDefault(menu.ResumedVisitId);
            if (
                prior == null
                && visits.GetValueOrDefault(joinedId) is { Recovery: { } known } current
                && known.Pid == view.Recovery.Pid
                && known.ProcessStartedTicks == view.Recovery.ProcessStartedTicks
                && known.RecordingKey == menu.RecordingKey
            )
                prior = current;
            var visit = prior
                ?? new LobbyVisit(
                    Guid.NewGuid().ToString("N"),
                    menu.LobbyName,
                    menu.Host,
                    menu.MapName,
                    menu.MapFile,
                    "",
                    LobbyVisitStage.Played,
                    now
                );
            joinedId = visit.Id;
            joinedKey = StayKey(view);
            playingConnection = (view.ObservationGeneration, view.ConnectionGeneration);
            Save(
                visit with
                {
                    Stage = LobbyVisitStage.Played,
                    Recovery = view.Recovery,
                    ObservedEndUtc = null,
                    SessionId = Prefer(view.Recovery?.ActiveSessionId ?? "", visit.SessionId),
                    Host = Prefer(visit.Host, menu.Host),
                    MapName = Prefer(visit.MapName, menu.MapName),
                },
                true
            );
        }
        else if (
            view.Connected
            && menu.Phase is (MenuPhase.Loading or MenuPhase.Playing)
            && joinedKey == StayKey(view)
            && visits.GetValueOrDefault(joinedId) is { } playing
        )
        {
            var earlier = RetainBeforeJoin(menu, playing);
            if (menu.Phase == MenuPhase.Playing && playing.Stage == LobbyVisitStage.Joined)
            {
                playingConnection = (view.ObservationGeneration, view.ConnectionGeneration);
                Save(
                    playing with
                    {
                        Stage = LobbyVisitStage.Played,
                        SeenUtc = now,
                        ObservedStartUtc = now,
                        BeforeJoin = earlier,
                        Recovery = view.Recovery,
                    },
                    true
                );
            }
            else if (earlier != playing.BeforeJoin || view.Recovery != null && view.Recovery != playing.Recovery)
                Save(playing with { BeforeJoin = earlier, Recovery = view.Recovery ?? playing.Recovery });
        }
        else if (menu.Phase is not (MenuPhase.Loading or MenuPhase.Playing))
        {
            joinedKey = joinedId = "";
            if (menu.Phase != MenuPhase.Browser || view.Highlight.CreateGameOpen || !view.Connected)
                lastHighlight = "";
        }
    }

    void ObserveHighlight(MenuActivityView view, SelectedListing selected, DateTimeOffset now)
    {
        joinedId = joinedKey = "";
        var row = selected.Listing;
        string listingKey = ListingKey(view.ConnectionGeneration, row);
        string id = activeListingVisits.GetValueOrDefault(listingKey, listingKey);
        ListingAssociation? advertisement = null;
        if (view.Highlight.HashReadingEnabled)
            advertisement = SelectionBinding.Advertisement(
                selected,
                view.Highlight.Association is { } ad ? [ad] : [],
                now
            );
        string sha = advertisement?.Sha1 ?? "";
        visits.TryGetValue(id, out var old);
        bool changed = lastHighlight != id;
        bool sameListing = old != null && MatchesListing(old, row);
        if (sameListing && old is { WasJoined: true } && (sha.Length == 0 || sha == old.Sha1))
        {
            // Keep the check and timestamp on the historical visit. A fresh highlight
            // of the same listing supplies no new observation of the file in use.
            if (changed)
                focus = id;
            lastHighlight = id;
            return;
        }
        bool splitVisit = old is { WasJoined: true };
        if (splitVisit)
        {
            // The listing now describes different evidence. Leave the past visit
            // intact and let this highlight, and its next join, use a new row.
            id = Guid.NewGuid().ToString("N");
            changed = true;
        }
        if (
            sha.Length == 0
            && old is { Stage: LobbyVisitStage.Selected }
            && view.Highlight.HashReadingEnabled
            && view.Highlight.Association?.Status is null or AssociationStatus.Missing or AssociationStatus.Stale
            && sameListing
            && old.MapFile == row.MapFile
        )
            sha = old.Sha1;
        var earlier =
            sameListing
            && old is { Stage: LobbyVisitStage.Selected }
            && old.Sha1.Equals(sha, StringComparison.OrdinalIgnoreCase)
                ? old.BeforeJoin
                : null;
        if (
            earlier == null
            && advertisement?.EvidenceUtc is { } read
            && sha.Length == 40
            && sha.All(char.IsAsciiHexDigit)
        )
            earlier = new(row.Name, row.MapFile, sha, read);
        // Preserve the original read time for this digest. A refresh of the same evidence does not rewrite history.
        var visit = new LobbyVisit(
            id,
            row.Name,
            row.Host,
            row.MapName,
            row.MapFile,
            sha,
            LobbyVisitStage.Selected,
            changed || old is not { Stage: LobbyVisitStage.Selected } ? now : old.SeenUtc
        )
        {
            BeforeJoin = earlier,
            BrowserListing =
                !splitVisit && sameListing && old?.BrowserListing is { } saved ? saved : ObservedListing.From(row),
        };
        Save(visit, changed);
        highlighted = ObservedListing.From(row, highlighted ?? visit.BrowserListing);
        if (splitVisit && visits.ContainsKey(id))
            activeListingVisits[listingKey] = id;
        lastHighlight = id;
    }

    void ObserveJoinedLobby(MenuActivityView view, DateTimeOffset now, string mapsRoot)
    {
        var menu = view.Menu;
        string key = StayKey(view);
        if (seenKey != key)
        {
            seenKey = key;
            seenSince = now;
        }
        // The lobby screen opens before the game says which lobby it is, and
        // the first message that does names the map by the host's file name
        // and has no players. Nothing is written until the lobby has settled:
        // the highlighted entry stays as it is, and stays remembered, so the
        // settled lobby can be recognised as the same one.
        bool named = menu.LobbyName.Length > 0 || menu.MapFile.Length > 0;
        bool settled = !menu.LobbyPending || now - seenSince > MenuSnapshot.SettleLimit;
        if (!named || !settled)
            return;
        bool entered = joinedKey != key;
        string targetId = entered ? Guid.NewGuid().ToString("N") : joinedId;
        string? replaces = null;
        if (menu.JoinedListing is { } listing)
        {
            string listingKey = ListingKey(view.ConnectionGeneration, listing);
            string id = activeListingVisits.GetValueOrDefault(listingKey, listingKey);
            var existing = visits.GetValueOrDefault(id);
            bool preserveSelection =
                menu.BeforeJoinWithdrawn
                && existing is { Stage: LobbyVisitStage.Selected }
                && !RetainsSelectionHash(existing, menu);
            if (targetId != id && existing?.Stage != LobbyVisitStage.Played && !preserveSelection)
            {
                // A timed-out stay may already have a provisional Joined row.
                if (visits.ContainsKey(targetId))
                    replaces = targetId;
                targetId = id;
            }
        }
        else if (entered && !menu.BeforeJoinWithdrawn)
        {
            // Without a listing ID, names and host can recur for another map. Only merge
            // a compatible selection that keeps its known digest as a live or earlier fact.
            var prior = visits.GetValueOrDefault(lastHighlight);
            if (
                prior is { Stage: LobbyVisitStage.Selected, LobbyName.Length: > 0, Host.Length: > 0 }
                && prior.LobbyName == menu.LobbyName
                && prior.Host == menu.Host
                && CompatibleMap(prior, menu.MapFile, menu.MapName)
                && RetainsSelectionHash(prior, menu)
            )
                targetId = prior.Id;
        }
        var old = visits.GetValueOrDefault(targetId);
        var sameStay = !entered ? visits.GetValueOrDefault(joinedId) : null;
        if (
            menu.AttachedInLobby
            && menu.Host.Length > 0
            && menu.LobbyName.Length > 0
            && view.Recovery is { Roster.Length: > 0 } current
            && savedJoined.Count > 0
        )
        {
            bool MatchesSavedStay(LobbyVisit visit)
            {
                if (!savedJoined.Contains(visit.Id) || visit.Stage != LobbyVisitStage.Joined)
                    return false;
                if (visit.Recovery is not { } prior)
                    return false;
                if (prior.Pid != current.Pid || prior.ProcessStartedTicks != current.ProcessStartedTicks)
                    return false;

                if (prior.Roster != current.Roster || visit.LobbyName != menu.LobbyName || !Same(visit.Host, menu.Host))
                    return false;
                if (!CompatibleMap(visit, menu.MapFile, menu.MapName) || !Compatible(visit.Sha1, menu.LobbySha1))
                    return false;

                var lastSeen = prior.LastSeenInLobbyUtc ?? visit.SeenUtc;
                return now >= lastSeen && now - lastSeen <= TimeSpan.FromMinutes(30);
            }

            // A second plausible stay rules out recovery.
            var candidates = visits.Values.Where(MatchesSavedStay).Take(2).ToArray();
            savedJoined.Clear();
            if (candidates is [var saved])
            {
                replaces = old != null && old.Id != saved.Id ? old.Id : null;
                targetId = saved.Id;
                old = sameStay = saved;
                entered = false;
            }
        }
        // A merged row can describe a previous listing or stay. Only this stay can lend its hash.
        string sha = Prefer(menu.LobbySha1, sameStay?.Sha1 ?? "");
        var matchedSelection =
            menu.JoinedListing is { } matched
            && old is { Stage: LobbyVisitStage.Selected }
            && MatchesListing(old, matched)
                ? old
                : null;
        var earlier = RetainBeforeJoin(menu, sameStay, matchedSelection);
        var (checkedFile, wrong) = RetainCheckedFile(sameStay, sha, allowFirstHash: true);
        // With the advertised hash, the listing's path and the hash find the
        // local copy whatever name it was saved under. Without it, the path
        // the lobby settled on is the only pointer to the file.
        string file =
            sha.Length > 0 ? Prefer(old?.MapFile ?? "", menu.MapFile) : Prefer(menu.MapFile, old?.MapFile ?? "");
        string reported = LocalMapPaths.Resolve(menu.GameReportedPath, mapsRoot) ?? "";
        if (
            reported.Length > 0
            && sameStay?.GameReportedPath is { Length: > 0 } previous
            && !reported.Equals(previous, StringComparison.OrdinalIgnoreCase)
        )
            (checkedFile, wrong) = (null, null);
        Save(
            new(
                targetId,
                Prefer(menu.LobbyName, old?.LobbyName ?? ""),
                Prefer(menu.Host, old?.Host ?? ""),
                Prefer(menu.MapName, old?.MapName ?? ""),
                file,
                sha,
                LobbyVisitStage.Joined,
                entered || old == null ? now : old.SeenUtc
            )
            {
                SessionId = old?.SessionId ?? "",
                ReplayId = old?.ReplayId ?? "",
                Recovery = view.Recovery,
                GameReportedPath = Prefer(reported, sameStay?.GameReportedPath ?? ""),
                BrowserListing = menu.JoinedListing is { } source
                    ? ObservedListing.From(source, old?.BrowserListing)
                    : sameStay?.BrowserListing,
                BeforeJoin = earlier,
                CheckedFileInUse = checkedFile,
                WrongFileInUse = wrong,
            },
            entered,
            replaces
        );
        joinedId = targetId;
        joinedKey = key;
        lastHighlight = "";
    }
}
