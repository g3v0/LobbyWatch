using LobbyWatch;
using Wc3.SimpleApi;

internal sealed partial class MainForm
{
    MatchHistoryStore? matchHistory;
    ReplayHistoryService? replayHistory;
    readonly System.Windows.Forms.Timer replayClock = new() { Interval = 60000 };
    long seenRosterRevision = -1;
    bool savingSightings;

    void EnsureMatchHistory()
    {
        matchHistory ??= new(Path.Combine(state, "match-history.json"));
        replayHistory ??= new(matchHistory);
    }

    (long History, long Catalog, OfficialSnapshot? Sources)? mapFactsKey;
    bool syncingMapFacts;

    /// <summary>
    /// Tells the match history what the map catalog knows about each map file
    /// its games were played on: a publisher release, a trusted entry, a known
    /// cheat. Runs on the tick, and does nothing unless the history, the
    /// catalog or the publisher list changed since the last time.
    /// </summary>
    void SyncMatchMapFacts()
    {
        if (matchHistory == null || syncingMapFacts || closing.IsCancellationRequested)
            return;
        var key = (History: matchHistory.Revision, Catalog: catalog.Revision, Sources: official.Snapshot);
        if (mapFactsKey != key)
            _ = UpdateMapFacts(matchHistory, key.History, key.Catalog, key.Sources);
    }

    async Task UpdateMapFacts(MatchHistoryStore history, long revision, long catalogRevision, OfficialSnapshot sources)
    {
        syncingMapFacts = true;
        try
        {
            var token = closing.Token;
            var lookup = reputation.Value;
            long? published = await Task.Run<long?>(
                () =>
                {
                    var facts = new Dictionary<string, MapFacts>(StringComparer.Ordinal);
                    foreach (string sha1 in history.MapHashes)
                    {
                        token.ThrowIfCancellationRequested();
                        if (MapFactsFor(lookup.LookupSha1(sha1, checkPresence: false)) is { } known)
                            facts[sha1] = known;
                    }
                    if (catalog.Revision != catalogRevision || !ReferenceEquals(official.Snapshot, sources))
                        return null;
                    return history.TrySetMapFacts(revision, facts, out long result) ? result : null;
                },
                token
            );
            if (
                !token.IsCancellationRequested
                && published.HasValue
                && catalog.Revision == catalogRevision
                && ReferenceEquals(official.Snapshot, sources)
            )
                mapFactsKey = (published.Value, catalogRevision, sources);
        }
        catch (Exception error)
        {
            if (!closing.IsCancellationRequested)
                status.Text = "Match map checks: " + error.Message;
        }
        finally
        {
            syncingMapFacts = false;
        }
    }

    // An advertised SHA-1 can belong to more than one local file. Any known
    // cheat among them decides it; "trusted" needs every one of them trusted.
    internal static MapFacts? MapFactsFor(AdvertisedMapReputation known)
    {
        if (known.Matches.FirstOrDefault(m => m.Kind == MapReputationKind.KnownCheat) is { } cheat)
            return new(MapKnowledge.Cheat, cheat.Label);
        bool trusted =
            known.Matches.Count > 0
            && known.Matches.All(m =>
                m.Kind
                    is MapReputationKind.OfficialRelease
                        or MapReputationKind.TrustedRelease
                        or MapReputationKind.PersonalTrust
            );
        return trusted ? new(MapKnowledge.Trusted, known.Matches[0].Label) : null;
    }

    void InitializeMatchHistory()
    {
        if (preview)
            return;
        try
        {
            EnsureMatchHistory();
        }
        catch (Exception error)
        {
            status.Text = "Match history unavailable: " + error.Message;
        }
        replayClock.Tick += async (_, _) => await ImportSavedReplays();
        Shown += async (_, _) => await ImportSavedReplays();
        replayClock.Start();
    }

    async Task ImportSavedReplays()
    {
        if (
            preview
            || closing.IsCancellationRequested
            || replayHistory == null
            || matchHistory == null
            || replayHistory.Busy
        )
            return;
        var options = matchHistory.Preferences;
        if (
            !options.AutoImport
            || options.Folder.Length == 0
            || menuObserver.Snapshot.Phase is MenuPhase.Playing or MenuPhase.Loading
        )
            return;
        try
        {
            await replayHistory.PollNewAsync(closing.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!closing.IsCancellationRequested)
                status.Text = "Replay history: " + error.Message;
        }
    }

    async Task ObserveHistoryRoster()
    {
        if (preview || savingSightings || matchHistory == null || closing.IsCancellationRequested)
            return;
        var roster = menuObserver.Players;
        if (roster.Revision == seenRosterRevision || roster.Frozen || roster.ObservedUtc == null)
            return;
        savingSightings = true;
        try
        {
            await Task.Run(() => matchHistory.Observe(roster), closing.Token);
            seenRosterRevision = roster.Revision;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!closing.IsCancellationRequested)
                status.Text = "Player history: " + error.Message;
        }
        finally
        {
            savingSightings = false;
        }
    }

    void ShowMatchHistory() => ShowPlayerHistory(null);

    void ShowPlayerHistory(BattleTag? selected)
    {
        EnsureMatchHistory();
        var page = (MatchHistoryForm)OpenWorkspace(WorkspaceId.History, () =>
            new MatchHistoryForm(
                matchHistory!,
                replayHistory!,
                advanced: settings.Presentation.AdvancedMode,
                openReview: game => OpenPostGameReview(game),
                reviewObserved: game => OpenPostGameReview(observedGame: game),
                localSkill: settings.Presentation.LocalSkill,
                findLocalMap: sha1 => OpenLocalMapsPage().FindBySha1(sha1),
                reviewRatings: ReviewRatings,
                savedColumns: settings.Presentation.MatchColumns,
                saveColumns: columns =>
                {
                    settings.Presentation.MatchColumns = columns;
                    SaveSettings();
                }
            )
        );
        if (selected != null)
            page.SelectPlayer(selected);
        page.RefreshView();
    }
}
