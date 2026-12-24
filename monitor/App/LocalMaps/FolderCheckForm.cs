using System.ComponentModel;
using LobbyWatch;
using static LobbyWatch.MapReviewFinding;
using Category = MapReviewForm.Category;
using Entry = MapReviewForm.Entry;

internal sealed class FolderCheckForm : WorkspaceForm
{
    readonly TextBox path = new()
    {
        Name = "FolderCheckPath",
        AccessibleName = "Map folder to check",
        PlaceholderText = "Enter a folder path",
        Multiline = true,
        WordWrap = true,
    };
    readonly WardButton browse = Command("FolderCheckBrowse", "Browse…");
    readonly WardButton reset = Command("FolderCheckReset", "Use download folder");
    readonly WardButton start = Command("FolderCheckStart", "Start check");
    readonly WardButton cancel = Command("FolderCheckCancel", "Cancel");
    readonly WardButton cleanup = Command("FolderResultsAttention", "Guided cleanup");
    readonly WardProgressBar bar = new()
    {
        Name = "FolderCheckProgress",
        Dock = DockStyle.Fill,
        Height = 12,
        Margin = new(0, 4, 0, 10),
    };
    readonly Label message = Line("", AppTheme.Strong);
    readonly Label counts = Line("", AppTheme.Strong);
    readonly Panel results = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    readonly RowStyle resultsRow = new(SizeType.Percent, 0);
    readonly RowStyle spaceBelow = new(SizeType.Percent, 100);
    readonly Control divider = AppTheme.Divider(new(0, 8, 0, 8));
    readonly TableLayoutPanel content = new()
    {
        Dock = DockStyle.Fill,
        ColumnCount = 1,
        RowCount = 2,
        Margin = Padding.Empty,
    };
    readonly WardButton inspect = Command("FolderResultsOpen", "Review selected…");
    readonly WardComboBox category = new() { Name = "FolderResultsView", AccessibleName = "Show findings" };
    readonly TextBox search = new()
    {
        Name = "FolderResultsSearch",
        AccessibleName = "Search results",
        PlaceholderText = "Filter maps, files or findings…",
    };
    readonly WardGrid grid = MapReviewForm.ResultGrid("FolderResultsGrid");
    readonly BindingList<Entry> rows = [];
    readonly Label empty = Line("No matches. Try another search or view.", AppTheme.Body);
    readonly Label scope = Line("Subfolders are skipped. Your monitored folder stays the same.", AppTheme.Small);
    bool changingView,
        descending;
    int sortColumn;

    sealed record Choice(Category View, string Caption)
    {
        public override string ToString() => Caption;
    }

    Category View => (category.ChosenItem as Choice)?.View ?? Category.All;
    readonly Action refresh;
    string defaultPath;
    bool busy;
    bool hasCleanup;
    internal bool Checking { get; private set; }
    MapReviewProgress progress = new();
    MapReviewResult? result;
    MapFolderReview? service;

    internal override Control ActiveSearch => result != null && category.Items.Count > 0 && !Checking ? search : path;

    static WardButton Command(string name, string text) =>
        new()
        {
            Name = name,
            Text = text,
            AutoSize = true,
        };

    static Label Line(string text, Font font)
    {
        var label = AppTheme.Label(text, font);
        label.AutoSize = true;
        label.Dock = DockStyle.Top;
        label.Margin = new(0, 4, 0, 8);
        return label;
    }

