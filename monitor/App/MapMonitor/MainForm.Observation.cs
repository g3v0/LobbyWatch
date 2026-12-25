using System.Diagnostics;
using LobbyWatch;

internal sealed partial class MainForm
{
    int observedGamePid;

    async Task MonitorTick()
    {
        try
        {
            await Poll();
            if (closing.IsCancellationRequested)
                return;
            await RecoverRecording();
            if (closing.IsCancellationRequested)
                return;
            ScheduleScoreboardPoll();
            await ObservePostGameReview();
            if (closing.IsCancellationRequested)
                return;
            await ObserveHistoryRoster();
            if (closing.IsCancellationRequested)
                return;
            RenderTick();
            // Refresh release metadata even when Warcraft is closed.
            if (settings.MonitoringEnabled && notifications && !preview && !sourceRefreshing && catalogs.NeedsRefresh)
                _ = RefreshOfficial();
            CheckStartupMaps();
            hashScheduler.SetPaused(!AutomaticAllowed);
            if (!AutomaticAllowed)
            {
                hashCancellation?.Cancel();
                return;
            }
            FlushWatcherChanges();
            if (!hashing)
                _ = ProcessHashes();
        }
        catch (Exception error)
        {
            if (!closing.IsCancellationRequested)
            {
                diagnosticError = error.ToString();
                MonitoringError(error.Message);
            }
        }
    }

    LobbyWatch.Replays.ActiveRecordingReader? recordingReader;
    MenuObserver.RecordingTarget? recordingTarget;
    long nextRecordingCheck;
    bool checkingRecording;

    async Task RecoverRecording()
    {
        if (checkingRecording || preview)
            return;
        var target = menuObserver.CurrentRecordingTarget;
        if (target != recordingTarget)
        {
            recordingTarget = target;
            recordingReader = target == null ? null : new();
            nextRecordingCheck = 0;
        }
        if (target == null || recordingReader is not { } reader || Environment.TickCount64 < nextRecordingCheck)
            return;
        checkingRecording = true;
        try
        {
            var recording = await Task.Run(() => reader.Poll(target.Game), closing.Token);
            if (recording != null && !closing.IsCancellationRequested && settings.MonitoringEnabled)
                menuObserver.RecoverRecording(target, recording, visits.All, matchHistory?.ObservedGames);
        }
        finally
        {
            nextRecordingCheck = Environment.TickCount64 + 5000;
            checkingRecording = false;
        }
    }

    readonly System.Windows.Forms.Timer scoreboardClock = new();
    bool readingScoreboard;

    void ApplyObservationIntervals()
    {
        lobbyOverlay?.SetPollInterval(settings.Observation.ListIconPollMilliseconds);
        menuObserver.ListingHashPollMilliseconds = settings.Observation.ListingHashPollMilliseconds;
        menuObserver.HighlightPollMilliseconds = settings.Observation.HighlightPollMilliseconds;
        menuObserver.ScoreboardPollMilliseconds = settings.Observation.ScoreboardPollMilliseconds;
        scoreboardClock.Stop();
        ScheduleScoreboardPoll();
    }

    void ScheduleScoreboardPoll()
    {
        if (servicesDisposed)
            return;
        if (
            preview
            || !settings.MonitoringEnabled
            || matchHistory == null
            || readingScoreboard
            || menuObserver.NextScoreboardPollMilliseconds is not int delay
        )
        {
            scoreboardClock.Stop();
            return;
        }
        if (scoreboardClock.Enabled)
            return;
        scoreboardClock.Interval = Math.Max(1, delay);
        scoreboardClock.Start();
    }

    async Task PollScoreboard()
    {
        scoreboardClock.Stop();
        if (
            readingScoreboard
            || servicesDisposed
            || preview
            || !settings.MonitoringEnabled
            || matchHistory is not { } history
        )
            return;
        readingScoreboard = true;
        try
        {
            if (await menuObserver.CaptureFinalScoreboardAsync() is { Scoreboard: { } board } game)
                await Task.Run(() => history.RecordScoreboard(game, board.CapturedUtc, board.Rows));
        }
        catch (Exception error)
        {
            if (!closing.IsCancellationRequested)
            {
                diagnosticError = error.ToString();
                status.Text = "Scoreboard capture: " + error.Message;
            }
        }
        finally
        {
            readingScoreboard = false;
            ScheduleScoreboardPoll();
        }
    }

