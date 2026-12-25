using LobbyWatch;
using Wc3.SimpleApi;

internal sealed partial class MainForm
{
    StatusDisplayForm? badge;
    LobbyVerdictOverlay? lobbyOverlay;
    JoinedLobbyOverlay? roomOverlay;
    nint foregroundBeforeHud,
        lastLobbyGame;
    (SelectedListing Selection, SelectedLobbyDisplay Card, ListingAssociation? Proof)? selectedRow;
    (MenuObserver.RoomKey Key, SelectedLobbyDisplay Display)? roomDisplay;
    bool trackingIcons;
    readonly BadgeVisibility badgeVisibility = new();

    void ConfigureBadge()
    {
        var presentation = settings.Presentation;
        if (presentation.BadgeMode != BadgeMode.Never || (hud != null && !presentation.HudShowsCard))
        {
            badge ??= new StatusDisplayForm();
            badge.Configure(presentation);
        }
        else
        {
            badge?.Dispose();
            badge = null;
        }
    }

    void ConfigureStatusDisplays()
    {
        // Diagnostic and preview windows never create persistent desktop displays.
        if (!notifications || preview)
            return;

        var presentation = settings.Presentation;
        hud?.SetShowsCard(presentation.HudShowsCard);
        ConfigureBadge();
        if (presentation.JoinedLobbyAnnotations)
            roomOverlay ??= new(
                menuObserver.ReadRoomViewportAsync,
                menuObserver.CurrentRoom,
                window => RowSurface(window, GetForegroundWindow()),
                EditRoomNote,
                box => hud?.KeepAboveRoomChip(box)
            )
            {
                Timings = menuObserver.Timings,
            };
        else
        {
            roomOverlay?.Dispose();
            roomOverlay = null;
            roomDisplay = null;
        }
        if (presentation.LobbyRows == LobbyRowPlacement.Off)
        {
            lobbyOverlay?.Dispose();
            lobbyOverlay = null;
        }
        else if (lobbyOverlay == null)
        {
            lobbyOverlay = new(
                menuObserver.ReadLobbyViewportAsync,
                menuObserver.IsViewportCurrent,
                LobbyMark,
                game => RowSurface(game, GetForegroundWindow()),
                CreateGameMarks,
                OverlayHostMark,
                HostNote,
                menuObserver.IsBrowserRedrawPossible
            )
            {
                Timings = menuObserver.Timings,
            };
            lobbyOverlay.SetPollInterval(settings.Observation.ListIconPollMilliseconds);
        }
    }

    void RefreshFloatingDisplays(MenuActivityView view, MapActivity activity, SelectedLobbyDisplay display)
    {
        badge?.Render(display);

        nint foreground = hudFocus?.Refresh() ?? 0;
        bool gameForeground = observedGamePid != 0 && WindowPid(foreground) == observedGamePid;
        RefreshGameHud(foreground, gameForeground, view.Menu, display);
        string? highlightKey = null;
        if (display.CreateGameFile)
            highlightKey = activity.MapFile;
        else if (display.Browsing && display.Current && view.Highlight.Selection?.Listing is { } listing)
            highlightKey = $"{view.ConnectionGeneration}:{listing.ConnectionId}:{listing.Generation}:{listing.Id}";
        RefreshLobbyDisplays(view, display, highlightKey, foreground);
    }

    void RefreshLobbyDisplays(
        MenuActivityView view,
        SelectedLobbyDisplay display,
        string? highlightKey,
        nint foreground
    )
    {
        var gameWindow = LobbyGameWindow(foreground);
        var presentation = settings.Presentation;
        selectedRow =
            display is { Current: true, Browsing: true, CreateGameFile: false }
            && view.Highlight.Selection is { } current
            && view.Highlight.HashReadingEnabled
                ? (current, display, highlightedPresenter.DisplayedAdvertisement)
                : null;
        var target = badgeVisibility.Update(
            view.Menu,
            highlightKey,
            display.Category,
            display.Body,
            display.Flags,
            presentation.BadgeMode,
            gameWindow != 0 && settings.MonitoringEnabled && !switchingProviders,
            hud != null,
            presentation.DurationSeconds,
            DateTimeOffset.UtcNow,
            presentation.HudShowsCard
        );
        badge?.SetBadgeTarget(target);
        RefreshInlineOverlays(view, foreground, gameWindow, display);
    }

