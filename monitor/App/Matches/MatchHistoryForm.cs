using System.ComponentModel;
using LobbyWatch;
using Wc3.SimpleApi;

internal sealed partial class MatchHistoryForm : WorkspaceForm
{
    readonly MatchHistoryStore store;
    readonly ReplayHistoryService service;
    readonly Action<string>? findLocalMap;
    readonly LinkLabel matchMap = new()
    {
        Name = "MatchMapHash",
        Dock = DockStyle.Top,
        AutoSize = false,
        Height = AppTheme.Small.Height + 12,
        Padding = new(12, 0, 4, 0),
        TextAlign = ContentAlignment.MiddleLeft,
        BackColor = AppTheme.Surface,
        ForeColor = AppTheme.Muted,
        Font = AppTheme.Small,
        LinkColor = AppTheme.Info,
        ActiveLinkColor = AppTheme.Ink,
        VisitedLinkColor = AppTheme.Info,
    };
    readonly Func<MatchReviewView, MatchReviewView>? reviewRatings;
    readonly Func<string, string, string?>? mapMismatch;
    readonly WardText participantFacts = new() { Name = "ParticipantOwner", Dock = DockStyle.Fill };
    readonly StatusFacts participantElo = new(
        ("Starting ELO", WardIcon.Players),
        ("Change", WardIcon.Arrow),
        ("Resulting ELO", WardIcon.Players),
        ("Scoreboard result", WardIcon.Matches)
    )
    {
        Name = "ParticipantScoreboardElo",
        AutoSize = true,
        Visible = false,
    };
    readonly BindingList<ParticipantRow> participantRows = new();
    MatchReviewView? participantReview;
    readonly TextBox folder = new() { ReadOnly = true };
    readonly TextBox self = new()
    {
        Width = 170,
        PlaceholderText = "Name#1234",
        MaxLength = 80,
        AccessibleName = "Your BattleTag",
    };
    readonly WardNumericUpDown recent = new()
    {
        Minimum = 1,
        Maximum = 500,
        Value = 50,
        Width = 65,
        AccessibleName = "Number of recent replays to scan",
    };
    readonly CheckBox automatic = new WardToggle { Text = "Auto-import new replays", AutoSize = true };
    readonly WheelSafeComboBox player = new()
    {
        Name = "HistoryPlayer",
        Width = 180,
        DropDownStyle = ComboBoxStyle.DropDown,
        AccessibleName = "Player filter",
    };
    readonly WardComboBox pool = new()
    {
        Name = "HistoryPool",
        Width = 208,
        DropDownWidth = 360,
        AccessibleName = "Map filter",
        CompactCaption = item =>
            item is MapChoice { AcrossVersions: true, Pool: { } name } ? GameText.Plain(name) + " · all" : null,
    };

    // Cheat-map games are discarded, so the list leaves them out unless asked.
    readonly WardComboBox games = new()
    {
        Name = "HistoryGames",
        Width = 194,
        AccessibleName = "Which games to list",
    };

