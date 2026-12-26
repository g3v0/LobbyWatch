using LobbyWatch;

internal sealed partial class MainForm
{
    bool settingsOpen,
        switchingProviders;
    long mapStyleRevision;

    void ShowSettings() => ShowSettings(false);

    void ShowSettings(bool updatesFirst)
    {
        if (settingsOpen)
            return;
        settingsOpen = true;
        bool updateNow;
        try
        {
            using var dialog = new SettingsForm(() => settings, ApplySettings, catalogs);
            openSettings = dialog;
            dialog.ConnectUpdates(
                appUpdates,
                () => catalogs.Sources().Single(s => s.Id == MapCatalogs.Signed),
                () => RefreshOfficial(true, MapCatalogs.Signed),
                () => sourceRefreshing,
                updatesFirst
            );
            dialog.RefreshPublishers = async () =>
            {
                if (preview)
                    return "Publisher checks are off in preview.";
                if (sourceRefreshing)
                    return "Already checking for releases.";
                if (catalogs.SettingsError.Length > 0)
                    return catalogs.SettingsError;
                await RefreshOfficial(true, MapCatalogs.PublisherLists);
                return official.LastError.Length > 0
                    ? official.LastError
                    : $"{official.Snapshot.AllReleases.Count():N0} enabled releases · See Catalog updates for check times";
            };
            updateNow = dialog.ShowDialog(this) == SettingsForm.UpdateNow;
        }
        finally
        {
            openSettings = null;
            settingsOpen = false;
        }
        if (updateNow && appUpdates?.Pending != null)
        {
            // Use the tray's exit path. An editor can veto Close, in which case a later Exit must stay closed.
            RequestExit();
            UpdateNow = NormalExit;
        }
    }

    async Task ApplySettings(Settings next)
    {
        next.Normalize();
        // A failed write leaves the running session and its existing permissions intact.
        // A reset can select the standard folder before Warcraft has created it.
        FileSystemWatcher? prepared = null;
        if (
            !preview
            && next.MapsFolder != settings.MapsFolder
            && (next.MapsFolder != new Settings().MapsFolder || Directory.Exists(next.MapsFolder))
        )
            prepared = CreateFolderWatcher(next.MapsFolder);
        try
        {
            settingsStore.Save(next);
        }
        catch
        {
            prepared?.Dispose();
            throw;
        }
        var previous = settings;
        settings = next;
        if (previous.IncludeReleaseCandidates != next.IncludeReleaseCandidates && appUpdates?.CanCancel == true)
            appUpdates.Cancel();
        if (appUpdates != null)
        {
            RefreshUpdateNotice();
            if (previous.AppSchedule != next.AppSchedule)
                appUpdates.Tick();
        }
        if (prepared != null)
            UseFolderWatcher(prepared);
        if (previous.MapsFolder != next.MapsFolder)
            RefreshCatalogPages();
        if (
            previous.MapsFolder != next.MapsFolder
            && workspaces.GetValueOrDefault(WorkspaceId.LocalMaps) is LocalMapsForm library
        )
            library.ChangeDefaultFolder(previous.MapsFolder, next.MapsFolder);
        var before = previous.Observation;
        var after = next.Observation;
        bool stylesChanged = CategoryStylesChanged(previous.Presentation, next.Presentation);
        if (stylesChanged)
            mapStyleRevision++;

        bool indexChanged =
            previous.MapsFolder != next.MapsFolder
            || previous.MonitoringEnabled != next.MonitoringEnabled
            || before.OpenMapDetectionEnabled != after.OpenMapDetectionEnabled;
        bool sourcesChanged =
            indexChanged
            || previous.GameExecutable != next.GameExecutable
            || previous.MenuDetectionEnabled != next.MenuDetectionEnabled
            || before.MenuTransport != after.MenuTransport;
        if (sourcesChanged)
        {
            // Drain the old transport before granting permissions or refreshing its Listings view.
            await SwitchObservationSources(previous, indexChanged && prepared == null);
            if (closing.IsCancellationRequested)
                return;
        }
        bool confirmationChanged = before.RequireMenuConfirmation != after.RequireMenuConfirmation;
        if (confirmationChanged)
            menuObserver.ConfigureNativeDiscovery(after.RequireMenuConfirmation);
        bool listingPolicyChanged =
            before.FollowHighlightedLobby != after.FollowHighlightedLobby
            || before.ListingIdentityEnabled != after.ListingIdentityEnabled;
        if (listingPolicyChanged)
            menuObserver.FollowSelectionEnabled = after.FollowHighlightedLobby;
        if (
            listingPolicyChanged
            || stylesChanged
            || sourcesChanged
            || previous.Presentation.LobbyRows != next.Presentation.LobbyRows
            || previous.Presentation.HostWarnings != next.Presentation.HostWarnings
        )
        {
            if (workspaces.GetValueOrDefault(WorkspaceId.Listings) is ListingsForm listings)
                listings.UpdatePreferences(
                    after.ListingIdentityEnabled,
                    after.FollowHighlightedLobby,
                    next.Presentation
                );
            else if (listingPolicyChanged)
                menuObserver.IdentityEnabled = after.ListingIdentityEnabled;
        }

        if (
            sourcesChanged
            || before.ListIconPollMilliseconds != after.ListIconPollMilliseconds
            || before.ListingHashPollMilliseconds != after.ListingHashPollMilliseconds
            || before.HighlightPollMilliseconds != after.HighlightPollMilliseconds
            || before.ScoreboardPollMilliseconds != after.ScoreboardPollMilliseconds
        )
            ApplyObservationIntervals();
        if (sourcesChanged || confirmationChanged)
            RenderMenuState();

        ApplyPresentationSettings(
            previous.Presentation,
            next.Presentation,
            stylesChanged,
            sourcesChanged || listingPolicyChanged
        );
        if (sourcesChanged)
            await Poll();
    }