    internal FolderCheckForm(string folder, Func<string, Task> check, Action stop, Action refresh)
    {
        this.refresh = refresh;
        Text = "LobbyWatch · Check folder";
        Size = new(800, 700);
        MinimumSize = new(560, 460);
        AppTheme.Window(this);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 10,
            Padding = new(16, 12, 16, 12),
            Margin = Padding.Empty,
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int row = 0; row < 6; row++)
            layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(resultsRow);
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(spaceBelow);
        layout.Controls.Add(CommandRow(Line("Check folder", AppTheme.Brand), reset), 0, 0);
        defaultPath = path.Text = folder;
        var field = AppTheme.SearchField(path, WardIcon.Folder);
        field.MaximumSize = Size.Empty;
        var pathRow = CommandRow(field, browse);
        layout.Controls.Add(pathRow, 0, 1);
        // The standard search frame always requests a single line. Size
        // its containing row from the lines that Windows actually wrapped.
        bool fitPending = false;
        void QueueFit()
        {
            // EDIT updates line breaks after WM_SIZE. Read them once Windows
            // finishes resizing the textbox, including during docking.
            if (fitPending || !IsHandleCreated || IsDisposed)
                return;
            fitPending = true;
            BeginInvoke(() =>
            {
                fitPending = false;
                FitPath();
            });
        }
        void FitPath()
        {
            if (!path.IsHandleCreated || path.Width <= 0)
                return;
            int lines = Math.Clamp(path.GetLineFromCharIndex(path.TextLength) + 1, 1, 4);
            int height = lines * path.Font.Height + field.Padding.Vertical + 2 + field.Margin.Vertical;
            height = Math.Max(height, browse.PreferredSize.Height + browse.Margin.Vertical);
            var row = layout.RowStyles[1];
            if (row.Height != height)
            {
                row.Height = height;
                row.SizeType = SizeType.Absolute;
            }
        }
        scope.ForeColor = AppTheme.Muted;
        layout.Controls.Add(scope, 0, 2);
        message.Name = "FolderCheckStatus";
        counts.Name = "FolderCheckSummary";
        layout.Controls.Add(message, 0, 3);
        layout.Controls.Add(counts, 0, 4);
        layout.Controls.Add(bar, 0, 5);
        layout.Controls.Add(results, 0, 6);
        layout.Controls.Add(divider, 0, 7);
        var footer = CommandRow(
            new Panel { Size = Size.Empty, Margin = Padding.Empty },
            start,
            cancel,
            inspect,
            cleanup
        );
        footer.Name = "FolderCheckFooter";
        layout.Controls.Add(footer, 0, 8);
        BuildResults();
        Controls.Add(layout);
        AppTheme.Apply(this);
        foreach (var button in new[] { reset, start, cancel, inspect, cleanup })
        {
            button.Padding = new(8, 3, 8, 3);
            button.Margin = button == reset ? new(0, 0, 6, 0) : new(6, 0, 0, 0);
        }
        AppTheme.Button(start, primary: true);
        AppTheme.Button(cleanup, primary: true);
        start.Padding = cleanup.Padding = new(8, 3, 8, 3);
        cleanup.Click += (_, _) => ReviewResults(Category.Attention, true);
        ControlHelp.Set(
            cleanup,
            "Guided cleanup",
            "Review the whole folder, including files hidden by filters. You confirm each change."
        );
        ControlHelp.Set(
            start,
            "Check maps",
            "Compare the files in this folder with publisher releases and known cheat definitions. No files change during a check."
        );
        ControlHelp.Set(reset, "Use download folder", "Restore the folder configured in Settings → Maps.");
        reset.Click += (_, _) => path.Text = defaultPath;
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                InitialDirectory = path.Text.Trim(),
                ShowNewFolderButton = false,
                UseDescriptionForTitle = true,
                Description = "Choose the folder to check without changing your download folder",
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                path.Text = dialog.SelectedPath;
        };
        path.TextChanged += (_, _) =>
        {
            ResetResults();
            QueueFit();
        };
        path.VisibleChanged += (_, _) => QueueFit();
        path.SizeChanged += (_, _) => QueueFit();
        path.HandleCreated += (_, _) => QueueFit();
        path.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            start.PerformClick();
        };
        start.Click += async (_, _) =>
        {
            if (busy)
                return;
            string selected = path.Text.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(selected))
            {
                ShowMessage("Enter a full folder path or choose Browse.", AppTheme.Warning);
                return;
            }
            try
            {
                await check(selected);
            }
            catch (Exception error)
            {
                if (!IsDisposed)
                    ShowMessage(error.Message, AppTheme.Warning);
            }
        };
        cancel.Click += (_, _) => stop();
        ResetResults();
    }

    internal void ChangeDefault(string folder)
    {
        bool follow = !Checking && path.Text.Equals(defaultPath, StringComparison.OrdinalIgnoreCase);
        defaultPath = folder;
        if (follow)
            path.Text = folder;
        SetBusy(busy);
    }

    void ResetResults()
    {
        result = null;
        progress = new();
        results.SetVisible(false);
        changingView = true;
        search.Clear();
        category.Items.Clear();
        rows.Clear();
        changingView = false;
        sortColumn = 0;
        descending = false;
        AppTheme.Button(start, primary: true);
        start.Padding = new(8, 3, 8, 3);
        start.Text = "Start check";
        SetBusy(busy);
        ArrangeProgress();
        ShowMessage("Check for altered maps and known cheats without changing any files.", AppTheme.Muted);
    }

    void ShowMessage(string text, Color color)
    {
        message.SetVisible(true);
        counts.SetVisible(false);
        message.ForeColor = color;
        message.Text = text;
    }

    internal void SetBusy(bool value)
    {
        busy = value;
        start.Enabled = !busy && !string.IsNullOrWhiteSpace(path.Text);
        inspect.Enabled = !busy && rows.Count > 0;
        cleanup.Enabled = !busy;
        reset.Enabled = !busy;
        reset.SetVisible(!Checking && !path.Text.Equals(defaultPath, StringComparison.OrdinalIgnoreCase));
        browse.Enabled = results.Enabled = !busy;
        path.ReadOnly = busy;
    }

    void ArrangeProgress()
    {
        bool hasResults = !Checking && category.Items.Count > 0;
        // Only the results list needs to grow. Keep Start and Cancel next
        // to the path or progress, even in a maximized workspace.
        resultsRow.Height = hasResults ? 100 : 0;
        spaceBelow.Height = hasResults ? 0 : 100;
        divider.SetVisible(hasResults);
        bar.SetVisible(Checking);
        cancel.SetVisible(Checking);
        start.SetVisible(!Checking);
        scope.SetVisible(!Checking && result == null);
        reset.SetVisible(!Checking && !path.Text.Equals(defaultPath, StringComparison.OrdinalIgnoreCase));
        results.SetVisible(hasResults);
        inspect.SetVisible(hasResults);
        cleanup.SetVisible(hasResults && hasCleanup);
    }

    internal void BeginCheck()
    {
        Checking = true;
        cancel.Enabled = true;
        results.SetVisible(false);
        bar.Style = ProgressBarStyle.Marquee;
        ShowMessage("Looking for maps…", AppTheme.Info);
        ArrangeProgress();
    }

    internal void Report(int done, int total)
    {
        if (!Checking)
            return;
        bar.Style = ProgressBarStyle.Continuous;
        bar.Maximum = Math.Max(1, total);
        bar.Value = done;
    }

    internal void ShowTime(int seconds, bool cancelling)
    {
        if (!Checking)
            return;
        cancel.Enabled = !cancelling;
        string stage =
            cancelling ? "Cancelling…"
            : bar.Style == ProgressBarStyle.Marquee ? "Looking for maps…"
            : $"Checking maps   {bar.Value:N0} of {bar.Maximum:N0}";
        ShowMessage($"{stage}   ·   {seconds:N0}s elapsed", AppTheme.Info);
    }

    internal void EndCheck(MapReviewResult? completed, MapFolderReview checker)
    {
        Checking = false;
        ArrangeProgress();
        if (completed == null)
        {
            ShowMessage(
                result == null ? "Check cancelled." : "Check cancelled. Showing the previous results.",
                AppTheme.Muted
            );
            return;
        }
        service = checker;
        if (result?.Root != completed.Root)
            progress = new();
        result = checker.RefreshOffers(completed);
        start.Text = "Re-check";
        ShowResults(result, checker);
    }

    internal void RefreshOffers()
    {
        if (Checking || result == null || service == null || !Enabled)
            return;
        var updated = service.RefreshOffers(result);
        if (ReferenceEquals(updated, result))
            return;
        result = updated;
        ShowResults(result, service);
    }

    void BuildResults()
    {
        content.ColumnStyles.Add(new(SizeType.Percent, 100));
        content.RowStyles.Add(new(SizeType.AutoSize));
        content.RowStyles.Add(new(SizeType.Percent, 100));
        results.Controls.Add(content);
        category.Width = Math.Max(category.LogicalToDeviceUnits(164), AppTheme.Body.Height * 10);
        category.Margin = new(0, 3, 0, 3);
        var query = AppTheme.ClearableSearchField(search, "FolderResultsClear");
        query.Margin = new(0, 3, 8, 3);
        var toolbar = CommandRow(query, category);
        toolbar.Margin = new(0, 4, 0, 6);
        content.Controls.Add(toolbar, 0, 0);
        var table = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        table.Controls.Add(grid);
        table.Controls.Add(empty);
        content.Controls.Add(table, 0, 1);

        MapReviewForm.ConfigureResults(grid, rows);
        grid.ShowSortHeaders();
        grid.DataSource = rows;
        WardScrollTrack.Attach(grid);
        grid.ColumnHeaderMouseClick += (_, e) =>
        {
            if (e.ColumnIndex < 0 || e.Button != MouseButtons.Left || busy)
                return;
            descending = sortColumn == e.ColumnIndex && !descending;
            sortColumn = e.ColumnIndex;
            BindResults();
        };
        category.ChosenChanged += (_, _) =>
        {
            if (changingView)
                return;
            sortColumn = 0;
            descending = false;
            BindResults();
        };
        search.TextChanged += (_, _) => BindResults();
        inspect.Click += (_, _) => ReviewResults(View, false);
        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                inspect.PerformClick();
        };
        grid.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            inspect.PerformClick();
        };
        ControlHelp.SetGridDetail(grid, (i, _) =>
            (uint)i < rows.Count ? rows[i].Item?.Map.Path ?? rows[i].Offer?.Url : null
        );
        results.Resize += (_, _) => FitResults();
        results.VisibleChanged += (_, _) => FitResults();
    }

    void FitResults()
    {
        if (!results.Visible)
            return;
        grid.Columns[1].Visible = results.ClientSize.Width >= grid.LogicalToDeviceUnits(680);
    }

    void BindResults()
    {
        if (changingView || result == null)
            return;
        bool releases = MapReviewForm.IsReleaseList(View);
        grid.Columns[0].HeaderText =
            releases ? "Availability"
            : View == Category.Older ? "Version"
            : "Finding";
        grid.Columns[1].HeaderText = releases ? "Official release" : "In-game map name";
        foreach (DataGridViewColumn column in grid.Columns)
            column.HeaderCell.SortGlyphDirection =
                column.Index != sortColumn ? SortOrder.None
                : descending ? SortOrder.Descending
                : SortOrder.Ascending;
        var next = MapReviewForm.ResultRows(result, progress, View, sortColumn, descending, search.Text.Trim());
        grid.SyncRows(rows, next, MapReviewForm.EntryKey);
        grid.SetVisible(rows.Count > 0);
        empty.SetVisible(rows.Count == 0);
        inspect.Enabled = rows.Count > 0;
        FitResults();
    }

    void ShowResults(MapReviewResult completed, MapFolderReview checker)
    {
        progress.Refresh(completed, checker);
        var files = completed.Files;
        int flagged = files.Count(f => f.Flagged);
        int errors = files.Count(f => f.Finding == Unreadable);
        int names = files.Count(f => f.Finding is Rename or NameTaken);
        int missing = progress.Missing.Count;
        int updates = completed.Offers.Count(o => o.ForInstalledMap);
        hasCleanup = flagged + names + missing > 0;
        AppTheme.Button(inspect, primary: !hasCleanup && files.Count > 0);
        AppTheme.Button(start, primary: files.Count == 0);
        inspect.Padding = start.Padding = new(8, 3, 8, 3);
        var summary = new List<string> { $"{files.Count - errors:N0} checked", $"{flagged:N0} flagged" };
        if (errors > 0)
            summary.Add($"{errors:N0} unreadable");
        if (missing > 0)
            summary.Add($"{missing:N0} missing");
        if (updates > 0)
            summary.Add(updates == 1 ? "1 update" : $"{updates:N0} updates");
        message.SetVisible(false);
        counts.Text = files.Count == 0 ? "No Warcraft III maps found in this folder." : string.Join("   ·   ", summary);
        counts.ForeColor = flagged + errors > 0 ? AppTheme.Warning : AppTheme.Ink;
        counts.SetVisible(true);

        var choices = new List<Choice>();
        foreach (
            var kind in new[]
            {
                Category.All,
                Category.Flagged,
                Category.Errors,
                Category.Copies,
                Category.Names,
                Category.Older,
                Category.Missing,
                Category.Downloads,
                Category.Catalog,
            }
        )
        {
            int count = kind switch
            {
                Category.Downloads => updates,
                Category.Missing => missing,
                Category.Catalog => completed.Offers.Count,
                _ => files.Count(f => MapReviewForm.Includes(f, kind)),
            };
            if (count == 0)
                continue;
            string caption = kind == Category.All ? "All files" : MapReviewForm.Caption(kind);
            choices.Add(new(kind, $"{caption}  ({count:N0})"));
        }
        if (!category.Items.Cast<Choice>().SequenceEqual(choices))
        {
            var previous = View;
            changingView = true;
            category.Items.Clear();
            category.Items.AddRange(choices.ToArray());
            if (choices.Count != 0)
                category.SelectedIndex = Math.Max(0, choices.FindIndex(c => c.View == previous));
            changingView = false;
        }
        ArrangeProgress();
        BindResults();
    }

    void ReviewResults(Category category, bool guide)
    {
        if (result == null || service == null || busy)
            return;
        using var review = new MapReviewForm(result, service, simple: true, session: progress);
        review.OpenCategory(category, guide, grid.CurrentRow?.DataBoundItem as Entry);
        review.ShowDialog(this);
        if (IsDisposed)
            return;
        if (review.NeedsRecheck)
        {
            ResetResults();
            ShowMessage("Check the folder again to see the latest files.", AppTheme.Warning);
        }
        else
        {
            result = service.RefreshOffers(review.CurrentResult);
            ShowResults(result, service);
        }
        refresh();
    }
}