    void ResetWatcher() =>
        UseFolderWatcher(Directory.Exists(settings.MapsFolder) ? CreateFolderWatcher(settings.MapsFolder) : null);

    void UseFolderWatcher(FileSystemWatcher? next)
    {
        bool replacedWatcher = watcher != null;
        watcher?.Dispose();
        watcher = next;
        ShowMapsFolder();
        FolderCheck?.ChangeDefault(settings.MapsFolder);
        RenderHistoryChrome();
        watcherChanges.Clear();
        watcherOverflow = replacedWatcher;
        StartDirectoryIndex();
    }

    FileSystemWatcher CreateFolderWatcher(string folder)
    {
        var currentWatcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = true,
            NotifyFilter =
                NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        void Change(string path, bool mayContainMaps = false)
        {
            PostWatcherEvent(currentWatcher, () =>
            {
                if (closing.IsCancellationRequested)
                    return;
                directoryIndex?.Changed(path, mayContainMaps);
                InvalidatePickerFile(path);
                if (watcherChanges.Count < 1024)
                    watcherChanges.Add(path);
                else
                    watcherOverflow = true;
                // A directly named change is never dismissed using metadata.
                foreach (
                    var row in maps.Values.Where(r =>
                        SamePath(r.Path, path) || mayContainMaps && Descendant(r.Path, path)
                    )
                )
                    InvalidateMap(row, MapVerificationReason.WatcherMapChange);
                watcherDebounce.Stop();
                watcherDebounce.Start();
            });
        }
        currentWatcher.Changed += (_, e) => Change(e.FullPath);
        currentWatcher.Created += (_, e) => Change(e.FullPath, true);
        currentWatcher.Deleted += (_, e) => Change(e.FullPath, true);
        currentWatcher.Renamed += (_, e) =>
        {
            Change(e.OldFullPath, true);
            Change(e.FullPath, true);
        };
        currentWatcher.Error += (_, _) => PostWatcherEvent(currentWatcher, () =>
            {
                directoryIndex?.Changed(null);
                InvalidatePickerFile(null);
                watcherOverflow = true;
                foreach (var row in maps.Values)
                    InvalidateMap(row, MapVerificationReason.WatcherOverflow);
                status.Text = "Folder events were missed; rechecking known files";
            });
        try
        {
            currentWatcher.EnableRaisingEvents = true;
            return currentWatcher;
        }
        catch
        {
            currentWatcher.Dispose();
            throw;
        }
    }

    void PostWatcherEvent(FileSystemWatcher source, Action action)
    {
        if (closing.IsCancellationRequested || !IsHandleCreated)
            return;
        try
        {
            BeginInvoke(() =>
            {
                if (!closing.IsCancellationRequested && ReferenceEquals(watcher, source))
                    action();
            });
        }
        catch (InvalidOperationException) when (closing.IsCancellationRequested || !IsHandleCreated) { }
    }

    static bool Descendant(string file, string parent) =>
        file.Length > parent.Length
        && file[parent.Length] == Path.DirectorySeparatorChar
        && file.StartsWith(parent, StringComparison.OrdinalIgnoreCase);

    static bool SamePath(string first, string second) => MapHistoryView.SamePath(first, second);

    void InvalidateMap(MapRow row, string reason)
    {
        row.BeginVerification(reason, true);
        row.SetVerificationAvailability(AutomaticAllowed);
        fingerprints.Remove(row.Path);
        if (!row.LocalDiscovery && !MapFileObservation.TracksOpenFile(row.Observation))
        {
            hashScheduler.Forget(row.Path, reason);
            row.LoseObservation(true);
            return;
        }
        QueueHash(row.Path, reason, true);
    }

