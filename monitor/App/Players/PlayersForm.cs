using System.ComponentModel;
using LobbyWatch;
using Wc3.SimpleApi;

internal sealed class PlayersForm : WorkspaceForm
{
    readonly Func<PlayerRosterSnapshot> roster;
    readonly PlayerNotesStore store;
    readonly PlayerRatingHistoryStore? ratings;
    readonly MatchHistoryStore? matchHistory;
    readonly RatingHistoryPanel? ratingPanel;
    readonly DataGridView current = Grid(),
        saved = Grid();
    readonly Label currentEmpty = AppTheme.Label("", color: AppTheme.Muted);
    readonly Label savedEmpty = AppTheme.Label("", color: AppTheme.Muted);
    readonly StatusFacts status = new(
        ("Roster", WardIcon.Players),
        ("Player count", WardIcon.Players),
        ("Avoided", WardIcon.Warning)
    );
    readonly WardText identity = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    readonly TableLayoutPanel personHeader = new()
    {
        Dock = DockStyle.Fill,
        ColumnCount = 2,
        Margin = Padding.Empty,
    };
    readonly TextBox playerSearch = new()
    {
        Name = "PlayerSearch",
        PlaceholderText = "Find a player or add Name#1234",
        AccessibleName = "Find or add a player by BattleTag",
    };
    readonly WardButton addPlayer = new()
    {
        Name = "OpenBattleTag",
        Text = "Add player",
        AutoSize = true,
        Enabled = false,
    };
    readonly TextBox note = new()
    {
        Name = "PlayerNote",
        Multiline = true,
        ScrollBars = ScrollBars.Vertical,
        MaxLength = 4000,
        AccessibleName = "Private note about this player",
    };
    readonly CheckBox avoid = new WardToggle()
    {
        Name = "PlayerAvoid",
        Text = "Avoid player",
        Dock = DockStyle.Fill,
        AutoSize = false,
        ForeColor = AppTheme.Warning,
    };
    readonly WardComboBox personalRating = new()
    {
        Name = "PersonalRating",
        Width = 110,
        AccessibleName = "Your player rating",
    };
    readonly Button reload = new WardButton
    {
        Name = "ReloadPlayerNotes",
        Text = "Reload saved notes",
        AutoSize = true,
    };
    readonly RowStyle legendRow = new(SizeType.Absolute, 0);
    readonly Label legend = AppTheme.Label("", AppTheme.Small, AppTheme.Muted);
    readonly StatusFacts playerStats = new(
        ("Record", WardIcon.Matches),
        ("Appearances", WardIcon.Players),
        ("Games left", WardIcon.Clock)
    );
    readonly RowStyle playerStatsRow = new(SizeType.Absolute);
    readonly Label feedback = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    readonly TableLayoutPanel caption = new()
    {
        Dock = DockStyle.Fill,
        ColumnCount = 2,
        RowCount = 1,
        Margin = Padding.Empty,
    };
    readonly Label editorCaption = AppTheme.Label("PRIVATE PLAYER NOTE", AppTheme.Small, AppTheme.Muted);
    readonly WardButton reveal = new()
    {
        Name = "RevealEditedPlayer",
        Text = "Show player",
        AutoSize = true,
        Margin = Padding.Empty,
    };
    readonly WardButton save = new() { Name = "SavePlayer", Text = "Save player" };
    readonly WardButton delete = new() { Name = "RemovePlayerDetails", Text = "Remove note, rating and flag" };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    BattleTag? editing;
    string? version;
    bool dirty,
        binding,
        searchChanged;

    Control? playersFooter;
    WardButton? historyButton;
    bool localSkill,
        advancedMode;
    Row[] currentRows = [],
        savedRows = [];
    MatchLedger? historySnapshot;
    BattleTag? ownIdentity;
    PlayerOwner owner;
    long rowBuilds,
        gridRebinds,
        rowUpdates;
    readonly LobbyWatchTabs playerTabs = new() { Name = "PlayerTabs", Dock = DockStyle.Fill };
    readonly TabPage legacyRatings = new("Replay archive");
    readonly HostHistoryTab? hosts;

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal Action<BattleTag?>? OpenHistory { get; set; }
    long rosterRevision = -1,
        notesRevision = -1,
        ratingsRevision = -1,
        matchesRevision = -1;

    internal sealed record Row(
        string BattleTag,
        string Flag,
        string Note,
        string Position,
        string Key,
        string Version,
        string Elo,
        string Games,
        string Skill = "—",
        string Record = "—",
        string Encounters = "—",
        string LastSeen = "—",
        string WinRate = "—",
        string PersonalRating = "—"
    )
    {
        public Wc3.SimpleApi.BattleTag? Identity { get; init; }
        public PlayerNote? SavedNote { get; init; }
        public int? ColorIndex { get; init; }
        public DateTimeOffset? SeenUtc { get; init; }
        public string SideResult { get; init; } = "";
        public string Departure { get; init; } = "";
        public string EloHelp { get; init; } = "";
        public PlayerMatchSummary? Tracked { get; init; }
        public MatchReviewPlayer? Reading { get; init; }
        public bool IsOwner { get; init; }
        public bool Avoid => SavedNote?.Avoid == true;

        public bool Matches(string query) => PlayerName.MatchesSearch(BattleTag, query);
    }

    internal static string PersonalRatingText(bool isOwner, PlayerNote? note)
    {
        if (isOwner)
            return "(You)";
        return note?.PersonalRating is int rating ? $"{rating}/5" : "—";
    }

    static string NoteFlag(PlayerNote? note) =>
        note switch
        {
            null => "",
            { Avoid: true } => "AVOID",
            _ => "Note",
        };

