using LobbyWatch;
using Wc3.SimpleApi;

internal sealed partial class MainForm
{
    Control? quickPlayers;
    readonly TabPage playersTab = new("Players")
    {
        Name = "PlayersTab",
        BackColor = AppTheme.Surface,
        Padding = new(10, 10, 10, 6),
    };
    readonly System.ComponentModel.BindingList<QuickPlayer> quickRows = new();
    readonly Panel quickList = new() { Dock = DockStyle.Fill };
    readonly Panel quickEditor = new() { Dock = DockStyle.Fill, Visible = false };
    readonly TextBox quickNote = new()
    {
        Name = "QuickNote",
        AccessibleName = "Private note",
        PlaceholderText = "Private note",
        Multiline = true,
        MaxLength = 4000,
        Dock = DockStyle.Fill,
    };
    readonly WardComboBox quickRating = new()
    {
        Name = "QuickRating",
        AccessibleName = "Your rating",
        Font = AppTheme.Body,
    };
    readonly WardToggle quickAvoid = new()
    {
        Name = "QuickAvoid",
        Text = "Avoid",
        AutoSize = true,
    };
    readonly WardText quickIdentity = new() { Dock = DockStyle.Top, Height = 28 };
    BattleTag? quickEditing;
    string? quickVersion;
    Control quickInput = null!,
        quickAction = null!;
    string quickPlayerHeading = "Player";
    const string NoRecordedPlayers = "No players were recorded for this game.";
    readonly TextBox quickSearch = new()
    {
        Name = "QuickPlayerSearch",
        PlaceholderText = "Find a BattleTag…",
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None,
    };
    readonly DataGridView quickRoster = new WardGrid()
    {
        Name = "QuickPlayers",
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AutoGenerateColumns = false,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        RowHeadersVisible = false,
        ColumnHeadersVisible = true,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
    };
    readonly Label quickContext = AppTheme.Label("", AppTheme.Small, AppTheme.Muted);
    readonly WardCard quickEmptyCard = new() { Dock = DockStyle.Fill, BackColor = AppTheme.Inset };
    readonly Label quickEmpty = AppTheme.Label(NoRecordedPlayers, AppTheme.Strong, AppTheme.Ink);
    WardButton quickEmptyAction = null!;
    bool? quickEmptyActionPaused;

    readonly record struct QuickRevisionKey(
        bool Simple,
        bool CurrentOnly,
        bool MonitoringEnabled,
        string? QuickVisit,
        long RosterRevision,
        MenuPhase Phase,
        string? ActiveId,
        string? RecentId,
        int? RecentWinner,
        long? MatchRevision,
        long? NotesRevision,
        string Query,
        bool Historical,
        string? SelectedId,
        string? SelectedStage,
        string? SelectedSessionId,
        string? SelectedReplayId
    );

    QuickRevisionKey? quickRevision;
    bool quickNotesFailed;
    string? quickEditorVisit,
        quickVisit;

    sealed record QuickDraft(string Note, int Rating, bool Avoid, string? Version);

    QuickDraft? initialQuickRecord;
    readonly Dictionary<string, QuickDraft> quickDrafts = new();
    bool quickHistoryFailed;

    sealed record QuickPlayer(
        string Name,
        BattleTag? Identity,
        bool Avoid,
        bool IsOwner,
        int? Rating,
        string Team,
        string TeamResult,
        string Result,
        int? ColorIndex,
        string Note,
        string Elo,
        bool LastElo,
        string EloHelp
    )
    {
        internal bool Compact { get; init; }
        internal bool StartsTeam { get; init; }
        internal int TeamIndex { get; init; }
        internal int? Slot { get; init; }
        internal bool Empty { get; init; }
        internal bool Editable { get; init; }
        public string Summary =>
            Empty
                ? WardRosterPaint.WithColorName($"Empty\n{Team}", ColorIndex)
                : string.Join(
                    "\n",
                    new[]
                    {
                        Name,
                        WardRosterPaint.WithColorName(
                            string.Join(" · ", new[] { Team, Result }.Where(s => s.Length > 0)),
                            ColorIndex
                        ),
                        IsOwner ? "(You)" : "",
                        Avoid ? "Avoid" : "",
                        Rating is int n ? $"{n}/5" : "",
                        Elo.Length > 0 ? (LastElo ? "Last ELO " : "Game ELO ") + Elo : "ELO unavailable",
                        Note,
                        EloHelp,
                    }.Where(s => s.Length > 0)
                );
    }

