using System.ComponentModel;
using LobbyWatch;
using Wc3.SimpleApi;

internal sealed class HostHistoryTab : TabPage
{
    readonly HostHistory history;
    readonly PlayerNotesStore notes;
    readonly WardComboBox filter = new() { Name = "HostFilter", AccessibleName = "Show hosts" };
    readonly WardComboBox order = new() { Name = "HostOrder", AccessibleName = "Sort hosts by" };
    readonly Label count = AppTheme.Label("", AppTheme.Body, AppTheme.Muted);
    readonly Label empty = AppTheme.Label("", AppTheme.Body, AppTheme.Muted);
    readonly DataGridView grid = PlayersForm.Grid();
    readonly BindingList<Row> rows = [];
    readonly WardText reason = new() { Name = "HostReason", Dock = DockStyle.Fill };
    readonly WardText totals = new() { Name = "HostTotals", Dock = DockStyle.Fill };
    readonly WardText dates = new() { Name = "HostDates", Dock = DockStyle.Fill };
    (long Hosts, long Notes, PlayerOwner Owner, string Query, int Filter, int Order)? rendered;

    sealed record Row(HostProfile Profile, PlayerNote? Note)
    {
        // BattleTag equality ignores case, but a spelling change must repaint the row.
        public string BattleTag { get; } = Profile.Tag.Display;
        public int Fake => Profile.Record.Fake;
        public int Legit => Profile.Record.Legit;
        public string FakeSessions =>
            Profile.Record.Sessions == 0 ? "—" : $"{Profile.Record.FakeSessions} / {Profile.Record.Sessions}";
        public string Recent =>
            Profile.Record.Sessions < HostRecord.RecentWindow
                ? "—"
                : $"{Profile.Record.RecentFake} / {HostRecord.RecentWindow}";
        public string Latest => Stamp(Profile.LatestListingUtc);
        public HostSummary Hosting => new(Profile.Record, Note?.Avoid == true);
        public string Explanation =>
            Profile.Record switch
            {
                { Cheater: true } => Hosting.Reason,
                { Sessions: < HostRecord.MinimumSessions } =>
                    $"No warning · fewer than {HostRecord.MinimumSessions} sessions",
                _ => "No warning · fake listings in half or fewer sessions",
            };
    }

    static string Stamp(DateTimeOffset? when) => when?.ToLocalTime().ToString("yy-MM-dd HH:mm") ?? "—";

    public HostHistoryTab(
        HostHistory history,
        PlayerNotesStore notes,
        Action<BattleTag> select,
        Action refresh,
        IReadOnlyDictionary<string, int>? widths,
        Action<string, int>? saveWidth
    )
        : base("Hosts")
    {
        this.history = history;
        this.notes = notes;
        Name = "Hosts";
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new(6),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        var options = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 1,
            Margin = Padding.Empty,
        };
        options.ColumnStyles.Add(new(SizeType.AutoSize));
        options.ColumnStyles.Add(new(SizeType.AutoSize));
        options.ColumnStyles.Add(new(SizeType.Percent, 100));
        filter.Items.AddRange(["Repeated fake listings", "Any fake listing", "All hosts"]);
        order.Items.AddRange([
            "Most fake sessions",
            "Most fake listings",
            "Latest fake",
            "Latest listing",
            "BattleTag",
        ]);
        filter.SelectedIndex = order.SelectedIndex = 0;
        foreach (var box in new[] { filter, order })
        {
            box.Width =
                box.Items.Cast<string>().Max(s => TextRenderer.MeasureText(s, AppTheme.Body).Width)
                + SystemInformation.VerticalScrollBarWidth
                + 36;
            box.ChosenChanged += (_, _) => refresh();
            options.Controls.Add(box);
        }
        count.TextAlign = ContentAlignment.MiddleRight;
        options.Controls.Add(count, 2, 0);
        layout.Controls.Add(options, 0, 0);
        ControlHelp.Set(
            filter,
            "Host history",
            "Show hosts with a current warning, anyone with a fake listing, or all hosts with classified listings. Warnings reflect the maps advertised. They tell you nothing about how someone played."
        );
        ControlHelp.Set(
            order,
            "Sort hosts",
            "Rank hosts by fake sessions or listings, view the newest listings first, or sort by full BattleTag."
        );