    internal static Row[] DirectoryRows(PlayerNotesStore notes, MatchLedger? history, PlayerOwner owner = default)
    {
        var known = notes.All().Select(n => n.BattleTag).Concat(history?.Players ?? []);
        if (owner.Identity != null)
            known = known.Append(owner.Identity.Display);
        return known
            .Select(Parse)
            .DistinctBy(t => t.Key)
            .OrderBy(t => t.Display, StringComparer.OrdinalIgnoreCase)
            .Select(tag =>
            {
                bool self = owner.IsOwner(tag);
                var note = self ? null : notes.Find(tag);
                var seen = history?.LastSeen(tag);
                return new Row(
                    tag.Display,
                    NoteFlag(note),
                    note?.Note ?? "",
                    "",
                    tag.Key,
                    note?.Version ?? "",
                    "—",
                    "—",
                    PersonalRating: PersonalRatingText(self, note),
                    LastSeen: seen?.ToLocalTime().ToString("yy-MM-dd HH:mm") ?? "—"
                )
                {
                    SavedNote = note,
                    Identity = tag,
                    SeenUtc = seen,
                    IsOwner = self,
                };
            })
            .ToArray();
    }

    internal static DataGridView Grid() =>
        new WardGrid()
        {
            Dock = DockStyle.Fill,
            AutoGenerateColumns = false,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            RowHeadersVisible = false,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BackgroundColor = Color.White,
            BorderStyle = BorderStyle.None,
        };

    public PlayersForm(
        Func<PlayerRosterSnapshot> roster,
        PlayerNotesStore store,
        PlayerRatingHistoryStore? ratings,
        MatchHistoryStore? matchHistory = null,
        ReplayHistoryService? replayService = null,
        bool advanced = false,
        bool localSkill = false,
        IReadOnlyDictionary<string, int>? columnWidths = null,
        Action<string, int>? saveWidth = null,
        HostHistory? hostHistory = null
    )
    {
        this.matchHistory = matchHistory;
        advancedMode = advanced;
        this.localSkill = localSkill;
        this.roster = roster;
        this.store = store;
        this.ratings = ratings;
        if (ratings != null)
            ratingPanel = new(ratings, RefreshRoster, OpenArchivedPlayer, columnWidths, saveWidth);
        Text = "LobbyWatch · Players";

        Size = matchHistory == null ? new(1120, 820) : new(1280, 820);
        MinimumSize = matchHistory == null ? new(1020, 720) : new(1120, 720);
        StartPosition = FormStartPosition.CenterParent;
        Font = new("Segoe UI", 10);
        BackColor = Color.FromArgb(245, 247, 250);

        var layout = CreatePlayerLayout();
        var (actions, replayHelp) = AddToolbar(layout);
        AddRosterTabs(columnWidths, saveWidth);
        if (hostHistory != null)
        {
            hosts = new(hostHistory, store, SelectIdentity, RefreshHosts, columnWidths, saveWidth);
            playerTabs.TabPages.Add(hosts);
        }
        if (ratingPanel != null)
            legacyRatings.Controls.Add(ratingPanel);
        UpdateReplayTab();
        Disposed += (_, _) => legacyRatings.Dispose();

        var workspace = CreatePlayerWorkspace();
        layout.Controls.Add(workspace, 0, 2);
        if (matchHistory != null && replayService != null)
            historyButton = CreateHistoryButton(matchHistory, replayService);
        Control[] rightFooter = historyButton != null ? [historyButton] : [];
        playersFooter = ActionFooter("PlayersFooter", [reload], rightFooter);
        layout.Controls.Add(playersFooter, 0, 3);
        Controls.Add(layout);
        playerTabs.SelectedIndexChanged += (_, _) =>
        {
            bool legacy = playerTabs.SelectedTab == legacyRatings;
            actions.Visible = !legacy;
            replayHelp.Visible = legacy;
            UpdateFooterVisibility();
            workspace.ShowFirstOnly(legacy);
            UpdateLegend();
            RefreshHosts();
            if (playerTabs.SelectedTab == hosts)
                hosts?.SyncSelection(editing);
            UpdateEditorContext();
        };

        if (!advanced)
        {
            HideAdvancedColumns(current);
            HideAdvancedColumns(saved);
        }
        ApplyLocalSkill();
        ConnectEditorEvents();
        ConnectWindowEvents();
        AppTheme.Window(this);
        AppTheme.Apply(this);
        delete.ForeColor = AppTheme.DangerInk;
        delete.FlatAppearance.BorderSize = 0;
        addPlayer.MinimumSize = addPlayer.PreferredSize;
        UpdateFooterVisibility();
        LoadEditor(null);
        RefreshRoster();
        if (roster().Players.Count == 0)
            playerTabs.SelectedIndex = 1;
    }