    // A return from Alt+Tab can restart a stopped overlay between dashboard
    // ticks. Use the same eligibility checks, without rerendering the dashboard.
    void RefreshInlineOverlays(MenuActivityView view, nint foreground, nint gameWindow, SelectedLobbyDisplay? display)
    {
        bool monitoring = settings.MonitoringEnabled && !switchingProviders && view.Connected;
        bool inList =
            monitoring
            && lobbyOverlay != null
            && view.Menu.Phase == MenuPhase.Browser
            && !view.Menu.Countdown
            && (
                view.Highlight.CreateGameOpen
                    ? settings.Observation.FollowHighlightedLobby
                    : view.Highlight.HashReadingEnabled
            );
        bool inRoom =
            monitoring
            && roomOverlay != null
            && settings.MenuDetectionEnabled
            && view.Menu is { Phase: MenuPhase.Lobby, LobbyPending: false };
        var icons = inList || inRoom ? LobbyOverlayWindow(foreground, gameWindow) : 0;
        lobbyOverlay?.Track(icons, inList ? observedGamePid : 0, settings.Presentation.LobbyRows);
        if (roomOverlay != null)
        {
            var key = menuObserver.CurrentRoom(observedGamePid, out var roster);
            if (!inRoom || key?.Stay != view.Menu.LobbyStay || key?.Connection != view.ConnectionGeneration)
                key = null;
            // Only the dashboard resolves map evidence. On refocus never reuse
            // a verdict across a connection, lobby stay or roster change.
            if (key == null || roomDisplay?.Key != key)
                roomDisplay = null;
            if (key is { } current && display != null)
                roomDisplay = (current, display);
            display = roomDisplay?.Display;
            if (icons == 0)
                key = null;
            var header =
                key == null || display == null ? null
                : display.WrongFile
                    ? new JoinedLobbyOverlay.Mark(
                        MapFlagText.Headline(MapFlags.NotTheAdvertisedFile),
                        WardIcon.Warning,
                        AppTheme.Danger
                    )
                : display.Body.Length > 0
                    ? new JoinedLobbyOverlay.Mark(
                        display.Body,
                        VerdictIcon(display),
                        WardChip.Ink(
                            WardChip.VerdictColor(
                                display.Category,
                                StatusDisplayForm.ParseColor(display.Color),
                                display.Strong,
                                display.Suspicious,
                                display.ReputationKind,
                                display.Flags
                            )
                        )
                    )
                : null;
            roomOverlay.Track(
                icons,
                key,
                roster.Players,
                PlayerOwner.Resolve(roster.Players, matchHistory?.Preferences.OwnBattleTag),
                playerNotes,
                header,
                matchHistory?.Snapshot
            );
        }
        if (trackingIcons && icons == 0)
            shutdown.OverlaysCleared();
        trackingIcons = icons != 0;
    }

    nint LobbyGameWindow(nint foreground)
    {
        // The interactive HUD can take keyboard focus. Its saved Warcraft
        // window still owns the coordinates until the user switches away.
        if (hud is { IsHandleCreated: true } && foreground == hud.Handle)
        {
            if (hudGamePid != observedGamePid || foregroundBeforeHud != hudGameWindow)
                return 0;
            foreground = hudGameWindow;
        }
        else
            foregroundBeforeHud = foreground;
        return observedGamePid != 0 && WindowPid(foreground) == observedGamePid ? foreground : 0;
    }

