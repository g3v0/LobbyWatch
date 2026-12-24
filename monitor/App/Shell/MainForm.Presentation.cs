using LobbyWatch;
using Wc3.SimpleApi;

internal sealed partial class MainForm
{
    readonly SelectedLobbyPresenter highlightedPresenter = new();
    readonly AdvertisedVerdicts advertisedVerdicts = new();

    MenuActivityView? previewMenuView;

    SelectedLobbyDisplay RefreshStatusDisplays(bool refreshLocalSelection = false) =>
        RefreshStatusDisplays(
            previewMenuView ?? menuObserver.GetActivityView(true),
            refreshLocalSelection: refreshLocalSelection
        );

    SelectedLobbyDisplay RefreshStatusDisplays(
        MenuActivityView view,
        bool recordLobby = true,
        bool refreshLocalSelection = false
    )
    {
        var now = DateTimeOffset.UtcNow;
        if (settings.MonitoringEnabled)
            SaveHostHistory();
        var activity = diagnosticActivity ?? activityTracker.Update(view, settings, now);
        ReconcileActivity(activity);
        if (recordLobby && settings.MonitoringEnabled)
            ObserveLobby(view, now);
        ImportPlayedLobbies();
        bool wasShowingCreateGame = showingCreateGame;
        showingCreateGame =
            settings.MonitoringEnabled
            && settings.MenuDetectionEnabled
            && settings.Observation.FollowHighlightedLobby
            && view.Connected
            && view.Menu.Phase == MenuPhase.Browser
            && view.Highlight.CreateGameOpen;
        createGameFile = showingCreateGame ? CreateGameEntry(activity) : null;
        RenderMonitoringLine(view.Menu, view.Highlight.CreateGameOpen);

        bool inLobby =
            settings.MonitoringEnabled
            && activity.Kind != MapActivityKind.Files
            && view.Menu.Phase is (MenuPhase.Lobby or MenuPhase.Loading or MenuPhase.Playing);
        var beforeJoin =
            settings.MonitoringEnabled && view.Connected && inLobby && view.Menu.LobbySha1.Length == 0
                ? ReadSelection(view.Menu.BeforeJoin)
                : null;
        var display = SelectStatusDisplay(view, activity, inLobby, beforeJoin, now);
        currentEvidence = ResolveCurrentEvidence(view, activity, display, inLobby, beforeJoin, now);
        display = WithFileEvidence(display, currentEvidence, activity);

        if (RecentMatchDisplay(view.Menu.Phase, display, now) is { } finished)
        {
            display = finished;
            currentEvidence = new(MenuPhase.Results, MapIdentityReport.Empty);
        }
        else if (
            activity.Key.Length > 0
            && maps.Values.Any(row =>
                row.ActivityKey == activity.Key && row.VerificationState == MapVerificationState.Checking
            )
        )
            display = display with { Activity = "Hashing…" };
        else if (inLobby && activity.Paused)
            display = display with { Activity = "Checks paused", FileChecksPaused = true };

        RenderLobbyGrid();
        if (refreshLocalSelection || showingCreateGame || wasShowingCreateGame || !LocalFiles)
            ShowSelected();
        display = display.WithPlainText();
        if (display.HostName.Length > 0)
            display = display with { Hosting = HostingFor(display.HostName) };
        RenderStatusSurfaces(view, activity, display);
        return display;
    }

    MapHistoryEntry? CreateGameEntry(MapActivity activity)
    {
        if (activity.Kind != MapActivityKind.CreateGame)
            return null;

        var observed = maps.GetValueOrDefault(activity.MapFile);
        var verified = VerifiedSelectionFile(activity.MapFile, activity.Key);
        // An earlier selection of the same path may still have a saved result.
        var file = new MapRow
        {
            Path = activity.MapFile,
            Observation = MapFileObservation.CreateGameSelection,
            Hash = verified?.Sha256 ?? "",
            LastVerified = verified != null ? observed!.LastVerified : null,
            Flags = verified != null ? FileIdentity(verified).Flags : MapFlags.None,
            VerificationState =
                observed?.ActivityKey == activity.Key ? observed.VerificationState : MapVerificationState.None,
        };
        file.Display = LocalFileVerdict(file, file.Hash);
        if (verified != null)
            file.Status = CompactMapStatus.From(file.Display, flags: file.Flags).Caption;
        else
            file.Status =
                file.VerificationState == MapVerificationState.RetryPending ? "Retry pending" : activity.IdleText;
        return new(activity.Key, file, [file]);
    }