    // One list for the life of the page. Updates edit it in place (SyncRows).
    readonly BindingList<MatchRow> matchRows = new();
    readonly PlayerRecordStrip summary = new()
    {
        Name = "PlayerHistorySummary",
        Dock = DockStyle.Fill,
        Padding = new(14, 10, 14, 10),
        BackColor = Color.White,
    };
    readonly MatchOverview selectedMatch = new()
    {
        Name = "SelectedMatchSummary",
        Dock = DockStyle.Fill,
        Padding = new(12),
        ForeColor = AppTheme.Ink,
        BackColor = AppTheme.Surface,
    };
    readonly StatusFacts status = new(("Import status", WardIcon.Source), ("Replay", WardIcon.File));
    readonly LinkLabel importIssues = new()
    {
        Name = "ReplayImportIssues",
        AutoSize = true,
        Anchor = AnchorStyles.Right,
        LinkColor = AppTheme.Warning,
        ActiveLinkColor = AppTheme.Ink,
        VisitedLinkColor = AppTheme.Warning,
        Font = AppTheme.Small,
        Margin = new(12, 0, 0, 0),
        Visible = false,
    };
    string displayedServiceStatus = "";
    IReadOnlyList<ReplayImportProblem>? displayedProblems;
    readonly LobbyWatchTabs matchTabs = new() { Dock = DockStyle.Fill };
    readonly DataGridView matches = Grid("RecordedMatches"),
        participants = Grid("MatchParticipants");
    readonly TextBox evidence = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
    };
    readonly WardComboBox decision = new()
    {
        Name = "MatchResultChoice",
        Width = 250,
        AccessibleName = "Result to record for this match",
        CompactCaption = item =>
            item switch
            {
                DecisionChoice { MapCheat: true } => "Mark cheat map",
                DecisionChoice { MapCheat: false } => "Accept map",
                DecisionChoice { MapSha1.Length: > 0 } => "Undo map review",
                DecisionChoice { Result: MatchResultKind.Excluded } => "Ignore match",
                DecisionChoice { Result: null } => "Automatic",
                _ => null,
            },
    };
    readonly Button scan = new WardButton()
    {
        Name = "ScanRecentReplays",
        Symbol = WardIcon.Search,
        Text = "Scan replays",
        AutoSize = true,
    };
    readonly Button importFile = new WardButton()
    {
        Name = "ImportReplayFile",
        Symbol = WardIcon.File,
        Text = "Import file…",
        AutoSize = true,
    };
    readonly Button recovery = new WardButton()
    {
        Name = "LegionRecoveryOptions",
        Text = "Legion stats…",
        AccessibleName = "Legion stats, optional online recovery",
        AutoSize = true,
    };
    readonly Button cancel = new WardButton()
    {
        Text = "Cancel import",
        AutoSize = true,
        Enabled = false,
    };
    readonly Button saveResult = new WardButton()
    {
        Name = "SaveMatchResult",
        Text = "Save result",
        AutoSize = true,
    };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly CancellationTokenSource closing = new();
    CancellationTokenSource? importing;
    long revision = -1;
    Dictionary<string, PostGameSession> observedByReplay = [];
    PostGameSession[] withoutReplay = [];
    bool binding,
        disposed;

    // Local skill is an experimental setting, off by default. With it off the
    // page shows results, records and win rates only.
    bool advanced,
        localSkill;

    sealed record MatchRow(
        string Id,
        DateTimeOffset RecordedAt,
        string Map,
        string Outcome,
        string Evidence,
        string LocalSkill,
        string GameElo,
        string Length
    )
    {
        public string HistoryKey { get; init; } = Id;
        public string EloHelp { get; init; } = "";
        public string Saved => RecordedAt.ToLocalTime().ToString("MMM d · HH:mm");
        public string Host { get; init; } = "";
        public string MapName { get; init; } = "";
        public string MapSha1 { get; init; } = "";
        public MapStanding Standing { get; init; }
        public bool Held => Standing == MapStanding.Unreviewed && Outcome is not ("Ignored" or "Excluded");
        public string? Mismatch { get; init; }
        public bool Excluded { get; init; }
        public bool ShortRecording { get; init; }
        public bool MapWarning => Mismatch != null && Excluded;
        public string Result =>
            Standing == MapStanding.Cheat ? "Cheat map"
            : MapWarning ? MapFlagText.Fraudulent
            : ShortRecording ? "Under 2 min"
            : Held ? $"Held · {Outcome}"
            : Outcome;
        public string MapReview =>
            Standing switch
            {
                MapStanding.Official => "Official",
                MapStanding.Accepted => "Accepted",
                MapStanding.Cheat => "Cheat map",
                MapStanding.NotTracked => "Not tracked",
                _ => MapSha1.Length == 40 ? "Needs review" : "No hash",
            };
        public string LobbyAndMap => MapName.Length > 0 && Map != MapName ? Map + "\n" + MapName : Map;
    }

    sealed record ParticipantRow(
        string Name,
        string Team,
        string Result,
        string LocalSkill,
        string GameElo,
        string EarlyLeave,
        bool IsOwner
    )
    {
        public string BattleTag => IsOwner ? Name + " (You)" : Name;
        public int? ColorIndex { get; init; }
        public string EloHelp { get; init; } = "";
    }

    sealed record DecisionChoice(string Title, MatchResultKind? Result, int? Winner = null)
    {
        // A choice about the map file rather than this one result. It applies to every game on that file.
        public string MapSha1 { get; init; } = "";
        public bool? MapCheat { get; init; }

        public override string ToString() => Title;
    }

    static DataGridView Grid(string name) =>
        new WardGrid()
        {
            Name = name,
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AutoGenerateColumns = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            RowHeadersVisible = false,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        };

    public MatchHistoryForm(
        MatchHistoryStore store,
        ReplayHistoryService service,
        BattleTag? selected = null,
        bool advanced = false,
        Action<ResolvedMatch>? openReview = null,
        Action<PostGameSession>? reviewObserved = null,
        bool localSkill = false,
        MatchColumnSetting[]? savedColumns = null,
        Action<MatchColumnSetting[]>? saveColumns = null,
        Func<MatchReviewView, MatchReviewView>? reviewRatings = null,
        Action<string>? findLocalMap = null,
        Func<string, string, string?>? mapMismatch = null
    )
    {
        this.findLocalMap = findLocalMap;
        this.mapMismatch = mapMismatch;
        matchMap.LinkClicked += (_, _) =>
        {
            if (matches.CurrentRow?.DataBoundItem is MatchRow { MapSha1.Length: 40 } current)
                this.findLocalMap?.Invoke(current.MapSha1);
        };
        this.saveColumns = saveColumns;
        this.reviewRatings = reviewRatings;
        this.store = store;
        this.service = service;
        this.advanced = advanced;
        this.localSkill = localSkill;
        summary.ShowSkill = selectedMatch.ShowSkill = localSkill;
        Text = "LobbyWatch · Matches";
        Size = new(1380, 940);
        MinimumSize = new(1120, 800);
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.Window(this);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 7,
            Padding = new(20, 12, 20, 12),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        var preferencesRow = new RowStyle(SizeType.Absolute, 0);
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Absolute, 44));
        layout.RowStyles.Add(new(SizeType.Absolute, 114));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(preferencesRow);
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(BuildHeader(), 0, 0);
        var filters = BuildFilterRow();
        layout.Controls.Add(filters, 0, 1);
        layout.Controls.Add(summary, 0, 2);
        ConfigureTables(filters, savedColumns ?? []);
        layout.Controls.Add(BuildWorkspaceSplit(openReview, reviewObserved), 0, 3);
        AddPreferencesAndFooter(layout, preferencesRow);
        Controls.Add(layout);
        AppTheme.Apply(this);
        AppTheme.SetCueBanner(player, "All players");
        WireGridPainting();
        matches.CellToolTipTextNeeded += (_, e) =>
        {
            if (
                e.RowIndex >= 0
                && e.ColumnIndex >= 0
                && matches.Columns[e.ColumnIndex].DataPropertyName == "GameElo"
                && matches.Rows[e.RowIndex].DataBoundItem is MatchRow row
            )
                e.ToolTipText = row.EloHelp;
        };
        ControlHelp.SetGridDetail(matches, (r, c) =>
            r >= 0 && c >= 0 && matches.Columns[c].DataPropertyName == "GameElo"
                ? (matches.Rows[r].DataBoundItem as MatchRow)?.EloHelp
                : null
        );
        ControlHelp.SetGridDetail(participants, (r, c) =>
            r >= 0 && c >= 0 && participants.Columns[c].DataPropertyName == "GameElo"
                ? (participants.Rows[r].DataBoundItem as ParticipantRow)?.EloHelp
                : null
        );
        ControlHelp.Set(
            scan,
            "Scan saved replays offline",
            "Choose a folder under Replay options to import recent games. Copies of the same replay count once. Active recordings and unsupported files are skipped.",
            () => "Wait for the current import to finish, or cancel it."
        );
        ControlHelp.Set(
            cancel,
            "Cancel replay import",
            "Stop importing replays. Games already saved stay in your history.",
            () => "Start an import first."
        );
        ControlHelp.Set(
            saveResult,
            "Review this match result",
            "You can record a result from the observed teams without a replay. Choose Automatic to undo your decision. A recorded early departure can count as a personal loss in a draw.",
            () => "Select a game with a uniquely identified roster."
        );
        ControlHelp.Set(
            automatic,
            "Import replays",
            "Check this folder once a minute. Monitoring also looks for a saved replay after a game, even with this option off. Both checks stay offline."
        );
        ControlHelp.Set(
            summary,
            "Reading a player record",
            "Win rate is wins divided by wins plus losses. A player can receive a personal loss for leaving early even when the match ends in a win or draw for their team. Games left counts recorded early departures in this history."
        );
        var options = store.Preferences;
        folder.Text = options.Folder;
        if (folder.TextLength == 0)
        {
            var paths = ReplayHistoryService.FindFolders();
            if (paths.Count == 1)
                folder.Text = paths[0];
        }
        self.Text = options.OwnBattleTag;
        recent.Value = options.RecentCount;
        automatic.Checked = options.AutoImport;
        player.Text = selected?.Display ?? options.OwnBattleTag;
        player.TextChanged += (_, _) =>
        {
            if (!binding)
                RefreshView();
        };
        pool.ChosenChanged += (_, _) =>
        {
            if (!binding)
                RefreshView();
        };
        games.ChosenChanged += (_, _) =>
        {
            if (!binding)
                RefreshView();
        };
        // SelectionChanged can run before CurrentRow switches to the new match.
        matches.CurrentCellChanged += (_, _) =>
        {
            if (!binding)
                ShowMatch();
        };
        participants.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && participants.Rows[e.RowIndex].DataBoundItem is ParticipantRow row)
                player.Text = row.Name;
        };
        scan.Click += async (_, _) => await ImportRecent();
        importFile.Click += async (_, _) => await ChooseReplay();
        recovery.Click += async (_, _) => await ConfigureRecovery();
        cancel.Click += (_, _) =>
        {
            importing?.Cancel();
            service.Cancel();
        };
        ControlHelp.Set(
            importFile,
            "Import a saved replay",
            "Read one saved replay offline. You can choose a file from any folder."
        );
        ControlHelp.Set(
            recovery,
            "Optional online recovery",
            "Look up missing Legion TD starting stats for a player, a game or your history. You can review what will be sent before confirming each request."
        );
        participants.CurrentCellChanged += (_, _) =>
        {
            if (!binding)
                ShowPlayerEvidence();
        };
        saveResult.Click += async (_, _) => await SaveReview();
        timer.Tick += (_, _) =>
        {
            if (Visible)
                RefreshTick();
        };
        Shown += (_, _) =>
        {
            RefreshView();
            timer.Start();
        };
        // Start on the match list. Focusing the editable player filter instead
        // would open the page with its text selected, as if mid-edit.
        ActiveControl = matches;
        VisibleChanged += (_, _) => ClearFilterHighlight();
        player.Resize += (_, _) => ClearFilterHighlight();
        RefreshView();
    }

    bool warningsChanged;

    internal void MapWarningsChanged() => warningsChanged = true;

    internal override void RefreshTick()
    {
        if (store.Revision != revision || warningsChanged)
            RefreshView();
        // A failed automatic import may leave the ledger unchanged. Its
        // status and reasons still need to appear without reopening the page.
        bool issuesChanged = !ReferenceEquals(displayedProblems, service.Problems);
        if (displayedServiceStatus != service.Status || issuesChanged)
        {
            RenderStatus();
            RefreshImportNotices();
            if (issuesChanged)
                ShowMatch();
        }
        UpdateBusy();
    }

    readonly StatusFacts counts = new(
        ("Shown", WardIcon.Matches),
        ("Counted", WardIcon.Check),
        ("Not counted", WardIcon.Review)
    );

    // Keep the count of already recorded matches visible across status refreshes.
    void RenderStatus() =>
        status.ShowFacts(
            service.Status,
            !service.Busy && service.LastImport is { Recovery: null } scan
                ? $"{scan.AlreadyKnown} already recorded"
                : ""
        );

    // An editable combo box highlights its whole text whenever its value or
    // size changes, even without focus, which reads as a half-finished edit.
    void ClearFilterHighlight()
    {
        if (!IsHandleCreated || IsDisposed)
            return;
        BeginInvoke(() =>
        {
            if (!IsDisposed && !player.Focused)
                player.SelectionLength = 0;
        });
    }

    Control BuildPreferences()
    {
        var root = new TableLayoutPanel
        {
            Name = "ReplayPreferences",
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 2,
            Margin = Padding.Empty,
        };
        root.ColumnStyles.Add(new(SizeType.Percent, 100));
        root.ColumnStyles.Add(new(SizeType.AutoSize));
        root.ColumnStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.Absolute, 42));
        root.RowStyles.Add(new(SizeType.Absolute, 42));
        var choose = new WardButton { Text = "Choose folder…", AutoSize = true };
        choose.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Choose the autosaved Multiplayer replay folder",
                SelectedPath = folder.Text,
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                folder.Text = dialog.SelectedPath;
        };
        ControlHelp.Set(
            choose,
            "Choose an autosave folder",
            "Choose the Multiplayer folder containing saved .w3g files. Only this folder is scanned; subfolders are not traversed."
        );
        folder.AccessibleName = "Autosaved replay folder";
        folder.PlaceholderText = "Choose the folder Warcraft III autosaves multiplayer replays to";
        root.Controls.Add(new WardInputFrame(folder) { Dock = DockStyle.Fill, Margin = new(0, 3, 8, 3) }, 0, 0);
        root.Controls.Add(choose, 1, 0);
        root.Controls.Add(recovery, 2, 0);
        var options = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        var save = new WardButton
        {
            Text = "Save options",
            AutoSize = true,
            Margin = new(12, 1, 0, 0),
        };
        Label OptionLabel(string text, int left) =>
            new()
            {
                Text = text,
                AutoSize = true,
                Margin = new(left, 10, 6, 0),
                ForeColor = AppTheme.Muted,
            };
        automatic.Margin = new(14, 1, 0, 0);
        options.Controls.AddRange([
            OptionLabel("Your BattleTag", 0),
            new WardInputFrame(self) { Width = 190, Margin = new(0, 1, 0, 0) },
            OptionLabel("Replays to scan", 14),
            new WardInputFrame(recent) { Width = 86, Margin = new(0, 1, 0, 0) },
            automatic,
            save,
        ]);
        save.Click += async (_, _) =>
        {
            try
            {
                var next = ReadOptions();
                await Task.Run(() => store.SavePreferences(next));
                RefreshView();
                status.ShowFacts("Replay options saved", "");
            }
            catch (Exception e)
            {
                ShowError(e);
            }
        };
        ControlHelp.Set(
            save,
            "Save replay options",
            "Save your full BattleTag, replay folder, recent-file limit and automatic-import choice. Your identity controls teammate/opponent comparisons and which games are excluded because you left early or had a disconnect/unknown-outcome record. Changing it can recalculate history."
        );
        root.Controls.Add(options, 0, 1);
        root.SetColumnSpan(options, 3);
        return root;
    }

    static void Columns(DataGridView grid, (string Title, string Property, int Weight)[] columns)
    {
        foreach (var c in columns)
            grid.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    HeaderText = c.Title,
                    DataPropertyName = c.Property,
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = c.Weight,
                    MinimumWidth = c.Property == "GameElo" ? 100 : 65,
                    SortMode = DataGridViewColumnSortMode.NotSortable,
                }
            );
    }

    ReplayHistorySettings ReadOptions()
    {
        if (self.TextLength > 0 && !BattleTag.TryParse(self.Text.Trim(), out _))
            throw new InvalidDataException("Enter your full BattleTag, including # and its digits.");
        if (automatic.Checked && !Directory.Exists(folder.Text))
            throw new InvalidDataException("Choose a replay folder before enabling automatic imports.");
        var options = store.Preferences;
        options.Folder = folder.Text;
        options.OwnBattleTag = self.Text.Trim();
        options.AutoImport = automatic.Checked;
        options.RecentCount = (int)recent.Value;
        return options;
    }

    async Task ImportRecent()
    {
        try
        {
            var options = ReadOptions();
            importing = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
            UpdateBusy();
            await Task.Run(() => store.SavePreferences(options), importing.Token);
            var progress = new Progress<ReplayImportProgress>(p =>
            {
                if (!IsDisposed)
                    status.ShowFacts($"Reading {p.Completed} of {p.Total}", p.FileName);
            });
            var result = await service.ScanAsync(options, progress, importing.Token);
            if (closing.IsCancellationRequested)
                return;
            RefreshView();
            if (result == null)
                status.ShowFacts("Import already running", "");
            else
                RenderStatus();
            ShowMatch();
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed)
                status.ShowFacts("Import cancelled", "");
        }
        catch (Exception e)
        {
            ShowError(e);
        }
        finally
        {
            importing?.Dispose();
            importing = null;
            if (!IsDisposed)
                UpdateBusy();
        }
    }

    void UpdateBusy()
    {
        bool busy = service.Busy || importing != null;
        scan.Enabled = importFile.Enabled = recovery.Enabled = !busy;
        cancel.Enabled = busy;
        cancel.SetVisible(busy);
    }

    void RefreshImportNotices()
    {
        displayedServiceStatus = service.Status;
        displayedProblems = service.Problems;
        int count = service.Problems.Count;
        importIssues.Text = count == 1 ? "1 import issue" : $"{count} import issues";
        importIssues.Visible = count > 0;
        importIssues.AccessibleDescription = string.Join(
            Environment.NewLine,
            service.Problems.Select(p => p.FileName + ": " + p.Reason)
        );
    }

    void ShowImportProblems()
    {
        var problems = service.Problems;
        if (problems.Count == 0)
            return;
        using var dialog = new Form
        {
            Text = "Replay import issues",
            Size = new(820, 440),
            MinimumSize = new(500, 300),
            StartPosition = FormStartPosition.CenterParent,
            Padding = new(16),
        };
        var report = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Text = string.Join("\r\n\r\n", problems.Select(p => p.FileName + "\r\n" + p.Reason)),
            AccessibleName = "Replay filenames and import errors",
        };
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 48,
            FlowDirection = FlowDirection.RightToLeft,
        };
        var close = new WardButton
        {
            Text = "Close",
            AutoSize = true,
            DialogResult = DialogResult.OK,
        };
        footer.Controls.Add(close);
        dialog.AcceptButton = close;
        dialog.CancelButton = close;
        dialog.Controls.Add(report);
        dialog.Controls.Add(footer);
        AppTheme.Window(dialog);
        AppTheme.Apply(dialog);
        dialog.ShowDialog(this);
    }

    async Task SaveReview()
    {
        if (matches.CurrentRow?.DataBoundItem is not MatchRow row || decision.ChosenItem is not DecisionChoice choice)
            return;
        try
        {
            await Task.Run(() =>
            {
                if (choice.MapSha1.Length > 0)
                    store.ReviewMap(choice.MapSha1, choice.MapCheat);
                else
                    store.Decide(row.Id, choice.Result, choice.Winner);
            });
            if (!IsDisposed)
                RefreshView();
        }
        catch (Exception e)
        {
            ShowError(e);
        }
    }

    void ShowError(Exception error)
    {
        if (!IsDisposed)
        {
            status.ShowFacts(error.Message, "");
            evidence.Text = error.Message;
        }
    }

    internal void RefreshView()
    {
        var snapshot = store.Snapshot;
        string query = player.Text.Trim();
        binding = true;
        try
        {
            MapChoice map = RefreshMapChoices(snapshot);
            var gamesFilter = games.ChosenItem as GamesFilter ?? GamesFilter.Normal;
            if (store.Revision != revision)
                RefreshHistoryIndex(snapshot, query);
            BattleTag.TryParse(query, out var selected);
            BattleTag.TryParse(store.Preferences.OwnBattleTag, out var me);
            var subject = selected ?? (query.Length == 0 ? me : null);
            var observedStandings = withoutReplay.ToDictionary(game => game.Id, store.Standing);
            var rows = ListMatches(snapshot, map, gamesFilter, query, selected, subject, observedStandings);
            // Only the rows that differ are touched; the selected match and
            // the scroll position stay where they are.
            matches.SyncRows(matchRows, rows, row => row.HistoryKey);
            warningsChanged = false;
            RenderSummary(subject == null ? null : snapshot.Summary(subject, map.Pool, me), subject, me);
            revision = store.Revision;
            // The first number follows the filters; the other two describe the whole history.
            int total = snapshot.Matches.Count + withoutReplay.Length;
            int cheat =
                snapshot.Matches.Count(m => m.Map.Standing == MapStanding.Cheat)
                + observedStandings.Values.Count(s => s.Standing == MapStanding.Cheat);
            int held =
                snapshot.Matches.Count(m => m.HeldForMapReview)
                + observedStandings.Values.Count(s => s.Standing == MapStanding.Unreviewed);
            int counted = snapshot.Matches.Count(m => m.CountsAnyPersonal);
            int ignored = snapshot.Matches.Count(m =>
                m.Result == MatchResultKind.Excluded && m.Map.Standing != MapStanding.Cheat
            );
            counts.ShowFacts($"{rows.Length} of {total}", counted.ToString(), (total - counted).ToString());
            counts.SetDetail(
                2,
                $"Across all matches\r\nHeld: {held}\r\nDiscarded: {cheat}\r\nIgnored: {ignored}\r\n"
                    + "Matches without a resolved personal result also stay out of player records."
            );
            counts.Fit(counts.ClientSize.Width);
            RenderStatus();
            RefreshImportNotices();
        }
        finally
        {
            binding = false;
        }
        ShowMatch();
        UpdateBusy();
        ClearFilterHighlight();
    }

    static string Rate(int wins, int losses) => wins + losses == 0 ? "—" : $"{100.0 * wins / (wins + losses):0.#}%";

    static string UnratedSkillText(MatchResultKind result) =>
        result switch
        {
            MatchResultKind.Draw => "No change",
            MatchResultKind.Excluded => "Ignored",
            _ => "—",
        };

    static string PlayerResult(ResolvedMatch game, MatchPlayer player) =>
        game.ResultFor(player) + (game.CountsPersonal(player) && game.LeftEarly(player) ? " (early exit)" : "");

    static string Departure(ResolvedMatch game, MatchPlayer player)
    {
        string when = game.DepartureMilliseconds(player) is { } ms
            ? " at " + TimeSpan.FromMilliseconds(ms).ToString(@"h\:mm\:ss")
            : "";
        if (game.LeftEarly(player))
            return "Left early" + when + (player.DisconnectReported ? " · DC/unknown" : "");
        return player.DisconnectReported ? "DC/unknown" + when
            : game.ScoreboardFor(player) is { } row ? game.Scoreboard?.FinishStatus(row.Name) ?? "—"
            : "—";
    }

    void RenderSummary(PlayerMatchSummary? s, BattleTag? subject, BattleTag? me)
    {
        if (s == null)
        {
            summary.Show(null, "Your player record", false);
            summary.Text =
                "Choose a full BattleTag to see their record, "
                + (localSkill ? "local skill, " : "")
                + "last seen, and your results together.\n\n"
                + (
                    localSkill
                        ? "Local skill starts at 1500 per map and carries across its versions. Choose a version under Map to see its record.\n"
                        : ""
                )
                + "Win rates use personal wins divided by wins plus losses.";
            return;
        }
        summary.Show(s, subject!.Display, me != null && me.Key != subject.Key);
        string rating = s.Rating?.ToString("0") ?? (s.RatedGames == 0 ? "Unrated" : "Separate ratings by map");
        string provisional = s.RatedGames < 20 ? " · Provisional" : "";
        string last = s.LastSeenUtc?.ToLocalTime().ToString("g") ?? "Never recorded";
        summary.Text =
            $"{subject!.Display}  ·  "
            + (localSkill ? $"Local skill {rating}{provisional}  ·  " : "")
            + $"{s.Wins}W / {s.Losses}L / {s.Draws}D  ·  Win rate {Rate(s.Wins, s.Losses)}\n"
            + $"{s.Seen} appearances · {s.Unresolved} unresolved · Games left {s.EarlyExits} · DC/unknown {s.DisconnectRecords} · Last seen {last}\n";
        if (me == null)
            summary.Text += "Set your full BattleTag above to calculate teammate and opponent records.";
        else if (me.Key == subject.Key)
            summary.Text += "Select another player to compare your results as teammates and opponents.";
        else
            summary.Text +=
                $"Together: {s.Together} games · your record {s.TogetherWins}W / {s.TogetherLosses}L / {s.TogetherDraws}D · {Rate(s.TogetherWins, s.TogetherLosses)}\n"
                + $"Opponents: {s.Opposed} games · your record {s.AgainstWins}W / {s.AgainstLosses}L / {s.AgainstDraws}D · {Rate(s.AgainstWins, s.AgainstLosses)}\n"
                + $"Without them as a teammate: {Rate(s.MyOtherWins, s.MyOtherLosses)} ({s.MyOtherWins + s.MyOtherLosses} decided games). Association, not causal impact.";
    }

    public bool SelectMatch(string id)
    {
        player.Text = "";
        pool.SelectedItem = MapChoice.All;
        RefreshView();
        DataGridViewRow? Find() =>
            matches
                .Rows.Cast<DataGridViewRow>()
                .FirstOrDefault(r => r.DataBoundItem is MatchRow m && (m.Id == id || m.HistoryKey == id));
        var row = Find();
        if (row == null)
        {
            games.SelectedItem = GamesFilter.All;
            RefreshView();
            row = Find();
        }
        if (row != null)
        {
            matches.CurrentCell = row.Cells[matches.Columns.GetFirstColumn(DataGridViewElementStates.Visible)!.Index];
            row.Selected = true;
            ShowMatch();
            matchTabs.SelectedIndex = 0; // Overview
        }
        return row != null;
    }

    void ShowMapLink(MatchRow? row)
    {
        string sha1 = row?.MapSha1 ?? "";
        bool known = sha1.Length == 40;
        bool link = known && findLocalMap != null;
        string text = !known
            ? "No map hash recorded"
            : (link ? "Find in Local maps  ·  " : "") + "SHA-1 " + sha1[..12] + "…";
        if (matchMap.Text != text)
        {
            matchMap.Text = text;
            matchMap.LinkArea = new LinkArea(0, link ? text.Length : 0);
            matchMap.TabStop = link;
        }
        ControlHelp.SetDetail(
            matchMap,
            known
                ? $"Recorded map SHA-1\r\n{sha1}\r\nSearch the current Local maps folder by exact hash. A matching copy may no longer be present."
                : "A filename alone cannot identify this map. File review requires the recorded SHA-1."
        );
        matchMap.SetVisible(row != null);
    }

    static string MapIdentityText(string file, string hash)
    {
        string name = GameText.Plain(MapFileNames.Leaf(file));
        return (name.Length > 0 ? $"\r\nMap filename: {name}" : "")
            + (
                hash.Length == 40
                    ? $"\r\nRecorded map SHA-1: {hash}"
                    : "\r\nMap SHA-1 not recorded. The filename alone cannot identify a file to review."
            );
    }

    void ShowMatch()
    {
        string importDetail = string.Join(
            Environment.NewLine,
            service.Problems.Select(p => p.FileName + ": " + p.Reason)
        );
        var row = matches.CurrentRow?.DataBoundItem as MatchRow;
        ShowMapLink(row);
        var game = row == null ? null : store.Snapshot.Matches.FirstOrDefault(m => m.Match.Id == row.Id);
        saveResult.Enabled = game != null;
        if (game == null && row != null && store.ObservedGames.FirstOrDefault(g => g.Id == row.Id) is { } observed)
        {
            var review = MatchReviewView.Waiting(
                observed,
                store.ObservedCounters(observed),
                store.Preferences.OwnBattleTag,
                store.Standing(observed),
                store.Snapshot
            );
            review = ReviewWithRatings(review) with { MapMismatch = row.Mismatch };
            BattleTag.TryParse(
                player.Text.Trim().Length > 0 ? player.Text.Trim() : store.Preferences.OwnBattleTag,
                out var selectedPerson
            );
            participantReview = review;
            selectedMatch.Show(
                review,
                personal: selectedPerson == null
                    ? ""
                    : review.Players.FirstOrDefault(p => p.Identity == selectedPerson)?.Result ?? ""
            );
            selectedMatch.Text = observed.Title + "\n" + row.Result;
            matchEvidence =
                (row.Mismatch == null ? "" : row.Mismatch + "\r\n\r\n")
                + review.Evidence
                + MapIdentityText(observed.MapFile, observed.MapSha1)
                + (
                    observed.Players.Any(p => p.Identity == null)
                        ? "\r\nThe roster is incomplete. A result could be assigned to the wrong player."
                        : "\r\nNo unique replay match. This observation is kept separate to avoid double counting."
                )
                + BoardEvidence(observed.Scoreboard);
            SetChoices("", [], null);
            SetParticipants(
                review
                    .Players.Select(p => new ParticipantRow(
                        p.Name,
                        review.TeamLabel(p.Team),
                        p.Result,
                        p.Departure,
                        p.RosterElo,
                        "—",
                        p.IsOwner
                    )
                    {
                        ColorIndex = p.ColorIndex,
                        EloHelp = p.EloHelp,
                    })
                    .ToArray()
            );
            ShowPlayerEvidence();
            return;
        }
        if (game == null)
        {
            participantReview = null;
            selectedMatch.Show(null);
            selectedMatch.Text = "Select a recorded match to see its result and participants.";
            SetChoices("", [], null);
            SetParticipants([]);
            evidence.Text =
                importDetail.Length > 0
                    ? importDetail
                    : "No matching games yet. Finish a two-team game with monitoring on, or import a saved replay.";
            return;
        }
        string teamResult = game.Result switch
        {
            MatchResultKind.TeamWin => game.TeamResult,
            MatchResultKind.Draw => "Draw · no contest",
            _ => game.Result.ToString(),
        };
        selectedMatch.Text =
            $"{GameText.Plain(game.Match.MapName)}\n{row!.RecordedAt.ToLocalTime():yyyy-MM-dd HH:mm} · {row.Length}\n\nDisplayed result: {row.Result} · {game.Source}\nTeam result: {teamResult}\n"
            + (localSkill ? $"Local skill: {row.LocalSkill} · " : "")
            + $"Game ELO: {row.GameElo}\n";
        BattleTag.TryParse(
            player.Text.Trim().Length > 0 ? player.Text.Trim() : store.Preferences.OwnBattleTag,
            out var subject
        );
        bool hasPlayer = subject != null && game.Match.Players.Any(p => MatchLedger.Key(p.BattleTag) == subject.Key);
        var played = observedByReplay.GetValueOrDefault(game.Match.Id);
        var matchReview = ReviewWithRatings(
            MatchReviewView.From(game, store.Snapshot, played, store.Preferences.OwnBattleTag)
        ) with
        {
            MapMismatch = row.Mismatch,
        };
        participantReview = matchReview;
        selectedMatch.Show(matchReview, row.Length, hasPlayer ? row.Outcome : "", row.LocalSkill, row.GameElo);
        var choices = new List<DecisionChoice> { new("Automatic (follow the evidence)", null) };
        if (game.Match.TeamsReliable && MatchLedger.Interruption(game.Match, store.Preferences.OwnBattleTag) == null)
        {
            if (!game.Match.ExplicitDraw)
                foreach (int team in game.Match.Players.Select(p => p.Team).Distinct().Order())
                    choices.Add(new DecisionChoice($"Team {team + 1} won", MatchResultKind.TeamWin, team));
            choices.Add(new DecisionChoice("Draw / no contest", MatchResultKind.Draw));
        }
        choices.Add(new DecisionChoice("Keep unresolved", MatchResultKind.Unknown));
        choices.Add(new DecisionChoice("Ignore / disconnected / aborted", MatchResultKind.Excluded));
        // The map file itself. Offered whenever the file is not a known official build.
        string sha1 = game.Match.MapSha1;
        bool mapReviewed = store.MapReviews.Any(r => r.Sha1 == sha1);
        if (
            sha1.Length == 40
            && (game.Map.Standing is MapStanding.Unreviewed or MapStanding.Cheat or MapStanding.Accepted || mapReviewed)
        )
        {
            if (game.Map.Standing != MapStanding.Accepted)
                choices.Add(
                    new DecisionChoice("Map file: accept, count its games", null) { MapSha1 = sha1, MapCheat = false }
                );
            if (!(mapReviewed && game.Map.Standing == MapStanding.Cheat))
                choices.Add(
                    new DecisionChoice("Map file: cheat map, discard its games", null)
                    {
                        MapSha1 = sha1,
                        MapCheat = true,
                    }
                );
            if (mapReviewed)
                choices.Add(new DecisionChoice("Map file: remove my review", null) { MapSha1 = sha1 });
        }
        var savedChoice =
            game.SourceKind == MatchSourceKind.OwnerReview
                ? choices.FirstOrDefault(c => c.Result == game.Result && c.Winner == game.WinnerTeam) ?? choices[0]
                : choices[0];
        SetChoices($"{row.HistoryKey}|{savedChoice.Title}|{sha1}", choices, savedChoice);
        var ratings = store
            .Snapshot.Ratings.Where(p => p.MatchId == game.Match.Id)
            .ToDictionary(p => MatchLedger.Key(p.BattleTag));
        var reviewPlayers = matchReview.Players.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        SetParticipants(
            game.Match.Players.OrderBy(p => p.Team)
                .ThenBy(p => p.Color)
                .Select(p =>
                {
                    var rating = ratings.GetValueOrDefault(MatchLedger.Key(p.BattleTag));
                    var reviewed = reviewPlayers[p.BattleTag];
                    return new ParticipantRow(
                        p.BattleTag,
                        p.Team < 0 ? "Unknown" : "Team " + (p.Team + 1),
                        PlayerResult(game, p),
                        rating == null ? UnratedSkillText(game.Result) : $"{rating.Before:0} → {rating.After:0}",
                        game.Result == MatchResultKind.Excluded ? "Ignored" : reviewed.RosterElo,
                        Departure(game, p),
                        reviewed.IsOwner
                    )
                    {
                        ColorIndex = reviewed.ColorIndex,
                        EloHelp = reviewed.EloHelp,
                    };
                })
                .ToArray()
        );
        string mapLine = game.Map.Standing switch
        {
            MapStanding.Official => "Map file: official. " + game.Map.Reason,
            MapStanding.Accepted => "Map file: accepted. " + game.Map.Reason,
            MapStanding.Unreviewed when sha1.Length == 0 => game.Map.Reason
                + " Results cannot count until the map is identified.",
            MapStanding.Unreviewed => "Map file: needs review. "
                + game.Map.Reason
                + " The result is shown, but the game is not counted until the file is recognised or you accept it.",
            MapStanding.Cheat => "Map file: cheat map. " + game.Map.Reason + MapVerdict.Discarded,
            _ => "Map file: not a map LobbyWatch keeps records for.",
        };
        string participantNote = "";
        if (matchReview.Players.Any(p => p.Scoreboard != null))
            participantNote = "Select a participant to see their recorded Legion scoreboard result and ELO.\r\n";
        else if (game.Counted)
            participantNote = "Early leavers receive personal losses; teammates keep their team's result.\r\n";
        string recording;
        if (matchReview.ReplayAvailable)
        {
            recording =
                "\r\nDeparture records do not establish whether leaving was intentional. No automatic Avoid flag or ban is created.\r\n"
                + $"\r\nSaved file: {game.Match.FileName}\r\nSaved time: {game.Match.SavedUtc:O} (file timestamp; not a server match time)"
                + $"\r\nReplay SHA-256: {game.Match.ReplaySha256}\r\nContent identity: {game.Match.Id}";
        }
        else
        {
            recording = $"\r\nObserved end: {game.Match.SavedUtc.ToLocalTime():g}";
            if (game.Scoreboard == null)
                recording += "\r\nNo final scoreboard was captured.";
            recording += "\r\nNo matching saved replay.";
        }
        string recordedDraw = game.IgnoredDraw
            ? "\r\nA draw was recorded, but the interruption rule excludes this game from player records."
            : "";
        matchEvidence =
            (row.Mismatch == null ? "" : row.Mismatch + "\r\n\r\n")
            + $"{game.Source}: {game.Detail}{recordedDraw}\r\n\r\n{mapLine}"
            + MapIdentityText(game.Match.MapFile, sha1)
            + StartupEvidence(game)
            + $"\r\n\r\n{game.Match.TeamEvidence}\r\n{game.Match.OutcomeEvidence}\r\n"
            + (game.WinnerTeam is int && game.Counted ? $"\r\nTeam result: {game.TeamResult}.\r\n" : "")
            + participantNote
            + string.Join(
                "\r\n",
                game.Match.Players.Where(p => game.LeftEarly(p) || p.DisconnectReported)
                    .Select(p => p.BattleTag + ": " + Departure(game, p))
            )
            + recording
            + BoardEvidence(game.Scoreboard)
            + "\r\n\r\nGames on cheat maps are discarded and games on unrecognised map files are not counted. A draw can still include a personal loss for a player who left early. Your interrupted recordings are ignored. Game ELO is the map's own reported figure."
            + (
                localSkill
                    ? $"\r\n\r\nLocal skill (experimental): {MatchLedger.RatingVersion}, initial 1500, K=32, expected result from the opposing teams' average ratings. Early leavers receive an ordinary local loss, with no guessed extra game penalty or redistribution to teammates. One rating carries across the versions of a map; choose a single version under Map to see that version's own record and rating. Only counted games move it. First 20 wins/losses are provisional."
                    : ""
            )
            + (importDetail.Length > 0 ? "\r\n\r\nLast import notices:\r\n" + importDetail : "");
        ShowPlayerEvidence();
    }

    static string BoardEvidence(LegionScoreboard? board)
    {
        if (board?.Table is not { } table)
            return "";
        var lines = table
            .Cells.Where(row => row.Any(value => value.Length != 0))
            .Select(row => string.Join("  |  ", row.Select(value => value.Length == 0 ? "—" : value)));
        return "\r\n\r\nCaptured Legion scoreboard\r\n"
            + (table.Title.Length > 0 ? table.Title + "\r\n" : "")
            + string.Join("\r\n", lines);
    }

    string decisionKey = "\0";

    // The result list is rebuilt only when the match, or what is recorded for it,
    // changes. This method also runs from the timer; clearing the list there
    // closed it while open and threw away a choice not yet saved.
    void SetChoices(string key, IReadOnlyList<DecisionChoice> choices, DecisionChoice? selected)
    {
        key += "|" + string.Join("|", choices.Select(c => c.Title));
        if (key == decisionKey)
            return;
        decisionKey = key;
        decision.BeginUpdate();
        decision.Items.Clear();
        decision.Items.AddRange(choices.ToArray());
        decision.EndUpdate();
        decision.Enabled = choices.Count > 0;
        if (choices.Count > 0)
            decision.DropDownWidth =
                choices.Max(choice => TextRenderer.MeasureText(choice.Title, decision.Font).Width)
                + SystemInformation.VerticalScrollBarWidth
                + LogicalToDeviceUnits(24);
        decision.SelectedItem = selected;
    }

    // Rebinding identical rows resets the list's scroll position and selection.
    void SetParticipants(ParticipantRow[] rows)
    {
        participants.SyncRows(participantRows, rows, p => p.Name);
        var eloColumn = participants.Columns.Cast<DataGridViewColumn>().First(c => c.DataPropertyName == "GameElo");
        foreach (DataGridViewRow row in participants.Rows)
            if (row.DataBoundItem is ParticipantRow p && row.Cells[eloColumn.Index].ToolTipText != p.EloHelp)
                row.Cells[eloColumn.Index].ToolTipText = p.EloHelp;
        RenderParticipantFacts();
    }

    MatchReviewView ReviewWithRatings(MatchReviewView review) =>
        reviewRatings?.Invoke(review) ?? review.WithRatingHistory(store.Snapshot);

    void RenderParticipantFacts()
    {
        var selected = participants.CurrentRow?.DataBoundItem as ParticipantRow;
        var player = participantReview?.Players.FirstOrDefault(p => p.Name == selected?.Name);
        bool owner = player?.IsOwner == true;
        participantElo.SetVisible(player?.Scoreboard != null);
        participantFacts.SetVisible(owner || player?.Scoreboard != null);
        if (player?.Scoreboard is { } board)
        {
            participantFacts.SetRuns([
                new(owner ? "This is you.  " : "", TextRole.Muted),
                .. WardText.Fact("Source", LegionScoreboard.Source),
            ]);
            var report = player.Evidence;
            participantElo.SetLabel(0, report?.StartingElo != null ? "Starting ELO" : "Displayed ELO");
            participantElo.ShowFacts(
                (report?.StartingElo ?? report?.DisplayedElo)?.ToString() ?? "—",
                report?.Change?.ToString("+0;-0;0") ?? "—",
                report?.EndingElo?.ToString() ?? "—",
                board.Result
            );
            participantElo.Fit(participantElo.ClientSize.Width);
        }
        else if (player != null && owner)
            participantFacts.SetRuns([
                new("This is you.  ", TextRole.Muted),
                .. WardText.Fact(player.LastEloDate == null ? "Game ELO" : "Last known ELO", player.GameElo),
            ]);
    }

    internal void SelectPlayer(BattleTag tag) => player.Text = tag.Display;

    // Which optional columns show. The participant detail columns follow their own toggle.
    void ApplyColumns()
    {
        ApplyMatchColumns();
        foreach (DataGridViewColumn column in participants.Columns)
            if (column.DataPropertyName == "LocalSkill")
                column.Visible = localSkill;
    }

    internal void SetLocalSkill(bool enabled)
    {
        if (localSkill == enabled)
            return;
        localSkill = enabled;
        summary.ShowSkill = selectedMatch.ShowSkill = enabled;
        ApplyColumns();
        RefreshView();
    }

    internal void SetAdvanced(bool advanced)
    {
        this.advanced = advanced;
        ApplyColumns();
        matches.Invalidate();
        if (Controls.Find("ParticipantDetails", true).SingleOrDefault() is CheckBox details)
            details.Checked = advanced;
    }

    internal void DiagnosticPlayer(string tag) => player.Text = tag;

    internal int DiagnosticRows => matches.Rows.Count;

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            closing.Cancel();
            importing?.Cancel();
            timer.Stop();
            timer.Dispose();
            closing.Dispose();
        }
        base.Dispose(disposing);
    }
}