    // Only inline marks can follow the last game across a focus change. The
    // badge, note editor and shortcut registrations still require actual focus.
    nint LobbyOverlayWindow(nint foreground, nint focused)
    {
        roomOverlay?.SetFocused(focused != 0);
        if (focused != 0)
            return lastLobbyGame = focused;
        if (observedGamePid == 0 || WindowPid(lastLobbyGame) != observedGamePid)
            return lastLobbyGame = 0;
        if (
            foreground == 0
            || hudFocus is { Settling: true }
            || hud is { IsHandleCreated: true } && foreground == hud.Handle
        )
            return 0;
        return LobbyRowSurface.Locate(lastLobbyGame, 0, foreground).Bounds.IsEmpty ? 0 : lastLobbyGame;
    }

    LobbyRowSurface RowSurface(nint game, nint foreground)
    {
        if (observedGamePid == 0 || WindowPid(game) != observedGamePid)
            return default;
        nint focused = LobbyGameWindow(foreground);
        if (focused == 0 && (game != lastLobbyGame || hud is { IsHandleCreated: true } && foreground == hud.Handle))
            return default;
        var surface = LobbyRowSurface.Locate(game, focused, foreground);
        return hudFocus is { Settling: true } ? surface with { Paused = true } : surface;
    }

    void CloseStatusDisplays()
    {
        hud?.Dispose();
        badge?.Dispose();
        lobbyOverlay?.Dispose();
        roomOverlay?.Dispose();
        roomOverlay = null;
        roomDisplay = null;
        lobbyOverlay = null;
        lastLobbyGame = 0;
        badge = null;
    }

    internal LobbyRowMark LobbyMark(ListingAssociation item, ListingProofForDisplay? rowProof = null)
    {
        var mark = MapMark(item, rowProof);
        var warning = OverlayHostMark(item.Listing.Host);
        return warning == HostWarning.None ? mark : mark with { Host = warning };
    }

    LobbyRowMark MapMark(ListingAssociation item, ListingProofForDisplay? rowProof)
    {
        var now = DateTimeOffset.UtcNow;
        var bound =
            rowProof != null ? rowProof.Update(item.Listing, item, now)
            : item.HasFreshNativeBinding(now) ? item
            : null;
        if (item.Status == AssociationStatus.Ambiguous)
            return new(WardIcon.Warning, "Conflict", AppTheme.Suspicious, false);
        if (
            selectedRow is { } selected
            && selected.Selection.Listing.MapName == item.Listing.MapName
            && SelectionBinding.Current(selected.Selection, [item.Listing], now) != null
        )
        {
            // The highlight and visible rows refresh independently. A card
            // still waiting for its hash cannot supersede a proven row.
            bool waiting = item.Status is AssociationStatus.Missing or AssociationStatus.Stale;
            if (selected.Proof is { } proof && ListingProofForDisplay.Matches(proof, item.Listing, now))
            {
                if (waiting && (bound == null || proof.EvidenceUtc > bound.EvidenceUtc))
                    bound = rowProof?.Update(item.Listing, proof, now) ?? proof;
                if (bound != null && string.Equals(bound.Sha1, proof.Sha1, StringComparison.OrdinalIgnoreCase))
                    return CardMark(selected.Card, proof);
            }
            else if (waiting && bound == null && selected.Proof == null)
                return CardMark(selected.Card, null);
        }
        if (bound?.Sha1 == null)
            return LobbyRowMark.Pending;
        RefreshVisitStates();
        var file = StateFor(item.Listing.MapFile, bound.Sha1, item.Listing.MapName);
        return LobbyRowMark.FromVerdict(
            settings.Presentation,
            file.Category,
            file.Flags,
            file.Kind,
            file.Verdict,
            file.LocalBytes
        );
    }

    LobbyRowMark CardMark(SelectedLobbyDisplay card, ListingAssociation? proof)
    {
        if (proof == null && card.Category == MapDisplayCategory.ReviewRequired)
            return new(WardIcon.Warning, "Conflict", AppTheme.Suspicious, false);
        if (proof == null && !card.Suspicious)
            return LobbyRowMark.Pending;
        return LobbyRowMark.FromVerdict(
            settings.Presentation,
            card.Category,
            card.Flags,
            card.ReputationKind,
            card.Body,
            card.Strong
        );
    }
}
