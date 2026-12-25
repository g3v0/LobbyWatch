using LobbyWatch;

internal sealed partial class MainForm
{
    readonly TextBox search = new()
    {
        Name = "MapSearch",
        PlaceholderText = "Search lobby, host, map or hash…",
        Dock = DockStyle.Fill,
    };
    readonly Label mapCount = AppTheme.Label("History", AppTheme.Brand);
    readonly Label historyCount = AppTheme.Label("", AppTheme.Small, AppTheme.Muted);
    readonly Label emptyHistory = AppTheme.Label(
        "Your map history starts here.\n\nOpen Warcraft III to see lobby and map evidence.",
        color: AppTheme.Muted
    );
    string evidenceTitle = "Selected file";
    TableLayoutPanel? dashboardLayout;

    enum MapActionTarget
    {
        AnyFile,
        HistoryEntry,
        SelectedFile,
        HashedFile,
    }

    readonly List<(Button Button, MapActionTarget Target)> mapActions = [];
    string currentMapText => mapCard.Summary;
    internal static readonly Size DefaultWindowSize = new(1480, 1024);
    static readonly Padding MonitorPadding = new(12, 4, 12, 8);
    int MonitorBarHeight => LogicalToDeviceUnits(48);

    void BuildLayout()
    {
        SuspendLayout();
        Text = "LobbyWatch";
        StartPosition = FormStartPosition.CenterScreen;
        AppTheme.Window(this);
        var main = dashboardLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            Padding = MonitorPadding,
            Margin = Padding.Empty,
        };
        main.ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (int height in new[] { MonitorBarHeight, 0, MonitorBarHeight })
            main.RowStyles.Add(new(SizeType.Absolute, height));
        main.RowStyles.Add(new(SizeType.Percent, 100));
        // Only the lists give up height when an extra status row appears.
        main.RowStyles.Add(new(SizeType.AutoSize));
        main.RowStyles.Add(new(SizeType.AutoSize));
        main.Name = "DashboardLayout";
        main.Controls.Add(BuildHeader(), 0, 0);
        main.Controls.Add(BuildCurrentMap(), 0, 1);
        mapCard.ContentHeightChanged += SizeDashboard;
        // A newly arrived saved filename may add a line. Keep the open filter anchored until it closes.
        historyScope.DropDownClosed += (_, _) => BeginInvoke(SizeDashboard);
        var filters = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        filters.Controls.Add(historyFilter = BuildSearch());
        filters.Controls.Add(playerHeader = BuildPlayerHeader());
        main.Controls.Add(filters, 0, 2);
        main.Controls.Add(BuildEvidenceWorkspace(), 0, 3);
        main.Controls.Add(BuildConnectionStatus(), 0, 5);
        BuildShell(main);
        ConfigureControlHelp();
        AppTheme.Apply(this);
        ApplyAdvancedLayout();
        search.TextChanged += (_, _) => RefreshRows();
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.Modifiers == Keys.Alt && e.KeyCode is >= Keys.D1 and <= Keys.D4)
            {
                if (!advancedMode.Checked && e.KeyCode == Keys.D2)
                    recent.PerformClick();
                else if (!advancedMode.Checked && e.KeyCode == Keys.D3)
                    navigation[WorkspaceId.FolderCheck].PerformClick();
                else if (advancedMode.Checked || e.KeyCode == Keys.D1)
                    navigation[(WorkspaceId)(e.KeyCode - Keys.D1)].PerformClick();
                else
                    return;
                e.SuppressKeyPress = true;
            }
            if (e.KeyCode == Keys.Escape && reviewedVisit != null && quickPlayers?.IsEditing != true)
            {
                ShowMonitor(true);
                e.SuppressKeyPress = true;
            }
            if (e.Control && e.KeyCode == Keys.F)
            {
                if (activeWorkspace != WorkspaceId.Monitor)
                {
                    e.SuppressKeyPress = workspaces.GetValueOrDefault(activeWorkspace)?.FocusSearch() == true;
                    return;
                }
                if ((SimpleCurrent || reviewedVisit != null) && quickPlayers?.IsEditing != true)
                    ShowMonitor(true);
                if (search.Visible)
                {
                    search.Focus();
                    search.SelectAll();
                    e.SuppressKeyPress = true;
                }
            }
        };
        SizeChanged += (_, _) => SizeDashboard();
        ResumeLayout(true);
        SizeDashboard();
    }

    readonly CheckBox advancedMode = new WardToggle()
    {
        Name = "AdvancedMode",
        Text = "Advanced mode",
        Dock = DockStyle.Fill,
        AutoSize = false,
    };
    readonly List<(Control Item, RowStyle Row, bool AdvancedOnly)> navigationRows = [];
    FlowLayoutPanel? evidenceActions;
    TableLayoutPanel? evidenceLayout;
    WardCard? evidencePane;
    TabControl? evidenceTabs;
    bool changingMode;

    Control BuildNavigation()
    {
        var rail = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.Rail,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new(14, 12, 14, 8),
            Margin = Padding.Empty,
        };
        rail.ColumnStyles.Add(new(SizeType.Percent, 100));
        rail.RowStyles.Add(new(SizeType.Absolute, 46));
        rail.RowStyles.Add(new(SizeType.Percent, 100));
        rail.RowStyles.Add(new(SizeType.AutoSize));
        var brand = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
        };
        brand.ColumnStyles.Add(new(SizeType.Absolute, 38));
        brand.ColumnStyles.Add(new(SizeType.Percent, 100));
        int brandAlpha = SystemInformation.HighContrast ? 255 : 180;
        // The label needs an opaque ink color. Blend it into the rail by the same amount as the logo.
        Color BrandText(Color ink)
        {
            int Blend(int foreground, int background) => background + (foreground - background) * brandAlpha / 255;
            var bg = rail.BackColor;
            return Color.FromArgb(Blend(ink.R, bg.R), Blend(ink.G, bg.G), Blend(ink.B, bg.B));
        }
        brand.Controls.Add(
            new WardSymbol
            {
                Symbol = WardIcon.Logo,
                ForeColor = Color.FromArgb(brandAlpha, AppTheme.Ink),
                Dock = DockStyle.Fill,
                Margin = new(0, 4, 6, 4),
            },
            0,
            0
        );
        brand.RowStyles.Add(new(SizeType.Percent, 100));
        brand.Controls.Add(AppTheme.Label("LobbyWatch", AppTheme.Brand, BrandText(AppTheme.Ink)), 1, 0);
        rail.Controls.Add(brand, 0, 0);
        var nav = new TableLayoutPanel
        {
            Name = "MenuActionBar",
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new(0, 8, 0, 0),
            Margin = Padding.Empty,
        };
        nav.ColumnStyles.Add(new(SizeType.Percent, 100));
        void AddRow(Control item, bool advancedOnly)
        {
            var style = new RowStyle(SizeType.Absolute);
            nav.RowStyles.Add(style);
            nav.Controls.Add(item, 0, nav.RowCount++);
            navigationRows.Add((item, style, advancedOnly));
        }
        void Section(string title, bool advancedOnly)
        {
            var heading = AppTheme.Label(title, AppTheme.Small, AppTheme.Muted);
            heading.Margin = new(
                12,
                nav.RowCount == 0 ? 0
                    : title == "DEFINITIONS" ? 12
                    : 7,
                0,
                3
            );
            AddRow(heading, advancedOnly);
        }
        void AddButton(WardButton button, WardIcon icon, bool advancedOnly, bool secondary = false)
        {
            button.AutoSize = false;
            button.Dock = DockStyle.Fill;
            button.Margin = new(0, 0, 0, secondary ? 1 : 4);
            button.TextAlign = ContentAlignment.MiddleLeft;
            AppTheme.Button(button, navigation: true);
            if (secondary)
            {
                button.Font = AppTheme.ChipFont;
                button.ForeColor = AppTheme.Muted;
            }
            button.Navigation = true;
            button.Symbol = icon;
            AddRow(button, advancedOnly);
        }
        void Nav(WorkspaceId page, string caption, WardIcon icon, Action action)
        {
            var button = Button(caption, action);
            button.Name = "MenuAction." + page;
            button.Selected = page == activeWorkspace;
            navigation[page] = button;
            bool secondary =
                page is WorkspaceId.Catalog or WorkspaceId.Sources or WorkspaceId.Listings or WorkspaceId.Status;
            AddButton(button, icon, RequiresAdvancedMode(page), secondary);
        }
        Section("MAIN", advancedOnly: false);
        Nav(WorkspaceId.Monitor, "Map monitor", WardIcon.Map, () => ShowMonitor(false));
        recent = Button("History", () => ShowMonitor(true));
        recent.Name = "MenuAction.Recent";
        AddButton(recent, WardIcon.Clock, advancedOnly: false);
        Nav(WorkspaceId.Players, "Players", WardIcon.Players, ShowPlayers);
        Nav(WorkspaceId.History, "Matches", WardIcon.Matches, ShowMatchHistory);

        Section("MAPS", advancedOnly: false);
        Nav(WorkspaceId.LocalMaps, "Local maps", WardIcon.Folder, ShowLocalMaps);
        Nav(WorkspaceId.FolderCheck, "Check folder", WardIcon.Review, ShowFolderCheck);
        navigation[WorkspaceId.FolderCheck].Name = "CheckMapFolder";

        Section("DEFINITIONS", advancedOnly: true);
        Nav(WorkspaceId.Catalog, "Map catalogs", WardIcon.Shield, ShowCatalog);
        Nav(WorkspaceId.Sources, "Catalog updates", WardIcon.Source, ShowSources);

        Section("DEBUG", advancedOnly: true);
        Nav(WorkspaceId.Listings, "Custom games", WardIcon.Search, ShowListings);
        Nav(WorkspaceId.Status, "Game status", WardIcon.Clock, ShowGameStatus);
        nav.RowCount++;
        nav.RowStyles.Add(new(SizeType.Percent, 100));
        rail.Controls.Add(nav, 0, 1);
        var bottom = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 5,
            Margin = Padding.Empty,
        };
        bottom.ColumnStyles.Add(new(SizeType.Percent, 100));
        bottom.RowStyles.Add(new(SizeType.Absolute, 16));
        bottom.RowStyles.Add(new(SizeType.AutoSize));
        bottom.RowStyles.Add(new(SizeType.Absolute, 36));
        bottom.RowStyles.Add(new(SizeType.Absolute, 36));
        bottom.RowStyles.Add(new(SizeType.Absolute, 22));
        // Keep the divider just above the footer controls even on pages that cannot pop out.
        bottom.Controls.Add(
            new Panel
            {
                Height = 1,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = Padding.Empty,
                BackColor = SystemInformation.HighContrast ? SystemColors.WindowText : AppTheme.Border,
            },
            0,
            0
        );
        windowAction.AutoSize = true;
        windowAction.Dock = DockStyle.Fill;
        windowAction.Margin = new(0, 0, 0, 5);
        windowAction.Visible = false;
        AppTheme.Button(windowAction);
        bottom.Controls.Add(windowAction, 0, 1);
        advancedMode.Checked = settings.Presentation.AdvancedMode;
        advancedMode.CheckedChanged += (_, _) =>
        {
            if (changingMode)
                return;
            bool previous = settings.Presentation.AdvancedMode;
            settings.Presentation.AdvancedMode = advancedMode.Checked;
            try
            {
                SaveSettings();
                ApplyAdvancedLayout();
            }
            catch (Exception error)
            {
                settings.Presentation.AdvancedMode = previous;
                ApplyAdvancedLayout();
                ShowError(error);
            }
        };
        ControlHelp.Set(
            advancedMode,
            "Show advanced tools",
            "Open Players, Matches, Local maps, source catalogs and diagnostics. This changes the interface only, not observation permissions, verification or result rules."
        );
        bottom.Controls.Add(advancedMode, 0, 2);
        settingsButton = Button("Settings", () =>
            ShowSettings(appUpdates?.Notify == true || appUpdates?.Pending != null)
        );
        settingsButton.Name = "MenuAction.Settings";
        settingsButton.AutoSize = false;
        settingsButton.Margin = Padding.Empty;
        settingsButton.Symbol = WardIcon.Settings;
        settingsButton.Navigation = true;
        settingsButton.Dock = DockStyle.Fill;
        AppTheme.Button(settingsButton, navigation: true);
        bottom.Controls.Add(settingsButton, 0, 3);
        var help = new LinkLabel
        {
            Name = "OpenHelp",
            Text = "Help (F1) · v" + Application.ProductVersion.Split('+')[0],
            Margin = Padding.Empty,
            Dock = DockStyle.Fill,
            Font = AppTheme.Small,
            LinkColor = AppTheme.Muted,
            ActiveLinkColor = AppTheme.Ink,
            VisitedLinkColor = AppTheme.Muted,
            TextAlign = ContentAlignment.MiddleLeft,
            AccessibleName = "Help for this page",
        };
        help.LinkClicked += (_, _) => ShowCurrentHelp();
        bottom.Controls.Add(help, 0, 4);
        rail.Controls.Add(bottom, 0, 2);
        return rail;
    }

    void ApplyAdvancedLayout()
    {
        bool advanced = settings.Presentation.AdvancedMode;
        changingMode = true;
        try
        {
            advancedMode.Checked = advanced;
        }
        finally
        {
            changingMode = false;
        }
        ApplyShellLayout(advanced);
        RenderHistoryChrome();
        FitTechnicalStatus();
        if (postGameWindow is { IsDisposed: false } review)
            review.SetAdvanced(advanced);
        SizeFooter();
        if (!advanced && RequiresAdvancedMode(activeWorkspace))
            ShowWorkspace(WorkspaceId.Monitor);
        foreach (var page in workspaces.Values)
        {
            if (page is PlayersForm players)
                players.SetAdvanced(advanced);
            if (page is MatchHistoryForm matches)
                matches.SetAdvanced(advanced);
            if (page is LocalMapsForm local)
                local.AdvancedMode = advanced;
        }
        if (evidenceTabs != null && rawTab != null && evidenceLayout != null && evidenceActions != null)
        {
            bool shown = evidenceTabs.TabPages.Contains(rawTab);
            bool before = changingMode;
            changingMode = true;
            try
            {
                if (advanced && !shown)
                    evidenceTabs.TabPages.Add(rawTab);
                else if (!advanced && shown)
                {
                    if (evidenceTabs.SelectedTab == rawTab)
                        evidenceTabs.SelectedIndex = 0;
                    evidenceTabs.TabPages.Remove(rawTab);
                }
            }
            finally
            {
                changingMode = before;
            }
        }
        RefreshQuickPlayers();
        PerformLayout();
    }

    // The experimental local skill figure, on every page that can show it.
    void ApplyLocalSkill()
    {
        bool enabled = settings.Presentation.LocalSkill;
        foreach (var page in workspaces.Values)
        {
            if (page is PlayersForm players)
                players.SetLocalSkill(enabled);
            if (page is MatchHistoryForm matches)
                matches.SetLocalSkill(enabled);
        }
        if (postGameWindow is { IsDisposed: false } review)
            review.SetLocalSkill(enabled);
    }

    internal void DiagnosticAdvanced(bool enabled)
    {
        settings.Presentation.AdvancedMode = enabled;
        ApplyAdvancedLayout();
    }

    readonly MonitoringBadge simpleMonitoringBadge = new();
    bool? pausePrimary;

    sealed class MonitoringBadge : Control
    {
        string caption = "";
        WardIcon symbol = WardIcon.Clock;
        Color accent = AppTheme.Info;

        internal MonitoringBadge()
        {
            Name = "SimpleMonitoringBadge";
            AccessibleRole = AccessibleRole.StatusBar;
            Anchor = AnchorStyles.Right;
            Margin = new(0, 0, 8, 0);
            TabStop = false;
            Visible = false;
            SetStyle(
                ControlStyles.UserPaint
                    | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer
                    | ControlStyles.ResizeRedraw,
                true
            );
        }

        internal void UpdateState(string text, WardIcon icon, Color color)
        {
            if (caption == text && symbol == icon && accent == color)
                return;
            caption = text;
            symbol = icon;
            accent = color;
            AccessibleName = text;
            Size = new(WardChip.Width(text, icon, DeviceDpi, compact: false), WardChip.Height(DeviceDpi));
            Invalidate();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            if (caption.Length > 0)
                Size = new(WardChip.Width(caption, symbol, DeviceDpi, compact: false), WardChip.Height(DeviceDpi));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? AppTheme.Canvas);
            if (caption.Length > 0)
                WardChip.Draw(e.Graphics, ClientRectangle, caption, symbol, accent, DeviceDpi);
        }
    }

    Control BuildHeader()
    {
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 1,
            Margin = Padding.Empty,
        };
        header.ColumnStyles.Add(new(SizeType.Percent, 100));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.Controls.Add(monitorHeading, 0, 0);
        header.Controls.Add(simpleMonitoringBadge, 1, 0);
        pause.Text = MonitoringAction;
        pause.AutoSize = true;
        pause.Anchor = AnchorStyles.Right;
        pause.Height = 38;
        AppTheme.Button(pause, primary: !settings.MonitoringEnabled);
        pausePrimary = !settings.MonitoringEnabled;
        pause.Click += (_, _) =>
        {
            try
            {
                ToggleMonitoring();
            }
            catch (Exception error)
            {
                ShowError(error);
            }
        };
        mapUpdates = Button("Map updates", ShowMapUpdates);
        mapUpdates.Name = "MapUpdates";
        mapUpdates.Anchor = AnchorStyles.Right;
        mapUpdates.SetVisible(false);
        ControlHelp.Set(
            mapUpdates,
            "Map updates",
            "Review available releases. Open a publisher link only when you choose to."
        );
        header.Controls.Add(mapUpdates, 2, 0);
        header.Controls.Add(pause, 3, 0);
        return header;
    }

    CurrentMapCard mapCard = null!;
    WardButton currentLobbyPlayers = null!;
    WardButton currentMapEvidence = null!;
    string currentEvidenceText => mapCard.EvidenceText;

    Control BuildCurrentMap()
    {
        var actions = new FlowLayoutPanel
        {
            Name = "CurrentMapActions",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            Margin = new(8, 0, 0, 0),
        };
        var players = currentLobbyPlayers = Button("Lobby players", () => OpenPlayers().ShowCurrentRoster());
        players.Name = "CurrentLobbyPlayers";
        players.Symbol = WardIcon.Players;
        AppTheme.Button(players, primary: true);
        // Reserve two digits so a join or departure cannot move the other actions.
        players.MinimumSize = players.SizeForCaption("Lobby players (24)");
        var explain = currentMapEvidence = Button("Inspect current map", ShowCurrentEvidence);
        explain.Symbol = WardIcon.Shield;
        explain.Name = "CurrentMapEvidence";
        actions.Controls.Add(players);
        actions.Controls.Add(explain);
        return mapCard = new CurrentMapCard(actions);
    }

    void ShowMapsFolder() => folderFact.ShowValue(settings.MapsFolder, TextRole.Mono);

    void SizeFooter()
    {
        // Current already shows the game state. Keep errors and actions on either Simple page.
        monitoringLine.SetVisible(settings.Presentation.AdvancedMode || monitoringError != null);
        connectFromMenus.SetVisible(connectFromMenus.Enabled);
        connectionHint.SetVisible(connectFromMenus.Enabled);
        // No forced layout here: this runs on every tick, and the footer
        // already lays itself out when one of these actually changes.
    }

    void FitTechnicalStatus() => technicalStatus.SetVisible(settings.Presentation.AdvancedMode);

    void SizeDashboard()
    {
        if (mapCard == null || historyScope.DroppedDown || dashboardLayout is not { } main)
            return;
        FitTechnicalStatus();
        bool compact = !settings.Presentation.AdvancedMode || ClientSize.Height < LogicalToDeviceUnits(750);
        mapCard.SetCompact(compact, simple: !settings.Presentation.AdvancedMode);
        int height =
            !settings.Presentation.AdvancedMode && browsingHistory
                ? 0
                : mapCard.ContentHeight + mapCard.Padding.Vertical + mapCard.Margin.Vertical;
        if (main.RowStyles[1].Height != height)
            main.RowStyles[1].Height = height;
    }

    void ShowSelectionDetails()
    {
        var page = evidenceView.Document.ToList();
        if (!settings.Presentation.AdvancedMode && !LocalFiles && SelectedVisit is { } visit)
        {
            // Keep the selected game's roster next to its verdict, before the file evidence.
            int section = page.FindIndex(block => block is EvidenceHeading);
            page.InsertRange(section < 0 ? page.Count : section, VisitRoster(visit));
        }
        ShowEvidenceDialog(evidenceTitle, page, ReadSelectionReport());
    }

    Control BuildSearch()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = new(0, 4, 0, 4),
        };
        bar.ColumnStyles.Add(new(SizeType.AutoSize));
        bar.ColumnStyles.Add(new(SizeType.AutoSize));
        bar.ColumnStyles.Add(new(SizeType.Percent, 100));
        // Wide enough for the longest count the history can show, measured in the real font.
        bar.ColumnStyles.Add(
            new(SizeType.Absolute, TextRenderer.MeasureText("999 of 999 lobbies", AppTheme.Small).Width + 12)
        );
        search.AccessibleName = "Search lobby or file history";
        // "All lobbies" includes ones that were only highlighted in the game list.
        historyScope.Items.AddRange(Enum.GetValues<HistoryView>().Select(HistoryCaption).ToArray());
        historyScope.AccessibleName = "History filter";
        historyScope.Anchor = AnchorStyles.Left;
        historyScope.SelectedIndex = settings.Presentation.LobbyHistoryScope;
        // Nothing in this row may move because data changed. The heading is
        // fixed text, and the live count sits in a cell wide enough for any
        // value, so a new lobby or a keystroke in search never shifts the
        // filter or the search box (a combo box closes its list when it moves).
        mapCount.Text = "History";
        mapCount.Dock = DockStyle.None;
        mapCount.AutoSize = true;
        mapCount.AutoEllipsis = false;
        mapCount.Anchor = AnchorStyles.Left;
        mapCount.Margin = new(0, 0, 12, 0);
        // Not auto-sized: its text changes with the data, and an auto-sized
        // label re-runs this row's layout every time it does.
        historyCount.AutoSize = false;
        historyCount.Dock = DockStyle.Fill;
        historyCount.TextAlign = ContentAlignment.MiddleRight;
        historyCount.Margin = new(0, 0, 8, 0);
        bar.Controls.Add(mapCount, 0, 0);
        bar.Controls.Add(historyScope, 1, 0);
        bar.Controls.Add(AppTheme.ClearableSearchField(search, "ClearMapSearch"), 2, 0);
        historyCount.Name = "HistoryCount";
        bar.Controls.Add(historyCount, 3, 0);
        return bar;
    }

    WardSplit? dashboardSplit;
    TabPage? rawTab;

    Control BuildEvidenceWorkspace()
    {
        // Simple History uses just the first pane. Advanced keeps the draggable split.
        var split = dashboardSplit = new WardSplit
        {
            Name = "MonitorSplit",
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        void SizePanes()
        {
            split.FirstMinimum = LobbyCard.MinimumPaneWidth(split.DeviceDpi);
            split.SecondMinimum = split.LogicalToDeviceUnits(300);
            split.PerformLayout();
        }
        SizePanes();
        split.DpiChangedAfterParent += (_, _) => SizePanes();
        split.Share = settings.Presentation.MonitorSplit;
        grid.Name = "MapHistory";
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.RowHeadersVisible = false;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.AutoGenerateColumns = false;
        AppTheme.Grid(grid);
        grid.RowTemplate.Height = 2 * WardChip.Height(grid.DeviceDpi) + LogicalToDeviceUnits(WardChip.Gap);
        foreach (var (title, property) in new[] { ("Map", "Name"), ("Seen", "Seen"), ("Last check", "Status") })
            grid.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    HeaderText = title,
                    DataPropertyName = property,
                    // The map name takes the spare room; the date and verdict badge are sized to fit.
                    // (The verdict cell paints one of a few short captions, so it has a set width.)
                    AutoSizeMode = property switch
                    {
                        "Name" => DataGridViewAutoSizeColumnMode.Fill,
                        "Seen" => DataGridViewAutoSizeColumnMode.AllCells,
                        _ => DataGridViewAutoSizeColumnMode.None,
                    },
                    Width = WardChip.Width(MapFlagText.HashFailure, WardIcon.Warning, grid.DeviceDpi) + 12,
                    MinimumWidth = property == "Name" ? 160 : 80,
                    SortMode = DataGridViewColumnSortMode.NotSortable,
                }
            );
        grid.CellFormatting += FormatMapCell;
        grid.CellPainting += PaintMapIdentity;
        // SelectionChanged can fire before CurrentRow moves. Details and actions
        // must follow the committed current cell, including programmatic picks.
        grid.CurrentCellChanged += (_, _) =>
        {
            if (!rebinding)
                ShowSelected();
        };
        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                ShowSelectionDetails();
        };
        var history = new WardCard
        {
            Dock = DockStyle.Fill,
            Padding = new(6),
            Margin = Padding.Empty,
        };
        var recentLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 2,
            ColumnCount = 1,
            Margin = Padding.Empty,
        };
        recentLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        recentLayout.RowStyles.Add(new(SizeType.Percent, 100));
        recentLayout.RowStyles.Add(new(SizeType.Absolute, 44));
        var historyBody = new WardCard
        {
            Name = "HistoryList",
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new(4),
            BackColor = AppTheme.Rail,
        };
        var fileActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new(0, 6, 0, 0),
        };
        // These two act on the row selected above; the card's buttons act on
        // the current lobby. The captions say which is which.
        var inspect = Button("View details", ShowSelectionDetails);
        inspect.Symbol = WardIcon.File;
        inspect.Name = "InspectFile";
        mapActions.Add((inspect, MapActionTarget.HistoryEntry));
        viewVisitPlayers = Button("View players", ShowVisitPlayers);
        viewVisitPlayers.Name = "ViewVisitPlayers";
        viewVisitPlayers.Symbol = WardIcon.Players;
        fileActions.Controls.AddRange([inspect, viewVisitPlayers]);
        recentLayout.Controls.Add(historyBody, 0, 0);
        recentLayout.Controls.Add(fileActions, 0, 1);
        history.Controls.Add(recentLayout);
        historyList = recentLayout;
        history.Controls.Add(BuildGettingStarted());
        emptyHistory.TextAlign = ContentAlignment.MiddleCenter;
        emptyHistory.Padding = new Padding(28);
        SetupLobbyGrid();
        historyBody.Controls.Add(grid);
        historyBody.Controls.Add(lobbyGrid);
        WardScrollTrack.Attach(grid);
        WardScrollTrack.Attach(lobbyGrid);
        historyBody.Controls.Add(emptyHistory);
        emptyHistory.BringToFront();

        // Details: the selected lobby or file as a formatted page.
        var tabs = evidenceTabs = new LobbyWatchTabs(AppTheme.Strong, WardIcon.Review, WardIcon.Players, WardIcon.File)
        {
            Dock = DockStyle.Fill,
            Name = "MonitorSideTabs",
        };
        var detailsTab = new TabPage("Details")
        {
            Name = "DetailsTab",
            BackColor = AppTheme.Surface,
            // The evidence cards already inset their borders and text.
            Padding = new Padding(0, 2, 0, 0),
        };
        var detailLayout = evidenceLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            BackColor = AppTheme.Surface,
        };
        detailLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        detailLayout.RowStyles.Add(new(SizeType.Percent, 100));
        detailLayout.RowStyles.Add(new(SizeType.Absolute, 0));
        var detailScroll = new WardScrollPanel
        {
            Name = "DetailsScroll",
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = AppTheme.Surface,
            Margin = Padding.Empty,
        };
        detailScroll.Controls.Add(evidenceView);
        detailLayout.Controls.Add(WardScrollTrack.Wrap(detailScroll), 0, 0);
        // The specialist actions: Advanced mode only.
        var actions = evidenceActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Visible = false,
        };
        detailsTab.Controls.Add(detailLayout);

        // Players: the lookup, in both modes.
        quickPlayers = BuildQuickPlayers();
        playersTab.Controls.Add(quickPlayers);

        // Raw text: the same evidence as selectable text, plus the scan report. Advanced mode only.
        details.Name = "FileEvidence";
        details.Dock = DockStyle.Fill;
        details.Multiline = true;
        details.ReadOnly = true;
        details.ScrollBars = ScrollBars.Vertical;
        details.BackColor = AppTheme.Surface;
        details.ForeColor = AppTheme.Ink;
        details.BorderStyle = BorderStyle.None;
        details.Font = AppTheme.Mono;
        details.WordWrap = true;
        details.Text = "Select a local file to see its source and verification history.";
        rawTab = new TabPage("Raw text")
        {
            Name = "RawTab",
            BackColor = AppTheme.Surface,
            Padding = new Padding(10),
        };
        var reportFrame = new WardCard { Dock = DockStyle.Fill, Padding = new(12) };
        reportFrame.Controls.Add(details);
        rawTab.Controls.Add(reportFrame);

        tabs.TabPages.Add(detailsTab);
        tabs.TabPages.Add(playersTab);
        tabs.SelectedIndex = settings.Presentation.MonitorSideTab == 1 ? 1 : 0;
        tabs.Selected += (_, e) =>
        {
            if (e.TabPage == rawTab && e.Action == TabControlAction.Selected)
                RenderSelectionText();
            // A choice made by hand is remembered; the Raw text tab coming and going with Advanced mode is not one.
            if (
                e.Action != TabControlAction.Selected
                || changingMode
                || preview
                || e.TabPageIndex is < 0 or > 1
                || settings.Presentation.MonitorSideTab == e.TabPageIndex
            )
                return;
            settings.Presentation.MonitorSideTab = e.TabPageIndex;
            try
            {
                SaveSettings();
            }
            catch (IOException error)
            {
                status.Text = error.Message;
            }
        };
        // Same rounded card as the list beside it.
        evidencePane = new WardCard
        {
            Name = "EvidencePane",
            Dock = DockStyle.Fill,
            Padding = new(4),
            Margin = Padding.Empty,
        };
        evidencePane.Controls.Add(tabs);
        split.SetPanes(history, evidencePane);
        // Where the bar is left is remembered, as a share of the width.
        split.ShareChosen += share =>
        {
            settings.Presentation.MonitorSplit = Math.Clamp(share, 0.3, 0.75);
            if (preview)
                return;
            try
            {
                SaveSettings();
            }
            catch (IOException error)
            {
                status.Text = error.Message;
            }
        };
        var body = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        body.Controls.Add(split);
        body.Controls.Add(simpleRoster);
        return body;
    }

    Control BuildProgress()
    {
        var progress = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = MonitorPadding,
        };
        progress.ColumnStyles.Add(new(SizeType.Percent, 100));
        progress.ColumnStyles.Add(new(SizeType.AutoSize));
        progress.RowStyles.Add(new(SizeType.AutoSize));
        progress.RowStyles.Add(new(SizeType.AutoSize));
        progress.RowStyles.Add(new(SizeType.AutoSize));
        operation.Dock = DockStyle.Fill;
        operation.AutoEllipsis = true;
        operation.TextAlign = ContentAlignment.MiddleLeft;
        operation.ForeColor = AppTheme.Muted;
        operation.Margin = Padding.Empty;
        operation.Height = operation.Font.Height + 4;
        activity.Dock = DockStyle.Fill;
        activity.Margin = new(0, 4, 0, 0);
        activity.Height = 12;
        AppTheme.Button(cancelScan);
        cancelScan.AutoSize = true;
        cancelScan.Anchor = AnchorStyles.Right;
        cancelScan.Visible = false;
        progress.Controls.Add(operation, 0, 0);
        scanTiming.AutoSize = true;
        scanTiming.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        progress.Controls.Add(scanTiming, 0, 1);
        progress.SetColumnSpan(scanTiming, 2);
        progress.Controls.Add(activity, 0, 2);
        progress.SetColumnSpan(activity, 2);
        progress.Controls.Add(cancelScan, 1, 0);
        cancelScan.Click += (_, _) => CancelCurrentScan();
        heartbeat.Tick += (_, _) => RenderProgress();
        scanTiming.SizeChanged += (_, _) => FitScanTiming();
        progress.Visible = false;
        operation.TextChanged += (_, _) =>
        {
            UpdateProgressVisibility();
            ControlHelp.SetDetail(operation, operation.Text);
        };
        return progress;
    }

    // The folder page has its own progress next to the selected path. Keep
    // Cancel reachable in the shell when viewing another page or popping out.
    void UpdateProgressVisibility() =>
        operation.Parent?.SetVisible(
            operation.Text != "Ready"
                && !(activeWorkspace == WorkspaceId.FolderCheck && FolderCheck is { Checking: true, TopLevel: false })
        );

    void FitScanTiming()
    {
        scanTiming.Fit(scanTiming.ClientSize.Width);
        var size = new Size(0, scanTiming.LineHeight * scanTiming.Lines);
        if (scanTiming.MinimumSize != size)
            scanTiming.MinimumSize = size;
    }

    readonly StatusFacts scanTiming = new(("Scan stage", WardIcon.Search), ("Elapsed time", WardIcon.Clock));

    readonly StatusFact feedFact = new("Game feed", WardIcon.Source);
    readonly StatusFact folderFact = new("Maps folder", WardIcon.Folder) { MiddleEllipsis = true };
    readonly TableLayoutPanel technicalStatus = new()
    {
        Name = "TechnicalStatus",
        Dock = DockStyle.Fill,
        BackColor = AppTheme.Inset,
        ColumnCount = 1,
        RowCount = 2,
        Padding = new(8, 3, 8, 3),
        Margin = new(0, 4, 0, 0),
    };
    readonly Label connectionHint = new()
    {
        Name = "ConnectionExplanation",
        Text = "Connection needs confirmation. Open Custom Games or a lobby in Warcraft, then confirm here.",
        AutoSize = true,
        ForeColor = AppTheme.Muted,
        Margin = new(0, 4, 16, 6),
    };

    Control BuildConnectionStatus()
    {
        var footer = new TableLayoutPanel
        {
            Name = "ConnectionFooter",
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 4,
            Margin = Padding.Empty,
        };
        footer.ColumnStyles.Add(new(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new(SizeType.AutoSize));
        for (int i = 0; i < 4; i++)
            footer.RowStyles.Add(new(SizeType.AutoSize));
        monitoringLine.MinimumSize = new(1, AppTheme.Body.Height + LogicalToDeviceUnits(6));
        monitoringLine.Margin = new(0, 4, 12, 4);
        RenderMonitoringLine(menuObserver.Snapshot);
        status.TextChanged += (_, _) =>
        {
            noticeUntil = DateTime.UtcNow.AddSeconds(10);
            status.SetVisible(status.Text.Length != 0);
        };
        int lineHeight =
            Math.Max(
                AppTheme.RunStyle(TextRole.Label).Font.Height,
                Math.Max(AppTheme.Body.Height, AppTheme.Mono.Height)
            ) + LogicalToDeviceUnits(4);
        technicalStatus.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int row = 0; row < technicalStatus.RowCount; row++)
            technicalStatus.RowStyles.Add(new(SizeType.Absolute, lineHeight));
        technicalStatus.Height = technicalStatus.RowCount * lineHeight + technicalStatus.Padding.Vertical;
        technicalStatus.MinimumSize = new(0, technicalStatus.Height);
        technicalStatus.Controls.Add(feedFact, 0, 0);
        technicalStatus.Controls.Add(folderFact, 0, 1);
        ShowMapsFolder();
        footer.Controls.Add(status, 0, 0);
        footer.Controls.Add(monitoringLine, 0, 3);
        footer.Controls.Add(connectionHint, 0, 1);
        footer.Controls.Add(technicalStatus, 0, 2);
        // Bound wrapping to the available text column; the action column measures
        // its buttons, so it can never be shorter than their preferred height.
        footer.SizeChanged += (_, _) =>
        {
            int width = Math.Max(120, footer.ClientSize.Width - 240);
            foreach (var label in new[] { status, connectionHint })
                label.MaximumSize = new(width, 0);
        };
        connectFromMenus.EnabledChanged += (_, _) => SizeFooter();
        connectFromMenus.Name = "MenuAction.Connect";
        AppTheme.Button(connectFromMenus);
        connectFromMenus.AutoSize = true;
        connectFromMenus.Margin = new(0, 4, 0, 4);
        connectFromMenus.Click += (_, _) =>
        {
            menuObserver.ConfirmMenus();
            RenderMenuState();
        };
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
        };
        actions.Controls.Add(connectFromMenus);
        footer.Controls.Add(actions, 1, 0);
        footer.SetRowSpan(actions, 4);
        elevate.Text = "Allow elevated monitor…";
        elevate.AutoSize = true;
        elevate.SetVisible(false);
        AppTheme.Button(elevate);
        elevate.Click += async (_, _) =>
        {
            try
            {
                await probe.Start(true);
                elevate.SetVisible(false);
                status.Text = "Monitoring helper elevated by request";
            }
            catch (Exception error)
            {
                ShowError(error);
            }
        };
        actions.Controls.Add(elevate);
        return footer;
    }

    void UpdateActionAvailability()
    {
        bool busy = scanning || folderScanning;
        FolderCheck?.SetBusy(busy);
        var file = Selected;
        viewVisitPlayers.Enabled = SelectedVisit != null;
        bool hasHistoryEntry = file != null || SelectedVisit != null || createGameFile != null;
        foreach (var (button, target) in mapActions)
        {
            button.Enabled =
                !busy
                && target switch
                {
                    MapActionTarget.AnyFile => true,
                    MapActionTarget.HistoryEntry => hasHistoryEntry,
                    MapActionTarget.SelectedFile => file != null,
                    MapActionTarget.HashedFile => file?.Hash.Length == 64,
                    _ => false,
                };
        }
    }
}