        grid.Name = "HostRecords";
        PlayerGridColumns.Configure(
            grid,
            widths,
            saveWidth,
            ("BattleTag", nameof(Row.BattleTag), 156),
            ("Fake", nameof(Row.Fake), 54),
            ("Legit", nameof(Row.Legit), 54),
            ("Fake sessions", nameof(Row.FakeSessions), 109),
            ("Last 5", nameof(Row.Recent), 68),
            ("Latest", nameof(Row.Latest), 86)
        );
        foreach (DataGridViewColumn column in grid.Columns)
        {
            if (column.Name is not (nameof(Row.BattleTag) or nameof(Row.Latest)))
                column.HeaderCell.Style.Alignment = column.DefaultCellStyle.Alignment =
                    DataGridViewContentAlignment.MiddleCenter;
            column.HeaderCell.ToolTipText = column.Name switch
            {
                nameof(Row.Fake) => "Listings for fraudulent maps or known cheats. Rehosts count separately.",
                nameof(Row.Legit) =>
                    "Listings for official or trusted releases, including solo and unknown attendance.",
                nameof(Row.FakeSessions) =>
                    "Sessions with a fake / all qualifying sessions. Rehosts within ten minutes count together.",
                nameof(Row.Recent) => "Fake sessions among the last five. This check starts at five sessions.",
                nameof(Row.Latest) => "First appearance of this host’s newest classified listing, in local time.",
                _ => "The full BattleTag. Host warnings and your private Avoid flag are independent.",
            };
        }
        ControlHelp.Set(
            grid,
            "Hosting history",
            "Only classified Custom Games listings count. One fake listing flags a session. A legit listing counts toward sessions once two players are seen together. After three sessions, a warning appears if more than half had fake listings, either overall or in the last five."
        );
        ControlHelp.SetGridDetail(grid, (index, _) =>
            index < 0
                ? null
                : $"{rows[index].BattleTag}\r\n{rows[index].Hosting.Detail}\r\nFirst listing: {Stamp(rows[index].Profile.FirstListingUtc)}"
                    + $"\r\nLast fake: {Stamp(rows[index].Profile.LastFakeUtc)}\r\nLast legit: {Stamp(rows[index].Profile.LastLegitUtc)}"
        );
        grid.DataSource = rows;
        grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not Row row)
                return;
            if (grid.Columns[e.ColumnIndex].Name == nameof(Row.BattleTag))
                MainForm.PaintPlayerName(e, row.BattleTag, row.Note, false, hostMark: row.Hosting.Warning);
            else if (grid.Columns[e.ColumnIndex].Name == nameof(Row.Latest))
            {
                var latest = row.Profile.LatestListingUtc.ToLocalTime();
                WardRosterPaint.TwoLine(e, latest.ToString("yy-MM-dd"), latest.ToString("HH:mm"));
            }
        };
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.CellStyle == null)
                return;
            if (grid.Columns[e.ColumnIndex].Name == nameof(Row.Fake) && e.Value is int and > 0)
                e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = AppTheme.Warning;
        };
        grid.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                select(rows[e.RowIndex].Profile.Tag);
        };
        grid.KeyUp += (_, e) =>
        {
            if (
                e.KeyCode is Keys.Enter or Keys.Up or Keys.Down or Keys.PageDown or Keys.PageUp or Keys.Home or Keys.End
                && grid.CurrentRow?.DataBoundItem is Row row
            )
                select(row.Profile.Tag);
        };
        var table = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        table.Controls.Add(grid);
        empty.TextAlign = ContentAlignment.MiddleCenter;
        empty.Padding = new(16);
        table.Controls.Add(empty);
        empty.BringToFront();
        layout.Controls.Add(table, 0, 1);
        foreach (var line in new[] { reason, totals, dates })
        {
            layout.RowStyles.Add(new(SizeType.Absolute, AppTheme.Body.Height + line.Margin.Vertical + 3));
            layout.Controls.Add(line);
        }
        ControlHelp.Set(
            totals,
            "Classified listings",
            "Each listing counts once. A legit listing with only the host or an unknown player count stays in the totals but is excluded from sessions."
        );
        ControlHelp.Set(
            dates,
            "Listing times",
            "Local time when the newest listing of each kind first appeared. A dash means there is no listing of that kind."
        );
        Controls.Add(layout);
    }

    internal bool HasSelection => grid.CurrentCell != null;

    internal bool HasHost(BattleTag player) => rendered != null && history.For(player).Total > 0;

    internal void ShowAllHosts() => filter.SelectedIndex = 2;

    internal bool RefreshRows(PlayerOwner owner, string query, BattleTag? editing)
    {
        var next = (history.Revision, notes.Revision, owner, query, filter.ChosenIndex, order.ChosenIndex);
        if (rendered == next)
            return false;
        var all = history.All();
        var matches = all.Where(p =>
            !owner.IsOwner(p.Tag)
            && (
                filter.ChosenIndex switch
                {
                    0 => p.Record.Cheater,
                    1 => p.Record.Fake > 0,
                    _ => true,
                }
            )
            && (query.Length == 0 || PlayerName.MatchesSearch(p.Tag.Display, query))
        );
        var sorted = order.ChosenIndex switch
        {
            1 => matches.OrderByDescending(p => p.Record.Fake),
            2 => matches.OrderByDescending(p => p.LastFakeUtc),
            3 => matches.OrderByDescending(p => p.LatestListingUtc),
            4 => matches.OrderBy(p => p.Tag.Key, StringComparer.Ordinal),
            _ => matches.OrderByDescending(p => p.Record.FakeSessions),
        };
        var visible = sorted
            .ThenByDescending(p => p.LatestListingUtc)
            .ThenBy(p => p.Tag.Key, StringComparer.Ordinal)
            .Select(p => new Row(p, notes.Find(p.Tag)))
            .ToArray();
        grid.SyncRows(rows, visible, row => row.Profile.Tag.Key);
        count.Text = rows.Count == 1 ? "1 host" : $"{rows.Count:N0} hosts";
        if (rows.Count == 0)
            empty.Text =
                query.Length > 0 ? "No hosts match this search and filter."
                : !all.Any(p => !owner.IsOwner(p.Tag))
                    ? "No classified listings yet.\n\nBrowse Custom Games with listing hash reads enabled."
                : filter.ChosenIndex == 0
                    ? "No current host warnings.\n\nChoose Any fake listing or All hosts to see more."
                : "No fake listings recorded.\n\nChoose All hosts to see legit listings.";
        empty.SetVisible(rows.Count == 0);
        rendered = next;
        SyncSelection(editing);
        return true;
    }

    internal void SyncSelection(BattleTag? editing)
    {
        // Filtering out the account being edited must never load a different
        // host into the editor, even when Windows highlights the first row.
        int index = -1;
        if (editing != null)
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].Profile.Tag == editing)
                {
                    index = i;
                    break;
                }
        if (index < 0)
        {
            if (grid.CurrentCell != null)
                grid.CurrentCell = null;
            reason.SetRuns(new TextRun("Select a host for details and private notes.", TextRole.Muted));
            totals.SetRuns(
                new TextRun(
                    $"Rehosts within {HostRecord.SessionMinutes} minutes count together. Any fake makes the session fake.",
                    TextRole.Muted
                )
            );
            dates.SetRuns(
                new TextRun(
                    $"Warnings need {HostRecord.MinimumSessions} sessions and a fake majority overall or in the last {HostRecord.RecentWindow}.",
                    TextRole.Muted
                )
            );
            return;
        }
        if (grid.CurrentCellAddress.Y != index)
            grid.CurrentCell = grid.Rows[index].Cells[0];
        var row = rows[index];
        var profile = row.Profile;
        reason.SetRuns(new TextRun(row.Explanation, profile.Record.Cheater ? TextRole.Alarm : TextRole.Strong));
        totals.SetRuns([
            .. WardText.Fact("Listings", $"{profile.Record.Total} ({(double)row.Fake / profile.Record.Total:P0} fake)"),
            .. WardText.Fact("     Excluded from sessions", profile.Record.Uncredited.ToString()),
            .. WardText.Fact("     First listing", Stamp(profile.FirstListingUtc)),
        ]);
        dates.SetRuns([
            .. WardText.Fact("Last fake", Stamp(profile.LastFakeUtc)),
            .. WardText.Fact("     Last legit", Stamp(profile.LastLegitUtc)),
        ]);
    }
}