    SelectedLobbyDisplay SelectStatusDisplay(
        MenuActivityView view,
        MapActivity activity,
        bool inLobby,
        SelectedListingEvidence? beforeJoin,
        DateTimeOffset now
    )
    {
        if (
            !showingCreateGame
            && settings.MonitoringEnabled
            && settings.Observation.FollowHighlightedLobby
            && view.Connected
            && view.Menu.Phase == MenuPhase.Browser
        )
        {
            var highlight = highlightedPresenter.Update(
                view.Highlight,
                hash => reputation.Value.LookupSha1(hash),
                settings.Presentation,
                now,
                advertisedVerdicts
            );
            return highlight.Current
                ? highlight
                : highlight with
                {
                    Body = "No active selection",
                    Activity = "Select a lobby",
                };
        }

        highlightedPresenter.Clear();
        if (showingCreateGame)
            return CreateGameDisplay();
        if (inLobby)
            return JoinedLobbyDisplay(view.Menu, activity, beforeJoin);
        if (
            settings.MonitoringEnabled
            && settings.MenuDetectionEnabled
            && view.Connected
            && view.Menu is { Phase: MenuPhase.Unknown, LastReportedMapTitle.Length: > 0 }
        )
            return new(
                view.Menu.LastReportedMapTitle,
                "Last map reported by Warcraft",
                "Game state unconfirmed",
                settings.Presentation.Unknown.ColorRgb,
                false,
                "Warcraft reported a map title. The current lobby and the file in use have not been confirmed."
            );

        // Without a map, the monitoring state takes the place of both title and verdict.
        if (!settings.MonitoringEnabled)
            return new(MapFileObservation.MonitoringPaused, "", "", settings.Presentation.Unknown.ColorRgb, false);
        if (activity is { Kind: MapActivityKind.None, Title.Length: 0 })
        {
            string title =
                monitoringError != null ? "Monitoring unavailable"
                : view.Menu.Phase == MenuPhase.Unknown && settings.Observation.OpenMapDetectionEnabled
                    ? WaitingState(view.Menu, observedGamePid != 0 || view.Connected)
                : activity.IdleText;
            return new(title, "", "", settings.Presentation.Unknown.ColorRgb, false, monitoringError ?? "");
        }
        return LocalActivityDisplay.Create(
            activity,
            maps.Values,
            settings.MapsFolder,
            row => row.HistoricalEvidence ? LocalFileVerdict(row, row.DetailsHash) : DisplayFor(row),
            settings.Presentation
        );
    }

    SelectedLobbyDisplay CreateGameDisplay()
    {
        if (createGameFile is not { Primary: var file })
            return new(
                "Create Game",
                "No active selection",
                "Select a map",
                settings.Presentation.Unknown.ColorRgb,
                false
            );

        var verdict = DisplayFor(file);
        var compact = CompactMapStatus.From(verdict, flags: file.Flags);
        bool verified = file.Hash.Length == 64;
        string progress = file.VerificationState == MapVerificationState.RetryPending ? "Retry pending" : "Hashing…";
        return new(
            file.Name,
            verified ? compact.Caption : "File not verified",
            verified ? "" : progress,
            compact.ColorRgb,
            true
        )
        {
            Category = verdict.Category,
            ReputationKind = verdict.ReputationKind,
            Unclassified = CompactMapStatus.Unclassified(verdict),
            Strong = compact.Strong,
            Flags = file.Flags,
            Browsing = true,
            CreateGameFile = true,
        };
    }

    SelectedLobbyDisplay JoinedLobbyDisplay(
        MenuSnapshot menu,
        MapActivity activity,
        SelectedListingEvidence? beforeJoin
    )
    {
        bool pending = menu.Phase == MenuPhase.Lobby && menu.LobbyPending;
        string body = activity.IdleText;
        string details = "";
        if (beforeJoin != null)
        {
            body = UnconfirmedLobbyMap;
            details = JoinedFileDescription(MapIdentityReport.Empty, beforeJoin, "\n");
        }
        else if (settings.MonitoringEnabled)
        {
            body = pending ? MapActivityTracker.WaitingForLobby : "Map hash unavailable";
            if (!pending)
                details =
                    "No listing hash is confirmed for this visit. A file with the same name does not identify the map.";
        }
        string lobbyName = Prefer(menu.LobbyName, activity.LobbyName);
        string title = Prefer(lobbyName, Prefer(menu.MapName, activity.Title));
        return new(title, body, "", settings.Presentation.Unknown.ColorRgb, false, details)
        {
            MapName = Prefer(menu.MapName, activity.MapName),
            HostName = Prefer(menu.Host, activity.Host),
        };
    }

