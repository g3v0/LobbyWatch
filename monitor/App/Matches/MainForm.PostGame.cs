using System.Globalization;
using LobbyWatch;
using Wc3.SimpleApi;

internal sealed partial class MainForm
{
    PostGameSession? savedSession;
    bool savingSession;
    readonly List<(PostGameSession Game, long RetryAt, int Delay)> pendingSessions = [];

    async Task SavePendingSession(PostGameSession? latest, MatchHistoryStore store)
    {
        if (latest != null && !ReferenceEquals(latest, savedSession))
        {
            int found = pendingSessions.FindIndex(p => p.Game.Id == latest.Id);
            if (found >= 0)
            {
                var prior = pendingSessions[found];
                pendingSessions[found] = (latest, prior.RetryAt, prior.Delay);
            }
            else
            {
                if (pendingSessions.Count >= 32)
                {
                    pendingSessions.RemoveAt(0);
                    status.Text = "History storage unavailable. The oldest pending game could not be saved.";
                }
                pendingSessions.Add((latest, 0, 0));
            }
        }
        if (savingSession)
            return;
        int index = pendingSessions.FindIndex(p => p.RetryAt <= Environment.TickCount64);
        if (index < 0)
            return;
        var item = pendingSessions[index];
        savingSession = true;
        try
        {
            await Task.Run(() => store.RecordSession(item.Game), closing.Token);
            // A late scoreboard update may have replaced this session during the write.
            pendingSessions.RemoveAll(p => ReferenceEquals(p.Game, item.Game));
            if (ReferenceEquals(menuObserver.LastGame, item.Game))
                savedSession = item.Game;
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (closing.IsCancellationRequested)
                return;
            index = pendingSessions.FindIndex(p => p.Game.Id == item.Game.Id);
            int delay = Math.Clamp(item.Delay * 2, 5, 300);
            if (index >= 0)
                pendingSessions[index] = (pendingSessions[index].Game, Environment.TickCount64 + delay * 1000L, delay);
            if (item.Delay == 0)
                status.Text =
                    "Match history save failed. Check storage and permissions. Retrying automatically. "
                    + error.Message;
        }
        finally
        {
            savingSession = false;
        }
    }

    PostGameSession? LatestReviewSession => menuObserver.LastGame ?? matchHistory?.ObservedGames.LastOrDefault();

    (
        PostGameSession Session,
        MatchHistoryStore? History,
        long Revision,
        CultureInfo Culture,
        TimeZoneInfo Zone
    )? currentReviewKey;
    MatchReviewView? currentReview;

    MatchReviewView CurrentReview(PostGameSession session)
    {
        var history = matchHistory;
        // The history revision covers replay, scoreboard, save, map standing and owner changes.
        var key = (session, history, history?.Revision ?? -1, CultureInfo.CurrentCulture, TimeZoneInfo.Local);
        if (currentReviewKey == key && currentReview != null)
            return currentReview;

        var ledger = history?.Snapshot;
        string? owner = history?.Preferences.OwnBattleTag;
        var review = ledger?.FindObservedMatch(session) is { } match
            ? MatchReviewView.From(match, ledger, session, owner)
            : MatchReviewView.Waiting(
                session,
                history?.ObservedCounters(session),
                owner,
                history?.Standing(session),
                ledger
            );
        currentReviewKey = key;
        return currentReview = review;
    }

    PostGameReviewForm? postGameWindow;
    string reviewWindowKey = "",
        autoReviewedSession = "";
    DateTimeOffset lastPostGameImport;
    bool importingPostGame;

    void QueuePostGameUpdate()
    {
        if (closing.IsCancellationRequested || !IsHandleCreated)
            return;
        try
        {
            BeginInvoke(async () =>
            {
                if (closing.IsCancellationRequested)
                    return;
                try
                {
                    RefreshStatusDisplays();
                    await ObservePostGameReview();
                    RefreshStatusDisplays();
                }
                catch (Exception error)
                {
                    if (!closing.IsCancellationRequested)
                        status.Text = "Match review: " + error.Message;
                }
            });
        }
        catch (InvalidOperationException) when (closing.IsCancellationRequested || !IsHandleCreated) { }
    }

