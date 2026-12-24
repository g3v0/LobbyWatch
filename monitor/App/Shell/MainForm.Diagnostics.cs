using LobbyWatch;

internal sealed partial class MainForm
{
    public void DiagnosticListingReads(bool enabled) =>
        menuObserver.IdentityEnabled = enabled && settings.Observation.ListingIdentityEnabled;

    public bool DiagnosticConnected => menuObserver.Connected;
    internal (int Hash, int Highlight, int Scoreboard, bool ScoreboardTimerRunning) DiagnosticPollIntervals =>
        (
            menuObserver.ListingHashPollMilliseconds,
            menuObserver.HighlightPollMilliseconds,
            menuObserver.ScoreboardPollMilliseconds,
            scoreboardClock.Enabled
        );
    public MenuSnapshot DiagnosticMenu => menuObserver.Snapshot;
    public IReadOnlyList<MenuMessage> DiagnosticMessages => menuObserver.Messages;
    public (
        long HashStarts,
        long HashReuses,
        long GridRebinds,
        long GridUpdates,
        bool Hashing,
        int Pending
    ) DiagnosticWork =>
        (hashStarts, hashReuses, gridRebinds, gridRowUpdates, hashing, hashScheduler.Snapshot.PendingPaths);

    public void DiagnosticWatchFolder(string folder)
    {
        settings.MapsFolder = folder;
        ResetWatcher();
    }

    internal string? DiagnosticWatchedFolder => watcher is { EnableRaisingEvents: true } ? watcher.Path : null;

    public void DiagnosticClearRows()
    {
        maps.Clear();
        fingerprints.Clear();
        hashScheduler.Clear("diagnostic_reset");
        RefreshRows();
    }

    public void DiagnosticObserveFile(string path)
    {
        var stamp = Fingerprints.ReadStamp(path);
        if (!maps.TryGetValue(path, out var row))
            maps[path] = row = new() { Path = path };
        row.BeginVerification("diagnostic_observation");
        row.Identity = stamp.Identity;
        row.Observation = MapFileObservation.HeldOpen;
        row.ActivityKey = CurrentActivity.Key;
        row.Seen = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        QueueHash(path, "diagnostic_observation");
        RefreshRows();
        SelectPath(path);
    }

    // Everything the one-second tick draws, without the observation that
    // precedes it. Fixtures use this to prove an idle tick changes nothing.
    public void DiagnosticIdleTick()
    {
        RefreshRows();
        RenderTick();
        foreach (var page in workspaces.Values)
            if (page.Visible)
                page.RefreshTick();
    }

    internal LobbyCard DiagnosticLobbyCard(LobbyVisit visit) => lobbyCards[visit.Id];

    internal IReadOnlyDictionary<string, LobbyCard> DiagnosticLobbyCards => lobbyCards;

    internal void DiagnosticSeedVisits(IEnumerable<LobbyVisit> items)
    {
        foreach (var visit in items)
            SaveVisit(visit);
        RenderLobbyGrid();
    }

    internal void DiagnosticQueueLobbyObservation(MenuActivityView observed, MenuActivityView current)
    {
        if (!preview || notifications)
            throw new InvalidOperationException("Requires an isolated fixture.");
        previewMenuView = current;
        diagnosticActivity = null;
        QueueLobbyObservation(observed, DateTimeOffset.UtcNow);
    }

    // A lobby arriving from the game, through the same path the observer uses.
    public void DiagnosticLobbyArrives(LobbyVisit visit)
    {
        SaveVisit(visit);
        RenderLobbyGrid();
        if (!LocalFiles)
            ShowLobbySelection();
    }

    // The history opens on recent lobbies. Fixtures that exercise local-file
    // rows must say so, or they act on a list that is not being shown.
    public void DiagnosticShowLocalFiles() => historyScope.SelectedIndex = (int)HistoryView.LocalFiles;

    // A map file the folder index has just hashed, as during a download.
    public void DiagnosticIndexFile(FileFingerprint file)
    {
        if (!preview)
            throw new InvalidOperationException("Index fixtures require an isolated preview");
        catalog.RecordFingerprint(file);
    }

    public string DiagnosticCurrentEvidence => currentEvidenceText;

    // The selection as plain text: what the Raw text tab shows in Advanced mode.
    public string DiagnosticRawEvidence => details.Text;
    public string? DiagnosticSelectedPath => Selected?.Path;

    public string? DiagnosticHash(string path) => maps.GetValueOrDefault(path)?.Hash;

    public void DiagnosticRefreshRows() => RefreshRows();

    public object DiagnosticSnapshot() =>
        new
        {
            status = monitoringLine.Text,
            operation = operation.Text,
            error = diagnosticError,
            scanning,
            hashing,
            handle_snapshots = handleSnapshots,
            hash_starts = hashStarts,
            hash_reuses = hashReuses,
            hash_schedule = hashScheduler.Snapshot,
            stamp_reads = stampReads,
            unrelated_events_ignored = unrelatedEvents,
            grid_rebinds = gridRebinds,
            grid_row_updates = gridRowUpdates,
            managed_allocated_bytes = GC.GetTotalAllocatedBytes(false),
            managed_heap_bytes = GC.GetTotalMemory(false),
            automatic_allowed = AutomaticAllowed,
            activity_context = CurrentActivity,
            menu_transport = menuObserver.TransportKind.ToString(),
            observation_settings = settings.Observation,
            menu = menuObserver.Snapshot,
            menu_connected = menuObserver.Connected,
            discovery_bytes = menuObserver.DiscoveryBytes,
            discovery_attempted_bytes = menuObserver.DiscoveryAttemptedBytes,
            listing_bytes = menuObserver.IdentityBytes,
            listing_attempted_bytes = menuObserver.IdentityAttemptedBytes,
            listing_detail = menuObserver.IdentityDetail,
            menu_counts = menuObserver.Counts,
            apartment = Thread.CurrentThread.GetApartmentState().ToString(),
            rows = maps.Values.ToArray(),
            elevated_helper = probe.Elevated,
        };
}
