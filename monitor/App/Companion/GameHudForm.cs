using System.ComponentModel;
using System.Runtime.InteropServices;
using LobbyWatch;
using Wc3.SimpleApi;
using Row = PlayersForm.Row;

internal sealed partial class GameHudForm : Form
{
    internal const Keys ShortcutKey = Keys.G;
    internal static readonly string ShortcutText = $"Ctrl+Shift+{ShortcutKey}";

    readonly PlayerNotesStore notes;
    readonly MatchHistoryStore? history;
    readonly CurrentMapCard card = new();
    readonly BindingList<Row> rows = new(),
        lastRows = new(),
        found = new();
    readonly WardGrid grid = Grid("HudPlayers"),
        lastGrid = Grid("HudLastPlayers"),
        results = Grid("HudSearchResults");

    static WardGrid Grid(string name) =>
        new()
        {
            Name = name,
            Dock = DockStyle.Fill,
            AutoGenerateColumns = false,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeColumns = false,
            RowHeadersVisible = false,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.CellSelect,
        };

    readonly WardText headerTitle = new()
    {
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
        Font = AppTheme.Strong,
    };
    readonly TextBox query = new()
    {
        Name = "HudSearch",
        AccessibleName = "Find a player",
        PlaceholderText = "Search by player name",
        Dock = DockStyle.Fill,
    };
    Control searchField = null!;
    readonly Label hint = AppTheme.Label("", AppTheme.Small, AppTheme.Muted);
    readonly LobbyWatchTabs tabs = new()
    {
        Name = "HudTabs",
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
    };
    readonly Label lastEmpty = AppTheme.Label("No finished game yet.", AppTheme.Body, AppTheme.Muted);
    bool opening = true;
    IReadOnlyList<LobbyPlayer> finished = [];
    IReadOnlyList<LobbyPlayer>? lastDrawn;
    (long Notes, long History)? lastRosterRevision,
        rosterRevision;
    bool lastNamedSides;
    int? lastWinner;
    readonly System.Windows.Forms.Timer debounce = new() { Interval = 180 };
    PlayerOwner owner,
        currentOwner,
        finishedOwner;
    Row[] directory = [];
    (long Notes, long History)? directoryKey;
    string? appliedQuery;
    (long Notes, long History) SearchRevision => (notes.Revision, history?.Revision ?? -1);
    bool namedSides;
    DataGridView? editingGrid;
    readonly Label empty = AppTheme.Label("No lobby or game yet.", AppTheme.Body, AppTheme.Muted);
    readonly WardText playerFacts = new() { Name = "HudPlayerFacts", Dock = DockStyle.Fill };
    MatchReviewView? lastReview;
    DateTimeOffset? lastEnded;
    readonly Label feedback = AppTheme.Label("", AppTheme.Small, AppTheme.Danger);
    readonly TextBox editor = new()
    {
        Name = "HudNoteEditor",
        AccessibleName = "Player note",
        MaxLength = 4000,
        Multiline = true,
        Visible = false,
    };
    readonly TableLayoutPanel layout = new()
    {
        // FitRoster measures the rows and caps the window to the work area.
        // The table must follow that cap even when the grid prefers more space.
        Dock = DockStyle.Fill,
        Padding = new(12),
        ColumnCount = 1,
        RowCount = 4,
    };
    readonly TableLayoutPanel header = new()
    {
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
        ColumnCount = 4,
        RowCount = 2,
    };

    sealed class HudGuideLabel : Label
    {
        public HudGuideLabel()
        {
            Font = AppTheme.Small;
            ForeColor = AppTheme.Muted;
            TextAlign = ContentAlignment.MiddleLeft;
            UseMnemonic = false;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (SystemInformation.HighContrast || Text.Length == 0)
            {
                base.OnPaint(e);
                return;
            }
            using var back = new SolidBrush(BackColor);
            e.Graphics.FillRectangle(back, ClientRectangle);
            var area = Rectangle.FromLTRB(
                Padding.Left,
                Padding.Top,
                Math.Max(Padding.Left + 1, Width - Padding.Right),
                Math.Max(Padding.Top + 1, Height - Padding.Bottom)
            );
            const TextFormatFlags flags =
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            int lineHeight = Font.Height;
            int x = area.Left,
                y = area.Top;
            int gap = TextRenderer.MeasureText("    ", Font, Size.Empty, flags).Width;
            foreach (string raw in Text.Split(["     "], StringSplitOptions.RemoveEmptyEntries))
            {
                string item = raw.Trim();
                if (item.Length == 0)
                    continue;
                int itemWidth = TextRenderer.MeasureText(item, Font, Size.Empty, flags).Width;
                if (x > area.Left && x + itemWidth > area.Right)
                {
                    x = area.Left;
                    y += lineHeight;
                }
                DrawGuideItem(e.Graphics, item, Font, x, y, lineHeight, flags);
                x += itemWidth + gap;
            }
        }