    TableLayoutPanel CreatePlayerLayout()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new(20, 12, 20, 12),
            RowCount = 4,
            ColumnCount = 1,
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 48));
        var toolbarRow = new RowStyle(SizeType.Absolute);
        layout.RowStyles.Add(toolbarRow);
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
        };
        header.RowStyles.Add(new(SizeType.Percent, 100));
        var heading = AppTheme.Label("Players", AppTheme.Heading);
        header.ColumnStyles.Add(
            new(SizeType.Absolute, TextRenderer.MeasureText(heading.Text, heading.Font).Width + 24)
        );
        header.ColumnStyles.Add(new(SizeType.Percent, 100));
        header.Controls.Add(heading, 0, 0);
        header.Controls.Add(status, 1, 0);
        layout.Controls.Add(header, 0, 0);
        return layout;
    }

    (Control Actions, Control ReplayHelp) AddToolbar(TableLayoutPanel layout)
    {
        playerSearch.TextChanged += (_, _) =>
        {
            searchChanged = true;
            RefreshRoster();
        };
        var toolbar = new Panel { Dock = DockStyle.Fill, Margin = new(0, 4, 0, 6) };
        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 1,
            ColumnCount = 2,
        };
        var replayHelp = AppTheme.Label(
            "Older imports stay here. Open Matches to import a replay or review game stats.",
            AppTheme.Body,
            AppTheme.Muted
        );
        replayHelp.Visible = false;
        toolbar.Controls.AddRange([actions, replayHelp]);
        actions.ColumnStyles.Add(new(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new(SizeType.AutoSize));
        // Reloading from disk only matters when another window edited the same
        // file, so it stays out of the everyday toolbar.
        reload.Visible = advancedMode;
        SetPlayerHelp();
        var field = AppTheme.ClearableSearchField(playerSearch, "ClearPlayerSearch");
        field.MinimumSize = new(
            TextRenderer.MeasureText(playerSearch.PlaceholderText, AppTheme.Body).Width + field.Padding.Horizontal + 48,
            field.PreferredSize.Height
        );
        actions.Controls.Add(field, 0, 0);
        actions.Controls.Add(addPlayer, 1, 0);
        // Keep the tabs under the pointer when the replay filter replaces roster search.
        layout.RowStyles[1].Height = field.MinimumSize.Height + field.Margin.Vertical + toolbar.Margin.Vertical;
        layout.Controls.Add(toolbar, 0, 1);
        playerSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            if (playerSearch.Text.Contains('#'))
                AddPlayer();
        };
        return (actions, replayHelp);
    }

    void SetPlayerHelp()
    {
        ControlHelp.Set(
            addPlayer,
            "Add or edit a player",
            "Open the private note for this BattleTag. Choose Save player to keep the note, rating and Avoid flag on this computer.",
            () =>
                BattleTag.TryParse(playerSearch.Text.Trim(), out var tag) && owner.IsOwner(tag)
                    ? "You cannot add a private note for yourself."
                    : "Enter a full BattleTag such as Name#1234."
        );
        ControlHelp.Set(
            reload,
            "Reload saved notes",
            "Reload notes from this computer, including edits saved by another app window. You will be asked what to do with unsaved edits first."
        );
        ControlHelp.Set(
            save,
            "Save player",
            "Press Ctrl+S to save this player's note, rating and Avoid flag on this computer. Nothing is sent to Warcraft or other players.",
            () => "Select a player with a full BattleTag, or add one above."
        );
        ControlHelp.Set(
            delete,
            "Remove private details",
            "Remove this player's note, rating and Avoid flag after confirmation. Match history and the replay archive are kept.",
            () => "Select a player with a saved entry."
        );
        ControlHelp.Set(
            avoid,
            "Avoid this player",
            "Add a private reminder beside this BattleTag. Choose Save player to keep it. This does not block, kick or report anyone.",
            () => "Select or add a player with a full BattleTag first."
        );
        ControlHelp.Set(
            reveal,
            "Show player",
            "Clear the search and return to the player in the editor. Your unsaved changes stay open."
        );
    }

    WardButton CreateHistoryButton(MatchHistoryStore historyStore, ReplayHistoryService replayService)
    {
        var history = new WardButton
        {
            Name = "OpenPlayerHistory",
            Text = "Player history…",
            AutoSize = true,
        };
        history.Click += (_, _) =>
        {
            if (OpenHistory != null)
            {
                OpenHistory(editing);
                return;
            }
            using var window = new MatchHistoryForm(
                historyStore,
                replayService,
                editing,
                advancedMode,
                localSkill: this.localSkill
            );
            window.ShowDialog(this);
        };
        ControlHelp.Set(
            history,
            "Player match history",
            "Open the selected player's recorded matches, reported starting ELO and your win rates together or against each other."
        );
        return history;
    }

    void AddRosterTabs(IReadOnlyDictionary<string, int>? columnWidths, Action<string, int>? saveWidth)
    {
        current.Name = "CurrentPlayers";
        saved.Name = "SavedPlayers";

        var columns = RosterColumns();
        foreach (
            var (title, grid, empty) in new[]
            {
                ("Current lobby / match", current, currentEmpty),
                ("Saved players", saved, savedEmpty),
            }
        )
        {
            PlayerGridColumns.Configure(grid, columnWidths, saveWidth, columns);

            SetRosterColumnHelp(grid);
            AddRosterTab(title, grid, empty);
            ConnectRosterEvents(grid);
        }
    }

    (string Heading, string Property, int PreferredWidth)[] RosterColumns()
    {
        List<(string Heading, string Property, int PreferredWidth)> columns =
        [
            ("BattleTag", nameof(Row.BattleTag), 185),
            ("Flag", nameof(Row.Flag), 74),
            ("My rating", nameof(Row.PersonalRating), 90),
        ];
        if (matchHistory == null)
            columns.Add(("Note", nameof(Row.Note), 200));
        else
            columns.AddRange([
                ("W / L / D", nameof(Row.Record), 105),
                ("Win rate", nameof(Row.WinRate), 84),
                ("Local skill", nameof(Row.Skill), 102),
                ("With / against", nameof(Row.Encounters), 145),
                ("Game ELO", nameof(Row.Elo), 105),
                ("Last seen", nameof(Row.LastSeen), 144),
            ]);
        columns.Add(("Context", nameof(Row.Position), 170));
        return columns.ToArray();
    }

    static void SetRosterColumnHelp(DataGridView grid)
    {
        foreach (DataGridViewColumn column in grid.Columns)
            column.HeaderCell.ToolTipText = column.DataPropertyName switch
            {
                "Skill" =>
                    "Experimental. Local team ELO from recorded results, one figure per map across its versions. * means fewer than 20 rated games.",
                "WinRate" =>
                    "Recorded wins divided by wins plus losses. Draws, unresolved games and exclusions are not in this percentage.",
                "Encounters" =>
                    "Recorded encounters as your teammate / as your opponent. Set your BattleTag in Match history.",
                "Elo" =>
                    "Latest game ELO recorded for this player. Match history shows the rating and its source for each game.",
                "PersonalRating" =>
                    "Your own 1–5 rating for this player. It is separate from game ELO and from any calculated figure.",
                _ => column.HeaderText,
            };
    }

    void AddRosterTab(string title, DataGridView grid, Label empty)
    {
        // The first row is highlighted whenever a grid binds or is first
        // shown. Keep the highlight on the player the editor actually holds.
        grid.DataBindingComplete += (_, _) => SyncEditorSelection();
        grid.VisibleChanged += (_, _) =>
        {
            if (grid.Visible && grid.IsHandleCreated)
                grid.BeginInvoke(SyncEditorSelection);
        };
        var tab = new TabPage(title);
        tab.Controls.Add(grid);
        empty.Name = grid.Name + "Empty";
        empty.TextAlign = ContentAlignment.MiddleCenter;
        empty.Padding = new Padding(24);
        tab.Controls.Add(empty);
        empty.BringToFront();
        playerTabs.TabPages.Add(tab);
    }

    void ConnectRosterEvents(DataGridView grid)
    {
        grid.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && grid.Rows[e.RowIndex].DataBoundItem is Row row)
                SelectRow(row);
        };
        grid.KeyUp += (_, e) =>
        {
            if (e.KeyCode is Keys.Enter or Keys.Up or Keys.Down && grid.CurrentRow?.DataBoundItem is Row row)
                SelectRow(row);
        };
        grid.CellPainting += PaintPlayer;
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not Row row)
                return;
            string property = grid.Columns[e.ColumnIndex].DataPropertyName;
            if (
                property == nameof(Row.PersonalRating)
                || property == nameof(Row.Note) && row.SavedNote?.PersonalRating != null
            )
                WardRosterPaint.RatingColors(e.CellStyle, row.SavedNote?.PersonalRating);
        };
        ControlHelp.SetGridDetail(grid, (rowIndex, columnIndex) =>
        {
            if (rowIndex < 0 || grid.Rows[rowIndex].DataBoundItem is not Row row)
                return null;
            return grid.Columns[columnIndex].DataPropertyName switch
            {
                "BattleTag" when row.ColorIndex.HasValue => WardRosterPaint.WithColorName(
                    row.BattleTag,
                    row.ColorIndex
                ),
                "Elo" when row.EloHelp.Length > 0 => row.EloHelp,
                "Position" => row.Departure.Length > 0 ? row.Position + "\n" + row.Departure : row.Position,
                _ => null,
            };
        });
    }

    static void HideAdvancedColumns(DataGridView table)
    {
        foreach (DataGridViewColumn column in table.Columns)
            if (column.DataPropertyName is "Encounters" or "LastSeen" or "Position" or "Games" or "Elo")
                column.Visible = false;
    }

    WardSplit CreatePlayerWorkspace()
    {
        var workspace = new WardSplit(label: "Resize player list and private note")
        {
            Name = "PlayersSplit",
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            DefaultShare = 0.66,
            FirstMinimum = AppTheme.Body.Height * 23,
            SecondMinimum = AppTheme.Body.Height * 17,
        };
        var list = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
        };
        list.ColumnStyles.Add(new(SizeType.Percent, 100));
        list.RowStyles.Add(new(SizeType.Percent, 100));
        list.RowStyles.Add(legendRow);
        list.Controls.Add(playerTabs, 0, 0);
        legend.Name = "PlayerListLegend";
        list.Controls.Add(legend, 0, 1);

        var editor = CreatePlayerEditor(workspace);
        var editorCard = new WardCard { Name = "PlayerEditor", Padding = new(2) };
        editorCard.Controls.Add(editor);
        workspace.SetPanes(list, editorCard);
        return workspace;
    }

    TableLayoutPanel CreatePlayerEditor(WardSplit workspace)
    {
        var editor = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 7,
            Padding = new(16),
            BackColor = AppTheme.Surface,
            Margin = Padding.Empty,
        };
        editor.ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (int height in new[] { Math.Max(28, reveal.PreferredSize.Height), 52, 42 })
            editor.RowStyles.Add(new(SizeType.Absolute, height));
        editor.RowStyles.Add(playerStatsRow);
        editor.RowStyles.Add(new(SizeType.Percent, 100));
        editor.RowStyles.Add(new(SizeType.AutoSize));
        editor.RowStyles.Add(new(SizeType.Absolute, AppTheme.Body.Height + 10));
        caption.Name = "PlayerEditorContext";
        caption.ColumnStyles.Add(new(SizeType.Percent, 100));
        caption.ColumnStyles.Add(new(SizeType.AutoSize));
        caption.Controls.Add(editorCaption, 0, 0);
        caption.Controls.Add(reveal, 1, 0);
        reveal.Click += (_, _) => RevealPlayer();
        editor.Controls.Add(caption, 0, 0);
        personHeader.ColumnStyles.Add(new(SizeType.Absolute, 54));
        personHeader.ColumnStyles.Add(new(SizeType.Percent, 100));
        personHeader.Controls.Add(
            new WardSymbol
            {
                Symbol = WardIcon.Players,
                Dock = DockStyle.Fill,
                Margin = new(0, 10, 10, 10),
            },
            0,
            0
        );
        personHeader.Controls.Add(identity, 1, 0);
        editor.Controls.Add(personHeader, 0, 1);

        editor.Controls.Add(CreatePlayerPreferences(), 0, 2);
        editor.Controls.Add(playerStats, 0, 3);
        editor.Controls.Add(new WardTextFrame(note) { Dock = DockStyle.Fill, Margin = new(0, 8, 0, 12) }, 0, 4);

        editor.Controls.Add(CreateEditorActions(workspace, editor.Padding.Horizontal), 0, 5);
        editor.Controls.Add(feedback, 0, 6);
        return editor;
    }

    TableLayoutPanel CreatePlayerPreferences()
    {
        var preferences = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 1,
            ColumnCount = 2,
            Margin = Padding.Empty,
        };
        preferences.ColumnStyles.Add(new(SizeType.Percent, 100));
        preferences.ColumnStyles.Add(new(SizeType.Absolute, 112));
        preferences.RowStyles.Add(new(SizeType.Percent, 100));
        personalRating.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        personalRating.AddPersonalRatings();
        personalRating.ChosenChanged += (sender, e) =>
        {
            WardRosterPaint.NoteInk(note, personalRating.ChosenIndex);
            PlayerDetailChanged(sender, e);
        };
        preferences.Controls.Add(avoid, 0, 0);
        preferences.Controls.Add(personalRating, 1, 0);
        return preferences;
    }

    TableLayoutPanel CreateEditorActions(WardSplit workspace, int editorPadding)
    {
        var editActions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
        };
        editActions.ColumnStyles.Add(new(SizeType.Percent, 100));
        editActions.RowStyles.Add(new(SizeType.AutoSize));
        editActions.RowStyles.Add(new(SizeType.AutoSize));
        save.Dock = delete.Dock = DockStyle.Fill;
        AppTheme.Button(save, primary: true);
        AppTheme.Button(delete);
        save.MinimumSize = new(0, save.PreferredSize.Height);
        delete.MinimumSize = new(0, delete.PreferredSize.Height);
        workspace.SecondMinimum = Math.Max(
            workspace.SecondMinimum,
            delete.PreferredSize.Width + delete.Margin.Horizontal + editorPadding + 4
        );
        save.SizeChanged += (_, _) => SizeSaveCaption();
        editActions.Controls.Add(save, 0, 0);
        editActions.Controls.Add(delete, 0, 1);
        return editActions;
    }

    void ConnectEditorEvents()
    {
        note.PlaceholderText = "Your private notes about this player…";

        note.TextChanged += PlayerDetailChanged;
        avoid.CheckedChanged += PlayerDetailChanged;
        addPlayer.Click += (_, _) => AddPlayer();
        reload.Click += (_, _) => Run(ReloadNotes);
        save.Click += (_, _) => Run(Save);
        delete.Click += (_, _) => Run(Delete);
    }

    void PlayerDetailChanged(object? sender, EventArgs e)
    {
        if (!binding)
            MarkDirty();
    }

    void ReloadNotes()
    {
        if (!CanLeaveEditor())
            return;
        store.Reload();
        if (editing != null)
            LoadEditor(editing);
        RefreshRoster();
    }

    void ConnectWindowEvents()
    {
        timer.Tick += (_, _) =>
        {
            if (Visible)
                RefreshTick();
        };
        Shown += (_, _) =>
        {
            RefreshTick();
            timer.Start();
        };
        FormClosing += (_, e) =>
        {
            if (!CanLeaveEditor())
                e.Cancel = true;
        };
    }

    internal override TextBox ActiveSearch =>
        playerTabs.SelectedTab == legacyRatings && ratingPanel != null ? ratingPanel.Search : playerSearch;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.S) && save.Visible && save.Enabled)
        {
            save.PerformClick();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    void MarkDirty()
    {
        if (dirty)
            return;
        dirty = true;
        feedback.ForeColor = AppTheme.Warning;
        ShowDraftStatus(reveal.Enabled && playerSearch.Text.Trim().Length > 0);
    }

    void ShowDraftStatus(bool filtered)
    {
        feedback.Text = filtered ? "Clear search keeps your draft." : "Unsaved changes  ·  Ctrl+S to save";
    }

    void SizeSaveCaption()
    {
        var target = editing?.Display;
        save.Text =
            target == null
                ? "Save player"
                : "Save for " + WardText.ShortenMiddle(target, s => save.CanShowText("Save for " + s, save.Width));
        ControlHelp.SetDetail(save, target == null ? null : $"Save for {target}");
    }

    void UpdateEditorContext()
    {
        var active = playerTabs.SelectedTab;
        bool outside =
            editing != null
            && active != legacyRatings
            && (
                active == hosts && hosts != null
                    ? !hosts.HasSelection
                    : ((active == current.Parent ? current : saved).CurrentRow?.DataBoundItem as Row)?.Key
                        != editing.Key
            );
        bool canReveal =
            outside
            && (
                currentRows.Any(row => row.Key == editing!.Key)
                || savedRows.Any(row => row.Key == editing!.Key)
                || hosts?.HasHost(editing!) == true
            );
        bool filtered = canReveal && playerSearch.Text.Trim().Length > 0;
        reveal.Text = filtered ? "Clear search" : "Show player";
        reveal.AccessibleName =
            editing == null ? reveal.Text
            : filtered ? $"Clear search and return to {editing.Display}"
            : $"Show player {editing.Display}";
        if (dirty)
            ShowDraftStatus(filtered);
        editorCaption.Text =
            filtered ? "Hidden by search"
            : canReveal ? "Outside this list"
            : outside ? "New player"
            : "PRIVATE PLAYER NOTE";
        editorCaption.ForeColor = outside ? AppTheme.Warning : AppTheme.Muted;
        caption.BackColor =
            personHeader.BackColor =
            identity.BackColor =
                canReveal && !SystemInformation.HighContrast ? Color.FromArgb(63, 46, 28) : AppTheme.Surface;
        caption.AccessibleName = outside ? $"Editing {editing!.Display}. {editorCaption.Text}" : "Private player note";
        reveal.Enabled = canReveal;
        reveal.SetVisible(canReveal);
    }

    void RevealPlayer()
    {
        if (editing == null)
            return;
        playerSearch.Clear();
        var target =
            currentRows.Any(r => r.Key == editing.Key) ? current
            : savedRows.Any(r => r.Key == editing.Key) ? saved
            : null;
        if (target != null)
        {
            playerTabs.SelectedTab = (TabPage)target.Parent!;
            SyncEditorSelection();
            if (target.CurrentRow is { } row && !row.Displayed)
                target.FirstDisplayedScrollingRowIndex = row.Index;
        }
        else if (hosts != null)
        {
            playerTabs.SelectedTab = hosts;
            hosts.ShowAllHosts();
        }
        UpdateEditorContext();
        note.Focus();
    }

    void OpenArchivedPlayer(BattleTag tag)
    {
        SelectIdentity(tag);
        if (editing != tag)
            return;
        playerSearch.Clear();
        playerTabs.SelectedTab = (TabPage)saved.Parent!;
        note.Focus();
    }

    internal void ShowCurrentRoster()
    {
        playerSearch.Clear();
        playerTabs.SelectedTab = (TabPage)current.Parent!;
    }

    void AddPlayer() =>
        Run(() =>
        {
            if (!BattleTag.TryParse(playerSearch.Text.Trim(), out var tag))
                throw new InvalidDataException(
                    "Enter a complete BattleTag, including the number after #, for example Name#1234."
                );
            if (owner.IsOwner(tag))
                throw new InvalidDataException("You cannot add a private note for yourself.");
            SelectIdentity(tag!);
            if (editing != tag)
                return;
            if (!currentRows.Any(row => row.Identity == tag))
                playerTabs.SelectedTab = (TabPage)saved.Parent!;
            playerSearch.Clear();
            note.Focus();
        });

    internal override void RefreshTick() => Run(RefreshRoster, background: true);

    void PaintPlayer(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        var table = (DataGridView)sender!;
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || table.Rows[e.RowIndex].DataBoundItem is not Row row)
            return;
        string property = table.Columns[e.ColumnIndex].DataPropertyName;
        if (row.IsOwner && property == "PersonalRating")
            WardRosterPaint.OwnerRating(e);
        else if (property == "Flag" && row.Flag.Length > 0)
            WardRosterPaint.Badge(
                e,
                row.Flag == "AVOID" ? "Avoid" : "Note",
                row.Flag == "AVOID" ? AppTheme.Warning : AppTheme.Muted
            );
        else if (property == "Position" && row.Departure.Length > 0)
            WardRosterPaint.TwoLine(e, row.Position, row.Departure);
        else if (property == "Skill" && row.Skill != "—")
            WardRosterPaint.Badge(e, row.Skill, Color.FromArgb(155, 201, 238));
        else if (property == "BattleTag")
        {
            e.PaintBackground(e.ClipBounds, true);
            var r = e.CellBounds;
            var text = new Rectangle(r.X + 50, r.Y, r.Width - 54, r.Height);
            if (row.ColorIndex.HasValue)
                text = WardRosterPaint.DrawPlayerColor(e.Graphics!, Rectangle.Inflate(r, -8, 0), row.ColorIndex);
            else
                WardRosterPaint.Avatar(
                    e.Graphics!,
                    row.BattleTag,
                    new(r.X + 8, r.Y + (r.Height - 32) / 2, 32, 32),
                    row.Flag == "AVOID"
                );
            WardText.Draw(e.Graphics!, text, WardText.Player(row.BattleTag, row.IsOwner));
            e.Handled = true;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Stop();
            timer.Dispose();
        }
        base.Dispose(disposing);
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal Action<string>? DiagnosticWarning { get; set; }

    bool Run(Action action, bool background = false)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (background)
                feedback.Text = e.Message;
            else if (DiagnosticWarning is { } report)
                report(e.Message);
            else
                MessageBox.Show(this, e.Message, "Players", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    internal bool CanLeaveEditor()
    {
        if (!dirty)
            return true;
        var result = MessageBox.Show(
            this,
            "Save changes to " + editing?.Display + "?",
            "Player note",
            MessageBoxButtons.YesNoCancel
        );
        if (result == DialogResult.Cancel)
            return false;
        if (result == DialogResult.No)
        {
            dirty = false;
            return true;
        }
        return Run(Save);
    }

    void SelectRow(Row row)
    {
        if (row.IsOwner)
        {
            SyncEditorSelection();
            return;
        }
        if (row.Key.Length == 0)
        {
            SyncEditorSelection();
            MessageBox.Show(
                this,
                "This player has no unique full BattleTag in the lobby snapshot.",
                "Players",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information
            );
            return;
        }
        if (row.Identity != null)
            SelectIdentity(row.Identity);
    }

    internal void SelectIdentity(BattleTag tag)
    {
        if (owner.IsOwner(tag) || editing?.Key == tag.Key || !CanLeaveEditor())
        {
            SyncEditorSelection();
            return;
        }
        LoadEditor(tag);
    }

    void SyncEditorSelection()
    {
        if (playerTabs.SelectedTab == hosts)
            hosts?.SyncSelection(editing);
        foreach (var table in new[] { current, saved })
        {
            if ((table.CurrentRow?.DataBoundItem as Row)?.Key == editing?.Key)
                continue;
            var selected = table
                .Rows.Cast<DataGridViewRow>()
                .FirstOrDefault(r => r.DataBoundItem is Row row && row.Key == editing?.Key);
            if (selected == null)
            {
                table.ClearSelection();
                table.CurrentCell = null;
                continue;
            }
            table.CurrentCell = selected.Cells[0];
            selected.Selected = true;
        }
    }

    void LoadEditor(BattleTag? tag)
    {
        binding = true;
        try
        {
            editing = tag;
            var record = tag == null ? null : store.Find(tag);
            version = record?.Version;
            identity.SetRuns(tag == null ? [new("No player selected", TextRole.Value)] : WardText.Player(tag.Display));
            SizeSaveCaption();
            feedback.ForeColor = AppTheme.Muted;
            save.AccessibleName = tag == null ? save.Text : $"Save private details for {tag.Display}";
            delete.AccessibleName = tag == null ? delete.Text : $"Remove note, rating and Avoid flag for {tag.Display}";
            note.AccessibleName = tag == null ? "Private note" : $"Private note for {tag.Display}";
            note.Text = record?.Note ?? "";
            avoid.Checked = record?.Avoid ?? false;
            personalRating.SelectedIndex = tag == null ? -1 : record?.PersonalRating ?? 0;
            WardRosterPaint.NoteInk(note, personalRating.ChosenIndex);
            foreach (Control field in new Control[] { personalRating, avoid, note.Parent!, save, delete })
                field.SetVisible(tag != null);
            personalRating.Enabled = note.Enabled = avoid.Enabled = save.Enabled = tag != null;
            delete.Enabled = record != null;
            dirty = false;
            feedback.Text =
                tag == null ? "Stored only on this computer."
                : record == null ? "Save to keep this entry."
                : "Saved " + record.UpdatedUtc.ToLocalTime().ToString("g");
        }
        finally
        {
            binding = false;
        }
        ratingPanel?.ShowPlayer(tag);
        UpdatePlayerStats();
        SyncEditorSelection();
        UpdateEditorContext();
    }

    void UpdatePlayerStats()
    {
        var stat = editing == null || matchHistory == null ? null : matchHistory.Snapshot.Summary(editing, null, null);
        if (stat == null)
            playerStats.ShowFacts(editing == null ? "Select a player" : "", "", "");
        else
            playerStats.ShowFacts(
                $"{stat.Wins}W / {stat.Losses}L / {stat.Draws}D",
                stat.Seen.ToString(),
                stat.EarlyExits.ToString()
            );
        playerStats.Stack();
        playerStatsRow.Height = playerStats.LineHeight * playerStats.Lines;
    }

    internal void Save()
    {
        if (editing == null || owner.IsOwner(editing))
            return;
        store.SaveWithRating(
            editing,
            note.Text,
            avoid.Checked,
            personalRating.ChosenIndex > 0 ? personalRating.ChosenIndex : null,
            version
        );
        LoadEditor(editing);
        RefreshRoster();
        feedback.Text = "Saved locally.";
    }

    void Delete()
    {
        if (editing == null || owner.IsOwner(editing) || version == null)
            return;
        if (
            MessageBox.Show(
                this,
                $"Remove the note, rating and Avoid flag for {editing.Display}?\n\nMatch history and replays will stay. Any unsaved edits for this player will be discarded.",
                "Remove private details",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2
            ) != DialogResult.OK
        )
            return;
        store.Delete(editing, version);
        LoadEditor(editing);
        RefreshRoster();
        feedback.Text = "Private details removed.";
    }

    void RefreshHosts()
    {
        if (hosts != null && playerTabs.SelectedTab == hosts)
            Run(
                () =>
                {
                    if (hosts.RefreshRows(owner, playerSearch.Text.Trim(), editing))
                        UpdateEditorContext();
                },
                background: true
            );
    }

    internal void RefreshRoster()
    {
        RefreshPlayers();
        RefreshHosts();
    }

    void RefreshPlayers()
    {
        var snapshot = roster();
        long nextNotes = store.Revision,
            nextRatings = ratings?.Revision ?? -1,
            nextMatches = matchHistory?.Revision ?? -1;
        if (nextRatings != ratingsRevision)
        {
            ratingsRevision = nextRatings;
            ratingPanel?.RefreshHistory();
            UpdateReplayTab();
        }
        bool historyChanged = nextNotes != notesRevision || nextMatches != matchesRevision;
        bool rosterChanged = snapshot.Revision != rosterRevision || historyChanged;
        if (!rosterChanged && !searchChanged)
            return;
        var nextOwner = PlayerOwner.Resolve(snapshot.Players, matchHistory?.Preferences.OwnBattleTag);
        historyChanged |= owner != nextOwner;
        owner = nextOwner;
        bool canOpen = BattleTag.TryParse(playerSearch.Text.Trim(), out var candidate) && !owner.IsOwner(candidate);
        bool hasEntry = canOpen && store.Find(candidate!) != null;
        addPlayer.Text = hasEntry ? "Edit player" : "Add player";
        addPlayer.Enabled = canOpen;
        if (owner.IsOwner(editing))
            LoadEditor(null);
        if (historyChanged)
        {
            historySnapshot = matchHistory?.Snapshot;
            BattleTag.TryParse(matchHistory?.Preferences.OwnBattleTag ?? "", out ownIdentity);
            savedRows = DirectoryRows(store, historySnapshot, owner).Select(row => Enrich(row, row.Identity)).ToArray();
            rowBuilds += savedRows.Length;
        }
        if (rosterChanged)
        {
            currentRows = snapshot
                .Players.Select(p =>
                {
                    bool self = owner.IsOwner(p.Identity, p.IsSelf);
                    var n = self || p.Identity == null ? null : store.Find(p.Identity);
                    return Enrich(
                        new Row(
                            p.Name,
                            NoteFlag(n),
                            n?.Note ?? "",
                            p.IsObserver
                                ? "Observer"
                                : WardRosterPaint.WithColorName("Slot " + (p.Slot + 1), p.ColorIndex),
                            p.Identity?.Key ?? "",
                            n?.Version ?? "",
                            "—",
                            "—"
                        )
                        {
                            ColorIndex = p.ColorIndex,
                            IsOwner = self,
                            Identity = p.Identity,
                            SavedNote = n,
                        },
                        p.Identity
                    );
                })
                .ToArray();
            rowBuilds += currentRows.Length;
        }
        Bind(current, currentRows.Where(MatchesSearch).ToArray());
        if (historyChanged || searchChanged)
            Bind(
                saved,
                savedRows.Where(r => MatchesSearch(r) && (!r.IsOwner || owner.ExactSearch(playerSearch.Text))).ToArray()
            );
        string noMatch = canOpen
            ? hasEntry
                ? "Choose Edit player to open the saved entry."
                : "Choose Add player to start a private note."
            : "Try another name or press Escape in the search field to clear it.";
        ShowEmpty(
            currentEmpty,
            current.Rows.Count,
            currentRows.Length == 0
                ? snapshot.ObservedUtc == null
                    ? "No current lobby.\n\nJoin a lobby to see its players here."
                    : "Waiting for players…"
                : "No players in this roster match your search.\n\n" + noMatch
        );
        ShowEmpty(
            savedEmpty,
            saved.Rows.Count,
            string.IsNullOrWhiteSpace(playerSearch.Text)
                ? "No saved players yet.\n\nEnter a BattleTag such as Name#1234 to add a player."
                : "No saved players match your search.\n\n" + noMatch
        );
        rosterRevision = snapshot.Revision;
        notesRevision = nextNotes;
        matchesRevision = nextMatches;
        searchChanged = false;
        UpdateEditorContext();
        if (historyChanged)
            UpdatePlayerStats();
        if (snapshot.ObservedUtc == null)
            status.ShowFacts("No current lobby", "", "");
        else
            status.ShowFacts(
                snapshot.Frozen ? "Match roster" : "Current lobby",
                currentRows.Length.ToString(),
                currentRows.Count(p => p.Avoid).ToString()
            );
        // A background refresh never moves the selected row, scroll position,
        // keyboard focus, text caret or the unsaved note editor.
    }

    static void ShowEmpty(Label label, int count, string message)
    {
        if (count == 0)
            label.Text = message;
        label.SetVisible(count == 0);
    }

    bool MatchesSearch(Row row) => row.Matches(playerSearch.Text.Trim());

    Row Enrich(Row row, BattleTag? tag)
    {
        if (row.IsOwner || tag != null)
            row = row with { PersonalRating = PersonalRatingText(row.IsOwner, row.SavedNote) };
        if (tag == null || matchHistory == null)
            return row;
        var me = ownIdentity;
        var history = historySnapshot ?? matchHistory.Snapshot;
        var summary = history.Summary(tag, null, me);
        var report = history.GetLatestElo(tag);
        row = row with
        {
            Elo = report.Number,
            EloHelp = report.Help,
            Games = report.Elo.HasValue ? report.GamesPlayed?.ToString() ?? "—" : "—",
        };
        if (row.Position.Length == 0)
            row = row with { Position = summary.Seen > 0 ? "Match History" : "No recorded match" };
        return WithMatchSummary(row, summary, me);
    }

    internal static Row WithMatchSummary(Row row, PlayerMatchSummary summary, BattleTag? me) =>
        row with
        {
            Skill = summary switch
            {
                { Rating: { } skill } => skill.ToString("0") + (summary.RatedGames < 20 ? "*" : ""),
                { RatedGames: > 0 } => "Per map",
                _ => "—",
            },
            Record = summary switch
            {
                { RatedGames: > 0 } or { Draws: > 0 } => $"{summary.Wins} / {summary.Losses} / {summary.Draws}",
                { Seen: > 0 } => "Unresolved",
                _ => "—",
            },
            Encounters = me switch
            {
                null => "Set your BattleTag",
                _ when me == row.Identity => "You",
                _ => $"{summary.Together} / {summary.Opposed}",
            },
            LastSeen = summary.LastSeenUtc?.ToLocalTime().ToString("yy-MM-dd HH:mm") ?? "—",
            WinRate = summary.WinRate is { } rate ? rate.ToString("0.#") + "%" : "—",
            Departure = summary switch
            {
                { EarlyExits: > 0 } => $"Games left {summary.EarlyExits}",
                { DisconnectRecords: > 0 } => $"DC/unknown {summary.DisconnectRecords}",
                _ => "",
            },
        };

    static BattleTag Parse(string text)
    {
        BattleTag.TryParse(text, out var tag);
        return tag!;
    }

    static string RowIdentity(Row row) => row.Key.Length > 0 ? row.Key : row.Position + ":" + row.BattleTag;

    void Bind(DataGridView grid, Row[] rows)
    {
        // Preserve the current cell and scroll position when only the values changed.
        if (
            grid.DataSource is BindingList<Row> previous
            && previous.Select(RowIdentity).SequenceEqual(rows.Select(RowIdentity))
        )
        {
            UpdateRows(previous, rows);
            return;
        }
        string? selected = (grid.CurrentRow?.DataBoundItem as Row)?.Key ?? editing?.Key;
        int first = grid.FirstDisplayedScrollingRowIndex,
            horizontal = grid.HorizontalScrollingOffset;
        grid.DataSource = new BindingList<Row>(rows.ToList());
        gridRebinds++;
        grid.ClearSelection();
        grid.CurrentCell = null;

        if (!string.IsNullOrEmpty(selected))
            RestoreSelection(grid, selected);
        if (first >= 0 && grid.Rows.Count > 0)
            grid.FirstDisplayedScrollingRowIndex = Math.Min(first, grid.Rows.Count - 1);
        if (horizontal > 0)
            grid.HorizontalScrollingOffset = horizontal;
    }

    void UpdateRows(BindingList<Row> previous, Row[] rows)
    {
        for (int i = 0; i < rows.Length; i++)
        {
            if (previous[i] == rows[i])
                continue;
            previous[i] = rows[i];
            rowUpdates++;
        }
    }

    static void RestoreSelection(DataGridView grid, string selected)
    {
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.DataBoundItem is not Row item || item.Key != selected)
                continue;
            grid.CurrentCell = row.Cells[0];
            row.Selected = true;
            return;
        }
    }

    void ApplyLocalSkill()
    {
        foreach (var table in new[] { current, saved })
        foreach (DataGridViewColumn column in table.Columns)
            if (column.DataPropertyName == "Skill")
                column.Visible = localSkill;
        legend.Text =
            matchHistory != null && localSkill
                ? "* Provisional local skill: fewer than 20 rated games on that map."
                : "";
        UpdateLegend();
    }

    void UpdateLegend()
    {
        bool show =
            legend.Text.Length > 0 && playerTabs.SelectedTab != legacyRatings && playerTabs.SelectedTab != hosts;
        legend.SetVisible(show);
        legendRow.Height = show ? legend.PreferredHeight + legend.Margin.Vertical : 0;
    }

    internal void SetLocalSkill(bool enabled)
    {
        if (localSkill == enabled)
            return;
        localSkill = enabled;
        ApplyLocalSkill();
    }

    void UpdateFooterVisibility()
    {
        bool legacy = playerTabs.SelectedTab == legacyRatings;
        // A child reports Visible = false while this page or its footer is hidden.
        playersFooter?.SetVisible(!legacy && (advancedMode || historyButton != null));
    }

    internal void SetAdvanced(bool advanced)
    {
        advancedMode = advanced;
        reload.Visible = advanced;
        UpdateFooterVisibility();
        foreach (var table in new[] { current, saved })
        foreach (DataGridViewColumn column in table.Columns)
            if (column.DataPropertyName is "Encounters" or "LastSeen" or "Position" or "Games" or "Elo")
                column.Visible = advanced;
        UpdateReplayTab();
    }

    void UpdateReplayTab()
    {
        bool show = advancedMode && ratings?.All().Count > 0;
        if (show == playerTabs.TabPages.Contains(legacyRatings))
            return;
        if (show)
            playerTabs.TabPages.Add(legacyRatings);
        else
        {
            if (playerTabs.SelectedTab == legacyRatings)
                playerTabs.SelectedTab = (TabPage)saved.Parent!;
            playerTabs.TabPages.Remove(legacyRatings);
        }
    }

    internal (long RowBuilds, long Rebinds, long Updates) DiagnosticRefreshWork => (rowBuilds, gridRebinds, rowUpdates);
    internal (int Current, int Saved, string Status) DiagnosticSnapshot =>
        (current.Rows.Count, saved.Rows.Count, status.ValueAt(0));
    internal RatingHistoryPanel DiagnosticRatings =>
        ratingPanel ?? throw new InvalidOperationException("Replay archive is unavailable.");
}
