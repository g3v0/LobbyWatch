using System.Diagnostics;
using System.Runtime.InteropServices;
using LobbyWatch;
using Wc3.SimpleApi;

internal sealed partial class MainForm
{
    const int HudHotkeyId = 0x4D58,
        HudEscapeId = 0x4D59;
    GameHudForm? hud;
    nint hudGameWindow;
    int hudGamePid;
    bool hudWanted,
        hudRegistered,
        escapeWanted,
        escapeRegistered,
        warnedHudShortcut;

    [DllImport("user32.dll")]
    static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnregisterHotKey(nint window, int id);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WatchHudForeground();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        ReleaseHudShortcuts();
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0312 && (message.WParam == HudHotkeyId || message.WParam == HudEscapeId))
        {
            HandleHudShortcut(message.WParam == HudEscapeId);
            return;
        }
        base.WndProc(ref message);
    }

    static uint WindowPid(nint window)
    {
        if (window == 0)
            return 0;
        GetWindowThreadProcessId(window, out uint pid);
        return pid;
    }

    delegate void ForegroundEvent(
        nint hook,
        uint eventId,
        nint window,
        int objectId,
        int childId,
        uint threadId,
        uint time
    );

    [DllImport("user32.dll")]
    static extern nint SetWinEventHook(
        uint first,
        uint last,
        nint module,
        ForegroundEvent callback,
        uint process,
        uint thread,
        uint flags
    );

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(nint hook);

    ForegroundEvent? foregroundCallback;
    nint foregroundHook;

    int ForegroundGamePid(nint window)
    {
        int pid = (int)WindowPid(window);
        if (pid == 0 || pid == Environment.ProcessId)
            return 0;
        if (pid == observedGamePid)
            return pid;
        try
        {
            using var foreground = Process.GetProcessById(pid);
            string name = foreground.ProcessName;
            bool matches =
                settings.GameExecutable.Length > 0
                    ? name.Equals(
                        Path.GetFileNameWithoutExtension(settings.GameExecutable),
                        StringComparison.OrdinalIgnoreCase
                    )
                    : name.Equals("Warcraft III", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("war3", StringComparison.OrdinalIgnoreCase);
            return matches ? pid : 0;
        }
        catch (Exception error)
            when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }

    int hudForegroundPid;
    HudForegroundGuard? hudFocus;
    bool overlayResumePosted;

    void OnHudForeground(nint window)
    {
        long started = Stopwatch.GetTimestamp();
        var gameWindow = LobbyGameWindow(window);
        bool returning = gameWindow != 0 && gameWindow == window;
        var timings =
            observedGamePid != 0 && settings.MonitoringEnabled && (returning || hudForegroundPid == observedGamePid)
                ? menuObserver.Timings
                : null;
        timings?.Record(returning ? OverlayEvent.FocusGame : OverlayEvent.FocusAway);
        if (gameWindow == 0 && hud == null)
            badge?.SetBadgeTarget(BadgeTarget.Hidden);
        var icons = LobbyOverlayWindow(window, gameWindow);
        lobbyOverlay?.ForegroundChanged(icons);
        roomOverlay?.ForegroundChanged(icons);
        hudForegroundPid = ForegroundGamePid(window);
        UpdateHudShortcuts(window, hudForegroundPid != 0);
        if (returning && (lobbyOverlay != null || roomOverlay != null))
            QueueOverlayResume();
        timings?.Record(OverlayEvent.FocusHandler, started);
    }

    void QueueOverlayResume()
    {
        // Leave the native callback before starting a viewport read. Coalesce
        // switches and validate the final foreground again on the UI thread.
        if (overlayResumePosted || hudFocus is not { } guard || !IsHandleCreated)
            return;
        overlayResumePosted = true;
        long queued = Stopwatch.GetTimestamp();
        BeginInvoke(() =>
        {
            if (hudFocus != guard)
                return;
            overlayResumePosted = false;
            if (closing.IsCancellationRequested || switchingProviders || !settings.MonitoringEnabled)
                return;
            nint game = guard.Current;
            if (game == 0 || observedGamePid == 0 || WindowPid(game) != observedGamePid)
                return;
            menuObserver.Timings?.Record(OverlayEvent.FocusQueue, queued);
            RefreshInlineOverlays(previewMenuView ?? menuObserver.GetActivityView(), game, game, null);
        });
    }

    void WatchHudForeground()
    {
        if (preview || !notifications)
            return;
        var guard = hudFocus = new HudForegroundGuard(GetForegroundWindow, OnHudForeground);
        guard.BurstEnded += (duration, changes) =>
        {
            if (observedGamePid != 0 && settings.MonitoringEnabled)
                menuObserver.Timings?.Record(OverlayEvent.FocusBurst, changed: changes, duration: duration);
        };
        foregroundCallback = (hook, _, _, _, _, _, _) =>
        {
            if (hook == 0 || hook != foregroundHook || !IsHandleCreated || IsDisposed)
                return;
            guard.Refresh();
        };
        const uint systemForeground = 0x0003,
            outOfContext = 0;
        foregroundHook = SetWinEventHook(systemForeground, systemForeground, 0, foregroundCallback, 0, 0, outOfContext);
        guard.Refresh();
    }

    void RefreshGameHud(nint foreground, bool gameForeground, MenuSnapshot menu, SelectedLobbyDisplay display)
    {
        if (preview || !notifications || !IsHandleCreated)
            return;
        gameForeground |= hudForegroundPid != 0 && WindowPid(foreground) == hudForegroundPid;
        if (hud != null && gameForeground && WindowPid(foreground) == hudGamePid)
            hudGameWindow = foreground;
        if (hud != null && WindowPid(hudGameWindow) != hudGamePid)
        {
            // Changing screens can replace the game's HWND while the HUD has
            // focus. Follow the original process through that transition.
            try
            {
                using var game = Process.GetProcessById(hudGamePid);
                hudGameWindow = game.MainWindowHandle;
            }
            catch (ArgumentException)
            {
                hud.Close();
            } // The game exited.
            catch (InvalidOperationException)
            {
                hud.Close();
            }
        }
        if (hud != null)
        {
            if (WindowPid(hudGameWindow) == hudGamePid)
                hud.SetWorkArea(Screen.FromHandle(hudGameWindow).WorkingArea);
            var finished = menuObserver.FinishedRoster;
            var session = LatestReviewSession;
            // A game with observers or a non-reviewable roster still owns Last game.
            // Attach a review only to the same end event.
            if (finished.Ended != null && session?.EndedUtc != finished.Ended)
                session = null;
            var review = session == null ? null : CurrentReview(session);
            bool legion =
                LobbyWatch.Replays.LegionReplayMaps.Find(menu.LobbySha1) != null
                || LobbyWatch.Replays.LegionReplayMaps.VersionFromFileName(menu.MapFile) != null;
            var last = finished.Players ?? session?.Players;
            int? winner = review?.WinningSide;
            bool named = review?.NamedSides == true;
            if (last == null && matchHistory?.Snapshot.Matches.LastOrDefault() is { } replay)
            {
                last = HudReplayRoster(replay.Match);
                if (hudReplayRevision != matchHistory!.Revision)
                {
                    hudReplayReview = MatchReviewView.From(
                        replay,
                        matchHistory.Snapshot,
                        ownBattleTag: matchHistory.Preferences.OwnBattleTag
                    );
                    hudReplayRevision = matchHistory.Revision;
                }
                review = hudReplayReview;
                winner =
                    replay.Result == MatchResultKind.TeamWin && replay.Match.TeamsReliable ? replay.WinnerTeam : null;
                named = LobbyWatch.Replays.LegionReplayMaps.IsLegion(replay.Match);
            }
            hud.SetLocalSkill(settings.Presentation.LocalSkill);
            hud.Render(display, HudPlayers(menu), menu.Phase, legion, last, winner, named, review, finished.Ended);
        }
        UpdateHudShortcuts(foreground, gameForeground);
    }

    long hudReplayRevision = -1;
    MatchReviewView? hudReplayReview;
    RecordedMatch? hudReplay;
    IReadOnlyList<LobbyPlayer> replayRoster = [];

    IReadOnlyList<LobbyPlayer> HudReplayRoster(RecordedMatch match)
    {
        if (hudReplay == match)
            return replayRoster;
        hudReplay = match;
        replayRoster = match
            .Players.OrderBy(p => p.Color)
            .Select(
                (p, index) =>
                {
                    BattleTag.TryParse(p.BattleTag, out var tag);
                    return new LobbyPlayer(
                        index,
                        p.PlayerId,
                        match.TeamsReliable ? p.Team : -1,
                        p.BattleTag,
                        tag,
                        false,
                        false,
                        "",
                        ""
                    )
                    {
                        ColorIndex = p.Color >= 0 ? p.Color : null,
                    };
                }
            )
            .ToArray();
        return replayRoster;
    }

    void UpdateHudShortcuts(nint foreground, bool gameForeground)
    {
        bool focused = hud is { IsHandleCreated: true } && foreground == hud.Handle;
        hud?.SetRecordFocus(gameForeground || focused);
        bool wanted = settings.Presentation.HudShortcut && (gameForeground || focused);
        if (wanted != hudWanted)
        {
            hudWanted = wanted;
            if (hudRegistered)
                UnregisterHotKey(Handle, HudHotkeyId);
            hudRegistered =
                wanted && RegisterHotKey(Handle, HudHotkeyId, 0x4000 | 0x2 | 0x4, (uint)GameHudForm.ShortcutKey);
            if (wanted && !hudRegistered && !warnedHudShortcut)
            {
                warnedHudShortcut = true;
                // The caller also updates the monitoring line during this refresh.
                BeginInvoke(() =>
                    status.Text = $"{GameHudForm.ShortcutText} is unavailable (possibly used by another app)."
                );
            }
        }
        // While ShowWithoutActivation leaves keyboard input with Warcraft, Esc
        // needs a scoped registration too. Inside the HUD its editor handles Esc.
        SetHudEscape(hud != null && gameForeground);
    }

    IReadOnlyList<LobbyPlayer> HudPlayers(MenuSnapshot menu) =>
        menu.Phase switch
        {
            MenuPhase.Lobby => menu.LobbyPending ? [] : menuObserver.Players.Players,
            MenuPhase.Loading or MenuPhase.Playing => menuObserver.Players is { Players.Count: > 0 } roster
                ? roster.Players
                : menuObserver.ActiveGame?.Players ?? [],
            _ => [],
        };

    void SetHudEscape(bool wanted)
    {
        if (wanted == escapeWanted)
            return;
        escapeWanted = wanted;
        if (escapeRegistered)
            UnregisterHotKey(Handle, HudEscapeId);
        escapeRegistered = wanted && RegisterHotKey(Handle, HudEscapeId, 0x4000, (uint)Keys.Escape);
    }

    void ReleaseHudShortcuts()
    {
        if (foregroundHook != 0)
            UnhookWinEvent(foregroundHook);
        foregroundHook = 0;
        foregroundCallback = null;
        hudFocus?.Dispose();
        hudFocus = null;
        overlayResumePosted = false;
        hudForegroundPid = 0;
        SetHudEscape(false);
        if (hudRegistered)
            UnregisterHotKey(Handle, HudHotkeyId);
        hudWanted = hudRegistered = false;
    }

    internal GameHudForm CreateGameHud(PlayerNotesStore notes, Rectangle workArea, MatchHistoryStore? history)
    {
        var window = new GameHudForm(
            notes,
            workArea,
            history,
            settings.Presentation.HudShowsCard,
            settings.Presentation.HudOffset,
            showGuide: !settings.Presentation.HudGuideDismissed
        );
        window.GuideChanged += visible =>
        {
            settings.Presentation.HudGuideDismissed = !visible;
            try
            {
                SaveSettings();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                status.Text = "Could not save the HUD guide setting: " + error.Message;
            }
        };
        window.SetLocalSkill(settings.Presentation.LocalSkill);
        window.OffsetChanged += offset =>
        {
            settings.Presentation.HudOffset = offset;
            try
            {
                SaveSettings();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                status.Text = "Could not save the HUD position: " + error.Message;
            }
        };
        return window;
    }

    void HandleHudShortcut(bool escape)
    {
        nint foreground = GetForegroundWindow();
        int pid = ForegroundGamePid(foreground);
        bool inGame = pid != 0;
        if (!inGame && (hud == null || foreground != hud.Handle))
            return;
        if (hud != null)
        {
            if (escape)
                hud.Escape();
            else
                hud.Close();
            return;
        }
        if (escape || !settings.Presentation.HudShortcut)
            return;
        OpenGameHud(foreground, pid);
    }

    void EditRoomNote(BattleTag tag)
    {
        var game = LobbyGameWindow(GetForegroundWindow());
        if (game == 0 || menuObserver.CurrentRoom(observedGamePid) == null)
            return;
        if (hud == null)
            OpenGameHud(game, observedGamePid);
        if (hud is { IsDisposed: false } window)
        {
            ActivateWindow(window);
            window.EditCurrentNote(tag);
        }
    }

    void OpenGameHud(nint foreground, int pid)
    {
        try
        {
            playerNotes ??= new(Path.Combine(state, "players.json"));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            status.Text = "Player notes unavailable: " + error.Message;
            return;
        }
        hudGamePid = pid;
        hudGameWindow = foreground;
        var window = hud = CreateGameHud(playerNotes, Screen.FromHandle(foreground).WorkingArea, matchHistory);
        window.FormClosed += (_, _) =>
        {
            if (
                !preview
                && notifications
                && !servicesDisposed
                && window.IsHandleCreated
                && GetForegroundWindow() == window.Handle
                && hudGameWindow != 0
                && WindowPid(hudGameWindow) == hudGamePid
            )
                SetForegroundWindow(hudGameWindow);
        };
        window.Disposed += (_, _) =>
        {
            hud = null;
            SetHudEscape(false);
            hudGameWindow = 0;
            if (servicesDisposed)
                return;
            ConfigureBadge();
            // Closing can occur inside RefreshGameHud when Warcraft exits.
            // Re-evaluate after focus returns, outside that refresh.
            BeginInvoke(() =>
            {
                if (!servicesDisposed)
                    RefreshStatusDisplays();
            });
        };
        ConfigureBadge();
        RefreshStatusDisplays();
        if (!window.IsDisposed)
            window.Show();
    }
}