    async Task ObservePostGameReview()
    {
        if (preview || !settings.MonitoringEnabled || closing.IsCancellationRequested)
            return;
        var session = menuObserver.LastGame;
        if (matchHistory != null)
            await SavePendingSession(session, matchHistory);
        if (closing.IsCancellationRequested)
            return;
        var phase = menuObserver.Snapshot.Phase;
        if (phase is MenuPhase.Loading or MenuPhase.Playing)
        {
            if (postGameWindow?.Visible == true)
                postGameWindow.Hide();
            return;
        }
        if (session == null || DateTimeOffset.UtcNow - session.EndedUtc > TimeSpan.FromMinutes(2))
            return;
        if (autoReviewedSession != session.Id)
        {
            autoReviewedSession = session.Id;
            lastPostGameImport = default;
            if (settings.Presentation.PostGameReview && phase != MenuPhase.Lobby)
                OpenPostGameReview(automatic: true);
        }
        TimeSpan retry =
            DateTimeOffset.UtcNow - session.EndedUtc < TimeSpan.FromSeconds(10)
                ? TimeSpan.FromSeconds(1)
                : TimeSpan.FromSeconds(5);
        if (
            DateTimeOffset.UtcNow - lastPostGameImport >= retry
            && matchHistory != null
            && string.IsNullOrEmpty(matchHistory.Snapshot.FindObservedMatch(session)?.Match.ReplaySha256)
        )
            await ImportPostGameReplay(session);
    }

    async Task ImportPostGameReplay(PostGameSession session)
    {
        if (
            importingPostGame
            || replayHistory == null
            || matchHistory == null
            || replayHistory.Busy
            || closing.IsCancellationRequested
            || menuObserver.Snapshot.Phase is MenuPhase.Loading or MenuPhase.Playing
        )
            return;
        lastPostGameImport = DateTimeOffset.UtcNow;
        var options = matchHistory.Preferences;
        if (options.Folder.Length == 0)
            options.Folder = ReplayHistoryService.FindFolders().FirstOrDefault() ?? "";
        if (options.Folder.Length == 0)
            return;
        options.RecentCount = Math.Min(options.RecentCount, 20);
        importingPostGame = true;
        try
        {
            await replayHistory.ScanAsync(options, token: closing.Token, writtenSince: session.StartedUtc);
            if (!closing.IsCancellationRequested)
            {
                RefreshStatusDisplays();
                if (postGameWindow is { IsDisposed: false })
                    postGameWindow.RefreshReview();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!closing.IsCancellationRequested)
                status.Text = "Post-game replay import: " + error.Message;
        }
        finally
        {
            importingPostGame = false;
        }
    }

    internal MatchReviewView ReviewRatings(MatchReviewView view) => view.WithRatingHistory(matchHistory?.Snapshot);

    PlayerRatingHistoryStore? ReviewRatingHistory()
    {
        if (playerRatings == null && !reviewRatingsFailed)
        {
            try
            {
                playerRatings = new(Path.Combine(state, "player-ratings.json"));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                reviewRatingsFailed = true;
                status.Text = "Rating history unavailable: " + error.Message;
            }
        }
        return playerRatings;
    }

    bool reviewRatingsFailed;