        static void DrawGuideItem(Graphics g, string item, Font font, int x, int y, int height, TextFormatFlags flags)
        {
            int pos = 0;
            void DrawSpan(string span, Color color)
            {
                if (span.Length == 0)
                    return;
                int w = TextRenderer.MeasureText(span, font, Size.Empty, flags).Width;
                TextRenderer.DrawText(g, span, font, new Rectangle(x, y, w, height), color, flags);
                x += w;
            }
            if (item[0] is '■' or '★' or '⚠')
            {
                DrawSpan(item[..1], AppTheme.Info);
                pos = 1;
            }
            foreach (string key in new[] { "Enter", "Esc" })
            {
                if (item.StartsWith(key, StringComparison.Ordinal))
                {
                    DrawSpan(key, AppTheme.Ink);
                    DrawSpan(item[key.Length..], AppTheme.Muted);
                    return;
                }
            }
            int open = item.IndexOf('(', pos);
            int close = open >= 0 ? item.IndexOf(')', open) : -1;
            if (open >= 0 && close > open)
            {
                DrawSpan(item[pos..open], AppTheme.Muted);
                DrawSpan(item[open..(close + 1)], AppTheme.Ink);
                DrawSpan(item[(close + 1)..], AppTheme.Muted);
                return;
            }
            int range = item.IndexOf("1–5", pos, StringComparison.Ordinal);
            if (range >= 0)
            {
                DrawSpan(item[pos..range], AppTheme.Muted);
                DrawSpan("1–5", AppTheme.Ink);
                DrawSpan(item[(range + 3)..], AppTheme.Muted);
                return;
            }
            DrawSpan(item[pos..], AppTheme.Muted);
        }
    }

    readonly Label guide = new HudGuideLabel();
    readonly WardButton guideToggle = new()
    {
        Name = "HudGuideToggle",
        Dock = DockStyle.Fill,
        AutoSize = true,
        Margin = new(6, 0, 6, 0),
    };
    bool showGuide,
        guideChosen;
    bool CompactHud => workArea.Height <= LogicalToDeviceUnits(600);
    bool ShowGuide => showGuide && (guideChosen || workArea.Height > LogicalToDeviceUnits(420));
    string lobbyTitle = "",
        lobbyLabel = "";
    public event Action<bool>? GuideChanged;
    IReadOnlyList<LobbyPlayer> people = [];
    IReadOnlyList<LobbyPlayer>? drawn;
    Row? editing;
    Rectangle workArea;
    Point offset,
        dragOrigin;
    bool showsCard,
        dragging,
        fitAfterDrag;
    public event Action<Point>? OffsetChanged;

