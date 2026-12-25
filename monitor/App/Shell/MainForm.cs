using System.ComponentModel;
using System.Text.Json;
using LobbyWatch;

// The window is built in code. Open its partial files in the Visual Studio code editor.
[DesignerCategory("Code")]
internal sealed partial class MainForm : PinnableForm
{
    readonly bool preview;
    readonly bool notifications;
    readonly Func<DateTime> localToday;
    readonly string state;
    readonly string package = AppContext.BaseDirectory;
    readonly Catalog catalog;
    readonly HostHistory hostHistory;
    readonly SettingsStore settingsStore;
    PlayerNotesStore? playerNotes;
    PlayerRatingHistoryStore? playerRatings;
    readonly ScanService scanner;
    readonly OfficialSources official;
    readonly MapCatalogs catalogs;
    readonly Lazy<MapReputationLookup> reputation;
    readonly IOpenMapSource probe;
    readonly MenuObserver menuObserver;
    readonly ShutdownLog shutdown;

    IMenuTransport CurrentTransport() => MenuTransports.Create(settings.Observation.MenuTransport, shutdown.Socket);

    CancellationTokenSource? hashCancellation;
    string? hashingPath;
    readonly MapActivityTracker activityTracker = new();
    MapActivity? diagnosticActivity;
    MapActivity CurrentActivity =>
        diagnosticActivity
        ?? activityTracker.Update(menuObserver.GetActivityView(true), settings, DateTimeOffset.UtcNow);
    bool AutomaticAllowed =>
        !switchingProviders
        && settings.MonitoringEnabled
        && (settings.Observation.OpenMapDetectionEnabled || CurrentActivity.Kind == MapActivityKind.CreateGame)
        && (
            diagnosticActivity?.CanObserve
            ?? (
                !settings.MenuDetectionEnabled
                || (
                    settings.Observation.MenuTransport != MenuTransportKind.Disabled
                        ? menuObserver.AutomaticChecksAllowed
                        : !menuObserver.Snapshot.SuspendAutomatic
                )
            )
        )
        && CurrentActivity.CanObserve;
    Settings settings;
    readonly Dictionary<string, MapRow> maps = new(StringComparer.OrdinalIgnoreCase);
    readonly MapHashScheduler hashScheduler = new();
    readonly Dictionary<string, FileFingerprint> fingerprints = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> watcherChanges = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Windows.Forms.Timer watcherDebounce = new() { Interval = 350 };
    bool watcherOverflow;
    BindingList<MapHistoryEntry> displayedRows = new();
    IReadOnlyList<MapHistoryEntry> historyEntries = [];
    MapPresentation[] displayed = [];
    bool rebinding;
    (MapPresentation Row, IdentityRevision Revision)? shownDetails;

    sealed record MapPresentation(
        string Key,
        string Path,
        string Name,
        string LocationLabel,
        string Observation,
        string Status,
        string Hash,
        string Identity,
        string Seen,
        VerifiedMapResult? LastVerified,
        string Error,
        string Locations
    )
    {
        public static MapPresentation Of(MapHistoryEntry entry)
        {
            var row = entry.Primary;
            return new(
                entry.Key,
                row.Path,
                entry.Name,
                entry.LocationLabel,
                row.Observation,
                row.Status,
                row.Hash,
                row.Identity,
                entry.Seen,
                row.LastVerified,
                row.VerificationError,
                entry.LocationDetails()
            );
        }
    }

    readonly DataGridView grid = new WardGrid();
    readonly TextBox details = new();
    readonly WardText monitoringLine = new() { Name = "MonitoringState", Dock = DockStyle.Fill };
    readonly Label status =
            new()
            {
                AutoSize = true,
                Visible = false,
                ForeColor = AppTheme.Muted,
            },
        operation =
            new()
            {
                Name = "ScanProgressText",
                Text = "Ready",
                AutoSize = false,
                Width = 720,
                Height = 26,
            };
    readonly WardProgressBar activity = new()
    {
        Width = 180,
        Height = 14,
        Style = ProgressBarStyle.Marquee,
        Visible = false,
    };
    readonly Button cancelScan = new WardButton()
    {
        Name = "CancelScan",
        Text = "Cancel",
        Width = 80,
        Height = 27,
        Enabled = false,
    };
    readonly System.Windows.Forms.Timer heartbeat = new() { Interval = 1000 };
    CancellationTokenSource? scanCancellation;
    DateTime operationStarted;
    string operationStage = "";
    readonly Button pause = new WardButton(),
        elevate = new WardButton();
    readonly Button connectFromMenus = new WardButton()
    {
        Text = "I’m in Custom Games",
        Width = 190,
        Height = 32,
        Enabled = false,
    };
    readonly System.Windows.Forms.Timer clock = new() { Interval = 1000 };
    readonly NotifyIcon tray = new();
    readonly CancellationTokenSource closing = new();
    FileSystemWatcher? watcher;
    bool polling,
        hashing,
        scanning,
        folderScanning;
    long handleSnapshots,
        hashStarts,
        hashReuses,
        gridRebinds,
        gridRowUpdates,
        stampReads,
        unrelatedEvents;
    string? notificationPath;
    string? diagnosticError;
    bool servicesDisposed;

