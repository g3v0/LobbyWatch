using LobbyWatch;

internal sealed partial class MainForm
{
    readonly TableLayoutPanel shell = new()
    {
        Dock = DockStyle.Fill,
        ColumnCount = 2,
        RowCount = 2,
        Margin = Padding.Empty,
    };
    readonly WardCard simpleRoster = new()
    {
        Name = "SimpleRoster",
        Dock = DockStyle.Fill,
        Margin = new(0, 6, 0, 0),
        Padding = new(12),
    };
    readonly MonitorHeading monitorHeading = new();
    (string State, string Game) currentHeading = ("Current", "");
    static readonly Size SimpleWindowSize = new(810, 740);
    readonly Size[] viewSizes = [SimpleWindowSize, DefaultWindowSize];
    int viewSize = -1;
    WardButton recent = null!;
    WardButton viewVisitPlayers = null!,
        scanFile = null!;
    Control historyFilter = null!,
        playerHeader = null!;
    readonly Label playerGame = AppTheme.Label("", AppTheme.Strong);
    LobbyVisit? reviewedVisit;
    bool browsingHistory;
    bool? advancedLayout;
    bool SimpleCurrent => !settings.Presentation.AdvancedMode && !browsingHistory;

    void BuildShell(Control dashboard)
    {
        shell.ColumnStyles.Add(new(SizeType.Absolute, 204));
        shell.ColumnStyles.Add(new(SizeType.Percent, 100));
        shell.RowStyles.Add(new(SizeType.Percent, 100));
        shell.RowStyles.Add(new(SizeType.AutoSize));
        var rail = BuildNavigation();
        shell.Controls.Add(rail, 0, 0);
        shell.SetRowSpan(rail, 2);
        shell.Controls.Add(BuildWorkspaceHost(dashboard), 1, 0);
        // A folder check can start on any page. Keep progress and Cancel in reach when switching pages.
        shell.Controls.Add(BuildProgress(), 1, 1);
        Controls.Add(shell);
    }

    // Neither a long game name nor a change of phase can move the header actions.
    sealed class MonitorHeading : Label
    {
        string state = "",
            game = "";

        internal MonitorHeading()
        {
            Name = "MonitorHeading";
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            Font = AppTheme.Brand;
            ForeColor = AppTheme.Ink;
            TextAlign = ContentAlignment.MiddleLeft;
            UseMnemonic = false;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        internal void ShowHeading(string caption, string name = "")
        {
            if (state == caption && game == name)
                return;
            (state, game) = (caption, name);
            Text = game.Length == 0 ? state : $"{state} — {game}";
            ControlHelp.SetDetail(this, Text);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (game.Length == 0)
            {
                base.OnPaint(e);
                return;
            }
            const TextFormatFlags flags =
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            int width = TextRenderer.MeasureText(state, Font).Width;
            int gap = LogicalToDeviceUnits(6);
            var title = ClientRectangle;
            var name = ClientRectangle;
            if (
                width + gap + TextRenderer.MeasureText(game, AppTheme.Strong).Width > Width
                && Height >= Font.Height + AppTheme.Strong.Height
            )
            {
                title.Height = (Height + Font.Height - AppTheme.Strong.Height) / 2;
                name.Y = title.Bottom;
                name.Height = Height - title.Height;
            }
            else
            {
                name.X = width + gap;
                name.Width = Math.Max(0, Width - name.X);
            }
            TextRenderer.DrawText(e.Graphics, state, Font, title, ForeColor, flags);
            TextRenderer.DrawText(
                e.Graphics,
                game,
                AppTheme.Strong,
                name,
                AppTheme.Info,
                flags | TextFormatFlags.EndEllipsis
            );
        }
    }

    void RenderMonitorHeading()
    {
        if (SimpleCurrent)
            monitorHeading.ShowHeading(currentHeading.State, currentHeading.Game);
        else
            monitorHeading.ShowHeading(
                settings.Presentation.AdvancedMode ? "Map monitor"
                : reviewedVisit != null ? "Players"
                : "History"
            );
    }