    void FlushWatcherChanges(FileFingerprint? completedFingerprint = null)
    {
        if (!AutomaticAllowed || (!watcherOverflow && watcherChanges.Count == 0))
            return;
        bool overflow = watcherOverflow;
        watcherOverflow = false;
        string[] changes = watcherChanges.ToArray();
        watcherChanges.Clear();
        DiscoverLocalMaps(CurrentActivity, changes);
        foreach (var row in maps.Values)
        {
            if (overflow)
            {
                InvalidateMap(row, MapVerificationReason.WatcherOverflow);
                continue;
            }
            if (changes.Any(path => SamePath(path, row.Path)))
                continue; // Already forced on arrival.
            if (row.Observation != MapFileObservation.HeldOpen && !row.LocalDiscovery)
                continue;
            // A path may be a junction alias. Compare a fresh handle's file ID,
            // size, write time AND change time before ignoring an unrelated event.
            try
            {
                var known =
                    completedFingerprint != null && SamePath(completedFingerprint.Path, row.Path)
                        ? completedFingerprint
                        : fingerprints.GetValueOrDefault(row.Path);
                if (known != null)
                {
                    stampReads++;
                    if (
                        Fingerprints.Matches(
                            known,
                            Fingerprints.ReadStamp(row.Path, out _, row.LocalDiscovery ? settings.MapsFolder : null)
                        )
                    )
                    {
                        unrelatedEvents++;
                        continue;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            InvalidateMap(row, MapVerificationReason.WatcherAliasOrMetadataChange);
        }
        RefreshRows();
    }

    void ChooseFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            SelectedPath = settings.MapsFolder,
            Description = "Warcraft III downloads folder",
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            SetMapsFolder(dialog.SelectedPath);
    }

    internal void SetMapsFolder(string folder)
    {
        var next = settings.DeepClone();
        next.MapsFolder = folder;
        var prepared = CreateFolderWatcher(folder);
        try
        {
            settingsStore.Save(next);
        }
        catch
        {
            prepared.Dispose();
            throw;
        }
        if (workspaces.GetValueOrDefault(WorkspaceId.LocalMaps) is LocalMapsForm library)
            library.ChangeDefaultFolder(settings.MapsFolder, folder);
        settings.MapsFolder = folder;
        UseFolderWatcher(prepared);
    }

    // The drawing half of each tick. Kept as one method so the live timer and
    // the stability fixtures cannot drift apart.
    void RenderTick()
    {
        SyncMatchMapFacts();
        RenderMenuState();
        RefreshStatusDisplays();
    }

    void RenderMenuState()
    {
        var snapshot = menuObserver.Snapshot;
        connectFromMenus.Enabled =
            settings.Observation.RequireMenuConfirmation
            && settings.Observation.MenuTransport == MenuTransportKind.DirectSocket
            && settings.MonitoringEnabled
            && settings.MenuDetectionEnabled
            && !switchingProviders
            && menuObserver.CanConfirmMenus;
        SizeFooter();
        string unknownDetail =
            settings.Observation.RequireMenuConfirmation
            && settings.Observation.MenuTransport != MenuTransportKind.Disabled
                ? snapshot.Detail.Replace("ordinary polling", "automatic checks paused", StringComparison.Ordinal)
                : snapshot.Detail;
        string feed;
        if (!settings.MonitoringEnabled)
            feed = "Monitoring paused";
        else if (!settings.MenuDetectionEnabled)
            feed = "Automatic game-state detection off · ordinary polling";
        else if (snapshot.Phase == MenuPhase.Unknown)
            feed = unknownDetail;
        else
            feed = snapshot.Label + (AutomaticAllowed ? " · Watching maps" : " · Automatic checks paused");
        if (feedFact.AccessibleDescription != feed)
            feedFact.ShowValue(feed);
    }

    void ShowGameStatus() =>
        OpenWorkspace(WorkspaceId.Status, () =>
            new MenuMessagesForm(
                menuObserver,
                settings.MenuDetectionEnabled,
                value =>
                {
                    settings.MenuDetectionEnabled = value;
                    if (!value)
                        menuObserver.Stop();
                    SaveSettings();
                    RenderMenuState();
                },
                shutdown,
                (owner, blocks) => ShowEvidenceDialog("Last Warcraft exit", blocks, owner: owner)
            )
        );

    void ShowListings() =>
        OpenWorkspace(WorkspaceId.Listings, () =>
            new ListingsForm(
                menuObserver,
                reputation.Value.LookupSha1,
                result => catalog.RecordFingerprint(result.Fingerprint),
                Path.Combine(state, "verification-evidence"),
                settings.Observation.ListingIdentityEnabled,
                settings.Presentation,
                (map, sha, name) => listingFiles.Get(this, map, sha, null, name),
                (map, sha, name) => StateFor(map, sha, name).Flags,
                advertisedVerdicts,
                LobbyMark,
                HostingFor
            )
        );

    void ShowPlayers() => OpenPlayers();

    PlayersForm OpenPlayers()
    {
        var page = (PlayersForm)OpenWorkspace(WorkspaceId.Players, () =>
        {
            playerNotes ??= new(Path.Combine(state, "players.json"));
            var archive = ReviewRatingHistory();
            try
            {
                EnsureMatchHistory();
            }
            catch (Exception error)
            {
                status.Text = "Match history unavailable: " + error.Message;
            }
            var players = new PlayersForm(
                () => menuObserver.Players,
                playerNotes,
                archive,
                matchHistory,
                replayHistory,
                settings.Presentation.AdvancedMode,
                settings.Presentation.LocalSkill,
                settings.Presentation.PlayerColumnWidths,
                (key, width) =>
                {
                    settings.Presentation.PlayerColumnWidths[key] = width;
                    try
                    {
                        SaveSettings();
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        status.Text = "Could not save player column widths. " + error.Message;
                    }
                },
                hostHistory
            );
            players.OpenHistory = ShowPlayerHistory;
            return players;
        });
        if (page.TopLevel && page.WindowState == FormWindowState.Minimized)
            page.WindowState = FormWindowState.Normal;
        page.RefreshRoster();
        return page;
    }

    async Task Poll()
    {
        if (preview || polling || switchingProviders || !settings.MonitoringEnabled || closing.IsCancellationRequested)
            return;
        polling = true;
        try
        {
            var names =
                settings.GameExecutable.Length > 0
                    ? new[] { Path.GetFileNameWithoutExtension(settings.GameExecutable) }
                    : new[] { "Warcraft III", "war3" };
            var games = names
                .SelectMany(name => Process.GetProcessesByName(name).Select(game => (game, name)))
                .ToArray();
            try
            {
                bool stillWaiting = !gameRunning && games.Length == 0;
                if (gameRunning != (games.Length > 0))
                    shutdown.GamePresence(games.Length > 0);
                gameRunning = games.Length > 0;
                observedGamePid = games.Length == 1 ? games[0].game.Id : 0;
                if (settings.MenuDetectionEnabled && games.Length == 1)
                {
                    try
                    {
                        menuObserver.Observe(
                            games[0].game.Id,
                            games[0].game.StartTime.ToUniversalTime().Ticks,
                            settings.GameExecutable,
                            games[0].name
                        );
                    }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        menuObserver.Stop("Cannot identify game for menu detection; ordinary polling");
                    }
                }
                else if (games.Length == 0)
                    menuObserver.ProcessExited();
                else
                    menuObserver.Stop(
                        games.Length > 1
                            ? "Multiple game clients; ordinary polling"
                            : "Automatic game-state detection off"
                    );
                var activity = CurrentActivity;
                // RenderTick still updates the lobby, status and discovery context.
                // Do not group and sort file history again on each unchanged idle tick.
                if (
                    stillWaiting
                    && monitoringError == null
                    && !LocalFiles
                    && !hashing
                    && activity.HistoryIsIdle(maps.Values)
                )
                {
                    RefreshVisibleLibrary();
                    return;
                }
                ReconcileActivity(activity);
                if (!AutomaticAllowed)
                {
                    hashCancellation?.Cancel();
                    foreach (
                        var row in maps.Values.Where(r =>
                            r.Observation is MapFileObservation.HeldOpen or MapFileObservation.Uncertain
                        )
                    )
                        row.PauseObservation();
                    monitoringError = null;
                    RefreshRows();
                    return;
                }
                DiscoverLocalMaps(activity, []);
                if (activity.Kind == MapActivityKind.CreateGame)
                {
                    monitoringError = null;
                    RefreshRows();
                    return;
                }
                var handles = new List<OpenMap>();
                bool complete = true;
                foreach (var (game, name) in games)
                {
                    using (game)
                    {
                        long started = 0;
                        try
                        {
                            started = game.StartTime.ToUniversalTime().Ticks;
                        }
                        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 5)
                        { /* The optional elevated helper can identify the process. */
                        }
                        handleSnapshots++;
                        long probeStarted = Stopwatch.GetTimestamp();
                        var snapshot = await probe.Capture(
                            new(game.Id, started, settings.MapsFolder, settings.GameExecutable, name)
                        );
                        if (activity.Kind == MapActivityKind.Lobby)
                            menuObserver.Timings?.Record(OverlayEvent.FileProbe, probeStarted, snapshot.Maps.Count);
                        if (closing.IsCancellationRequested || !AutomaticAllowed || CurrentActivity.Key != activity.Key)
                        {
                            RefreshRows();
                            return;
                        }
                        if (!snapshot.Complete)
                        {
                            complete = false;
                            MonitoringError(snapshot.Error ?? "Incomplete observation");
                            elevate.SetVisible(snapshot.ErrorCode == 5 && !probe.Elevated);
                        }
                        handles.AddRange(snapshot.Maps);
                    }
                }
                var observed = ApplyHandleSnapshot(activity, handles, complete && games.Length == 1);
                foreach (
                    var row in maps.Values.Where(r =>
                        MapFileObservation.TracksOpenFile(r.Observation) && !observed.Contains(r.Path)
                    )
                )
                {
                    if (row.LocalDiscovery && CanVerify(row, activity))
                    {
                        row.Observation = MapFileObservation.LocalFile;
                        continue;
                    }
                    row.LoseObservation(complete);
                    if (complete)
                        hashScheduler.Forget(row.Path, "observation_released");
                }
                if (complete)
                {
                    elevate.SetVisible(false);
                    monitoringError = null;
                }
                RefreshRows();
            }
            finally
            {
                foreach (var item in games)
                    item.game.Dispose();
            }
        }
        catch (Exception e)
        {
            if (!closing.IsCancellationRequested)
            {
                lobbyHandles = null;
                MonitoringError(e.Message);
                foreach (var row in maps.Values.Where(r => r.Observation == MapFileObservation.HeldOpen))
                    row.LoseObservation(complete: false);
                RefreshRows();
            }
        }
        finally
        {
            polling = false;
        }
    }