    SelectedLobbyDisplay WithFileEvidence(
        SelectedLobbyDisplay display,
        CurrentMapEvidence evidence,
        MapActivity activity
    )
    {
        var files = evidence.Report;
        if (files == MapIdentityReport.Empty)
            return display;

        bool hasJoinedVerdict =
            evidence.Joined && (files.AdvertisedSha1.Length == 40 || files.ObservedWithoutAdvertisement != null);
        if (hasJoinedVerdict)
        {
            var verdict = AssessLobbyMap(files).Display;
            var compact = CompactMapStatus.From(verdict, flags: files.Flags);
            string cue = !activity.Paused && verdict.IsAdvertised && files.Match == null ? "Not on this PC yet" : "";
            display = display with
            {
                Body = compact.Caption,
                Activity = cue,
                Color = compact.ColorRgb,
                Current = true,
                Details = compact.Caption + "\n" + verdict.EvidenceDetail,
                Category = verdict.Category,
                ReputationKind = verdict.ReputationKind,
                Unclassified = CompactMapStatus.Unclassified(verdict),
                Strong = compact.Strong,
            };
        }

        string details;
        if (evidence.Joined)
        {
            details = JoinedFileDescription(files, evidence.BeforeJoin, "\n");
            if (hasJoinedVerdict)
                details += "\n\n" + display.Details;
        }
        else
            details = display.Details + "\n\n" + files.Describe(advertised: false);
        return display.WithIdentityWarnings(files.Flags) with { SavedAs = SavedFileName(files), Details = details };
    }

    static string SavedFileName(MapIdentityReport files)
    {
        if (files.ObservedWithoutAdvertisement is { } observed)
        {
            string name = MapFileNames.Leaf(observed.Path);
            if (!name.Equals(files.File, StringComparison.OrdinalIgnoreCase))
                return name;
        }
        return files.Renamed && files.Match != null ? MapFileNames.Leaf(files.Match.Path) : "";
    }

    SelectedLobbyDisplay? RecentMatchDisplay(MenuPhase phase, SelectedLobbyDisplay display, DateTimeOffset now)
    {
        bool idle =
            phase is MenuPhase.Results or MenuPhase.Menus or MenuPhase.Unknown
            || phase == MenuPhase.Browser && !showingCreateGame && !display.Current;
        if (
            !settings.MonitoringEnabled
            || !idle
            || menuObserver.LastGame is not { } ended
            || now - ended.EndedUtc > TimeSpan.FromMinutes(2)
        )
            return null;

        var review = CurrentReview(ended);
        return new(
            ended.Title,
            review.Result,
            "Match finished",
            settings.Presentation.Unknown.ColorRgb,
            true,
            review.Evidence
        )
        {
            MapName = ended.MapName,
            HostName = ended.Host,
            MatchFinished = true,
        };
    }

    void RenderStatusSurfaces(MenuActivityView view, MapActivity activity, SelectedLobbyDisplay display)
    {
        currentHeading = CurrentHeading(view, activity, display);
        RenderMonitorHeading();
        RenderHighlightedStatus(display);
        RefreshFloatingDisplays(view, activity, display);
    }

    (string State, string Game) CurrentHeading(
        MenuActivityView view,
        MapActivity activity,
        SelectedLobbyDisplay display
    )
    {
        if (!settings.MonitoringEnabled)
            return ("Paused", "");
        if (monitoringError != null)
            return ("Monitoring unavailable", "");
        if (activity.Kind == MapActivityKind.Files)
            return ("Local map checks", "");
        var menu = view.Menu;
        // Use the accepted selection, never a stale highlight or a recent match
        // still displayed on the card after returning to the menus.
        string GameName() => CompactMapStatus.SafeText(Prefer(menu.LobbyName, activity.LobbyName), int.MaxValue);
        return menu.Phase switch
        {
            MenuPhase.Menus => ("In Menus", ""),
            MenuPhase.Browser when showingCreateGame => ("Create Game", ""),
            MenuPhase.Browser when display is { Current: true, Browsing: true } => (
                "Selected Lobby",
                view.Highlight.Selection?.Listing.Name.Length > 0 ? display.Title : ""
            ),
            MenuPhase.Browser => ("Custom Games List", ""),
            MenuPhase.Lobby => ("In Lobby", GameName()),
            MenuPhase.Loading => ("Loading", GameName()),
            MenuPhase.Playing => ("In Game", GameName()),
            MenuPhase.Results => ("Score Screen", GameName()),
            _ when view.Connected || observedGamePid != 0 || menu.LastReportedMapTitle.Length > 0 => (
                "Detecting game",
                ""
            ),
            _ => ("Current", ""),
        };
    }