    void ShowMonitor(bool history)
    {
        if (browsingHistory != history || reviewedVisit != null)
        {
            LeaveVisitPlayers();
            browsingHistory = history;
            ArrangeMonitor();
        }
        ShowWorkspace(WorkspaceId.Monitor);
        if (!SimpleCurrent)
            search.Focus();
    }

    Control BuildPlayerHeader()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
        };
        bar.ColumnStyles.Add(new(SizeType.AutoSize));
        bar.ColumnStyles.Add(new(SizeType.Percent, 100));
        var back = Button("Back to history", () => ShowMonitor(true));
        back.Name = "BackToHistory";
        back.Anchor = AnchorStyles.Left;
        bar.Controls.Add(back, 0, 0);
        playerGame.AutoEllipsis = true;
        playerGame.Margin = new(10, 0, 0, 0);
        bar.Controls.Add(playerGame, 1, 0);
        return bar;
    }

    void ShowVisitPlayers()
    {
        if (SelectedVisit is not { } visit)
            return;
        reviewedVisit = visit;
        playerGame.Text = GameText.Plain(visit.LobbyName.Length > 0 ? visit.LobbyName : visit.MapName);
        ArrangeMonitor();
        RefreshQuickPlayers();
        if (quickRoster.Visible)
            quickRoster.Focus();
        else
            playerHeader.Controls["BackToHistory"]?.Focus();
    }

    void LeaveVisitPlayers()
    {
        if (reviewedVisit is not { } visit)
            return;
        if (
            SelectedVisit?.Id != visit.Id
            && !LocalFiles
            && !showingCreateGame
            && lobbyGrid
                .Rows.Cast<DataGridViewRow>()
                .FirstOrDefault(r => r.DataBoundItem is LobbyVisit v && v.Id == visit.Id)
                is { } row
        )
            lobbyGrid.CurrentCell = row.Cells[0];
        reviewedVisit = null;
    }

    void ArrangeMonitor()
    {
        bool advanced = settings.Presentation.AdvancedMode;
        bool current = SimpleCurrent;
        var main = dashboardLayout!;
        main.SuspendLayout();
        try
        {
            bool reviewing = reviewedVisit != null;
            RenderMonitorHeading();
            simpleMonitoringBadge.SetVisible(!advanced && !current);
            historyFilter.SetVisible(!current && !reviewing);
            playerHeader.SetVisible(reviewing);
            main.RowStyles[2].Height = current ? 0 : 56;
            mapCount.SetVisible(advanced);
            mapCard.SetVisible(advanced || current);
            currentLobbyPlayers.SetVisible(advanced);
            scanFile?.SetVisible(advanced);
            currentMapEvidence.Text = advanced ? "Inspect current map" : "Details";
            dashboardSplit!.ShowFirstOnly(!advanced);
            dashboardSplit.SetVisible(!current && !reviewing);
            simpleRoster.SetVisible(current || reviewing);
            Control rosterHost = advanced ? playersTab : simpleRoster;
            if (quickPlayers!.Parent != rosterHost)
                rosterHost.Controls.Add(quickPlayers);
            SetNavigationSelection();
            SizeDashboard();
        }
        finally
        {
            main.ResumeLayout(true);
        }
    }

    void SetNavigationSelection()
    {
        bool history = !settings.Presentation.AdvancedMode && browsingHistory && activeWorkspace == WorkspaceId.Monitor;
        recent.Selected = history;
        foreach (var (name, button) in navigation)
            button.Selected = !history && name == activeWorkspace;
    }

    void ApplyShellLayout(bool advanced)
    {
        if (advancedLayout == advanced)
            return;
        advancedLayout = advanced;
        LeaveVisitPlayers();
        quickRoster.AccessibleName = advanced
            ? "Players, personal ratings and game ELO"
            : "Players, personal ratings, game ELO and notes";
        quickRoster.AccessibleDescription = advanced
            ? ""
            : "Choose the pencil or press Enter to rate a player or edit a private note.";
        var rail = (TableLayoutPanel)shell.GetControlFromPosition(0, 0)!;
        rail.Padding = advanced ? new(14, 12, 14, 8) : new(9, 12, 9, 8);
        var brand = (TableLayoutPanel)rail.GetControlFromPosition(0, 0)!;
        brand.GetControlFromPosition(1, 0)!.Font = advanced ? AppTheme.Brand : AppTheme.Strong;
        navigation[WorkspaceId.Monitor].Text = advanced ? "Map monitor" : "Current";
        int railWidth = Math.Max(
            advanced ? 204 : 166,
            windowAction.SizeForCaption("Open in window").Width + rail.Padding.Horizontal
        );
        foreach (var (item, row, advancedOnly) in navigationRows)
        {
            bool shown = item == recent ? !advanced : advanced || !advancedOnly;
            item.SetVisible(shown);
            if (!shown)
            {
                row.Height = 0;
                continue;
            }
            if (item is not WardButton button)
            {
                row.Height =
                    Math.Max(item.Font.Height, TextRenderer.MeasureText(item.Text, item.Font).Height)
                    + item.Margin.Vertical;
                continue;
            }
            var preferred = button.GetPreferredSize(Size.Empty);
            int height = advanced ? button.MinimumSize.Height : Math.Max(40, preferred.Height);
            row.Height = height + button.Margin.Vertical;
            railWidth = Math.Max(railWidth, preferred.Width + button.Margin.Horizontal + rail.Padding.Horizontal);
        }
        shell.ColumnStyles[0].Width = railWidth;
        advancedMode.Text = advanced ? "Advanced mode" : "Advanced";
        SetWindowActionCaption();
        dashboardLayout!.Padding = advanced ? new(26, 16, 26, 16) : new(14, 4, 14, 8);
        dashboardLayout.RowStyles[0].Height = advanced ? 60 : 48;
        ArrangeMonitor();
        SizeForMode(advanced);
    }

    // Only an explicit mode switch changes the window. Tab changes preserve the user's bounds.
    void SizeForMode(bool advanced)
    {
        int next = advanced ? 1 : 0;
        if (viewSize == next)
            return;
        bool opening = viewSize == -1;
        var area = opening ? Screen.FromPoint(Cursor.Position).WorkingArea : Screen.FromControl(this).WorkingArea;
        var old = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (!opening)
            viewSizes[viewSize] = old.Size;
        viewSize = next;
        MinimumSize = advanced ? new(1160, 710) : new(740, 580);
        if (!opening && WindowState != FormWindowState.Normal)
            return;

        // A user-enlarged Simple window takes precedence over the last Advanced size.
        bool enlarged = old.Width > SimpleWindowSize.Width || old.Height > SimpleWindowSize.Height;
        var target = !opening && advanced && enlarged ? old.Size : viewSizes[next];
        var size = new Size(
            Math.Clamp(target.Width, MinimumSize.Width, Math.Max(area.Width, MinimumSize.Width)),
            Math.Clamp(target.Height, MinimumSize.Height, Math.Max(area.Height, MinimumSize.Height))
        );
        if (opening)
            Size = size;
        else if (size != old.Size)
        {
            int x = Math.Clamp(old.X, area.Left, Math.Max(area.Left, area.Right - size.Width));
            int y = Math.Clamp(old.Y, area.Top, Math.Max(area.Top, area.Bottom - size.Height));
            Bounds = new(new Point(x, y), size);
        }
    }

    void SetWindowActionCaption()
    {
        bool floating = workspaces.GetValueOrDefault(activeWorkspace)?.TopLevel == true;
        windowAction.Text = floating ? "Bring back" : "Open in window";
    }
}