    // The complete handle sample retains path and file ID even if a later hash
    // changes the row's display text. It belongs to this activity only.
    (string Key, OpenMap[] Maps)? lobbyHandles;

    HashSet<string> ApplyHandleSnapshot(MapActivity activity, IReadOnlyList<OpenMap> handles, bool complete)
    {
        string root = settings.MapsFolder;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var local = handles.Where(h => LocalMapPaths.IsCandidate(h.Path, root)).ToArray();
        lobbyHandles = activity.Kind == MapActivityKind.Lobby && complete ? (activity.Key, local) : null;
        if (lobbyHandles != null && activity.AdvertisedSha1.Length == 40)
            DiscoverLocalMaps(activity, [], local.Select(h => h.Path));
        foreach (var map in handles)
        {
            if (
                !activity.Accepts(map.Path, root)
                && !(lobbyHandles != null && discovery.Get(map.Path, activity, root) != null)
            )
                continue;
            seen.Add(map.Path);
            ObserveGameMap(map, activity);
        }
        return seen;
    }

    void ObserveGameMap(OpenMap map, MapActivity activity)
    {
        if (!maps.TryGetValue(map.Path, out var row))
            maps[map.Path] = row = new() { Path = map.Path };
        row.ActivityKey = activity.Key;
        var recheck = row.Observe(map.Identity, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        if (recheck != null)
            QueueHash(map.Path, recheck.Reason, recheck.ForceHash);
        if (row.Hash.Length == 64)
            NotifyMap(row);
    }
}