    async Task SwitchObservationSources(Settings previous, bool indexChanged)
    {
        switchingProviders = true;
        try
        {
            hashScheduler.SetPaused(true);
            hashCancellation?.Cancel();
            probe.Dispose();
            if (previous.Observation.MenuTransport != settings.Observation.MenuTransport)
                await menuObserver.SetTransportAsync(CurrentTransport());
            if (closing.IsCancellationRequested)
                return;
            if (!settings.MonitoringEnabled)
                PauseObservations();
            else if (!settings.MenuDetectionEnabled)
                menuObserver.Stop("Automatic game-state detection off");
            if (indexChanged && !preview)
                ResetWatcher();
            if (!settings.Observation.OpenMapDetectionEnabled)
            {
                foreach (
                    var row in maps.Values.Where(row => MapFileObservation.CanSuspendOpenFileChecks(row.Observation))
                )
                {
                    row.PauseObservation(MapFileObservation.DetectionDisabled);
                    hashScheduler.Forget(row.Path, "open_map_detection_disabled");
                }
            }
            pause.Text = MonitoringAction;
        }
        finally
        {
            switchingProviders = false;
            if (!closing.IsCancellationRequested)
                hashScheduler.SetPaused(!AutomaticAllowed);
        }
    }

    void ApplyPresentationSettings(
        PresentationSettings before,
        PresentationSettings after,
        bool stylesChanged,
        bool observationChanged
    )
    {
        if (before.OnlyLatestSelected != after.OnlyLatestSelected)
            visits.OnlyLatestSelected = after.OnlyLatestSelected;
        if (workspaces.GetValueOrDefault(WorkspaceId.LocalMaps) is LocalMapsForm localMaps)
        {
            localMaps.SetSplitSearch(after.SplitLocalMapSearch);
            localMaps.SetMapArtwork(after.MapArtwork);
            localMaps.TrustedColor = ColorTranslator.FromHtml(after.Trusted.ColorRgb);
        }
        if (before.MainAlwaysOnTop != after.MainAlwaysOnTop)
            SetPinned(after.MainAlwaysOnTop);
        if (before.ReviewAlwaysOnTop != after.ReviewAlwaysOnTop)
            postGameWindow?.SetPinned(after.ReviewAlwaysOnTop);
        if (before.BattleTagStyle != after.BattleTagStyle)
            AppTheme.ApplyPlayerStyle(after.BattleTagStyle);
        if (before.AdvancedMode != after.AdvancedMode)
            ApplyAdvancedLayout();
        if (before.LocalSkill != after.LocalSkill)
            ApplyLocalSkill();

        bool displaysChanged =
            before.JoinedLobbyAnnotations != after.JoinedLobbyAnnotations
            || before.LobbyRows != after.LobbyRows
            || before.BadgeMode != after.BadgeMode
            || before.HudShowsCard != after.HudShowsCard
            || before.MonitorIndex != after.MonitorIndex
            || before.Corner != after.Corner
            || before.Opacity != after.Opacity;
        if (displaysChanged)
            ConfigureStatusDisplays();

        if (stylesChanged)
        {
            foreach (var row in maps.Values)
            {
                row.Display = null;
                if (row.Hash.Length == 64)
                    UpdateStatus(row);
            }
            grid.Invalidate();
        }
        if (stylesChanged || observationChanged || before.ShowMapLocationCount != after.ShowMapLocationCount)
        {
            renderedLobby = null;
            shownDetails = null;
            RefreshRows(); // Includes the lobby grid and status displays.
            return;
        }
        if (before.PlayedTime != after.PlayedTime || before.OnlyLatestSelected != after.OnlyLatestSelected)
            RenderLobbyGrid();
        if (
            displaysChanged
            || before.HostWarnings != after.HostWarnings
            || before.HudShortcut != after.HudShortcut
            || before.DurationSeconds != after.DurationSeconds
            || before.AutoAnalyzeSuspicious != after.AutoAnalyzeSuspicious
        )
            RefreshStatusDisplays();
    }

    static bool CategoryStylesChanged(PresentationSettings before, PresentationSettings after)
    {
        static (string, string, bool, bool) Values(CategoryPresentationSettings style) =>
            (style.Label, style.ColorRgb, style.TrayEnabled, style.SoundEnabled);
        return Enum.GetValues<MapDisplayCategory>()
            .Any(category => Values(before.Style(category)) != Values(after.Style(category)));
    }
}
