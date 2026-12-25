using System.ComponentModel;
using LobbyWatch;
using Wc3.SimpleApi;

internal sealed partial class MainForm
{
    // Values 0–3 are the saved lobby filters. The local-files page is temporary.
    enum HistoryView
    {
        AllLobbies = 0,
        JoinedOrPlayed = 1,
        Played = 2,
        JoinedOnly = 3,
        LocalFiles = 4,
    }

    static string HistoryCaption(HistoryView view) =>
        view switch
        {
            HistoryView.AllLobbies => "All lobbies",
            HistoryView.JoinedOrPlayed => "Joined",
            HistoryView.Played => "Played",
            HistoryView.JoinedOnly => "Joined, not played",
            HistoryView.LocalFiles => "Local map files",
            _ => throw new ArgumentOutOfRangeException(nameof(view)),
        };

    readonly WardComboBox historyScope = new() { Name = "LobbyHistoryScope", Width = 190 };

    // One list for the life of the window. Updates edit it in place (SyncRows).
    readonly BindingList<LobbyVisit> lobbyRows = new();
    readonly DataGridView lobbyGrid = new WardGrid
    {
        Name = "RecentLobbies",
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AutoGenerateColumns = false,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        MultiSelect = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
    };

    // The list's contents and the rules for one entry per lobby (LobbyVisits.cs).
    readonly LobbyVisits visits;
    (long Matches, long Visits)? replayVisitRevision;
    (long Revision, HistoryView Scope, string Search)? renderedVisits;
    (LobbyVisit Visit, IdentityRevision Revision)? renderedLobby;
    MapIdentityReport selectedFiles = MapIdentityReport.Empty;

    // The filter in effect: what was chosen, not the row an open list is highlighting.
    HistoryView HistoryFilter => (HistoryView)historyScope.ChosenIndex;
    bool LocalFiles => HistoryFilter == HistoryView.LocalFiles;
    LobbyVisit? SelectedVisit =>
        LocalFiles || showingCreateGame ? null : lobbyGrid.CurrentRow?.DataBoundItem as LobbyVisit;

    /// <summary>The user's saved record for a lobby's host, when the host is a full BattleTag that has one.</summary>
    PlayerNote? HostNote(string host) =>
        playerNotes != null
        && BattleTag.TryParse(GameText.Plain(host), out var tag)
        && tag != null
        && !HostOwner.IsOwner(tag)
            ? playerNotes.Find(tag)
            : null;

    void SaveHostHistory()
    {
        try
        {
            RefreshVisitStates();
            if (!closing.IsCancellationRequested && !menuObserver.Snapshot.SuspendAutomatic)
                hostHistory.Reassess(official.Snapshot, reputation.Value);
            hostHistory.Save(HostOwner, (listing, sha1) => StateFor(listing.MapFile, sha1, listing.MapName).Kind);
        }
        catch (IOException error)
        {
            status.Text = "Could not save host history. " + error.Message;
        }
    }

    HostSummary HostingFor(string raw) => HostingFor(raw, settings.Presentation.HostWarnings);

    HostWarning OverlayHostMark(string raw) =>
        HostingFor(raw, settings.Presentation.HostWarnings, iconOnly: true).Warning;

    HostSummary HostingFor(string raw, HostWarningSettings? overlay, bool iconOnly = false)
    {
        if (!BattleTag.TryParse(GameText.Plain(raw), out var tag) || tag == null || HostOwner.IsOwner(tag))
            return default;
        EnsurePlayerNotes();
        var note = playerNotes?.Find(tag);
        // With warnings off, painting a list of icons only needs the user's notes.
        var record = iconOnly && overlay is { Enabled: false } ? default : hostHistory.For(tag);
        return overlay == null ? new(record, note?.Avoid == true) : HostSummary.ForOverlay(record, note, overlay);
    }

    /// <summary>A saved record in a line: Avoid, the user's 1–5 rating, the note.</summary>
    internal static string NoteSummary(PlayerNote note, string separator = " · ") =>
        string.Join(
            separator,
            new[]
            {
                note.Avoid ? "Avoid" : "",
                note.PersonalRating is int rating ? $"{rating}/5" : "",
                note.Note.ReplaceLineEndings(" ").Trim(),
            }.Where(part => part.Length > 0)
        );

