using System.ComponentModel;
using LobbyWatch;
using Wc3.SimpleApi;

internal sealed class RatingHistoryPanel : UserControl
{
    readonly PlayerRatingHistoryStore store;
    readonly Action changed;
    readonly TextBox filter = new()
    {
        Width = 220,
        PlaceholderText = "Filter BattleTag",
        MaxLength = 80,
    };
    internal TextBox Search => filter;
    readonly Button remove = new WardButton() { Text = "Remove from archive", AutoSize = true };
    readonly DataGridView grid = new WardGrid()
    {
        Name = "RatingHistory",
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AutoGenerateColumns = false,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        RowHeadersVisible = false,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = Color.White,
        BorderStyle = BorderStyle.None,
    };
    readonly StatusFacts status = new(("Ratings", WardIcon.Matches), ("Import context", WardIcon.Source));
    readonly TextBox detail = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None,
    };
    readonly BindingList<PlayerRatingHistoryEntry> shown = [];
    bool syncing;

    public RatingHistoryPanel(
        PlayerRatingHistoryStore store,
        Action changed,
        Action<BattleTag> selectPlayer,
        IReadOnlyDictionary<string, int>? columnWidths = null,
        Action<string, int>? saveWidth = null
    )
    {
        this.store = store;
        this.changed = changed;
        Dock = DockStyle.Fill;
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 3,
            ColumnCount = 1,
            Padding = new(6),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Absolute, status.LineHeight));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = Padding.Empty,
        };
        var all = new WardButton { Text = "All players", AutoSize = true };
        var reload = new WardButton { Text = "Reload", AutoSize = true };
        ControlHelp.Set(all, "Show all players", "Clear the BattleTag filter to see every archived rating.");
        ControlHelp.Set(reload, "Reload replay archive", "Read older rating imports again from this computer.");
        ControlHelp.Set(
            remove,
            "Remove from archive",
            "Remove all archived ratings for this replay after confirmation. Match history, the replay file, notes and Avoid flags are kept.",
            () => "Select an archived rating first."
        );
        var search = AppTheme.ClearableSearchField(filter, "ClearArchiveSearch");
        search.Dock = DockStyle.None;
        search.Size = new(LogicalToDeviceUnits(260), filter.PreferredHeight + search.Padding.Vertical);
        actions.Controls.AddRange([search, all, reload, remove]);
        layout.Controls.Add(actions, 0, 0);
        layout.Controls.Add(status, 0, 1);
        var split = new WardSplit(stacked: true, label: "Resize archived ratings and replay details")
        {
            Name = "RatingHistorySplit",
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            FirstMinimum = AppTheme.Body.Height * 7,
            SecondMinimum = AppTheme.Body.Height * 3,
            PreferredFirstSize = room => room - AppTheme.Body.Height * 5,
        };
        split.SetPanes(grid, detail);
        layout.Controls.Add(split, 0, 2);
        Controls.Add(layout);
        PlayerGridColumns.Configure(
            grid,
            columnWidths,
            saveWidth,
            ("BattleTag", nameof(PlayerRatingHistoryEntry.BattleTag), 184),
            ("Starting ELO", nameof(PlayerRatingHistoryEntry.Elo), 114),
            ("Games played", nameof(PlayerRatingHistoryEntry.GamesPlayed), 122),
            ("Map version", nameof(PlayerRatingHistoryEntry.MapVersion), 122),
            ("Replay saved", nameof(PlayerRatingHistoryEntry.ReplaySavedUtc), 172),
            ("Provider", nameof(PlayerRatingHistoryEntry.MapFamily), 158)
        );
        grid.DataSource = shown;
        grid.CellFormatting += (_, e) =>
        {
            if (e.Value is DateTimeOffset saved)
            {
                e.Value = saved.ToLocalTime().ToString("g");
                e.FormattingApplied = true;
            }
        };
        grid.CellPainting += (_, e) =>
        {
            if (
                e.RowIndex >= 0
                && e.ColumnIndex >= 0
                && grid.Columns[e.ColumnIndex].DataPropertyName == nameof(PlayerRatingHistoryEntry.BattleTag)
            )
                MainForm.PaintPlayerName(e, Convert.ToString(e.Value) ?? "", null, false);
        };
        filter.TextChanged += (_, _) => RefreshHistory();
        all.Click += (_, _) => filter.Clear();
        reload.Click += (_, _) => Run(ReloadHistory);
        remove.Click += (_, _) =>
            Run(() =>
            {
                if (grid.CurrentRow?.DataBoundItem is not PlayerRatingHistoryEntry row)
                    return;
                if (
                    MessageBox.Show(
                        this,
                        "Remove this replay's archived ratings for all players? Match history, the replay file, notes and Avoid flags are kept.",
                        "Remove from archive",
                        MessageBoxButtons.OKCancel,
                        MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2
                    ) != DialogResult.OK
                )
                    return;
                store.RemoveReplay(row.ReplaySha256);
                RefreshHistory();
                changed();
            });
        grid.CurrentCellChanged += (_, _) =>
        {
            if (!syncing)
                ShowDetail();
        };
        grid.CellDoubleClick += (_, e) =>
        {
            if (
                e.RowIndex >= 0
                && grid.Rows[e.RowIndex].DataBoundItem is PlayerRatingHistoryEntry row
                && BattleTag.TryParse(row.BattleTag, out var tag)
            )
                selectPlayer(tag!);
        };
        AppTheme.Apply(this);
        RefreshHistory();
    }

    internal void ReloadHistory()
    {
        store.Reload();
        RefreshHistory();
        changed();
    }

    internal void ShowPlayer(BattleTag? tag)
    {
        filter.Text = tag?.Display ?? "";
    }

    internal void RefreshHistory()
    {
        string query = filter.Text.Trim();
        var rows = BattleTag.TryParse(query, out var tag)
            ? store.For(tag!)
            : store.All().Where(r => PlayerName.MatchesSearch(r.BattleTag, query)).ToArray();
        syncing = true;
        try
        {
            grid.SyncRows(shown, rows, row => (row.ReplaySha256, MatchLedger.Key(row.BattleTag)));
        }
        finally
        {
            syncing = false;
        }
        status.ShowFacts(
            rows.Count == 1 ? "1 archived rating" : $"{rows.Count} archived ratings",
            "Newest replay first"
        );
        ShowDetail();
    }

    void ShowDetail()
    {
        remove.Enabled = grid.CurrentRow?.DataBoundItem is PlayerRatingHistoryEntry;
        if (grid.CurrentRow?.DataBoundItem is not PlayerRatingHistoryEntry row)
        {
            if (shown.Count > 0)
                detail.Clear();
            else if (!string.IsNullOrWhiteSpace(filter.Text))
                detail.Text = "No saved starting ratings match this BattleTag. Choose All players to clear the filter.";
            else
                detail.Text = "No archived ratings. Open Matches to import a saved replay.";
            return;
        }
        var issues = store.Issues(row.ReplaySha256);
        detail.Text =
            $"Starting stats imported {row.ImportedUtc.ToLocalTime():g} · Mode {row.Mode} · Season {row.Season}\r\nReplay SHA-256: {row.ReplaySha256}"
            + (
                issues.Count == 0
                    ? ""
                    : "\r\nSkipped: " + string.Join("; ", issues.Select(i => i.BattleTag + ": " + i.Reason))
            );
    }

    void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            detail.Text = e.Message;
        }
    }

    internal int DiagnosticRows => grid.Rows.Count;
}