    public MainForm(
        bool preview = false,
        string? stateOverride = null,
        bool notifications = true,
        Func<DateTime>? localToday = null
    )
    {
        this.preview = preview;
        this.notifications = notifications;
        this.localToday = localToday ?? (() => DateTime.Today);
        state = stateOverride ?? (preview ? ProfilePaths.State + "-preview" : ProfilePaths.State);
        Directory.CreateDirectory(state);
        settingsStore = new(Path.Combine(state, "settings.json"));
        var loadedSettings = settingsStore.Load();
        settings = loadedSettings.Value;
        SetPinned(settings.Presentation.MainAlwaysOnTop);
        AppTheme.ApplyPlayerStyle(settings.Presentation.BattleTagStyle);
        string? settingsError = loadedSettings.Error;
        shutdown = new(state, enabled: !preview && notifications);
        menuObserver = new(CurrentTransport()) { Timings = !preview && notifications ? new(state) : null };
        ApplyObservationIntervals();
        menuObserver.ConfigureNativeDiscovery(settings.Observation.RequireMenuConfirmation);
        menuObserver.FollowSelectionEnabled = settings.Observation.FollowHighlightedLobby;
        menuObserver.IdentityEnabled = settings.Observation.ListingIdentityEnabled;
        catalog = new(Path.Combine(state, "catalog.sqlite"));
        hostHistory = new(catalog);
        scanner = new(package, state);
        official = new(state);
        reputation = new(() =>
            new(catalog, ScanService.EngineVersion, scanner.RulesVersion, official, null, () => settings.MapsFolder)
        );
        probe = new ProbeClient(Path.Combine(package, "LobbyWatch.HandleProbe.exe"));
        catalogs = new(state, catalog, official);
        visits = new(preview ? null : catalog.UpdateLobbies)
        {
            OnlyLatestSelected = settings.Presentation.OnlyLatestSelected,
        };
        visits.Load(catalog.RecentLobbies());
        BuildLayout();
        tray.Icon = AppTheme.SmallIcon;
        tray.Visible = !preview && notifications;
        var menu = new ContextMenuStrip { ShowItemToolTips = false, AccessibleName = "LobbyWatch" };
        menu.Items.Add("Open", null, (_, _) => Restore());
        menu.Items.Add("Settings…", null, (_, _) =>
        {
            try
            {
                ShowSettings();
            }
            catch (Exception error)
            {
                ShowError(error);
            }
        });
        menu.Items.Add("Exit", null, (_, _) => RequestExit());
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Restore();
        tray.BalloonTipClicked += (_, _) =>
        {
            Restore();
            if (notificationPath != null)
                SelectLocalFile(notificationPath);
        };
        menu.Items.Insert(1, new ToolStripMenuItem("Review last match", null, (_, _) => OpenPostGameReview()));
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized && settings.Presentation.MinimizeToTray && tray.Visible)
                Hide();
        };
        menuObserver.PostGameChanged += QueuePostGameUpdate;
        menuObserver.LobbyObserved += QueueLobbyObservation;
        menuObserver.ListingsObserved += hostHistory.Collect;
        clock.Tick += async (_, _) => await MonitorTick();
        scoreboardClock.Tick += async (_, _) => await PollScoreboard();
        watcherDebounce.Tick += (_, _) =>
        {
            watcherDebounce.Stop();
            if (AutomaticAllowed)
                FlushWatcherChanges();
        };
        int skippedHistory = 0;
        if (!preview)
        {
            foreach (string saved in catalog.History())
            {
                var row = MapRow.RestoreHistory(saved);
                if (row == null)
                {
                    skippedHistory++;
                    continue;
                }
                maps[row.Path] = row;
            }
            ConfigureStatusDisplays();
            RefreshRows();
            ResetWatcher();
            clock.Start();
        }
        else
        {
            maps["preview"] = new()
            {
                Path = @"C:\Maps\Example map.w3x",
                Observation = MapFileObservation.HeldOpen,
                Status = "Unknown map",
                Seen = "Now",
            };
            RefreshRows();
            RenderMonitoringLine(menuObserver.Snapshot);
        }
        InitializeMatchHistory();
        RenderMenuState();
        if (settingsError != null)
            status.Text = settingsError;
        else if (skippedHistory > 0)
            status.Text = $"Skipped {skippedHistory} unreadable history records; original data preserved.";
        FormClosed += (_, _) => DisposeServices();
    }

    WardButton Button(string caption, Action action)
    {
        var button = CreateButton(caption);
        button.Click += (_, _) =>
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                ShowError(error);
            }
        };
        return button;
    }

    WardButton Button(string caption, Func<Task> action)
    {
        var button = CreateButton(caption);
        button.Click += async (_, _) =>
        {
            try
            {
                await action();
            }
            catch (Exception error)
            {
                ShowError(error);
            }
        };
        return button;
    }

    WardButton CreateButton(string caption)
    {
        var button = new WardButton
        {
            Text = caption,
            AutoSize = true,
            Height = 36,
        };
        AppTheme.Button(button);
        return button;
    }

    string MonitoringAction => settings.MonitoringEnabled ? "Pause monitoring" : "Resume monitoring";

    void ToggleMonitoring()
    {
        settings.MonitoringEnabled = !settings.MonitoringEnabled;
        StartDirectoryIndex();
        hashScheduler.SetPaused(!AutomaticAllowed);
        pause.Text = MonitoringAction;
        if (!settings.MonitoringEnabled)
        {
            hashCancellation?.Cancel();
            probe.Dispose();
            PauseObservations();
        }
        SaveSettings();
        RefreshRows();
        RenderMenuState();
    }

    async Task SaveMonitoringPause(MatchHistoryStore history, PostGameSession current, DateTimeOffset paused)
    {
        try
        {
            await Task.Run(() => history.RecordMonitoringPause(current, paused));
        }
        catch (Exception error)
        {
            if (!closing.IsCancellationRequested)
                status.Text = "Could not record monitoring pause. " + error.Message;
        }
    }

    // Both the dashboard and Settings must clear the same stale status on pause.
    void PauseObservations()
    {
        if (
            !preview
            && !settings.MonitoringEnabled
            && menuObserver.Snapshot.Phase == MenuPhase.Playing
            && menuObserver.ActiveGame is { } current
            && matchHistory is { } history
        )
        {
            _ = SaveMonitoringPause(history, current, DateTimeOffset.UtcNow);
        }
        menuObserver.Stop("No game connection");
        observedGamePid = 0;
        monitoringError = null;
        scoreboardClock.Stop();
        foreach (var row in maps.Values.Where(r => MapFileObservation.CanSuspendOpenFileChecks(r.Observation)))
            row.PauseObservation(MapFileObservation.MonitoringPaused);
    }

    MapHistoryEntry? SelectedHistory => grid.CurrentRow?.DataBoundItem as MapHistoryEntry;
    bool showingCreateGame;
    MapHistoryEntry? createGameFile;
    MapRow? Selected
    {
        get
        {
            if (showingCreateGame)
                return null;
            if (LocalFiles)
                return SelectedHistory?.Primary;
            if (selectedFiles.Match is not { } fp)
                return null;
            return new MapRow
            {
                Path = fp.Path,
                Hash = fp.Sha256,
                Identity = fp.Identity,
                Observation = MapFileObservation.LocalFile,
            };
        }
    }

    static OpenFileDialog MapDialog() =>
        new() { Filter = "Warcraft III maps|*.w3x;*.w3m|All files|*.*", CheckFileExists = true };

    void ActivateWindow(Form window)
    {
        if (!preview && notifications)
            window.Activate();
#if !LOBBYWATCH_DISTRIBUTION
        else if (window.IsHandleCreated && window.Visible)
            Program.SetFixtureActiveWindow(window.Handle);
#endif
    }

    void Restore()
    {
        Show();
        WindowState = FormWindowState.Normal;
        ActivateWindow(this);
    }

    void SaveSettings() => settingsStore.Save(settings);

    void DisposeServices()
    {
        if (servicesDisposed)
            return;
        servicesDisposed = true;
        menuObserver.LobbyObserved -= QueueLobbyObservation;
        menuObserver.ListingsObserved -= hostHistory.Collect;
        if (!preview && settings.MonitoringEnabled)
        {
            SaveHostHistory();
            try
            {
                visits.SaveBeforeClose(menuObserver.GetActivityView(), DateTimeOffset.UtcNow);
            }
            catch (IOException)
            { /* The last committed observation remains available. */
            }
        }
        StopDirectoryIndex();
        DisposeWorkspaces();
        clock.Stop();
        scoreboardClock.Dispose();
        heartbeat.Stop();
        watcherDebounce.Stop();
        closing.Cancel();
        hashCancellation?.Cancel();
        replayClock.Stop();
        replayClock.Dispose();
        menuObserver?.Dispose();
        scanCancellation?.Cancel();
        watcher?.Dispose();
        probe?.Dispose();
        postGameWindow?.Dispose();
        CloseStatusDisplays();
        _ = menuObserver?.Timings?.Complete();
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        official?.Dispose();
        catalog?.Dispose();
        clock.Dispose();
        heartbeat.Dispose();
        watcherDebounce.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        // A hidden/preview form can be disposed without ever raising FormClosed.
        if (disposing)
            DisposeServices();
        base.Dispose(disposing);
    }

    void ShowError(Exception error)
    {
        if (!IsDisposed)
        {
            diagnosticError = error.ToString();
            status.Text = error.Message;
            if (notifications)
                MessageBox.Show(this, error.Message, "LobbyWatch", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    void RefreshRows()
    {
        ReconcileActivity(CurrentActivity);
        bool verificationAllowed = AutomaticAllowed;
        foreach (var row in maps.Values)
            row.SetVerificationAvailability(verificationAllowed);
        string? selected = SelectedHistory?.Primary.Path;
        var all = historyEntries = MapHistoryView.Build(
            maps.Values,
            historyEntries,
            settings.Presentation.ShowMapLocationCount
        );
        var rows = all.Where(entry => entry.Matches(search.Text)).ToList();
        // Only recorded here. RenderHistoryChrome is the one place that writes
        // the count and the empty-state message, for whichever list is showing.
        localFiles = (rows.Count, all.Count, all.Count == 0 && maps.Values.Any(row => row.VerificationPending));
        var next = rows.Select(MapPresentation.Of).ToArray();
        if (!displayed.Select(row => row.Key).SequenceEqual(next.Select(row => row.Key)) || grid.DataSource == null)
        {
            int first = grid.FirstDisplayedScrollingRowIndex;
            rebinding = true;
            try
            {
                displayedRows = new(rows);
                grid.DataSource = displayedRows;
                gridRebinds++;
                if (selected != null)
                    SelectPath(selected);
                if (first >= 0 && grid.Rows.Count > first)
                    grid.FirstDisplayedScrollingRowIndex = first;
            }
            finally
            {
                rebinding = false;
            }
        }
        else
        {
            for (int i = 0; i < next.Length; i++)
                if (next[i] != displayed[i])
                {
                    displayedRows[i] = rows[i];
                    gridRowUpdates++;
                }
        }
        displayed = next;
        RefreshStatusDisplays(refreshLocalSelection: true);
        RefreshVisibleLibrary();
    }

    void RefreshVisibleLibrary()
    {
        if (workspaces.GetValueOrDefault(WorkspaceId.LocalMaps) is LocalMapsForm { Visible: true } library)
            _ = library.RefreshSavedEvidence();
    }

    void ReconcileActivity(MapActivity activity)
    {
        discovery.Sync(activity, settings.MapsFolder);
        foreach (var row in maps.Values)
        {
            if (
                activity.CanObserve
                && row.LocalDiscovery
                && row.ActivityKey == activity.Key
                && discovery.Get(row.Path, activity, settings.MapsFolder) != null
            )
                continue;
            if (
                activity.Reconcile(
                    row,
                    settings.MapsFolder,
                    settings.Observation.OpenMapDetectionEnabled || activity.Kind == MapActivityKind.CreateGame
                )
            )
            {
                hashScheduler.Forget(row.Path, "map_context_ended");
                if (hashingPath != null && SamePath(hashingPath, row.Path))
                    hashCancellation?.Cancel();
            }
        }
    }

    void SelectPath(string path)
    {
        foreach (DataGridViewRow row in grid.Rows)
            if (row.DataBoundItem is MapHistoryEntry entry && entry.ContainsPath(path))
            {
                grid.CurrentCell = row.Cells[0];
                break;
            }
    }

    void ShowSelected()
    {
        if (!LocalFiles && !showingCreateGame)
        {
            ShowLobbySelection();
            return;
        }
        renderedLobby = null;
        UpdateActionAvailability();
        var entry = showingCreateGame ? createGameFile : SelectedHistory;
        if (entry?.Primary is not { } row)
        {
            shownDetails = null;
            if (showingCreateGame)
            {
                const string prompt = "Select a map on the Create Game screen to see its file verdict.";
                evidenceView.SetDocument([new EvidenceTitle("Create Game"), new EvidenceText(prompt)]);
                evidenceTitle = "Create Game";
                SetSelectionText(prompt);
                return;
            }
            evidenceView.SetDocument([
                new EvidenceTitle("File evidence"),
                new EvidenceText("Select a file to see its verdict, copies and file hashes."),
            ]);
            evidenceTitle = "File evidence";
            SetSelectionText("Select a local file to see its source and verification history.");
            return;
        }
        evidenceTitle = "Selected map · " + GameText.Plain(entry.Name);
        var key = (MapPresentation.Of(entry), IdentityRevisionAt(DateTime.UtcNow));
        if (shownDetails == key)
            return;
        shownDetails = key;
        // Compare publisher evidence only when the selected details change.
        string hash = row.DetailsHash;
        var identity = MapIdentityReport.Empty;
        if (hash.Length == 64)
        {
            var fingerprint =
                fingerprints.TryGetValue(row.Path, out var hashed) && hashed.Sha256 == hash
                    ? hashed
                    : new FileFingerprint(row.Path, hash, 0, 0, "");
            identity = FileIdentity(fingerprint);
        }
        // Historical evidence is only used for display. Trust actions/alerts still
        // require row.Hash, which stays empty until new verification is accepted.
        var sources = hash.Length == 64 ? catalog.Lookup(hash) : [];
        var source = hash.Length == 64 ? official.Match(row.Name, hash) : null;
        string sourceSummary =
            sources.Count > 0 ? Catalog.MatchLabel(sources) : source?.Status ?? "No verified file identity";
        string warnings =
            identity.Flags == MapFlags.None ? "" : string.Join("\n", MapFlagText.Labels(identity.Flags)) + "\n\n";
        // A past game can have fewer recorded locations than the folder index.
        // Only the exact paths in this history group are already accounted for.
        bool AlreadyShown(string path) => entry.Locations.Count > 1 && entry.ContainsPath(path);
        string described = identity.Describe("\r\n", alreadyShown: AlreadyShown);
        var reputed = hash.Length == 64 ? reputation.Value.LookupSha256(hash) : null;
        var shown = row.HistoricalEvidence ? LocalFileVerdict(row, hash, reputed) : DisplayFor(row);
        var compact = CompactMapStatus.From(shown, row.HistoricalEvidence, identity.Flags);
        string caption = shown.ReputationKind != null || compact.Suspicious ? compact.Caption : row.Status;
        string fileDetails =
            warnings
            + row.DetailsHeader(caption)
            + entry.LocationDetails()
            + (described.Length > 0 ? described + "\r\n\r\n" : "")
            + string.Join(
                "\r\n",
                sources.Select(s => $"{s.Classification}: {s.Name} {s.Version}\r\nSource: {s.Source}\r\n{s.Notes}")
            )
            + "\r\n"
            + (source != null ? source.Detail + "\r\nSource: " + source.Source + "\r\n\r\n" : "");
        SetSelectionText(GameText.Plain(fileDetails), identity: identity);
        string subject = row.HistoricalEvidence ? "Last checked file" : "Selected file";
        var namesakes = NamesakeFiles(identity, out var verifiedPath);
        var comparison = ComparePublisher(identity, reputed, verifiedPath);
        string fileSha1 = "";
        if (hash.Length == 64)
        {
            var sha1 =
                fingerprints.TryGetValue(row.Path, out var pair) && pair.Sha256 == hash
                    ? pair.Sha1
                    : catalog.Sha1For(hash).FirstOrDefault() ?? "";
            fileSha1 = sha1.ToLowerInvariant();
        }
        var fresh = new List<EvidenceBlock> { new EvidenceTitle(GameText.Plain(entry.Name)) };
        if (row.Observation.Length > 0)
            fresh.Add(new EvidenceField("Activity", row.Observation));
        if (row.LastVerified?.VerifiedUtc is { } checkedUtc)
            fresh.Add(new EvidenceField("Last verified", checkedUtc.ToLocalTime().ToString("MMM d, yyyy · HH:mm")));
        string reason;
        if (row.HistoricalEvidence)
            reason = "These results are from the last file check. A new check is pending.";
        else if (row.AdvertisementMismatch.Length > 0 && reputed?.Kind != MapReputationKind.KnownCheat)
            reason = row.AdvertisementMismatch;
        else if (reputed != null && reputed.Kind == shown.ReputationKind)
            reason = reputed.Detail;
        else
            reason = hash.Length == 0 ? MapReputationLookup.MissingHash : shown.EvidenceDetail;
        var badge = VerdictBadge(
            caption,
            compact.ColorRgb,
            shown.Category,
            reason,
            compact.Strong,
            compact.Suspicious,
            shown.ReputationKind,
            identity.Flags
        );
        fresh.AddRange(
            VerdictSection(
                badge,
                reputed,
                identity,
                hash.Length == 64,
                row.HistoricalEvidence || hash.Length != 64 ? null : true,
                identity.Flags,
                comparison
            )
        );
        fresh.Add(new EvidenceHeading("This file"));
        if (hash.Length == 64)
        {
            fresh.Add(
                new EvidenceFile(
                    row.Path,
                    fileSha1,
                    hash,
                    caption,
                    badge.Argb,
                    Relation: comparison != null ? subject : "",
                    Finding: comparison?.FileFinding,
                    StandingIcon: badge.Icon,
                    Caption: row.HistoricalEvidence ? "Hashes from the last check; a recheck is pending" : ""
                )
            );
        }
        else
        {
            fresh.Add(new EvidenceField("Path", row.Path, true, FilePath: true));
            fresh.Add(
                new EvidenceField(
                    "Hash",
                    "No verification completed",
                    Tone: AppTheme.Muted.ToArgb(),
                    Note: "The file has not been hashed, so nothing is known about its contents."
                )
            );
        }
        if (entry.Locations.Count > 1)
        {
            fresh.Add(new EvidenceHeading("Locations"));
            for (int i = 0; i < entry.Locations.Count; i++)
                fresh.Add(
                    new EvidenceFile(
                        entry.Locations[i].Path,
                        "",
                        "",
                        entry.Locations[i].Status,
                        Caption: i > 0
                            ? ""
                            : $"{entry.Locations.Count} locations had these contents at their last check",
                        Note: entry.Locations[i].Observation
                    )
                );
        }
        var otherCopies = identity.SameHash.Where(f => !AlreadyShown(f.Path)).ToArray();
        if (otherCopies.Length > 0)
        {
            fresh.Add(new EvidenceHeading("Identical copies on this computer"));
            foreach (var copy in otherCopies)
                fresh.Add(FileCard(copy, "Same contents"));
        }
        fresh.AddRange(RenamedPublisherBlocks(comparison));
        fresh.AddRange(namesakes);
        if (sources.Count > 0)
        {
            foreach (var known in sources)
            {
                fresh.Add(new EvidenceHeading(catalog.IsBundled(known) ? "Built-in warnings" : "My catalog"));
                fresh.Add(new EvidenceField("Listed as", Catalog.MatchLabel([known])));
                fresh.Add(new EvidenceField("Entry", $"{known.Name} {known.Version}".Trim(), Note: known.Notes));
                if (known.Source.Length > 0)
                    fresh.Add(new EvidenceField("Source", known.Source));
            }
        }
        if (hash.Length == 64)
        {
            foreach (var (label, claim) in catalogs.CommunityMatches(hash))
            {
                fresh.Add(new EvidenceHeading("Community list · " + label));
                fresh.Add(
                    new EvidenceField(
                        "Listed as",
                        $"{claim.Decision} · {claim.Title}",
                        Note: "A community claim about this SHA-256. It does not change the verdict."
                    )
                );
            }
        }
        fresh.AddRange(PublisherFields(identity.Official));
        evidenceView.SetDocument(fresh);
    }
}