    internal static void PaintPlayerName(
        DataGridViewCellPaintingEventArgs e,
        string name,
        PlayerNote? note,
        bool includeRating,
        bool owner = false,
        bool showOwnerLabel = false,
        int? colorIndex = null,
        HostWarning hostMark = HostWarning.None
    )
    {
        e.PaintBackground(e.ClipBounds, true);
        e.Handled = true;
        var player = LobbyCard.Player(name, note, includeRating, owner, showOwnerLabel);
        if (hostMark != HostWarning.None)
            player = player with { HostMark = hostMark };
        var bounds = WardRosterPaint.DrawPlayerColor(e.Graphics!, Rectangle.Inflate(e.CellBounds, -8, 0), colorIndex);
        player.Draw(e.Graphics!, bounds, (int)e.Graphics!.DpiX);
    }

    long renderedHostNotes = -1,
        renderedHostHistory = -1;
    ListingActivity? renderedActivity;
    PlayerOwner renderedHostOwner;
    PlayerOwner HostOwner => PlayerOwner.Resolve(menuObserver.Players.Players, matchHistory?.Preferences.OwnBattleTag);

    readonly record struct LobbyCardKey(
        LobbyVisit Visit,
        VisitState State,
        PlayerNote? Note,
        bool Owner,
        DateTime Day,
        PlayedTimeDisplay Time,
        string? Result,
        HostRecord Host
    );

    Dictionary<string, LobbyCard> lobbyCards = [];
    Dictionary<string, (LobbyCardKey Key, LobbyCard Card)> lobbyCardCache = [];
    Dictionary<string, ResolvedMatch> cardGames = [];
    Dictionary<string, PostGameSession> cardSessions = [];
    (
        long Visits,
        long Notes,
        PlayerOwner Owner,
        DateTime Day,
        long State,
        PlayedTimeDisplay Time,
        long Matches,
        long Hosts
    )? cardRevision;