    DateTime noticeUntil;
    string? monitoringError;

    void MonitoringError(string reason)
    {
        monitoringError = GameText.Plain(reason);
        status.Text = monitoringError;
        RenderMonitoringLine(menuObserver.Snapshot);
    }

    void RenderMonitoringLine(MenuSnapshot menu, bool createGame = false)
    {
        bool paused = !settings.MonitoringEnabled;
        if (pausePrimary != paused)
        {
            pausePrimary = paused;
            AppTheme.Button(pause, primary: paused);
            pause.Height = 38;
        }
        var (badgeText, badgeIcon, badgeColor) =
            paused ? ("Monitoring paused", WardIcon.Pause, AppTheme.Warning)
            : monitoringError != null ? ("Monitoring unavailable", WardIcon.Warning, AppTheme.Danger)
            : menu.Phase switch
            {
                MenuPhase.Menus => ("In menus", WardIcon.Check, AppTheme.Good),
                MenuPhase.Browser => (createGame ? "Create Game" : "Custom Games", WardIcon.Check, AppTheme.Good),
                MenuPhase.Lobby => (menu.LobbyPending ? "Lobby pending" : "In lobby", WardIcon.Check, AppTheme.Good),
                MenuPhase.Loading => ("Loading game", WardIcon.Check, AppTheme.Good),
                MenuPhase.Playing => ("In game", WardIcon.Check, AppTheme.Good),
                MenuPhase.Results => ("Score screen", WardIcon.Check, AppTheme.Good),
                _ => (
                    observedGamePid != 0 || menu.LastReportedMapTitle.Length > 0
                        ? "Waiting for game state"
                        : "Waiting for Warcraft III",
                    WardIcon.Clock,
                    AppTheme.Info
                ),
            };
        simpleMonitoringBadge.UpdateState(badgeText, badgeIcon, badgeColor);
        monitoringLine.SetRuns(
            MonitoringRuns(menu, settings.MonitoringEnabled, createGame, monitoringError != null, observedGamePid != 0)
        );
        if (monitoringLine.AccessibleDescription != monitoringError)
            monitoringLine.AccessibleDescription = monitoringError;
        if (status.Text.Length > 0 && DateTime.UtcNow >= noticeUntil)
            status.Text = "";
    }

    static string WaitingState(MenuSnapshot menu, bool gameRunning) =>
        gameRunning || menu.LastReportedMapTitle.Length > 0 ? "Waiting for game state" : "Waiting for Warcraft III";

    internal static TextRun[] MonitoringRuns(
        MenuSnapshot menu,
        bool enabled,
        bool createGame,
        bool error,
        bool gameRunning
    )
    {
        if (!enabled)
            return WardText.Fact("Monitoring", "Paused");
        if (error)
            return WardText.Fact("Monitoring", "Unavailable");
        return WardText.Fact(
            "Monitoring",
            menu.Phase switch
            {
                MenuPhase.Menus => "Menus",
                MenuPhase.Browser => createGame ? "Create Game" : "Custom game list",
                MenuPhase.Lobby => menu.LobbyPending ? "Lobby pending" : "Lobby",
                MenuPhase.Loading => "Loading",
                MenuPhase.Playing => "Playing",
                MenuPhase.Results => "Score screen",
                _ => WaitingState(menu, gameRunning),
            }
        );
    }

    SelectedLobbyDisplay? renderedHighlight => mapCard.Display;

    internal void RenderHighlightedStatus(SelectedLobbyDisplay highlight)
    {
        RefreshQuickPlayers();
        currentMapEvidence.Enabled = highlight.Current || highlight.Details.Length > 0 || highlight.MapName.Length > 0;
        mapCard.Render(highlight);
    }
}