    internal void OpenPostGameReview(
        ResolvedMatch? requested = null,
        bool automatic = false,
        PostGameSession? observedGame = null
    )
    {
        try
        {
            EnsureMatchHistory();
            playerNotes ??= new(Path.Combine(state, "players.json"));
            var session = observedGame ?? (requested == null ? LatestReviewSession : null);
            if (
                requested == null
                && observedGame == null
                && !automatic
                && session != null
                && matchHistory!.Snapshot.Matches.LastOrDefault() is { } newer
                && newer.Match.SavedUtc > session.EndedUtc.AddMinutes(2)
            )
            {
                requested = newer;
                session = null;
            }
            if (session == null && requested == null)
                requested = matchHistory!.Snapshot.Matches.OrderByDescending(m => m.Match.SavedUtc).FirstOrDefault();
            if (session == null && requested == null)
            {
                status.Text = "No match to review yet. Finish a game or import a saved replay from Matches.";
                return;
            }
            string key = session?.Id ?? requested!.Match.Id;
            if (
                postGameWindow is { IsDisposed: false } existing
                && key != reviewWindowKey
                && (requested == null || existing.DisplayedMatchId != requested.Match.Id)
            )
            {
                if (existing.HasUnsavedEdits)
                {
                    if (!automatic)
                        ShowReview(existing, automatic: false);
                    status.Text = "Save or finish the open player review before opening another match.";
                    return;
                }
                existing.Dispose();
                postGameWindow = null;
            }
            if (postGameWindow == null || postGameWindow.IsDisposed)
            {
                reviewWindowKey = key;
                MatchLedger? recordsLedger = null;
                string? recordsOwner = null;
                var records = new Dictionary<string, ReviewRecord>();
                MatchReviewView WithRecords(MatchReviewView view)
                {
                    var ledger = matchHistory!.Snapshot;
                    var owner = view.Players.FirstOrDefault(p => p.IsOwner);
                    BattleTag.TryParse(matchHistory.Preferences.OwnBattleTag, out var configured);
                    var self = owner == null ? configured : owner.Identity;
                    if (ledger != recordsLedger || self?.Key != recordsOwner)
                    {
                        records.Clear();
                        recordsLedger = ledger;
                        recordsOwner = self?.Key;
                    }
                    return view with
                    {
                        Players = view
                            .Players.Select(p =>
                            {
                                if (p.Identity is not { } tag)
                                    return p;
                                if (!records.TryGetValue(tag.Key, out var record))
                                    records[tag.Key] = record = ledger.PlayerRecord(tag, self);
                                return p with { Record = record };
                            })
                            .ToArray(),
                    };
                }
                MatchReviewView Read()
                {
                    if (session != null)
                        return CurrentReview(
                            menuObserver.LastGame is { } last && last.Id == session.Id ? last : session
                        );
                    var ledger = matchHistory!.Snapshot;
                    var match = ledger.Matches.FirstOrDefault(m => m.Match.Id == requested!.Match.Id) ?? requested!;
                    return MatchReviewView.From(
                        match,
                        ledger,
                        matchHistory.ObservedGames.LastOrDefault(g =>
                            ledger.FindObservedMatch(g)?.Match.Id == match.Match.Id
                        ),
                        matchHistory.Preferences.OwnBattleTag
                    );
                }
                // The review may show the last observed game before its history write completes.
                // Recheck on a new store revision or when the session becomes a replay.
                (long Revision, string Id, bool Saved)? destination = null;
                bool HasEvidence(string id)
                {
                    long revision = matchHistory!.Revision;
                    if (destination is { } prior && prior.Revision == revision && prior.Id == id)
                        return prior.Saved;
                    bool saved =
                        matchHistory.Snapshot.Matches.Any(m => m.Match.Id == id)
                        || matchHistory.ObservedGames.Any(g => g.Id == id);
                    destination = (revision, id, saved);
                    return saved;
                }
                postGameWindow = new(
                    playerNotes,
                    () => WithRecords(ReviewRatings(Read())),
                    OpenReviewHistory,
                    settings.Presentation.LocalSkill,
                    settings.Presentation.ReviewAlwaysOnTop,
                    HasEvidence,
                    settings.Presentation.AdvancedMode
                );
                RememberDividers(postGameWindow);
                postGameWindow.Activated += (_, _) =>
                    postGameWindow?.SetPinned(settings.Presentation.ReviewAlwaysOnTop);
            }
            ShowReview(postGameWindow, automatic);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            status.Text = "Match review unavailable: " + error.Message;
        }
    }

    void OpenReviewHistory(string id)
    {
        postGameWindow?.SetPinned(false);
        Restore();
        ShowMatchHistory();
        if (workspaces.GetValueOrDefault(WorkspaceId.History) is not MatchHistoryForm page)
            return;
        page.SelectMatch(id);
        // A pinned review yields the foreground while its history is being read.
        Form historyWindow = page.TopLevel ? page : this;
        historyWindow.Deactivate += RestoreReviewPin;
        void RestoreReviewPin(object? sender, EventArgs e)
        {
            historyWindow.Deactivate -= RestoreReviewPin;
            if (postGameWindow is { IsDisposed: false } review)
                review.SetPinned(settings.Presentation.ReviewAlwaysOnTop);
        }
    }

    void ShowReview(PostGameReviewForm window, bool automatic)
    {
        window.SetPinned(settings.Presentation.ReviewAlwaysOnTop);
        if (window.WindowState == FormWindowState.Minimized)
            window.WindowState = FormWindowState.Normal;
        window.Show();
        window.RaiseWithoutActivation();
        if (!automatic)
            ActivateWindow(window);
    }
}