    public GameHudForm(
        PlayerNotesStore notes,
        Rectangle workArea,
        MatchHistoryStore? history = null,
        bool showsCard = false,
        Point offset = default,
        bool showGuide = true
    )
    {
        this.notes = notes;
        this.history = history;
        this.offset = offset;
        this.showsCard = showsCard;
        this.showGuide = showGuide;
        AppTheme.Window(this);
        Text = "LobbyWatch game HUD";
        StartPosition = FormStartPosition.Manual;
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        MaximizeBox = false;
        MinimizeBox = false;
        // The window is sized from the layout in FitRoster. An auto-sized form ignores the
        // width of a docked child and shrank the first HUD to a two-pixel sliver.
        layout.ColumnStyles.Add(new(SizeType.Absolute));
        for (int i = 0; i < layout.RowCount; i++)
            layout.RowStyles.Add(new(SizeType.Absolute));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.ColumnStyles.Add(new(SizeType.Percent, 100));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.RowStyles.Add(new(SizeType.Percent, 100));
        header.RowStyles.Add(new(SizeType.Absolute, 0));
        var grip = AppTheme.Label("⠿", AppTheme.Strong, AppTheme.Muted);
        grip.AutoSize = true;
        grip.Margin = new(0, 0, 8, 0);
        header.Controls.Add(grip, 0, 0);
        headerTitle.Name = "HudTitle";
        header.Controls.Add(headerTitle, 1, 0);
        var close = new WardButton
        {
            Name = "HudClose",
            Text = "×",
            AccessibleName = "Close Players",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
        };
        close.Click += (_, _) => Close();
        guide.Name = "HudGuide";
        guide.BackColor = AppTheme.Inset;
        guide.Padding = new(8, 3, 8, 3);
        guideToggle.Click += (_, _) =>
        {
            this.showGuide = !ShowGuide;
            guideChosen = true;
            FitRoster();
            GuideChanged?.Invoke(this.showGuide);
        };
        header.Controls.Add(guideToggle, 2, 0);
        header.Controls.Add(close, 3, 0);
        header.Controls.Add(guide, 0, 1);
        header.SetColumnSpan(guide, 4);
        layout.Controls.Add(header, 0, 0);
        card.Visible = showsCard;
        layout.Controls.Add(card, 0, 1);
        // Both settings can change after the HUD opens. A newly shown card
        // needs room for the map and host as soon as the first selection arrives.
        card.ContentHeightChanged += () =>
        {
            if (this.showsCard && !this.workArea.IsEmpty)
                FitRoster();
        };
        var currentPage = new TabPage("This game");
        var lastPage = new TabPage("Last game");
        var searchPage = new TabPage("All players");
        tabs.TabPages.AddRange([currentPage, lastPage, searchPage]);
        layout.Controls.Add(tabs, 0, 2);
        void RosterPage(TabPage page, WardGrid table, Label placeholder)
        {
            page.Controls.Add(table);
            placeholder.TextAlign = ContentAlignment.MiddleCenter;
            page.Controls.Add(placeholder);
            placeholder.BringToFront();
        }
        SetupGrid(grid, rows, false);
        SetupGrid(lastGrid, lastRows, false);
        SetupGrid(results, found, true);
        RosterPage(currentPage, grid, empty);
        RosterPage(lastPage, lastGrid, lastEmpty);
        var search = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 2,
            ColumnCount = 1,
        };
        search.ColumnStyles.Add(new(SizeType.Percent, 100));
        search.RowStyles.Add(new(SizeType.AutoSize));
        search.RowStyles.Add(new(SizeType.Percent, 100));
        searchPage.Controls.Add(search);
        searchField = AppTheme.ClearableSearchField(query, "ClearHudSearch");
        searchField.Margin = new(0, 0, 0, 6);
        search.Controls.Add(searchField, 0, 0);
        var searchPanel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        searchPanel.Controls.Add(results);
        searchPanel.Controls.Add(hint);
        search.Controls.Add(searchPanel, 0, 1);
        query.TextChanged += (_, _) =>
        {
            debounce.Stop();
            debounce.Start();
        };
        debounce.Tick += (_, _) =>
        {
            debounce.Stop();
            RefreshSearch();
        };
        grid.Controls.Add(editor);
        var footer = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var shortcut = AppTheme.Label($"{ShortcutText} or Esc to close", AppTheme.Small, AppTheme.Muted);
        shortcut.Dock = DockStyle.Right;
        shortcut.Width = TextRenderer.MeasureText(shortcut.Text, shortcut.Font).Width;
        var message = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        message.Controls.AddRange([playerFacts, feedback]);
        footer.Controls.Add(message);
        feedback.BringToFront();
        tabs.SelectedIndexChanged += (_, _) =>
        {
            RecordHover.Dismiss();
            RenderPlayerFacts();
        };
        VisibleChanged += (_, _) =>
        {
            if (!Visible)
                RecordHover.Dismiss();
        };
        footer.Controls.Add(shortcut);
        layout.Controls.Add(footer, 0, 3);
        Controls.Add(layout);
        AppTheme.Apply(this);
        CaptionSurface.Attach(layout);
        SetWorkArea(workArea);
    }

    // Passive child HWNDs pass hits through to the form's caption hit test.
    // Grids (including their scrollbars and editor), buttons and inputs keep the mouse.
    sealed class CaptionSurface : NativeWindow
    {
        internal static void Attach(Control control)
        {
            if (control is ButtonBase or TextBoxBase or DataGridView or TabControl or WardInputFrame)
                return;
            var surface = new CaptionSurface();
            if (control.IsHandleCreated)
                surface.AssignHandle(control.Handle);
            control.HandleCreated += (_, _) => surface.AssignHandle(control.Handle);
            control.HandleDestroyed += (_, _) => surface.ReleaseHandle();
            foreach (Control child in control.Controls)
                Attach(child);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084)
                m.Result = -1; // WM_NCHITTEST → HTTRANSPARENT
            else
                base.WndProc(ref m);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x00A3 && m.WParam == 2)
            return; // WM_NCLBUTTONDBLCLK on HTCAPTION
        base.WndProc(ref m);
        if (m.Msg == 0x0084 && m.Result == 1)
            m.Result = 2; // HTCLIENT → HTCAPTION
    }

    void SetupGrid(DataGridView table, BindingList<Row> items, bool searching)
    {
        AppTheme.Grid(table);
        foreach (
            var (name, property, caption, width) in new[]
            {
                (
                    searching ? "LastSeen" : "Team",
                    searching ? "LastSeen" : "Position",
                    searching ? "Last seen" : "Side",
                    searching ? 138 : 88
                ),
                ("Name", "BattleTag", "Player", 170),
                ("Record", "Record", "W / L / D", 100),
                ("WinRate", "WinRate", "Win rate", 92),
                ("Elo", "Elo", table == lastGrid ? "Game ELO" : "Last ELO", 118),
                ("Skill", "Skill", "Local skill", 110),
                ("Rating", "PersonalRating", "Your rating", 108),
                ("Avoid", "Avoid", "Avoid", 76),
                ("Note", "Note", "Note", 200),
            }
        )
        {
            DataGridViewColumn column =
                name == "Avoid" ? new DataGridViewCheckBoxColumn() : new DataGridViewTextBoxColumn();
            column.Name = name;
            column.DataPropertyName = property;
            column.HeaderText = caption;
            column.MinimumWidth = name == "Note" ? 100 : width;
            column.Width = table == lastGrid && name == "Team" ? 136 : width;
            column.AutoSizeMode =
                name == "Note" ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None;
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            column.Visible = name != "Skill";
            table.Columns.Add(column);
        }
        table.DataSource = items;
        table.CellPainting += PaintRecord;
        table.ShowCellToolTips = true;
        table.CellToolTipTextNeeded += (_, e) =>
        {
            if (
                e.ColumnIndex >= 0
                && e.RowIndex >= 0
                && table.Columns[e.ColumnIndex].Name == "Elo"
                && table.Rows[e.RowIndex].DataBoundItem is Row row
            )
                e.ToolTipText = StatHelp("Elo", row, table == lastGrid);
        };
        ControlHelp.SetGridDetail(table, (r, c) =>
            r >= 0 && c >= 0 && table.Rows[r].DataBoundItem is Row row
                ? StatHelp(table.Columns[c].Name, row, table == lastGrid)
                : null
        );
        table.CellFormatting += (_, e) =>
        {
            if (
                e.RowIndex >= 0
                && e.ColumnIndex >= 0
                && table.Columns[e.ColumnIndex].Name == "Record"
                && !table.Columns["WinRate"]!.Visible
                && table.Rows[e.RowIndex].DataBoundItem is Row stats
                && stats.Record != "—"
            )
            {
                string record = stats.Record.Replace(" / ", "-");
                if (StackWinRate)
                {
                    e.CellStyle!.Font = AppTheme.Small;
                    e.CellStyle.WrapMode = DataGridViewTriState.True;
                    e.CellStyle.Padding = new(LogicalToDeviceUnits(8), 0, 0, 0);
                    e.Value = stats.WinRate == "—" ? record : $"{record}\n{stats.WinRate}";
                }
                else if (stats.WinRate != "—")
                    e.Value = $"{record}  {stats.WinRate}";
            }
            if (
                e.RowIndex >= 0
                && e.ColumnIndex >= 0
                && table.Columns[e.ColumnIndex].DataPropertyName == nameof(Row.Note)
                && table.Rows[e.RowIndex].DataBoundItem is Row row
                && row.SavedNote?.PersonalRating is int rating
            )
                WardRosterPaint.RatingColors(e.CellStyle, rating);
        };
        table.CellMouseClick += ClickRecord;
        table.KeyDown += (_, e) =>
        {
            if (
                editing != null
                || e.Modifiers != Keys.None
                || table.CurrentCell is not { } cell
                || cell.OwningRow?.DataBoundItem is not Row row
            )
                return;
            string column = cell.OwningColumn!.Name;
            int rating = e.KeyCode switch
            {
                >= Keys.D1 and <= Keys.D5 => e.KeyCode - Keys.D0,
                >= Keys.NumPad1 and <= Keys.NumPad5 => e.KeyCode - Keys.NumPad0,
                _ => 0,
            };
            if (
                !(
                    column == "Rating" && rating > 0
                    || column == "Avoid" && e.KeyCode == Keys.Space
                    || column == "Note" && e.KeyCode == Keys.F2
                )
            )
                return;
            e.SuppressKeyPress = true;
            EditCell(table, row, cell.ColumnIndex, rating);
        };
        table.CellMouseEnter += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && table.Columns[e.ColumnIndex].Name is "Record" or "WinRate")
                RecordHover.Probe(RecordAt);
        };
        table.MouseDown += (_, _) => RecordHover.Dismiss();
        table.CurrentCellChanged += (_, _) =>
        {
            if (table == SelectedTable())
                RenderPlayerFacts();
        };
        table.Scroll += (_, _) =>
        {
            RecordHover.Dismiss();
            PositionEditor();
        };
        table.SizeChanged += (_, _) =>
        {
            FitGridRows(table);
            PositionEditor();
        };
        table.ColumnWidthChanged += (_, _) => PositionEditor();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            debounce.Dispose();
            RecordHover.Dispose();
        }
        base.Dispose(disposing);
    }

    // Managed Form.TopMost explicitly takes focus on Show. Set only the native
    // z-order, so the game keeps input until the user clicks inside the HUD.
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    protected override bool ShowWithoutActivation => true;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern nint GetWindowLongPtr(nint window, int index);

    // Asking for the top-most band once after showing did not reliably hold over a live
    // game window. Set WS_EX_TOPMOST from creation and restore it if lost.
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x8 | 0x80;
            return p;
        } // TOPMOST | TOOLWINDOW
    }
    internal bool DiagnosticTopMost => IsHandleCreated && (GetWindowLongPtr(Handle, -20) & 0x8) != 0;

    void KeepOnTop()
    {
        if (IsHandleCreated && Visible && !DiagnosticTopMost)
            SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x13); // NOMOVE | NOSIZE | NOACTIVATE
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Handle creation and initial DPI scaling have finished, still before first show.
        FitRoster();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x13);
    }

    internal void KeepAboveRoomChip(Rectangle box)
    {
        if (Visible && Bounds.IntersectsWith(box))
            SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x13); // Keep HUD controls accessible without activating them.
    }

    internal void SetShowsCard(bool value)
    {
        if (showsCard == value)
            return;
        showsCard = value;
        card.SetVisible(value);
        UpdateTitle();
        FitRoster();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        WardText.ClearCache();
        base.OnDpiChanged(e);
        if (!workArea.IsEmpty)
            FitWorkArea();
    }

    internal void SetWorkArea(Rectangle area)
    {
        if (workArea == area)
            return;
        bool sizeChanged = workArea.Size != area.Size;
        workArea = area;
        if (sizeChanged)
            FitWorkArea();
        else
            PlaceFromOffset();
    }

    void FitWorkArea()
    {
        int Px(int n) => LogicalToDeviceUnits(n);
        int x = Px(CompactHud ? 10 : 22),
            y = Px(CompactHud ? 2 : 16);
        card.Padding = new(x, y, x, y);
        card.Margin = new(0, 0, 0, Px(CompactHud ? 4 : 12));
        layout.Padding = new(Px(CompactHud ? 4 : 12));
        UpdateTitle();
        card.SetCompact(CompactHud);
        foreach (var table in new[] { grid, lastGrid, results })
        {
            var padding =
                CompactHud || workArea.Width < Px(760)
                    ? new Padding(Px(4), Px(2), Px(4), Px(2))
                    : new Padding(Px(8), Px(4), Px(8), Px(4));
            table.ColumnHeadersDefaultCellStyle.Padding = table.DefaultCellStyle.Padding = padding;
            bool narrow = workArea.Width < Px(760);
            void FixedWidth(string name, int normal, int small)
            {
                var column = table.Columns[name]!;
                int width = Px(narrow ? small : normal);
                if (column.MinimumWidth != width)
                    column.MinimumWidth = width;
                if (column.Width != width)
                    column.Width = width;
            }
            if (table == grid)
                FixedWidth("Team", 88, 60);
            FixedWidth("Avoid", 76, 64);
            FixedWidth("Rating", 108, 100);
            FitGridRows(table);
        }
        FitRoster();
    }

    void UpdateTitle()
    {
        if ((showsCard && !CompactHud) || lobbyTitle.Length == 0)
            headerTitle.SetRuns([new("Players", TextRole.Value)]);
        else
            headerTitle.SetRuns(WardText.Fact(lobbyLabel, lobbyTitle));
        ControlHelp.SetDetail(headerTitle, headerTitle.Text);
    }

    void FitGridRows(DataGridView table)
    {
        int row = LogicalToDeviceUnits(46),
            head = LogicalToDeviceUnits(40);
        if (CompactHud)
        {
            // Leave the scrolling viewport exactly N rows high. Put spare pixels in the header.
            int height = table.ClientSize.Height;
            head = Math.Max(LogicalToDeviceUnits(24), AppTheme.Strong.Height + LogicalToDeviceUnits(4));
            row = Math.Max(LogicalToDeviceUnits(32), table.Font.Height + LogicalToDeviceUnits(6));
            int count = (height - head) / row;
            if (count > 0)
            {
                row = (height - head) / count;
                head = height - count * row;
            }
        }
        if (table.ColumnHeadersHeight != head)
            table.ColumnHeadersHeight = head;
        if (table.RowTemplate.Height == row)
            return;
        table.RowTemplate.Height = row;
        foreach (DataGridViewRow item in table.Rows)
            item.Height = row;
    }

    Point Centered => new(workArea.Left + (workArea.Width - Width) / 2, workArea.Top + (workArea.Height - Height) / 2);

    Point ClampLocation(long x, long y) =>
        new(
            (int)Math.Clamp(x, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width)),
            (int)Math.Clamp(y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height))
        );

    void PlaceFromOffset()
    {
        if (dragging)
            return;
        var center = Centered;
        var target = ClampLocation((long)center.X + offset.X, (long)center.Y + offset.Y);
        if (Location != target)
            Location = target;
    }

    protected override void OnResizeBegin(EventArgs e)
    {
        dragging = true;
        dragOrigin = Location;
        base.OnResizeBegin(e);
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        bool moved = dragging && Location != dragOrigin;
        dragging = false;
        if (fitAfterDrag)
            FitRoster(place: false);
        if (moved)
        {
            var point = ClampLocation(Left, Top);
            var center = Centered;
            var next = new Point(point.X - center.X, point.Y - center.Y);
            if (offset != next)
            {
                offset = next;
                OffsetChanged?.Invoke(offset);
            }
        }
        PlaceFromOffset();
        base.OnResizeEnd(e);
    }

    void FitRoster(bool place = true)
    {
        // A tick can bring new players or a different monitor during the native move loop.
        // Measure once on release so changing the size constraints cannot move the HWND.
        fitAfterDrag = dragging;
        if (dragging)
            return;
        if (MaximumSize != workArea.Size)
            MaximumSize = workArea.Size;
        foreach (var table in new[] { grid, lastGrid, results })
            FitColumns(table);
        int margin = layout.Padding.Vertical;
        int headerHeight = Math.Max(
            headerTitle.Font.Height + LogicalToDeviceUnits(6),
            header.Controls["HudClose"]!.GetPreferredSize(Size.Empty).Height
        );
        int cardHeight = showsCard ? card.ContentHeight + card.Padding.Vertical + card.Margin.Vertical : 0;
        int footer = AppTheme.Small.Height + LogicalToDeviceUnits(CompactHud ? 6 : 12);
        int GridWidth(DataGridView table) =>
            table
                .Columns.Cast<DataGridViewColumn>()
                .Where(c => c.Visible)
                .Sum(c => c.Name == "Note" ? LogicalToDeviceUnits(240) : c.Width);
        int width =
            Math.Max(GridWidth(grid), Math.Max(GridWidth(lastGrid), GridWidth(results)))
            + SystemInformation.VerticalScrollBarWidth
            + LogicalToDeviceUnits(16);
        layout.ColumnStyles[0].Width = Math.Max(1, Math.Min(width, workArea.Width - layout.Padding.Horizontal));
        guideToggle.Text = ShowGuide ? "Hide tips" : "Show tips";
        guideToggle.MinimumSize = guideToggle.SizeForCaption("Show tips");
        guide.Text =
            workArea.Width < LogicalToDeviceUnits(900)
                ? "★ Rate 1–5     ⚠ Avoid (Space)     Note (F2)     Enter saves     Esc cancels"
                : "■  Player color      ★  Your rating (1–5)      ⚠  Private Avoid flag (Space)      Note (F2)      Enter saves the note      Esc cancels";
        int guideHeight = ShowGuide
            ? TextRenderer
                .MeasureText(
                    guide.Text,
                    guide.Font,
                    new(Math.Max(1, (int)layout.ColumnStyles[0].Width - guide.Padding.Horizontal), int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix
                )
                .Height + guide.Padding.Vertical
            : 0;
        guide.SetVisible(ShowGuide);
        header.RowStyles[1].Height = guideHeight;
        headerHeight += guideHeight;
        layout.RowStyles[0].Height = headerHeight;
        layout.RowStyles[1].Height = cardHeight;
        int GridHeight(DataGridView table, int count) =>
            table.ColumnHeadersHeight + table.RowTemplate.Height * Math.Max(1, count) + 2;
        // Reserve a scrollable directory viewport even with a narrowed search.
        int content = Math.Max(
            GridHeight(grid, Math.Max(rows.Count, lastRows.Count)),
            searchField.GetPreferredSize(Size.Empty).Height + searchField.Margin.Vertical + GridHeight(results, 8)
        );
        int tabFrame = tabs.ItemSize.Height + LogicalToDeviceUnits(12);
        layout.RowStyles[2].Height = Math.Max(
            1,
            Math.Min(content + tabFrame, workArea.Height - margin - headerHeight - cardHeight - footer)
        );
        layout.RowStyles[3].Height = footer;
        ClientSize = layout.GetPreferredSize(Size.Empty);
        if (place)
            PlaceFromOffset();
    }

    internal void Render(
        SelectedLobbyDisplay display,
        IReadOnlyList<LobbyPlayer> roster,
        MenuPhase phase = MenuPhase.Lobby,
        bool legion = false,
        IReadOnlyList<LobbyPlayer>? lastRoster = null,
        int? winner = null,
        bool namedLast = false,
        MatchReviewView? review = null,
        DateTimeOffset? ended = null
    )
    {
        var through = review?.Date ?? ended;
        if (
            lastEnded != through
            || !ReferenceEquals(lastReview, review)
                && (
                    lastReview == null
                    || review == null
                    || lastReview.Id != review.Id
                    || lastReview.ReplaySha256 != review.ReplaySha256
                    || !lastReview.Players.SequenceEqual(review.Players)
                )
        )
            lastDrawn = null;
        lastEnded = through;
        lastReview = review;
        bool current = phase is MenuPhase.Lobby or MenuPhase.Loading or MenuPhase.Playing;
        if (namedSides != legion)
        {
            namedSides = legion;
            drawn = null;
        }
        if (lastWinner != winner || lastNamedSides != namedLast)
        {
            lastWinner = winner;
            lastNamedSides = namedLast;
            lastDrawn = null;
        }
        tabs.DimTab(current ? -1 : 0);
        people = current ? roster : [];
        finished = lastRoster ?? [];
        string? configured = history?.Preferences.OwnBattleTag;
        var liveOwner = PlayerOwner.Resolve(people, configured);
        var lastOwner = PlayerOwner.Resolve(finished, configured);
        var nextOwner = current ? liveOwner : lastOwner;
        if (currentOwner != liveOwner || finishedOwner != lastOwner || owner != nextOwner)
        {
            owner = nextOwner;
            currentOwner = liveOwner;
            finishedOwner = lastOwner;
            drawn = lastDrawn = null;
            directoryKey = null;
            if (editing != null && TableOwner(editingGrid).IsOwner(editing.Identity))
                FinishNote(false);
        }
        if (opening)
        {
            if (current)
                tabs.SelectedIndex = 0;
            else
                tabs.SelectedIndex = lastRoster != null ? 1 : 2;
            opening = false;
        }
        string message = "No current lobby or game.";
        if (current)
            message = phase == MenuPhase.Lobby ? "Waiting for lobby players…" : "No players recorded for this game.";
        if (empty.Text != message)
            empty.Text = message;
        string lastHint = lastRoster == null ? "No finished game yet." : "No players recorded for the last game.";
        if (lastEmpty.Text != lastHint)
            lastEmpty.Text = lastHint;
        KeepOnTop();
        lobbyLabel = display.Title.Length > 0 ? "Lobby" : "Map";
        lobbyTitle =
            current || display.Current || showsCard
                ? CompactMapStatus.SafeText(display.Title.Length > 0 ? display.Title : display.MapName, int.MaxValue)
                : "";
        UpdateTitle();
        if (showsCard)
            card.Render(display);
        RefreshPlayers();
        if (!debounce.Enabled && (appliedQuery == null || directoryKey != SearchRevision))
            RefreshSearch();
        RenderPlayerFacts();
    }

    void RefreshPlayers()
    {
        bool changed = SyncRoster(grid, rows, people, empty, namedSides, ref drawn, ref rosterRevision);
        changed |= SyncRoster(
            lastGrid,
            lastRows,
            finished,
            lastEmpty,
            lastNamedSides,
            ref lastDrawn,
            ref lastRosterRevision
        );
        if (changed)
            FitRoster();
    }

    PlayerOwner TableOwner(DataGridView? table)
    {
        if (table == grid)
            return currentOwner;
        return table == lastGrid ? finishedOwner : owner;
    }

    bool SyncRoster(
        WardGrid table,
        BindingList<Row> items,
        IReadOnlyList<LobbyPlayer> roster,
        Label placeholder,
        bool named,
        ref IReadOnlyList<LobbyPlayer>? previous,
        ref (long Notes, long History)? revision
    )
    {
        var key = SearchRevision;
        if (
            editingGrid == table
            || revision == key
                && previous != null
                && (ReferenceEquals(previous, roster) || previous.SequenceEqual(roster))
        )
            return false;
        var next = roster
            .OrderBy(p => p.Team)
            .ThenBy(p => p.Slot)
            .Select(p =>
            {
                bool self = TableOwner(table).IsOwner(p.Identity, p.IsSelf);
                var note = self || p.Identity == null ? null : notes.Find(p.Identity);
                string sideResult = "";
                if (table == lastGrid && !p.IsObserver && p.Team >= 0 && lastWinner is int side)
                    sideResult = p.Team == side ? "Win" : "Loss";
                var member =
                    table == lastGrid && p.Identity != null
                        ? lastReview?.Players.FirstOrDefault(m => m.Identity == p.Identity)
                        : null;
                var row = new Row(
                    GameText.Plain(p.Name),
                    "",
                    note?.Note ?? "",
                    p.IsObserver ? "Observer" : MatchReviewView.TeamLabel(p.Team, named),
                    p.Identity?.Key ?? $"slot:{p.Slot}",
                    note?.Version ?? "",
                    "—",
                    "—"
                )
                {
                    ColorIndex = !p.IsObserver ? member?.ColorIndex ?? p.ColorIndex : p.ColorIndex,
                    SavedNote = note,
                    Identity = p.Identity,
                    IsOwner = self,
                    PersonalRating = PlayersForm.PersonalRatingText(self, note),
                    SideResult = sideResult,
                };
                return WithStats(row, table, member);
            })
            .ToArray();
        previous = roster;
        revision = key;
        int count = items.Count;
        table.SyncRows(items, next, row => row.Key);
        placeholder.SetVisible(items.Count == 0);
        table.SetVisible(items.Count > 0);
        return count != items.Count;
    }

    void RefreshSearch()
    {
        if (editingGrid == results)
            return;
        var key = SearchRevision;
        string text = query.Text.Trim();
        if (appliedQuery == text && directoryKey == key)
            return;
        if (directoryKey != key)
        {
            directory = PlayersForm
                .DirectoryRows(notes, history?.Snapshot, owner)
                .OrderByDescending(r => r.SeenUtc)
                .ToArray();
            directoryKey = key;
        }
        appliedQuery = text;
        var eligible = directory.Where(row => !row.IsOwner || owner.ExactSearch(text));
        Row[] matches =
            text.Length == 0 ? eligible.Take(100).ToArray() : eligible.Where(row => row.Matches(text)).ToArray();
        results.SyncRows(found, matches.Select(row => WithStats(row, results)).ToArray(), row => row.Key);
        results.SetVisible(matches.Length > 0);
        hint.Text = text.Length == 0 ? "No players seen yet." : "No matching players.";
        hint.SetVisible(matches.Length == 0);
    }

    static Rectangle Mark(Rectangle cell, int index)
    {
        int left = cell.Left + cell.Width * index / 5;
        return new(left, cell.Top, cell.Left + cell.Width * (index + 1) / 5 - left, cell.Height);
    }

    void PaintRecord(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (
            e.RowIndex < 0
            || e.ColumnIndex < 0
            || sender is not DataGridView table
            || table.Rows[e.RowIndex].DataBoundItem is not Row row
        )
            return;
        string result =
            row.Reading is { } player && PlayerMatchResult.IsKnown(player.Result) ? player.Result : row.SideResult;
        if (table == lastGrid && table.Columns[e.ColumnIndex].Name == "Team" && result.Length > 0)
        {
            e.PaintBackground(e.ClipBounds, true);
            var bounds = e.CellBounds;
            int chip = Math.Min(bounds.Width, WardChip.Width(result, null, DeviceDpi));
            var box = new Rectangle(bounds.Right - chip - 5, bounds.Y, chip, bounds.Height);
            WardChip.Draw(e.Graphics!, box, result, null, MatchOverview.OutcomeColor(result), DeviceDpi);
            TextRenderer.DrawText(
                e.Graphics!,
                row.Position,
                table.Font,
                new Rectangle(bounds.X + 4, bounds.Y, Math.Max(1, box.Left - bounds.X - 8), bounds.Height),
                AppTheme.Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
            );
            e.Handled = true;
            return;
        }
        string column = table.Columns[e.ColumnIndex].Name;
        if (row.IsOwner && column is "Rating" or "Avoid" or "Note")
        {
            if (column == "Rating")
                WardRosterPaint.OwnerRating(e);
            else
                e.PaintBackground(e.ClipBounds, true);
            e.Handled = true;
            return;
        }
        if (column == "Name")
            MainForm.PaintPlayerName(
                e,
                row.BattleTag,
                row.SavedNote,
                includeRating: false,
                owner: row.IsOwner,
                colorIndex: row.ColorIndex
            );
        if (table.Columns[e.ColumnIndex].Name != "Rating")
            return;
        e.PaintBackground(e.ClipBounds, true);
        int rating = row.SavedNote?.PersonalRating ?? 0;
        for (int i = 0; i < 5; i++)
        {
            bool filled = i < rating;
            TextRenderer.DrawText(
                e.Graphics!,
                filled ? "★" : "☆",
                AppTheme.Strong,
                Mark(e.CellBounds, i),
                filled ? AppTheme.PersonalRatingInk(rating)
                    : e.State.HasFlag(DataGridViewElementStates.Selected) ? AppTheme.Ink
                    : AppTheme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding
            );
        }
        e.Handled = true;
    }

    DataGridView SelectedTable() =>
        tabs.SelectedIndex switch
        {
            1 => lastGrid,
            2 => results,
            _ => grid,
        };

    void RenderPlayerFacts()
    {
        var table = SelectedTable();
        List<TextRun> facts = [];
        if (table.CurrentRow?.DataBoundItem is Row row && feedback.Text.Length == 0)
        {
            void Fact(string label, string value) =>
                facts.AddRange(WardText.Fact((facts.Count > 0 ? "   " : "") + label, value));
            if (row.IsOwner)
                facts.Add(new("This is you.", TextRole.Muted));
            if (row.Reading is { Result.Length: > 0 } player)
            {
                Fact("Personal result", player.Result);
                Fact("Departure", player.Departure);
            }
            if (row.Tracked is { Seen: > 0 } stat)
            {
                Fact("Tracked games", stat.Seen.ToString());
                if (stat.EarlyExits > 0)
                    Fact("Games left", stat.EarlyExits.ToString());
                if (stat.Together + stat.Opposed > 0)
                    Fact("With / against you", row.Encounters);
            }
            if (row.IsOwner && row.Reading is { } own)
                Fact(own.LastEloDate == null ? "Game ELO" : "Last known ELO", own.GameElo);
        }
        playerFacts.SetRuns([.. facts]);
        ControlHelp.SetDetail(playerFacts, playerFacts.Text);
        playerFacts.SetVisible(facts.Count > 0);
        feedback.SetVisible(facts.Count == 0);
    }

    void ClickRecord(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (
            e.Button != MouseButtons.Left
            || e.RowIndex < 0
            || e.ColumnIndex < 0
            || sender is not DataGridView table
            || table.Rows[e.RowIndex].DataBoundItem is not Row row
        )
            return;
        int width = table.Columns[e.ColumnIndex].Width;
        // The same five equal cells as Mark, including the remainder pixels.
        EditCell(table, row, e.ColumnIndex, Math.Clamp(((e.X + 1) * 5 + width - 1) / width, 1, 5));
    }

    void EditCell(DataGridView table, Row row, int columnIndex, int rating)
    {
        if (editing != null)
        {
            if (!FinishNote(save: true))
                return;
            // Saving the note can also apply a deferred roster. Follow the player
            // clicked, even if someone just left or another player took that slot.
            var current = ((BindingList<Row>)table.DataSource!).FirstOrDefault(r => r.Key == row.Key);
            if (current == null)
                return;
            row = current;
        }
        feedback.Text = "";
        if (row.IsOwner)
        {
            int index = ((BindingList<Row>)table.DataSource!).IndexOf(row);
            if (index >= 0)
                table.CurrentCell = table.Rows[index].Cells[columnIndex];
            RenderPlayerFacts();
            return;
        }
        if (row.Identity == null)
        {
            feedback.Text = "A full BattleTag is required to save a record.";
            RenderPlayerFacts();
            return;
        }
        switch (table.Columns[columnIndex].Name)
        {
            case "Rating":
                Save(row, row.Note, row.Avoid, rating);
                break;
            case "Avoid":
                Save(row, row.Note, !row.Avoid, row.SavedNote?.PersonalRating);
                break;
            case "Note":
                BeginNote(table, row);
                break;
        }
    }

    void BeginNote(DataGridView table, Row row)
    {
        editingGrid = table;
        table.Controls.Add(editor);
        editing = row;
        editor.Text = row.Note;
        WardRosterPaint.NoteInk(editor, row.SavedNote?.PersonalRating);
        PositionEditor();
        editor.BringToFront();
        editor.Focus();
        editor.SelectAll();
    }

    internal void EditCurrentNote(BattleTag tag)
    {
        if (editing?.Identity == tag && editingGrid == grid)
        {
            editor.Focus();
            return;
        }
        if (!FinishNote(save: true))
            return;
        var row = rows.FirstOrDefault(r => r.Identity == tag && !r.IsOwner);
        if (row == null)
            return;
        tabs.SelectedIndex = 0;
        grid.CurrentCell = grid.Rows[rows.IndexOf(row)].Cells["Note"];
        BeginNote(grid, row);
    }

    // Windows raises a click only when the pointer is really over the window, which
    // a hidden desktop cannot arrange. Checks enter at the handler instead; that the
    // first native click on an inactive HUD arrives is confirmed in a live game.
    internal void DiagnosticClickCell(
        string column,
        int row,
        double fraction = 0.5,
        bool searching = false,
        bool last = false
    )
    {
        WardGrid table;
        if (searching)
            table = results;
        else
            table = last ? lastGrid : grid;
        table.DiagnosticClickCell(table.Columns[column]!.Index, row, fraction);
    }

    void PositionEditor()
    {
        if (editing == null || editingGrid == null)
            return;
        var bounds = editingGrid.GetCellDisplayRectangle(
            editingGrid.Columns["Note"]!.Index,
            ((BindingList<Row>)editingGrid.DataSource!).IndexOf(editing),
            true
        );
        editor.Bounds = bounds;
        editor.SetVisible(bounds.Width > 0 && bounds.Height > 0);
    }

    bool Save(Row row, string note, bool avoid, int? rating)
    {
        if (row.IsOwner)
            return false;
        try
        {
            notes.SaveWithRating(row.Identity!, note, avoid, rating, row.SavedNote?.Version);
            feedback.Text = "";
            RefreshPlayers();
            RefreshSearch();
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            feedback.Text = error.Message;
            RenderPlayerFacts();
            // A store conflict keeps the draft and its original expected version.
            // Esc returns to the current saved row, which can then be edited again.
            try
            {
                notes.Reload();
            }
            catch (Exception readError)
                when (readError is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                feedback.Text = readError.Message;
            }
            RefreshPlayers();
            RefreshSearch();
            return false;
        }
    }

    bool FinishNote(bool save)
    {
        if (editing is not { } row)
            return true;
        if (save && editor.Text != row.Note && !Save(row, editor.Text, row.Avoid, row.SavedNote?.PersonalRating))
            return false;
        editing = null;
        editingGrid = null;
        editor.SetVisible(false);
        RefreshPlayers();
        RefreshSearch();
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (editing != null && keyData == Keys.Enter)
        {
            FinishNote(true);
            return true;
        }
        if (keyData == Keys.Escape)
        {
            Escape();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    internal void Escape()
    {
        if (editing != null)
            FinishNote(false);
        else if (tabs.SelectedIndex == 2 && query.TextLength > 0)
        {
            query.Clear();
            debounce.Stop();
            RefreshSearch();
            query.Focus();
        }
        else
            Close();
    }
}