    void SetupLobbyGrid()
    {
        AppTheme.Grid(lobbyGrid);
        lobbyGrid.ColumnHeadersVisible = false;
        lobbyGrid.CellBorderStyle = DataGridViewCellBorderStyle.None;
        void FitCards()
        {
            int width = lobbyGrid.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
            int height = LobbyCard.RowHeight(width, lobbyGrid.DeviceDpi);
            if (lobbyGrid.RowTemplate.Height == height)
                return;
            lobbyGrid.RowTemplate.Height = height;
            foreach (DataGridViewRow row in lobbyGrid.Rows)
                row.Height = height;
        }
        FitCards();
        lobbyGrid.ClientSizeChanged += (_, _) => FitCards();
        lobbyGrid.DpiChangedAfterParent += (_, _) => FitCards();
        lobbyGrid.Columns.Add(
            new DataGridViewTextBoxColumn
            {
                Name = "LobbyCard",
                HeaderText = "Lobby",
                DataPropertyName = "Name",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            }
        );
        lobbyGrid.CellPainting += (_, e) =>
        {
            if (
                e.RowIndex < 0
                || e.ColumnIndex != 0
                || lobbyGrid.Rows[e.RowIndex].DataBoundItem is not LobbyVisit visit
                || !lobbyCards.TryGetValue(visit.Id, out var card)
            )
                return;
            e.PaintBackground(e.ClipBounds, false);
            card.Draw(
                e.Graphics!,
                e.CellBounds,
                lobbyGrid.DeviceDpi,
                (e.State & DataGridViewElementStates.Selected) != 0
            );
            e.Handled = true;
        };
        // Resolve the addressed row when help is opened, including rows that have never been painted.
        ControlHelp.SetGridDetail(lobbyGrid, (row, column) =>
            column == 0
            && row >= 0
            && row < lobbyGrid.Rows.Count
            && lobbyGrid.Rows[row].DataBoundItem is LobbyVisit visit
                ? lobbyCards.GetValueOrDefault(visit.Id)?.HelpText
                : null
        );
        lobbyGrid.CurrentCellChanged += (_, _) =>
        {
            if (!rebinding && !LocalFiles)
            {
                ShowSelected();
                RefreshQuickPlayers();
            }
        };
        lobbyGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                ShowSelectionDetails();
        };
        lobbyGrid.DataSource = lobbyRows;
        historyScope.ChosenChanged += (_, _) =>
        {
            RefreshRows();
            RefreshQuickPlayers();
            if (!preview && !LocalFiles && settings.Presentation.LobbyHistoryScope != (int)HistoryFilter)
            {
                settings.Presentation.LobbyHistoryScope = (int)HistoryFilter;
                try
                {
                    SaveSettings();
                }
                catch (IOException error)
                {
                    status.Text = error.Message;
                }
            }
        };
    }

    void SaveVisit(LobbyVisit visit, bool focus = false) => visits.Save(visit, focus);

    static string Prefer(string current, string prior) => LobbyVisits.Prefer(current, prior);

    void QueueLobbyObservation(MenuActivityView view, DateTimeOffset now)
    {
        if (closing.IsCancellationRequested || !IsHandleCreated)
            return;
        long queued = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            BeginInvoke(() =>
            {
                if (closing.IsCancellationRequested || !settings.MonitoringEnabled)
                    return;
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                if (view.Menu.Phase == MenuPhase.Lobby)
                    menuObserver.Timings?.Record(OverlayEvent.LobbyQueue, queued);
                // Drop the list before doing any history or file work. A
                // queued event must not clear a newer, already validated list.
                if (view.Menu.Phase != MenuPhase.Browser)
                    lobbyOverlay?.ClearIfRetired();
                ScheduleScoreboardPoll();
                ObserveLobby(view, now);
                // Keep every visit in order. Only the current observer view can drive
                // the live card, badge and file checks when the UI dequeues this update.
                RefreshStatusDisplays(previewMenuView ?? menuObserver.GetActivityView(true), recordLobby: false);
                if (view.Menu.Phase == MenuPhase.Lobby)
                    menuObserver.Timings?.Record(OverlayEvent.LobbyUpdate, started);
            });
        }
        catch (InvalidOperationException) when (closing.IsCancellationRequested || !IsHandleCreated) { }
    }

    void ObserveLobby(MenuActivityView view, DateTimeOffset now) =>
        visits.Observe(view, settings.Observation.FollowHighlightedLobby, now, settings.MapsFolder);

    void ImportPlayedLobbies()
    {
        if (matchHistory == null || replayVisitRevision == (matchHistory.Revision, visits.PlayedRevision))
            return;
        long revision = matchHistory.Revision;
        visits.ImportPlayed(matchHistory.ObservedGames, matchHistory.Snapshot, matchHistory.Preferences.OwnBattleTag);
        replayVisitRevision = (revision, visits.PlayedRevision);
    }

    void RenderLobbyGrid()
    {
        RefreshVisitStates();
        lobbyGrid.SetVisible(!LocalFiles);
        grid.SetVisible(LocalFiles);
        if (LocalFiles)
        {
            RenderHistoryChrome();
            return;
        }
        var owner = HostOwner;
        var day = localToday();
        var playedTime = settings.Presentation.PlayedTime;
        var revision = (
            visits.Revision,
            playerNotes?.Revision ?? -1,
            owner,
            day,
            visitStateRevision,
            playedTime,
            Matches: matchHistory?.Revision ?? -1,
            hostHistory.Revision
        );
        if (cardRevision != revision)
        {
            if (cardRevision?.Matches != revision.Matches)
            {
                cardGames = matchHistory?.Snapshot.Matches.ToDictionary(g => g.Match.Id) ?? [];
                cardSessions = matchHistory?.ObservedGames.ToDictionary(s => s.Id) ?? [];
            }
            var next = new Dictionary<string, LobbyCard>(visits.All.Count);
            var nextCache = new Dictionary<string, (LobbyCardKey Key, LobbyCard Card)>(visits.All.Count);
            var configuredOwner = matchHistory?.Preferences.OwnBattleTag;
            foreach (var visit in visits.All)
            {
                BattleTag.TryParse(GameText.Plain(visit.Host), out var host);
                bool self = owner.IsOwner(host);
                var result = LobbyCard.PersonalResult(visit, cardGames, cardSessions, configuredOwner);
                var state = StateFor(visit);
                var note = self || host == null ? null : playerNotes?.Find(host);
                var hostRecord = self || host == null ? default : hostHistory.For(host);
                var cardKey = new LobbyCardKey(visit, state, note, self, day, playedTime, result, hostRecord);
                var card =
                    lobbyCardCache.TryGetValue(visit.Id, out var cached) && cached.Key == cardKey
                        ? cached.Card
                        : LobbyCard.From(visit, state, note, self, day, playedTime, result, hostRecord);
                next.Add(visit.Id, card);
                nextCache.Add(visit.Id, (cardKey, card));
            }
            var previous = lobbyCards;
            lobbyCards = next;
            lobbyCardCache = nextCache;
            cardRevision = revision;
            foreach (DataGridViewRow row in lobbyGrid.Rows)
                if (
                    row.DataBoundItem is LobbyVisit visit
                    && previous.GetValueOrDefault(visit.Id) != next.GetValueOrDefault(visit.Id)
                )
                    lobbyGrid.InvalidateRow(row.Index);
        }
        var key = (visits.Revision, HistoryFilter, search.Text);
        if (renderedVisits != key)
        {
            renderedVisits = key;
            var inScope = visits
                .All.Where(v =>
                    HistoryFilter switch
                    {
                        HistoryView.JoinedOrPlayed => v.WasJoined,
                        HistoryView.Played => v.Stage == LobbyVisitStage.Played,
                        HistoryView.JoinedOnly => v.Stage == LobbyVisitStage.Joined,
                        _ => true,
                    }
                )
                .ToList();
            lobbiesInScope = inScope.Count;
            var rows = inScope
                .Where(v =>
                    new[] { v.LobbyName, v.Host, v.MapName, v.MapFile, v.Sha1, v.ReplayMapSha1 }.Any(s =>
                        s.Contains(search.Text, StringComparison.OrdinalIgnoreCase)
                    )
                )
                .OrderByDescending(v => v.SeenUtc)
                .ToList();
            string focus = visits.TakeFocus();
            rebinding = true;
            try
            {
                // A lobby the game has just moved to takes the selection;
                // otherwise the selected row and the scroll position stay.
                lobbyGrid.SyncRows(
                    lobbyRows,
                    rows,
                    visit => visit.Id,
                    focus.Length > 0 && quickPlayers?.IsEditing != true ? focus : null
                );
            }
            finally
            {
                rebinding = false;
            }
        }
        RenderHistoryChrome();
    }

    (int Shown, int Total, bool Checking) localFiles;
    int lobbiesInScope;
    bool? emptyShown;

    /// <summary>
    /// Update the count and empty state once per refresh for the active history view.
    /// Writing both views in turn causes the controls beside the text to move.
    /// </summary>
    void RenderHistoryChrome()
    {
        bool local = LocalFiles;
        int shown = local ? localFiles.Shown : lobbyGrid.Rows.Count,
            total = local ? localFiles.Total : lobbiesInScope;
        string noun;
        if (local)
            noun = total == 1 ? "file" : "files";
        else
            noun = total == 1 ? "lobby" : "lobbies";
        historyCount.Text = shown == total ? $"{total} {noun}" : $"{shown} of {total} {noun}";
        string empty;
        if (!local)
            empty =
                total > 0 ? "No matching lobbies.\n\nTry another search, or press Escape to clear it."
                : !settings.MonitoringEnabled
                    ? "Monitoring is paused.\n\nChoose Resume monitoring to follow Warcraft III lobbies, or open Check folder to verify downloaded maps."
                : HistoryFilter != HistoryView.AllLobbies
                    ? $"No {HistoryCaption(HistoryFilter).ToLowerInvariant()} lobbies recorded yet.\n\nSwitch the filter to All lobbies or join a game in Warcraft III."
                : "No lobbies recorded yet.\n\nOpen Warcraft III to follow lobbies automatically, or open Check folder to verify downloaded maps.";
        else if (localFiles.Checking)
            empty = "Checking the selected map…";
        else if (maps.Count == 0)
            empty = "No map files yet.\n\nOpen Warcraft III and join a lobby to see its map file here.";
        else
            empty = "No matching files.\n\nTry another search, or press Escape to clear it.";
        if (emptyHistory.Text != empty)
            emptyHistory.Text = empty;
        viewVisitPlayers.SetVisible(!settings.Presentation.AdvancedMode && !local && !showingCreateGame);
        bool firstUse =
            HistoryFilter == HistoryView.AllLobbies
            && search.TextLength == 0
            && !showingCreateGame
            && !settings.Presentation.AdvancedMode
            && watcher == null
            && visits.All.Count == 0
            && maps.Count == 0;
        gettingStarted?.SetVisible(firstUse);
        historyList?.SetVisible(!firstUse);
        bool nothing = shown == 0;
        if (nothing != emptyShown)
        {
            emptyShown = nothing;
            emptyHistory.SetVisible(nothing);
            if (nothing)
                emptyHistory.BringToFront();
        }
    }

    void ShowLobbySelection()
    {
        if (showingCreateGame)
        {
            ShowSelected();
            return;
        }
        shownDetails = null;
        var visit = SelectedVisit;
        var now = DateTime.UtcNow;
        var revision = visit == null ? default : IdentityRevisionAt(now);
        ListingActivity? activity =
            visit != null && visits.ListingFor(visit) is { } listing ? hostHistory.ActivityFor(listing) : null;
        bool LobbyDetailsChanged()
        {
            if (renderedLobby != (visit, revision))
                return true;
            return renderedHostNotes != (playerNotes?.Revision ?? -1)
                || renderedHostOwner != HostOwner
                || renderedHostHistory != hostHistory.Revision;
        }

        if (visit == null)
        {
            renderedLobby = null;
            selectedFiles = MapIdentityReport.Empty;
            evidenceTitle = "Lobby details";
            SetSelectionText("Select a lobby to inspect its map.");
            evidenceView.SetDocument([
                new EvidenceTitle("Lobby details"),
                new EvidenceText("Select a lobby to see its map, local files and publisher checks."),
            ]);
        }
        else if (LobbyDetailsChanged())
        {
            if (renderedLobby?.Visit.Id != visit.Id && evidenceView.Parent is ScrollableControl pane)
                pane.AutoScrollPosition = Point.Empty;
            renderedHostOwner = HostOwner;
            renderedHostNotes = playerNotes?.Revision ?? -1;
            renderedHostHistory = hostHistory.Revision;
            renderedActivity = activity;
            renderedLobby = (visit, revision);
            selectedFiles = ResolveLobbyIdentity(
                revision,
                now,
                visit.MapFile,
                VisitDigest(visit),
                ObservedVisitFile(visit),
                visit.MapName,
                hashFromReplay: visit.Sha1.Length == 0 && VisitDigest(visit).Length > 0
            );
            bool joined = visit.WasJoined;
            var verdict = AssessLobbyMap(selectedFiles, joined);
            var result = verdict.Display;
            evidenceTitle = visit.Name;
            string caption = StateFor(visit).Verdict;
            string description = joined
                ? JoinedFileDescription(selectedFiles, visit.BeforeJoin, "\r\n", history: true)
                : selectedFiles.Describe("\r\n", history: true);
            if (joined && visit.GameReportedPath.Length > 0 && selectedFiles.FileInUse == null)
                description = "Path reported by Warcraft: " + visit.GameReportedPath + "\r\n" + description;
            string lobbyDetails =
                visit.Name
                + "\r\n"
                + SelectedLobbyDisplay.Context(visit.MapName, visit.Host)
                + "\r\n\r\n"
                + GameText.Plain(description)
                + "\r\n"
                + MapFlagText.Joined(selectedFiles.Flags)
                + "\r\n\r\n"
                + caption
                + "\r\n"
                + (joined && selectedFiles.AdvertisedSha1.Length == 0 ? verdict.Reason : result.EvidenceDetail);
            SetSelectionText(lobbyDetails, identity: selectedFiles);
            evidenceView.SetDocument(LobbyPage(selectedFiles, visit, verdict, activity));
        }
        else if (activity is { } updated && renderedActivity != updated)
        {
            // A count or time change doesn't require another identity lookup or file scan.
            renderedActivity = updated;
            evidenceView.SetDocument(
                evidenceView.Document.Select(block =>
                    block is EvidenceField { Label: "Listing" } field
                        ? field with
                        {
                            Value = ListingDisplayRow.ActivityText(updated),
                        }
                        : block
                )
            );
        }
        UpdateActionAvailability();
    }

    void SelectLocalFile(string path)
    {
        ShowMonitor(!settings.Presentation.AdvancedMode);
        historyScope.SelectedIndex = (int)HistoryView.LocalFiles;
        SelectPath(path);
    }
}