    Control BuildQuickPlayers()
    {
        var card = new Panel
        {
            Name = "PlayerLookup",
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = AppTheme.Surface,
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            Margin = Padding.Empty,
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new(SizeType.AutoSize));
        quickContext.AutoSize = true;
        quickContext.Margin = new(3, 2, 0, 0);
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(quickContext, 0, 2);
        layout.SetColumnSpan(quickContext, 2);
        quickInput = AppTheme.ClearableSearchField(quickSearch, "ClearQuickSearch");
        quickInput.MinimumSize = new(1, 36);
        layout.Controls.Add(quickInput, 0, 0);
        quickSearch.TextChanged += (_, _) => RefreshQuickPlayers();
        quickRoster.Columns.Add(
            new DataGridViewTextBoxColumn
            {
                CellTemplate = new QuickPlayerCell(),
                DataPropertyName = nameof(QuickPlayer.Summary),
                SortMode = DataGridViewColumnSortMode.NotSortable,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            }
        );
        quickRoster.DataSource = quickRows;
        AppTheme.Grid(quickRoster);
        quickRoster.ColumnHeadersHeight = Math.Max(
            AppTheme.ChipFont.Height + quickRoster.LogicalToDeviceUnits(8),
            quickRoster.LogicalToDeviceUnits(26)
        );
        quickRoster.BackgroundColor = AppTheme.Rail;
        quickRoster.CellBorderStyle = DataGridViewCellBorderStyle.None;
        quickRoster.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
        quickRoster.CellPainting += (_, e) =>
        {
            if (e.ColumnIndex < 0)
                return;
            if (e.RowIndex == -1)
                DrawQuickHeadings(
                    e.Graphics!,
                    e.CellBounds,
                    quickRoster.DeviceDpi,
                    !settings.Presentation.AdvancedMode,
                    quickPlayerHeading
                );
            else if (quickRoster.Rows[e.RowIndex].DataBoundItem is QuickPlayer row)
                LayoutQuickPlayer(
                    row,
                    e.CellBounds,
                    quickRoster.DeviceDpi,
                    e.Graphics,
                    e.State.HasFlag(DataGridViewElementStates.Selected)
                );
            else
                return;
            e.Handled = true;
        };
        QuickPlayer? PencilAt(DataGridViewCellMouseEventArgs e)
        {
            if (
                e.RowIndex < 0
                || e.RowIndex >= quickRoster.RowCount
                || e.ColumnIndex != 0
                || quickRoster.Rows[e.RowIndex].DataBoundItem is not QuickPlayer { Compact: true, Editable: true } row
            )
                return null;
            var bounds = new Rectangle(0, 0, quickRoster.Columns[0].Width, quickRoster.Rows[e.RowIndex].Height);
            return QuickEditBounds(bounds, row.StartsTeam, quickRoster.DeviceDpi).Contains(e.Location) ? row : null;
        }
        quickRoster.CellMouseMove += (_, e) =>
            quickRoster.Cursor = PencilAt(e) != null ? Cursors.Hand : Cursors.Default;
        quickRoster.CellMouseLeave += (_, _) => quickRoster.Cursor = Cursors.Default;
        quickRoster.CellMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && PencilAt(e) is { } row)
                EditQuickPlayer(row);
        };
        quickRoster.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && quickRoster.Rows[e.RowIndex].DataBoundItem is QuickPlayer row)
                EditQuickPlayer(row);
        };
        quickRoster.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && quickRoster.CurrentRow?.DataBoundItem is QuickPlayer row)
            {
                EditQuickPlayer(row);
                e.Handled = true;
            }
        };
        var body = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        body.Controls.Add(quickRoster);
        WardScrollTrack.Attach(quickRoster);
        quickEmpty.TextAlign = ContentAlignment.MiddleCenter;
        quickEmpty.AutoSize = true;
        quickEmpty.Dock = DockStyle.Fill;
        quickEmpty.BackColor = AppTheme.Inset;
        quickEmpty.Padding = new(16, quickEmpty.LogicalToDeviceUnits(42), 16, 8);
        quickEmpty.Paint += (_, e) =>
        {
            int size = quickEmpty.LogicalToDeviceUnits(28);
            int top = Math.Max(4, quickEmpty.LogicalToDeviceUnits(6));
            WardPaint.Icon(
                e.Graphics,
                WardIcon.Players,
                new((quickEmpty.Width - size) / 2, top, size, size),
                AppTheme.Info
            );
        };
        quickEmptyAction = Button("Check downloaded maps…", () =>
        {
            if (!settings.MonitoringEnabled)
                ToggleMonitoring();
            else
                ShowFolderCheck();
        });
        quickEmptyAction.Name = "QuickEmptyAction";
        quickEmptyAction.Anchor = AnchorStyles.None;
        quickEmptyAction.Margin = new(0, 6, 0, 0);
        quickEmptyAction.Visible = false;
        var emptyLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.Inset,
            ColumnCount = 1,
            RowCount = 4,
            Margin = Padding.Empty,
        };
        emptyLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        emptyLayout.RowStyles.Add(new(SizeType.Percent, 50));
        emptyLayout.RowStyles.Add(new(SizeType.AutoSize));
        emptyLayout.RowStyles.Add(new(SizeType.AutoSize));
        emptyLayout.RowStyles.Add(new(SizeType.Percent, 50));
        emptyLayout.Controls.Add(quickEmpty, 0, 1);
        emptyLayout.Controls.Add(quickEmptyAction, 0, 2);
        quickEmptyCard.Controls.Add(emptyLayout);
        body.Controls.Add(quickEmptyCard);
        layout.Controls.Add(body, 0, 1);
        layout.SetColumnSpan(body, 2);
        var open = quickAction = Button("", () =>
        {
            if (quickRoster.CurrentRow?.DataBoundItem is QuickPlayer row)
                EditQuickPlayer(row);
        });
        open.AccessibleName = "Edit player";
        ControlHelp.Set(open, "Edit player", "Edit the selected player's private note, rating and Avoid flag.");
        quickRoster.CurrentCellChanged += (_, _) =>
            open.Enabled = quickRoster.CurrentRow?.DataBoundItem is QuickPlayer { Editable: true };
        open.Enabled = false;
        ((WardButton)open).Symbol = WardIcon.Edit;
        open.Dock = DockStyle.Fill;
        open.AutoSize = true;
        open.Margin = new(0, 3, 0, 3);
        layout.Controls.Add(open, 1, 0);
        quickList.Controls.Add(layout);
        card.Controls.Add(quickList);
        quickRating.AddPersonalRatings(" / ");
        quickRating.Width =
            quickRating.Items.Cast<string>().Max(value => TextRenderer.MeasureText(value, quickRating.Font).Width)
            + quickRating.LogicalToDeviceUnits(52);
        quickRating.ChosenChanged += (_, _) => WardRosterPaint.NoteInk(quickNote, quickRating.ChosenIndex);
        var fields = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        fields.Controls.AddRange([quickRating, quickAvoid]);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        var save = Button("Save player", SaveQuickPlayer);
        AppTheme.Button(save, primary: true);
        actions.Controls.Add(save);
        actions.Controls.Add(Button("Cancel", () =>
            {
                CloseQuickEditor();
                RefreshQuickPlayers();
            }));
        var noteFrame = new WardCard { Dock = DockStyle.Fill, Padding = new(10) };
        quickNote.BorderStyle = BorderStyle.None;
        noteFrame.Controls.Add(quickNote);
        var caption = AppTheme.Label("Private note", AppTheme.Small, AppTheme.Muted);
        caption.Dock = DockStyle.Top;
        caption.Height = caption.Font.Height + LogicalToDeviceUnits(10);
        quickEditor.Controls.AddRange([noteFrame, caption, fields, quickIdentity, actions]);
        card.Controls.Add(quickEditor);
        return card;
    }

    void EditQuickPlayer(QuickPlayer row)
    {
        if (!row.Editable || row.Identity == null || playerNotes == null)
            return;
        var saved = playerNotes.Find(row.Identity);
        quickEditing = row.Identity;
        quickEditorVisit = quickVisit;
        bool restoring = quickDrafts.TryGetValue(row.Identity.Key, out var draft);
        quickVersion = restoring ? draft!.Version : saved?.Version;
        initialQuickRecord = new(saved?.Note ?? "", saved?.PersonalRating ?? 0, saved?.Avoid ?? false, saved?.Version);
        quickIdentity.SetRuns(WardText.Player(row.Name));
        quickRating.SelectedIndex = draft?.Rating ?? saved?.PersonalRating ?? 0;
        quickAvoid.Checked = draft?.Avoid ?? saved?.Avoid ?? false;
        quickNote.Text = draft?.Note ?? saved?.Note ?? "";
        WardRosterPaint.NoteInk(quickNote, quickRating.ChosenIndex);
        quickList.SetVisible(false);
        quickEditor.SetVisible(true);
        quickEditor.BringToFront();
        quickNote.Focus();
    }

    void SaveQuickPlayer()
    {
        if (
            quickEditing == null
            || playerNotes == null
            || !quickRows.Any(r => r.Identity == quickEditing && !r.IsOwner)
            || HostOwner.IsOwner(quickEditing)
        )
            return;
        playerNotes.SaveWithRating(
            quickEditing,
            quickNote.Text,
            quickAvoid.Checked,
            quickRating.ChosenIndex > 0 ? quickRating.ChosenIndex : null,
            quickVersion
        );
        CloseQuickEditor();
        RefreshQuickPlayers();
    }

    void CloseQuickEditor()
    {
        if (quickEditing != null)
            quickDrafts.Remove(quickEditing.Key);
        quickEditing = null;
        quickRevision = null;
        quickEditor.SetVisible(false);
        quickList.SetVisible(true);
    }

    void RefreshQuickPlayers() =>
        RefreshQuickPlayers(
            (previewMenuView?.Menu ?? menuObserver.Snapshot).Phase,
            menuObserver.Players,
            menuObserver.ActiveGame,
            LatestReviewSession,
            SelectedVisit
        );

    void EnsurePlayerNotes()
    {
        if (playerNotes == null && !quickNotesFailed)
        {
            try
            {
                playerNotes = new(Path.Combine(state, "players.json"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                quickNotesFailed = true;
                foreach (var target in new Control[] { quickRoster, quickContext, quickEmpty })
                    ControlHelp.Set(
                        target,
                        "Saved notes unavailable",
                        error.Message + " The original file has been kept."
                    );
            }
        }
    }

    void EnsureVisitHistory(LobbyVisit selected)
    {
        if (
            selected.WasJoined
            && (selected.SessionId.Length > 0 || selected.ReplayId.Length > 0)
            && matchHistory == null
            && !quickHistoryFailed
        )
        {
            try
            {
                EnsureMatchHistory();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                quickHistoryFailed = true;
                status.Text = "Match history unavailable: " + error.Message;
            }
        }
    }

    MatchReviewView? RecordedVisit(LobbyVisit selected)
    {
        if (!selected.WasJoined || matchHistory == null)
            return null;
        var session = matchHistory.ObservedGames.FirstOrDefault(g => g.Id == selected.SessionId);
        var ledger = matchHistory.Snapshot;
        var replay = ledger.Matches.FirstOrDefault(m => m.Match.Id == selected.ReplayId)
            ?? (session == null ? null : ledger.FindObservedMatch(session));
        if (replay != null)
            return MatchReviewView.From(replay, ledger, session, matchHistory.Preferences.OwnBattleTag);
        return session == null ? null : CurrentReview(session);
    }

    IEnumerable<EvidenceBlock> VisitRoster(LobbyVisit visit)
    {
        EnsureVisitHistory(visit);
        var recorded = RecordedVisit(visit);
        var players = new List<(string Team, string Name)>();
        if (recorded != null)
            players.AddRange(recorded.Players.Select(p => (recorded.TeamLabel(p.Team), p.Name)));
        else if (visit.Id == visits.CurrentId && visit.WasJoined && settings.MonitoringEnabled)
            players.AddRange(
                HudPlayers(previewMenuView?.Menu ?? menuObserver.Snapshot)
                    .OrderBy(p => p.Team)
                    .ThenBy(p => p.Slot)
                    .Select(p => (p.IsObserver ? "Observer" : MatchReviewView.TeamLabel(p.Team, false), p.Name))
            );

        if (players.Count == 0)
        {
            yield return new EvidenceField("Players", "No players recorded for this visit.");
            yield break;
        }
        yield return new EvidenceHeading($"Players ({players.Count})");
        foreach (var team in players.GroupBy(p => p.Team))
            yield return new EvidenceField(team.Key, string.Join("   ·   ", team.Select(p => p.Name)));
    }

    internal void RefreshQuickPlayers(
        MenuPhase phase,
        PlayerRosterSnapshot roster,
        PostGameSession? active,
        PostGameSession? recent,
        LobbyVisit? selected = null
    )
    {
        if (quickPlayers == null)
            return;
        EnsurePlayerNotes();
        bool simple = !settings.Presentation.AdvancedMode;
        bool currentOnly = simple && reviewedVisit == null;
        if (simple)
            recent = null;
        // History can follow a new lobby while a previous game's roster is open.
        if (reviewedVisit is { } visit)
            selected = visits.Find(visit.Id) ?? visit;
        bool inGame = phase is MenuPhase.Playing or MenuPhase.Loading;
        // This shortcut opens the current roster even when History shows an older match.
        int count = settings.MonitoringEnabled && (inGame || phase == MenuPhase.Lobby) ? roster.Players.Count : 0;
        currentLobbyPlayers.Text = count > 0 ? $"Lobby players ({count})" : "Lobby players";
        bool historical =
            selected != null && (!(inGame || phase == MenuPhase.Lobby) || selected.Id != visits.CurrentId);
        quickVisit = currentOnly ? visits.CurrentId : selected?.Id;
        if (historical && selected != null)
            EnsureVisitHistory(selected);
        // A selected visit may need its replay linked even while Current is on screen.
        // Keep that lookup above, but never substitute its players for the live roster.
        if (currentOnly)
        {
            selected = null;
            historical = false;
        }
        bool postGame = !inGame && phase != MenuPhase.Lobby && recent != null;
        IReadOnlyList<LobbyPlayer> people;
        IReadOnlyList<OpenPlayerSlot>? open = null;
        if (currentOnly && (!settings.MonitoringEnabled || !inGame && phase != MenuPhase.Lobby))
            people = [];
        else if (inGame && active != null)
        {
            people = active.Players;
            open = active.OpenSlots ?? [];
        }
        else
        {
            people = postGame ? recent!.Players : roster.Players;
            if (inGame || phase == MenuPhase.Lobby)
                open = roster.OpenSlots;
        }
        // Keep a lookup typed in Advanced, but never filter a Simple roster by it.
        string query = simple ? "" : quickSearch.Text.Trim();
        var key = new QuickRevisionKey(
            simple,
            currentOnly,
            settings.MonitoringEnabled,
            quickVisit,
            roster.Revision,
            phase,
            active?.Id,
            recent?.Id,
            recent?.ScoreWinner,
            matchHistory?.Revision,
            playerNotes?.Revision,
            query,
            historical,
            selected?.Id,
            selected?.Stage,
            selected?.SessionId,
            selected?.ReplayId
        );
        if (key == quickRevision)
            return;
        quickRevision = key;
        MatchReviewView? recorded =
            historical && selected != null ? RecordedVisit(selected)
            : postGame ? CurrentReview(recent!)
            : null;
        var history = matchHistory?.Snapshot;
        if (recorded != null)
            recorded = recorded.WithRatingHistory(history);
        var owner = PlayerOwner.Resolve(historical ? null : people, matchHistory?.Preferences.OwnBattleTag);
        QuickPlayer Row(
            string name,
            BattleTag? tag,
            PlayerNote? note,
            string team,
            bool self = false,
            MatchReviewPlayer? reading = null,
            string teamResult = "",
            LobbyPlayer? member = null
        )
        {
            self = recorded != null && team.Length > 0 ? self : owner.IsOwner(tag, self);
            if (self)
                note = null;
            if (reading == null && team.Length > 0 && tag != null)
                reading = new MatchReviewPlayer(name, tag, -1, "", "", "Not reported", "")
                {
                    HasReportedElo = false,
                }.WithRatingHistory(history, historical ? selected?.SeenUtc : null);
            string result = reading != null && PlayerMatchResult.IsKnown(reading.Result) ? reading.Result : teamResult;
            bool last = reading?.LastEloDate != null;
            return new(
                name,
                tag,
                note?.Avoid == true,
                self,
                note?.PersonalRating,
                team,
                teamResult,
                result,
                member?.ColorIndex ?? reading?.ColorIndex,
                note?.Note.ReplaceLineEndings(" ").Trim() ?? "",
                reading != null && (last || reading.HasReportedElo) ? reading.GameElo : "",
                last,
                reading?.EloHelp ?? ""
            )
            {
                TeamIndex = member?.Team ?? reading?.Team ?? -1,
                Slot = member?.Slot ?? reading?.Slot,
                Editable = !self && tag != null && playerNotes != null,
            };
        }
        QuickPlayer[] live = [];
        if (recorded != null)
        {
            live = recorded
                .Players.Select(p =>
                {
                    string teamResult =
                        p.Team < 0 ? ""
                        : recorded.Draw ? PlayerMatchResult.Draw
                        : recorded.WinningSide is int winner
                            ? (p.Team == winner ? PlayerMatchResult.Win : PlayerMatchResult.Loss)
                        : "";
                    return Row(
                        p.Name,
                        p.Identity,
                        p.Identity == null ? null : playerNotes?.Find(p.Identity),
                        recorded.TeamLabel(p.Team),
                        p.IsOwner,
                        p,
                        teamResult: teamResult
                    );
                })
                .ToArray();
        }
        else if (!historical)
        {
            live = people
                .OrderBy(p => p.Team)
                .ThenBy(p => p.Slot)
                .Select(p =>
                    Row(
                        p.Name,
                        p.Identity,
                        p.Identity == null ? null : playerNotes?.Find(p.Identity),
                        p.IsObserver ? "Observer" : MatchReviewView.TeamLabel(p.Team, false),
                        p.IsSelf,
                        member: p
                    )
                )
                .ToArray();
        }
        bool gameRoster = currentOnly || selected != null || inGame || phase == MenuPhase.Lobby || postGame;
        IEnumerable<QuickPlayer> all = gameRoster
            ? live
            : (playerNotes?.All() ?? [])
                .Select(p =>
                {
                    BattleTag.TryParse(p.BattleTag, out var tag);
                    return Row(p.BattleTag, tag, p, "");
                })
                .Where(p => !p.IsOwner || owner.ExactSearch(query));
        if (query.Length > 0)
            all = all.Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
        // Only decorate this game's display. Empty seats never enter player
        // storage, the account lookup, ratings, results or the player count.
        if (historical)
            open = recorded?.OpenSlots;
        if (simple && open is { Count: > 0 })
        {
            bool unconfirmed = recorded != null && recorded.Players.All(p => p.Team < 0);
            all = all.Concat(
                    open.Select(s =>
                    {
                        int team = unconfirmed ? -1 : s.Team;
                        return new QuickPlayer(
                            "Empty",
                            null,
                            false,
                            false,
                            null,
                            MatchReviewView.TeamLabel(team, recorded?.NamedSides == true),
                            "",
                            "",
                            s.ColorIndex,
                            "",
                            "",
                            false,
                            ""
                        )
                        {
                            Empty = true,
                            Slot = s.Slot,
                            TeamIndex = team,
                        };
                    })
                )
                .OrderBy(p => p.TeamIndex)
                .ThenBy(p => p.Slot ?? int.MaxValue);
        }
        var rows = all.GroupBy(p => p.Team)
            .SelectMany(team =>
                team.Select((p, i) => p with { Compact = simple, StartsTeam = i == 0 && p.Team.Length > 0 })
            )
            .ToArray();
        if (quickEditing != null)
        {
            if (
                quickEditorVisit == quickVisit
                && !owner.IsOwner(quickEditing)
                && !rows.Any(r => r.Identity == quickEditing && r.IsOwner)
            )
                return;
            var previousTag = quickEditing;
            var draft = new QuickDraft(quickNote.Text, quickRating.ChosenIndex, quickAvoid.Checked, quickVersion);
            CloseQuickEditor();
            if (draft != initialQuickRecord && !owner.IsOwner(previousTag) && quickEditorVisit != quickVisit)
                quickDrafts[previousTag.Key] = draft;
        }
        int occupied = historical ? live.Length : people.Count(p => !p.IsObserver);
        quickPlayerHeading =
            !simple ? "Player"
            : open == null ? $"Players ({occupied})"
            : $"Players ({occupied}/{occupied + open.Count})";
        string header = simple ? $"{quickPlayerHeading}, My rating, Game ELO, Notes" : "Player, My rating, Game ELO";
        if (quickRoster.Columns[0].HeaderText != header)
            quickRoster.Columns[0].HeaderText = header;
        quickRoster.SyncRows(quickRows, rows, p => p.Empty ? p.Slot!.Value : p.Identity?.Key ?? p.Name);
        foreach (DataGridViewRow gridRow in quickRoster.Rows)
            if (gridRow.DataBoundItem is QuickPlayer row)
                gridRow.Cells[0].ToolTipText = row.Summary;
        bool emptyGame = gameRoster && live.Length == 0 && rows.Length == 0;
        quickInput.SetVisible(!simple && !emptyGame);
        quickAction.SetVisible(!simple && !emptyGame);
        string context;
        if (live.Length == 0)
            context = quickNotesFailed ? "Saved notes unavailable" : "Saved players";
        else if (historical)
            context = "Selected game";
        else if (inGame)
            context = "In game";
        else
            context = postGame ? "Last match" : "Current lobby";
        // A known result is already on the team ribbons. Keep context for live,
        // saved and unresolved rosters, where the heading supplies different information.
        quickContext.Text =
            recorded != null && live.Any(p => p.TeamResult.Length > 0) ? ""
            : recorded != null ? recorded.Result
            : context;
        quickContext.SetVisible(!simple && !emptyGame && quickContext.Text.Length > 0);
        playersTab.AccessibleDescription = emptyGame ? NoRecordedPlayers : context;
        quickEmpty.Text =
            !emptyGame ? "No matching players."
            : !currentOnly ? NoRecordedPlayers
            : !settings.MonitoringEnabled ? "Resume monitoring to see players here."
            : phase == MenuPhase.Lobby || inGame ? "Waiting for the player list…"
            : phase == MenuPhase.Unknown && observedGamePid == 0
                ? "Launch Warcraft III and join a lobby to see players here."
            : "Join a lobby to see players here.";
        bool showEmptyAction =
            simple
            && currentOnly
            && emptyGame
            && (!settings.MonitoringEnabled || (phase == MenuPhase.Unknown && observedGamePid == 0));
        if (showEmptyAction)
        {
            bool paused = !settings.MonitoringEnabled;
            if (quickEmptyActionPaused != paused)
            {
                quickEmptyActionPaused = paused;
                quickEmptyAction.Text = paused ? "Resume monitoring" : "Check downloaded maps…";
                quickEmptyAction.Symbol = paused ? WardIcon.Guard : WardIcon.Review;
                AppTheme.Button(quickEmptyAction, primary: paused);
            }
        }
        quickEmptyAction.SetVisible(showEmptyAction);
        quickEmptyCard.SetVisible(rows.Length == 0);
        if (rows.Length == 0)
            quickEmptyCard.BringToFront();
    }

    internal static string MapIdentityCaption(MapDisplayCategory category, bool verified, bool historical) =>
        category switch
        {
            MapDisplayCategory.KnownCheat => "Known cheat",
            MapDisplayCategory.ReviewRequired => "Review",
            _ when historical => "Needs recheck",
            MapDisplayCategory.Trusted => verified ? "Verified" : "Trusted",
            _ => "Unknown",
        };

    void FormatMapCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= grid.Rows.Count)
            return;
        if (e.ColumnIndex == 1)
        {
            if (e.Value is string seen && DateTime.TryParse(seen, out var time))
            {
                e.Value = time.Date == localToday() ? time.ToString("HH:mm") : time.ToString("MMM d");
                e.FormattingApplied = true;
            }
            return;
        }

        var row = grid.Rows[e.RowIndex];
        if (row.DataBoundItem is not MapHistoryEntry entry)
            return;
        if (e.ColumnIndex == 0)
        {
            row.Cells[0].ToolTipText = string.Join(
                "\r\n",
                entry.Locations.Select(location => GameText.Plain(location.Path))
            );
            return;
        }
        if (e.ColumnIndex != 2)
            return;

        var result = entry.Result;
        var compact = CompactMapStatus.From(DisplayFor(result), flags: result.Flags);
        if (compact.Suspicious && !result.VerificationPending)
        {
            e.Value = compact.Caption;
            e.FormattingApplied = true;
        }
        if (e.CellStyle is { } style)
            style.ForeColor = AppTheme.VerdictInk(ColorTranslator.FromHtml(compact.ColorRgb), compact.Suspicious);
    }

    void PaintMapIdentity(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not MapHistoryEntry entry)
            return;
        var row = entry.Result;
        if (e.ColumnIndex == 0)
        {
            e.PaintBackground(e.ClipBounds, true);
            var r = e.CellBounds;
            WardPaint.Icon(e.Graphics!, WardIcon.Map, new(r.X + 10, r.Y + (r.Height - 20) / 2, 20, 20), AppTheme.Muted);
            int countWidth =
                entry.LocationLabel.Length == 0 ? 0 : WardChip.Width(entry.LocationLabel, null, grid.DeviceDpi) + 8;
            countWidth = Math.Min(countWidth, Math.Max(0, r.Width - 85));
            TextRenderer.DrawText(
                e.Graphics!,
                GameText.Plain(entry.Name),
                AppTheme.Strong,
                new Rectangle(r.X + 40, r.Y, Math.Max(1, r.Width - 44 - countWidth), r.Height),
                AppTheme.Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
            );
            if (countWidth > 0)
                WardChip.Draw(
                    e.Graphics!,
                    new(r.Right - countWidth, r.Y, countWidth - 4, r.Height),
                    entry.LocationLabel,
                    null,
                    AppTheme.Muted,
                    grid.DeviceDpi
                );
            e.Handled = true;
        }
        else if (e.ColumnIndex == 2)
        {
            var presentation = DisplayFor(row);
            bool verified = row.Hash.Length == 64 && !row.HistoricalEvidence && !row.VerificationPending;
            if (row.HistoricalEvidence)
                presentation = PresentationPolicy.ForLocal(
                    reputation.Value.LookupSha256(row.DetailsHash),
                    row.DetailsHash,
                    settings.Presentation
                );
            var compact = CompactMapStatus.From(presentation, row.HistoricalEvidence, row.Flags);
            var flag = MapFlagText.Primary(row.Flags & ~MapFlagText.VersionInfo);
            var r = Rectangle.Inflate(e.CellBounds, -4, 0);
            int dpi = grid.DeviceDpi,
                height = WardChip.Height(dpi);
            e.PaintBackground(e.ClipBounds, true);
            var top = flag == MapFlags.None ? r : new Rectangle(r.X, r.Y, r.Width, height);
            var swatch = ColorTranslator.FromHtml(compact.ColorRgb);
            var accent = WardChip.VerdictColor(
                presentation.Category,
                swatch,
                compact.Strong,
                compact.Suspicious,
                presentation.ReputationKind,
                row.Flags
            );
            string label =
                verified || row.HistoricalEvidence
                    ? compact.Caption
                    : MapIdentityCaption(presentation.Category, false, false);
            WardChip.Draw(
                e.Graphics!,
                top,
                label,
                VerdictIcon(presentation.Category, presentation.ReputationKind, compact.Suspicious),
                accent,
                dpi
            );
            if (flag != MapFlags.None)
                WardChip.Draw(
                    e.Graphics!,
                    new(r.X, r.Bottom - height, r.Width, height),
                    MapFlagText.Headline(flag),
                    FlagIcon(flag),
                    WardFlagIcons.Color(flag),
                    dpi,
                    flag
                );
            e.Handled = true;
            grid.Rows[e.RowIndex].Cells[e.ColumnIndex].ToolTipText =
                flag == MapFlags.None ? row.Status : row.Status + "\r\n" + MapFlagText.Label(flag);
        }
    }
}
