using System.ComponentModel;
using System.Diagnostics;
using LobbyWatch;
using static LobbyWatch.MapReviewFinding;

internal sealed partial class MapReviewForm : Form
{
    internal sealed record Entry(
        string Result,
        string Title,
        string Name,
        int Priority,
        WardIcon Icon,
        Color Ink,
        MapReviewItem? Item = null,
        MapReleaseOffer? Offer = null
    );

    readonly BindingList<Entry> rows = [];
    readonly WardSplit split;
    readonly WardGrid grid = ResultGrid("ReviewGrid");

    internal static WardGrid ResultGrid(string name) =>
        new()
        {
            Name = name,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            ReadOnly = true,
            RowHeadersVisible = false,
            MultiSelect = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AutoGenerateColumns = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        };

    readonly WardButton more = new()
    {
        Name = "ReviewMore",
        AutoSize = true,
        Margin = new(0, 2, 0, 2),
    };
    readonly ContextMenuStrip otherViews = new() { AccessibleName = "More views", ShowItemToolTips = false };
    readonly Label headingLabel = AppTheme.Label("", AppTheme.Brand);
    readonly TextBox catalogFilter = new()
    {
        Name = "ReviewCatalogFilter",
        PlaceholderText = "Search catalog…",
        AccessibleName = "Filter catalog by map, version, filename or publisher",
    };
    readonly Control catalogSearch;
    static readonly Color WarningInk = Color.FromArgb(255, 178, 163);
    bool startupUpdates;
    readonly WardEvidence details = new()
    {
        Name = "ReviewDetails",
        Dock = DockStyle.Top,
        AlignFieldLabels = true,
        Compact = true,
    };
    readonly WardScrollPanel scroll = new()
    {
        Dock = DockStyle.Fill,
        AutoScroll = true,
        AutoScrollMargin = Size.Empty,
        BackColor = AppTheme.Canvas,
        Margin = new(0, 10, 0, 10),
    };
    readonly WardButton reveal = new()
    {
        Name = "ReviewReveal",
        Text = "Show selected file",
        AutoSize = true,
        Anchor = AnchorStyles.Right,
    };
    readonly WardButton publisher = new()
    {
        Name = "ReviewPublisher",
        AutoSize = true,
        Anchor = AnchorStyles.Right,
    };
    readonly WardButton previous = new()
    {
        Name = "ReviewPrevious",
        Text = "Previous",
        AutoSize = true,
        Anchor = AnchorStyles.Right,
    };
    readonly WardButton next = new()
    {
        Name = "ReviewNext",
        Text = "Next",
        AutoSize = true,
        Anchor = AnchorStyles.Right,
    };
    readonly Label position = AppTheme.Label("", AppTheme.Strong, AppTheme.Muted);
    readonly WardButton action = new()
    {
        Name = "ReviewAction",
        AutoSize = true,
        Anchor = AnchorStyles.Right,
    };
    readonly WardButton quarantine = new()
    {
        Name = "ReviewQuarantine",
        Text = "Quarantine…",
        AutoSize = true,
    };
    readonly WardButton moveAll = new()
    {
        Name = "MoveAllOlder",
        AutoSize = true,
        Anchor = AnchorStyles.Right,
    };
    readonly WardButton close = new()
    {
        Text = "Close",
        AutoSize = true,
        Anchor = AnchorStyles.Right,
    };
    readonly FlowLayoutPanel filters = new()
    {
        Dock = DockStyle.Fill,
        AutoSize = true,
        Margin = new(0, 2, 0, 6),
    };
    readonly Dictionary<Category, WardButton> counts = [];
    readonly WardButton recheck = new()
    {
        Name = "ReviewRecheck",
        Text = "Re-check folder",
        AutoSize = true,
    };
    readonly WardButton technical = new() { Name = "ReviewTechnical", AutoSize = true };
    readonly WardButton returnToFiles = new() { Name = "ReviewReturn", AutoSize = true };
    bool expanded;
    readonly Label status = AppTheme.Label("", color: AppTheme.Muted);
    readonly MapFolderReview service;
    readonly Action<string> recycle;
    readonly bool recursive;
    readonly bool advancedMode;
    readonly bool simple;
    internal MapReviewResult CurrentResult => review;
    internal bool NeedsRecheck { get; private set; }

    internal enum Category
    {
        Attention,
        All,
        Downloads,
        Older,
        Flagged,
        Copies,
        Names,
        Errors,
        Missing,
        Catalog,
    }

    int sortColumn,
        layoutRowCount;
    bool descending;
    readonly IReadOnlyDictionary<string, string>? scanFailures;
    MapReviewResult review;
    bool busy,
        binding;
    readonly CancellationTokenSource closing = new();

    internal MapReviewForm(
        MapReviewResult result,
        MapFolderReview service,
        bool recursive = false,
        IReadOnlyDictionary<string, string>? scanFailures = null,
        bool advancedMode = false,
        bool simple = false,
        Action<string>? recycle = null,
        bool startupUpdates = false,
        MapReviewProgress? session = null
    )
    {
        this.advancedMode = advancedMode;
        this.simple = simple;
        progress = session ?? new();
        this.scanFailures = scanFailures;
        review = result;
        this.service = service;
        this.recycle = recycle ?? (path => MapRecycleBin.Move(path, Handle));
        this.recursive = recursive;
        expanded = !simple;
        this.startupUpdates = startupUpdates;
        View =
            startupUpdates ? Category.Downloads
            : simple ? Category.All
            : Category.Attention;
        headingLabel.Text = startupUpdates ? "Map updates" : "Folder check";
        Text = "LobbyWatch · " + headingLabel.Text;
        AppTheme.Window(this);
        ClientSize = simple ? new(924, 674) : new(930, 652);
        MinimumSize = SizeFromClientSize(new(760, 610));
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new(16, 10, 16, 12),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++)
            layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        var heading = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 6,
            Margin = Padding.Empty,
        };
        heading.ColumnStyles.Add(new(SizeType.AutoSize));
        heading.ColumnStyles.Add(new(SizeType.AutoSize));
        heading.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++)
            heading.ColumnStyles.Add(new(SizeType.AutoSize));
        headingLabel.AutoSize = true;
        headingLabel.Anchor = AnchorStyles.Left;
        heading.Controls.Add(headingLabel, 0, 0);
        position.AutoSize = true;
        position.TextAlign = ContentAlignment.MiddleCenter;
        position.Margin = new(6, 0, 6, 0);
        catalogSearch = AppTheme.ClearableSearchField(catalogFilter, "ReviewClearCatalog");
        catalogSearch.Margin = new(12, 1, 8, 1);
        catalogFilter.TextChanged += (_, _) =>
        {
            if (View == Category.Catalog && !busy)
                Bind();
        };
        ControlHelp.Set(
            catalogFilter,
            "Filter catalog",
            "Search by map, filename, version, publisher or website. Folder results and updates are unaffected."
        );
        heading.Controls.Add(SelectionTools(), 1, 0);
        var context = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new(10, 0, 4, 0),
            Height = AppTheme.Body.Height + 22,
        };
        context.Controls.Add(ReviewBar());
        context.Controls.Add(catalogSearch);
        heading.Controls.Add(context, 2, 0);
        heading.Controls.Add(previous, 3, 0);
        heading.Controls.Add(position, 4, 0);
        heading.Controls.Add(next, 5, 0);
        previous.Click += (_, _) => Step(-1);
        next.Click += (_, _) => Step(1);
        ControlHelp.Set(previous, "Previous result", "Select the previous row in this list. Files stay unchanged.");
        ControlHelp.Set(next, "Next result", "Select the next row in this list. You can leave a file as it is.");
        recheck.Click += async (_, _) => await Act(recheckOnly: true);
        ControlHelp.Set(
            recheck,
            "Re-check folder",
            recursive
                ? "Verify the files in this folder and its subfolders, including new downloads."
                : "Verify the files in this folder again, including new downloads. Subfolders are excluded."
        );
        layout.Controls.Add(heading, 0, 0);
        foreach (
            var category in new[]
            {
                Category.All,
                Category.Flagged,
                Category.Copies,
                Category.Names,
                Category.Older,
                Category.Downloads,
            }
        )
        {
            var button = new WardButton
            {
                Name = "Review" + category,
                AutoSize = true,
                Margin = new(0, 2, 4, 2),
            };
            button.Click += (_, _) => Choose(category);
            filters.Controls.Add(button);
            counts.Add(category, button);
        }
        foreach (var category in new[] { Category.Attention, Category.Errors, Category.Missing, Category.Catalog })
        {
            var option = new ToolStripMenuItem { Name = "Review" + category, Tag = category };
            option.Click += (_, _) => Choose(category);
            otherViews.Items.Add(option);
        }
        if (simple)
        {
            otherViews.Items.Add(new ToolStripSeparator());
            var saved = new ToolStripMenuItem("Check a saved download…");
            saved.Click += async (_, _) => await CheckDownload();
            otherViews.Items.Add(saved);
        }
        if (advancedMode)
        {
            var preview = new ToolStripMenuItem("Folder summary") { Name = "ReviewSummary" };
            preview.Click += (_, _) =>
            {
                if (!busy)
                {
                    EndGuide();
                    ShowEntry();
                }
            };
            otherViews.Items.Add(preview);
        }
        more.ContextMenuStrip = otherViews;
        more.Click += (_, _) => otherViews.Show(more, new Point(0, more.Height));
        filters.Controls.Add(more);
        // Give each wrapping strip the actual window width. A nested auto-size
        // table can reserve a separate row for every button even after they fit.
        layout.Controls.Add(filters, 0, 1);
        layout.Controls.Add(CleanupSteps(), 0, 2);
        ConfigureResults(grid, rows);
        AddSelectionColumn();
        grid.ShowSortHeaders();
        grid.ColumnHeaderMouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.ColumnIndex < 0 || busy || e.ColumnIndex == pick.Index)
                return;
            descending = sortColumn == e.ColumnIndex && !descending;
            sortColumn = e.ColumnIndex;
            Bind(sorting: true);
        };
        grid.DataSource = rows;
        grid.CurrentCellChanged += (_, _) =>
        {
            if (!binding)
            {
                finished = false;
                ShowEntry();
            }
        };
        grid.CellClick += (_, e) =>
        {
            if (finished && e.RowIndex >= 0)
            {
                finished = false;
                ShowEntry();
            }
        };
        grid.DataBindingComplete += (_, _) =>
        {
            if (!binding)
                ShowEntry();
        };
        scroll.Controls.Add(details);
        var inspector = new Panel { Margin = Padding.Empty };
        var footer = new TableLayoutPanel { ColumnCount = 2, Margin = Padding.Empty };
        split = new WardSplit(stacked: true)
        {
            Name = "ReviewSplit",
            Dock = DockStyle.Fill,
            Margin = new(0, 0, 0, 5),
            FirstMinimum = grid.ColumnHeadersHeight + grid.RowTemplate.Height,
            SecondMinimum = 11 * AppTheme.Body.Height,
            PreferredFirstSize = room =>
            {
                room -= footer.PreferredSize.Height;
                int header = grid.ColumnHeadersHeight,
                    row = grid.RowTemplate.Height;
                int budget = simple && !expanded ? room - 9 * AppTheme.Body.Height : room / 2 + row / 2;
                if (simple && expanded && View is not (Category.Catalog or Category.Downloads))
                    budget = Math.Min(budget, room - 15 * AppTheme.Body.Height);
                int count = Math.Min(layoutRowCount, (budget - header) / row);
                return header + Math.Max(1, count) * row;
            },
        };
        split.SetPanes(grid, inspector);
        WardScrollTrack.Attach(grid);
        scroll.Dock = DockStyle.None;
        inspector.Controls.Add(scroll);
        WardScrollTrack.Attach(scroll);
        layout.Controls.Add(split, 0, 3);
        footer.RowStyles.Add(new(SizeType.Absolute, AppTheme.Body.Height + 5));
        footer.RowStyles.Add(new(SizeType.AutoSize));
        footer.RowStyles.Add(new(SizeType.AutoSize));
        footer.RowStyles.Add(new(SizeType.AutoSize));
        footer.ColumnStyles.Add(new(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new(SizeType.AutoSize));
        status.AutoSize = false;
        status.AutoEllipsis = true;
        status.Dock = DockStyle.Fill;
        status.Margin = new(3, 4, 0, 3);
        footer.Controls.Add(status, 0, 0);
        footer.SetColumnSpan(status, 2);
        var inspectActions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = Padding.Empty,
            Anchor = AnchorStyles.Left,
        };
        inspectActions.Controls.AddRange([technical, reveal, publisher, returnToFiles]);
        footer.Controls.Add(inspectActions, 0, 1);
        // Destructive and file-modifying actions stay in the selected-file strip,
        // separated by a divider from workflow navigation (Skip, Finish review, Close).
        var actions = new TableLayoutPanel
        {
            AutoSize = true,
            Margin = Padding.Empty,
            Anchor = AnchorStyles.Right,
            ColumnCount = 4,
        };
        foreach (var button in new[] { download, quarantine, action, moveAll })
        {
            actions.ColumnStyles.Add(new(SizeType.AutoSize));
            actions.Controls.Add(button, actions.ColumnStyles.Count - 1, 0);
        }
        footer.Controls.Add(actions, 1, 1);
        var footerDivider = AppTheme.Divider(new(0, 6, 0, 4));
        footer.Controls.Add(footerDivider, 0, 2);
        footer.SetColumnSpan(footerDivider, 2);
        var navigation = ReviewFooter();
        footer.Controls.Add(navigation, 0, 3);
        footer.SetColumnSpan(navigation, 2);
        inspector.Controls.Add(footer);
        // Pin the action bars to the bottom so switching rows never moves controls vertically.
        void FitInspector()
        {
            if (inspector.Width == 0 || inspector.Height == 0 || inspector.IsDisposed)
                return;
            int controls = footer.GetPreferredSize(new Size(inspector.Width, 0)).Height;
            int height = Math.Max(0, inspector.Height - controls);
            scroll.SetBounds(0, 0, inspector.Width, height);
            footer.SetBounds(0, height, inspector.Width, controls);
        }
        inspector.SizeChanged += (_, _) => FitInspector();
        details.SizeChanged += (_, _) => FitInspector();
        foreach (Control command in actions.Controls.Cast<Control>().Concat(inspectActions.Controls.Cast<Control>()))
            command.VisibleChanged += (_, _) => FitInspector();
        Shown += (_, _) => FitInspector();
        Controls.Add(layout);
        AppTheme.Apply(this);
        foreach (
            var button in actions
                .Controls.OfType<WardButton>()
                .Concat(inspectActions.Controls.OfType<WardButton>())
                .Concat(navigation.Controls.OfType<WardButton>())
        )
        {
            button.Padding = new(8, 3, 8, 3);
            button.Margin = new(4, 2, 0, 2);
        }
        technical.Margin = new(0, 2, 0, 2);
        recheck.Margin = new(0, 2, 0, 2);
        foreach (var button in filters.Controls.OfType<WardButton>().Concat(steps.Controls.OfType<WardButton>()))
        {
            button.Font = AppTheme.ChipFont;
            button.Padding = new(6, 3, 6, 3);
            button.BackColor = AppTheme.Canvas;
            button.FlatAppearance.BorderSize = 0;
        }
        foreach (var button in new[] { technical, reveal, publisher, recheck, previous, next })
        {
            button.BackColor = AppTheme.Canvas;
            button.FlatAppearance.BorderSize = 0;
            button.ForeColor = AppTheme.Info;
        }
        guide.Margin = new(14, 3, 0, 3);
        status.Name = "ReviewStatus";
        SetCategories();
        ControlHelp.Set(
            technical,
            "File details",
            "Show or hide technical information, including the selected file’s path and hashes."
        );
        ControlHelp.Set(
            publisher,
            "Official or kept copy",
            "Show the other file in Explorer, or review the publisher’s link before opening a browser."
        );
        technical.Click += (_, _) =>
        {
            expanded = !expanded;
            split.PerformLayout();
            ShowEntry();
        };
        returnToFiles.Click += (_, _) => Choose(flaggedCount > 0 ? Category.Flagged : Category.All);
        reveal.Click += (_, _) =>
        {
            if (!busy && Selected?.Item is { } item)
                details.RevealFile(item.Map.Path);
        };
        ControlHelp.Set(reveal, "Show selected file", "Select the highlighted file in File Explorer.");
        publisher.Click += (_, _) =>
        {
            if (busy || Selected?.Item is not { } item)
                return;
            if (item.Replacement is { LocalPath.Length: > 0 } local)
                details.RevealFile(local.LocalPath);
            else if (item.Replacement is { Url.Length: > 0 } option)
                OpenPublisher(option.Url, option.Direct, option.Release, collision: SameFilename(item));
            else if (item.Keep != null)
                details.RevealFile(item.Keep.Path);
        };
        action.Click += async (_, _) => await Act();
        quarantine.Click += async (_, _) => await Act(setAside: true);
        moveAll.Click += async (_, _) => await Act(all: true);
        close.Click += (_, _) =>
        {
            if (busy)
                closing.Cancel();
            else
                Close();
        };
        CancelButton = close;
        FormClosing += (_, e) =>
        {
            if (busy)
            {
                closing.Cancel();
                e.Cancel = true;
            }
        };
        ControlHelp.Set(
            more,
            "More views",
            "Check errors lists unreadable files. Missing maps shows current releases for flagged files. Browse catalog shows other available releases."
        );
        ControlHelp.Set(
            counts[Category.Names],
            "Renames",
            "Review verified copies whose official filename can be restored or is already taken."
        );
        ControlHelp.Set(
            counts[Category.Older],
            "Older releases",
            "See verified maps with at least three newer stable version numbers."
        );
        ControlHelp.Set(
            counts[Category.Downloads],
            "Updates",
            "See updates for installed maps. Choose More views to browse other catalog releases."
        );
        ControlHelp.Set(
            grid,
            "Folder results",
            "Select a row for details. In Guided cleanup, check rows or press Space to include them. Ctrl+A selects all available actions in this step. Click a heading to sort."
        );
        ControlHelp.Set(
            action,
            "Selected action",
            "Review the checked files together, or the highlighted row if nothing is checked. Get maps adds verified direct downloads and opens manual pages in your browser."
        );
        ControlHelp.Set(
            quarantine,
            "Move to Quarantine",
            "Keep this file in a separate Quarantine folder with .disabled added to its name. Review the destination first."
        );
        ControlHelp.Set(
            moveAll,
            "Move older releases",
            "Move the listed releases into the older folder. Keeps subfolders and never replaces existing files."
        );
        ControlHelp.Set(close, "Close review", "Leave the review. Completed changes are kept.");
        ControlHelp.SetGridDetail(grid, (i, _) =>
            (uint)i < rows.Count ? rows[i].Item?.Map.Path ?? rows[i].Offer?.Url : null
        );
        Bind();
    }

    // The workspace and the review dialog use the same findings, order and badges.
    internal static void ConfigureResults(WardGrid grid, IList<Entry> rows)
    {
        AppTheme.Grid(grid);
        grid.ColumnHeadersHeight = Math.Max(
            grid.LogicalToDeviceUnits(34),
            AppTheme.Strong.Height + grid.ColumnHeadersDefaultCellStyle.Padding.Vertical
        );
        grid.RowTemplate.Height = Math.Max(
            grid.LogicalToDeviceUnits(35),
            WardChip.Height(grid.DeviceDpi) + grid.LogicalToDeviceUnits(8)
        );
        foreach (
            var (property, caption, weight) in new[]
            {
                ("Result", "Finding", 26),
                ("Title", "In-game map name", 32),
                ("Name", "Filename", 42),
            }
        )
            grid.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    DataPropertyName = property,
                    HeaderText = caption,
                    FillWeight = weight,
                    MinimumWidth = 165,
                    SortMode = DataGridViewColumnSortMode.Programmatic,
                }
            );
        grid.Columns[0].MinimumWidth = Math.Max(
            grid.Columns[0].MinimumWidth,
            WardChip.Width(MapFlagText.Label(MapFlags.OlderUnsupported), WardIcon.Clock, grid.DeviceDpi, compact: true)
                + grid.LogicalToDeviceUnits(16)
        );
        grid.CellPainting += (_, e) =>
        {
            if (e.ColumnIndex != 0 || e.RowIndex < 0 || e.RowIndex >= rows.Count)
                return;
            var entry = rows[e.RowIndex];
            e.PaintBackground(e.ClipBounds, true);
            var bounds = Rectangle.Inflate(e.CellBounds, -grid.LogicalToDeviceUnits(8), 0);
            WardChip.Draw(e.Graphics!, bounds, entry.Result, entry.Icon, entry.Ink, grid.DeviceDpi, compact: true);
            e.Handled = true;
        };
    }

    string? Failure(MapReviewItem item) =>
        item.Map.File is { } file ? scanFailures?.GetValueOrDefault(file.Sha256) : null;

    Category View { get; set; }
    bool ShowingOlder => View == Category.Older;
    int flaggedCount;

    int Count(Category category) =>
        category switch
        {
            Category.Downloads => review.Offers.Count(o => o.ForInstalledMap),
            Category.Missing => progress.Missing.Count,
            Category.Catalog => review.Offers.Count,
            _ => review.Files.Count(f => Included(f, category)),
        };

    bool Included(MapReviewItem item, Category category) => Includes(item, category, Failure(item));

    internal static bool Includes(MapReviewItem item, Category category, string? failure = null) =>
        category switch
        {
            Category.Attention => item.Finding is not (Official or Other)
                || item.PendingVersion != null
                || failure != null,
            Category.All => true,
            Category.Older => item.Older != null,
            Category.Flagged => item.Flagged,
            Category.Copies => item.Finding == Duplicate,
            Category.Names => item.Finding is Rename or NameTaken,
            Category.Errors => item.Finding == Unreadable || failure != null,
            _ => false,
        };

    void Choose(Category category)
    {
        if (busy || (View == category && !guiding && !finished))
            return;
        guiding = finished = false;
        View = category;
        if (View != Category.Catalog)
            catalogFilter.Clear();
        sortColumn = 0;
        descending = false;
        Bind();
    }

    internal static string Caption(Category category) =>
        category switch
        {
            Category.All => "All",
            Category.Attention => "Needs attention",
            Category.Errors => "Check errors",
            Category.Missing => "Missing maps",
            Category.Catalog => "Browse catalog",
            Category.Copies => "Duplicates",
            Category.Names => "Renames",
            Category.Downloads => "Updates",
            _ => category.ToString(),
        };

    void SetCategories()
    {
        marked.Clear();
        progress.Refresh(review, service);
        nameCount = Count(Category.Names);
        unreadable = review.Files.Count(f => f.Finding == Unreadable);
        unknown = review.Files.Count(f => !f.Flagged && f.Reputation?.Kind == MapReputationKind.KnownLocalFile);
        pendingHashes = review.Files.Count(f => f.PendingVersion != null);
        verified = review.Files.Count(f => f.Reputation?.VerifiedPublisher == true);
        foreach (var (category, button) in counts)
        {
            int count = Count(category);
            button.Text = $"{Caption(category)} {count:N0}";
            button.AccessibleName = button.Text;
            if (category != Category.Flagged)
                continue;
            flaggedCount = count;
            button.Symbol = count > 0 ? WardIcon.Warning : null;
            button.FlatAppearance.BorderSize = count > 0 ? 1 : 0;
            button.Padding = new(10, 3, 10, 3);
            button.FlatAppearance.BorderColor = count > 0 ? WarningInk : AppTheme.Border;
            button.ForeColor = count > 0 ? WarningInk : AppTheme.Ink;
            button.AccessibleName = count switch
            {
                0 => "No flagged files",
                1 => "Warning, 1 flagged file",
                _ => $"Warning, {count:N0} flagged files",
            };
        }
        foreach (var option in otherViews.Items.OfType<ToolStripMenuItem>())
        {
            if (option.Tag is not Category category)
                continue;
            option.Text = $"{Caption(category)} {Count(category):N0}";
        }
        AppTheme.Button(returnToFiles, primary: flaggedCount > 0);
    }

    void ShowActiveCategory()
    {
        foreach (var (category, button) in counts)
        {
            button.Selected = View == category && !finished;
            button.SetVisible(category == Category.All || View == category || Count(category) > 0);
        }
        string? active = null;
        foreach (var option in otherViews.Items.OfType<ToolStripMenuItem>())
        {
            if (option.Tag is not Category category)
                continue;
            option.Checked = View == category && !finished;
            if (option.Checked)
                active = option.Text;
        }
        more.Selected = active != null;
        more.Text = (active ?? "More views") + "  ▾";
        more.AccessibleName = active == null ? "More views" : $"{active}, more views";
    }

    static Entry FileEntry(MapReviewItem item, string root, bool showingOlder, string? failure)
    {
        var (label, priority, icon, ink) = item.Finding switch
        {
            _ when showingOlder => (item.Older!.Version, 0, WardIcon.Shield, AppTheme.Info),
            KnownCheat => ("Known cheat", 0, WardIcon.Warning, AppTheme.Danger),
            _ when item.Mismatch?.Result == OfficialNameResult.UnrecognizedFile => (
                "Unlisted file",
                1,
                WardIcon.Warning,
                AppTheme.Warning
            ),
            _ when item.Mismatch != null => (
                MapFlagText.Fraudulent + (item.Finding == Duplicate ? " · copy" : ""),
                1,
                WardIcon.Warning,
                AppTheme.FakeMap
            ),
            Unreadable => ("Could not check", 2, WardIcon.Warning, AppTheme.Warning),
            _ when item.PendingVersion != null && item.Finding == Other => (
                "Hash pending",
                3,
                WardIcon.Clock,
                AppTheme.Warning
            ),
            Review => (item.Reputation!.Label, 3, WardIcon.Review, AppTheme.Warning),
            Duplicate => ("Duplicate", 4, WardIcon.File, AppTheme.Warning),
            Rename => ("Official · rename", 5, WardIcon.Shield, AppTheme.Good),
            NameTaken => ("Name taken", 5, WardIcon.Review, AppTheme.Warning),
            Official when item.VersionStatus?.Flag == MapFlags.OlderRelease => (
                CompactMapStatus.OlderVerified,
                6,
                WardIcon.Shield,
                WardChip.ReleaseColor(AppTheme.Good, MapFlags.OlderRelease)
            ),
            Official => ("Official release", 6, WardIcon.Shield, AppTheme.Good),
            Other when item.Reputation?.TrustedFromHive == true => (
                MapReputationLookup.HiveLabel,
                6,
                WardIcon.Check,
                AppTheme.Info
            ),
            Other when item.VersionStatus is { } status => (
                MapFlagText.Label(status.Flag),
                7,
                WardFlagIcons.For(status.Flag),
                AppTheme.Info
            ),
            _ => (item.Reputation!.Label, 7, WardIcon.Question, AppTheme.Muted),
        };
        return new(
            label,
            item.Map.Title.Length > 0 ? item.Map.Title : "Name unavailable",
            Path.GetRelativePath(root, item.Map.Path),
            priority,
            icon,
            ink,
            item
        );
    }

    static string Publisher(MapReleaseOffer offer)
    {
        string host = new Uri(offer.Url).Host;
        string name = offer.Release.Publisher;
        return name.Length == 0 ? host : $"{name}   ·   {host}";
    }

    internal static bool IsReleaseList(Category category) =>
        category is Category.Downloads or Category.Catalog or Category.Missing;

    internal static Entry[] ResultRows(
        MapReviewResult review,
        MapReviewProgress progress,
        Category category,
        int sortColumn,
        bool descending,
        string query,
        Func<MapReviewItem, string?>? failure = null
    )
    {
        bool downloads = IsReleaseList(category);
        bool showingOlder = category == Category.Older;
        bool ShowOffer(MapReleaseOffer offer) => category == Category.Catalog || offer.ForInstalledMap;
        var offers = category == Category.Missing ? progress.Missing : review.Offers.Where(ShowOffer);
        var entries = downloads
            ? offers
                .Select(offer => new Entry(
                    category == Category.Missing ? "Missing copy"
                        : offer.Update ? "Update available"
                        : offer.ForInstalledMap ? "Newer release"
                        : offer.Current ? "Latest release"
                        : "Listed release",
                    offer.Family + " " + offer.Release.Version,
                    offer.Release.Name,
                    offer.ForInstalledMap ? 0
                        : offer.Current ? 1
                        : 2,
                    WardIcon.Source,
                    AppTheme.Info,
                    Offer: offer
                ))
                .ToArray()
            : review
                .Files.Where(item => Includes(item, category, failure?.Invoke(item)))
                .Select(item => FileEntry(item, review.Root, showingOlder, failure?.Invoke(item)))
                .ToArray();
        if (query.Length > 0)
        {
            bool Match(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
            entries = entries
                .Where(e =>
                    Match(e.Title)
                    || Match(e.Name)
                    || Match(e.Result)
                    || e.Offer is { } release && (Match(release.Family) || Match(Publisher(release)))
                )
                .ToArray();
        }
        var text = StringComparer.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering
        );
        IOrderedEnumerable<Entry> sorted = sortColumn switch
        {
            0 when !showingOlder => descending
                ? entries.OrderByDescending(e => e.Priority)
                : entries.OrderBy(e => e.Priority),
            0 => descending ? entries.OrderByDescending(e => e.Result, text) : entries.OrderBy(e => e.Result, text),
            1 => descending ? entries.OrderByDescending(e => e.Title, text) : entries.OrderBy(e => e.Title, text),
            _ => descending ? entries.OrderByDescending(e => e.Name, text) : entries.OrderBy(e => e.Name, text),
        };
        return sorted.ThenBy(e => e.Name, text).ToArray();
    }

    void Bind(bool sorting = false, int startAt = 0, bool advance = false)
    {
        if (advance && guiding)
        {
            var before = View;
            AdvanceStep();
            if (View != before)
            {
                sorting = false;
                startAt = 0;
            }
        }
        bool downloads = IsReleaseList(View);
        ShowActiveCategory();
        grid.Columns[0].HeaderText =
            downloads ? "Availability"
            : ShowingOlder ? "Version"
            : "Finding";
        grid.Columns[1].HeaderText = downloads ? "Official release" : "In-game map name";
        var ordered = ResultRows(
            review,
            progress,
            View,
            sortColumn,
            descending,
            View == Category.Catalog ? catalogFilter.Text.Trim() : "",
            Failure
        );
        binding = true;
        try
        {
            if (!sorting && marked.Count > 0)
            {
                marked.Clear();
                grid.InvalidateColumn(pick.Index);
            }
            eligibleCount = guiding ? ordered.Count(CanMark) : 0;
            foreach (DataGridViewColumn column in grid.Columns)
                column.HeaderCell.SortGlyphDirection =
                    column.Index != sortColumn ? SortOrder.None
                    : descending ? SortOrder.Descending
                    : SortOrder.Ascending;
            // The scrollbar can trigger layout during ResetBindings. Resizing the grid
            // mid-reset leaves newly exposed rows unpainted until the next resize.
            grid.SyncRows(rows, ordered, EntryKey);
            if (layoutRowCount != rows.Count || !sorting)
            {
                layoutRowCount = rows.Count;
                grid.Parent?.PerformLayout();
            }
            if (rows.Count > 0 && grid.Rows.Count > 0)
            {
                if (advance && guiding)
                    SelectPending(sorting && grid.CurrentCellAddress.Y >= 0 ? grid.CurrentCellAddress.Y : startAt);
                else if (!sorting || grid.CurrentRow == null)
                    grid.CurrentCell = grid.Rows[Math.Clamp(startAt, 0, grid.RowCount - 1)].Cells[0];
                if (grid.CurrentCellAddress.Y >= 0 && (!sorting && !advance || !grid.CurrentRow!.Displayed))
                    grid.FirstDisplayedScrollingRowIndex = grid.CurrentCellAddress.Y;
            }
        }
        finally
        {
            binding = false;
        }
        ShowEntry();
    }

    Entry? Selected => grid.CurrentRow?.DataBoundItem as Entry;

    void Step(int change)
    {
        int index = grid.CurrentCellAddress.Y + change;
        if (!busy && (uint)index < rows.Count)
            grid.CurrentCell = grid.Rows[index].Cells[0];
    }

    void UpdateSteps()
    {
        UpdateReviewBar();
        int index = grid.CurrentCellAddress.Y;
        bool catalog = View == Category.Catalog;
        bool step = !finished && !catalog && rows.Count > 1;
        previous.Text = guiding || simple ? "←" : "Previous";
        next.Text = guiding || simple ? "→" : "Next";
        previous.AccessibleName = "Previous result";
        next.AccessibleName = "Next result";
        previous.SetVisible(step);
        next.SetVisible(step);
        position.SetVisible(catalog || step);
        previous.Enabled = !busy && index > 0;
        next.Enabled = !busy && index >= 0 && index + 1 < rows.Count;
        position.Text =
            catalog ? (rows.Count == 1 ? "1 result" : $"{rows.Count:N0} results")
            : index < 0 ? "No results"
            : guiding ? $"{index + 1}/{rows.Count}"
            : $"{index + 1:N0} of {rows.Count:N0}";
    }

    void ShowEntry()
    {
        split.ShowSecondOnly(finished);
        if (finished)
            ShowActiveCategory();
        UpdateSteps();
        var row = finished ? null : Selected;
        var item = row?.Item;
        bool batch = marked.Count > 0;
        string caption = item?.Finding switch
        {
            _ when ShowingOlder && item?.Older != null => "Move to older…",
            _ when item is { CanQuarantine: true, Finding: Review } => "Recycle fake…",
            KnownCheat when item?.Replacement != null || guiding => "Recycle cheat…",
            KnownCheat => "Move cheat to Recycle Bin…",
            Duplicate when item?.CanQuarantine == true => "Recycle copy…",
            _ when item?.CanRecycle == true => "Move to Recycle Bin…",
            Rename => "Rename…",
            _ => row?.Offer is { } offer
                ? offer.Direct
                    ? "Download in browser…"
                    : "Open publisher page"
                : "",
        };
        if (batch)
            caption = View switch
            {
                Category.Flagged => $"Recycle ({marked.Count:N0})…",
                Category.Names => $"Rename ({marked.Count:N0})…",
                _ => $"Get maps ({marked.Count:N0})…",
            };
        bool showPaths = !simple || expanded;
        reveal.SetVisible(showPaths && !batch && item != null && !ShowingOlder);
        quarantine.Text = batch ? $"Quarantine ({marked.Count:N0})…" : "Quarantine…";
        quarantine.SetVisible(batch ? View == Category.Flagged : item?.CanQuarantine == true && !ShowingOlder);
        var option = item?.Replacement;
        publisher.Text =
            option is { LocalPath.Length: > 0 } ? "Show official copy"
            : option is { Direct: true } ? "Official download…"
            : option is { Url.Length: > 0 } ? "Publisher releases…"
            : "Show kept copy";
        publisher.AccessibleName = publisher.Text;
        publisher.ForeColor = option is { LocalPath.Length: > 0 } ? AppTheme.Good : AppTheme.Ink;
        bool deferDownload = guiding && option is { Release: not null, LocalPath.Length: 0 };
        publisher.SetVisible(
            !batch
                && !ShowingOlder
                && !deferDownload
                && (showPaths || option is { LocalPath.Length: 0, Url.Length: > 0 })
                && (option is { LocalPath.Length: > 0 } or { Url.Length: > 0 } || item?.Keep != null)
        );
        technical.Text =
            expanded ? "Less detail"
            : simple ? "Details and paths"
            : "More detail";
        AppTheme.Button(guide, primary: !guiding && !finished);
        guide.Padding = new(8, 3, 8, 3);
        AppTheme.Button(close, primary: finished);
        close.Padding = new(8, 3, 8, 3);
        bool destructive = item?.CanRecycle == true || batch && View == Category.Flagged;
        AppTheme.Button(action, danger: destructive);
        action.Padding = new(8, 3, 8, 3);
        technical.SetVisible((!batch && item?.Map.File != null) || row?.Offer != null);
        action.Text = caption;
        action.SetVisible(caption.Length > 0);
        moveAll.Text = "Choose files…";
        moveAll.SetVisible(!finished && advancedMode && ShowingOlder && rows.Count > 1);
        returnToFiles.Text =
            flaggedCount > 0
                ? $"View {flaggedCount:N0} flagged {(flaggedCount == 1 ? "file" : "files")}"
                : "View all files";
        returnToFiles.SetVisible(row == null && review.Files.Count > 0 && !finished);
        bool remaining = !finished && row == null && flaggedCount > 0;
        status.Font = remaining ? AppTheme.Strong : AppTheme.Body;
        status.ForeColor = remaining ? WarningInk : AppTheme.Muted;
        status.Text = ReviewHint(row, caption.Length > 0);
        scroll.AutoScrollPosition = Point.Empty;
        details.SetDocument(finished ? Summary() : Describe(row));
        ControlHelp.SetDetail(details, details.PlainText());
    }

    string ReviewHint(Entry? row, bool hasAction)
    {
        if (finished)
            return "Choose a view above to keep reviewing files, or select Done.";
        if (marked.Count > 0)
            return $"{marked.Count:N0} selected. {BatchHint()}";
        if (row == null)
            return flaggedCount > 0 ? "Flagged files still need your attention." : "";
        if (guiding && Skipped(row))
            return "Skipped in this pass. You can still act on this suggestion.";

        if (View == Category.Missing)
            return guiding
                ? "Check maps to get them together, or open one link and choose Check download… after saving."
                : "Save the official file in Downloads, then choose Check download… to verify and add it.";
        if (row.Offer != null)
            return "LobbyWatch won’t install anything automatically. Check the download before adding it to your maps.";

        var item = row.Item;
        if (guiding)
        {
            if (item?.CanQuarantine == true)
                return "Quarantine keeps a disabled copy. Recycle moves it to the Recycle Bin. Skip leaves it here.";
            if (item?.Finding == NameTaken)
                return "The official name is in use. Resolve the conflict and re-check, or skip this file.";
            if (item?.Finding == Rename)
                return "Restore the publisher’s filename or skip to keep the current name.";
        }

        if (item is { Replacement.LocalPath.Length: > 0 })
            return simple && !expanded
                ? "Choose Details and paths to compare both files before recycling."
                : "Compare both paths before recycling.";
        if (item is { Replacement.Release: not null, Replacement.Url.Length: > 0 })
            return "Check the publisher’s copy before removing this file.";
        return hasAction ? "You’ll confirm before any file changes." : "No file change suggested.";
    }

    IEnumerable<EvidenceBlock> Describe(Entry? row)
    {
        if (row == null)
        {
            yield return new EvidenceText(
                View switch
                {
                    Category.All => "No Warcraft III maps found in this folder.",
                    Category.Older => "No files to move. Only verified maps with three newer stable releases qualify.",
                    Category.Attention => "No files need attention. Choose All to see every result.",
                    Category.Downloads =>
                        "No confirmed updates for maps in this folder. Use More views to browse the catalog.",
                    Category.Missing =>
                        "No missing official copies identified from flagged files. Choose More views → Browse catalog for other releases.",
                    Category.Catalog when catalogFilter.Text.Trim().Length > 0 =>
                        "No catalog releases match your search. Clear the filter to see all releases.",
                    Category.Catalog => "No other catalog downloads available for this folder.",
                    Category.Flagged => "No flagged files in this folder. Choose All to see every result.",
                    Category.Errors => "No check errors in this folder. Choose Flagged to review map warnings.",
                    _ => "No files in this category. Choose All to see every result.",
                }
            );
            yield return new EvidenceField("Folder", review.Root, true);
            yield break;
        }
        if (batchErrors.TryGetValue(EntryKey(row), out string? reason))
            yield return new EvidenceField("Last batch", reason, Tone: AppTheme.Warning.ToArgb());
        if (row.Offer is { } offer)
        {
            yield return new EvidenceTitle(offer.Release.Name);
            if (View == Category.Missing)
            {
                bool occupied = review.Files.Any(f =>
                    f.Map.Path.Equals(Path.Combine(review.Root, offer.Release.Name), StringComparison.OrdinalIgnoreCase)
                );
                yield return new EvidenceField(
                    "Why listed",
                    "A flagged file belongs to this series. No checked file matches the suggested official release.",
                    Note: occupied
                            ? "The filename is in use. Move the conflicting file before adding the official copy."
                        : marked.Count > 0
                            ? "Get maps uses the checked releases. Check downloads matches saved files by SHA-256."
                        : "Choose Check download… to verify the saved file against this exact release."
                );
            }
            if (offer.ForInstalledMap)
                yield return new EvidenceField("Installed", offer.Installed);
            yield return new EvidenceField(
                "Official release",
                offer.Release.Version + (offer.Release.Prerelease ? " (pre-release)" : ""),
                Note: offer.Current
                    ? "The publisher listed this version at the last check."
                    : "This is a recorded release. A newer version may exist."
            );
            yield return new EvidenceField("Source", Publisher(offer));
            if (!expanded)
                yield break;
            yield return new EvidenceField(offer.Direct ? "Direct file" : "Release page", offer.Url, true);
            yield return new EvidenceField("Publisher SHA-256", offer.Release.Sha256, true);
            yield return new EvidenceField(recursive ? "With subfolders" : "This folder only", review.Root, true);
            yield break;
        }
        var item = row.Item!;
        yield return new EvidenceTitle(
            MapFileNames.Leaf(item.Map.Path),
            simple && !expanded ? ""
                : item.Map.Title.Length > 0
                    ? $"In-game name   ·   {item.Map.Title}" + (expanded ? $"   ({item.Map.Metadata!.Source})" : "")
                : "In-game name unavailable."
        );
        if (item.PendingVersion is { } versionClaim)
        {
            yield return new EvidenceField(
                "Name suggests",
                $"Direct Strike {versionClaim}",
                Note: "No verified release hash for this version. The name alone can’t confirm its origin. Check the publisher’s page."
            );
        }
        if (item.Finding == KnownCheat)
            yield return new EvidenceBadge(
                "Known cheat",
                AppTheme.Danger.ToArgb(),
                WardIcon.Warning,
                item.Reputation!.Detail
            );
        var mismatch = item.Mismatch == null ? null : WarningBadge(item.Mismatch);
        if (mismatch != null || item is { Finding: KnownCheat, Replacement.Release: not null })
        {
            if (mismatch != null && (item.Finding != KnownCheat || expanded))
                yield return mismatch;
            if (item.Replacement is { LocalPath.Length: > 0 } copy)
                yield return new EvidenceField(
                    "Official copy",
                    expanded ? copy.LocalPath : Path.GetRelativePath(review.Root, copy.LocalPath),
                    Mono: expanded,
                    Tone: AppTheme.Good.ToArgb(),
                    Note: expanded ? "" : "Already in this folder."
                );
            else if (item.Replacement?.Release is { } version)
                yield return new EvidenceField(
                    "Suggested release",
                    $"{version.Name} · Newest stable release on file.",
                    Note: guiding ? "You can get the verified release in step 3."
                        : SameFilename(item) ? CollisionHint
                        : "Use Re-check folder after saving the download."
                );
            else if (VersionConflict(item) is { } conflict)
                yield return new EvidenceField(
                    "Versions",
                    conflict,
                    Note: "Check the publisher’s releases before choosing a version."
                );
            else
                yield return new EvidenceText(
                    "No single official download could be identified. Check the publisher’s releases."
                );
        }
        else if (item.Finding != KnownCheat && !ShowingOlder)
            yield return new EvidenceBadge(row.Result, row.Ink.ToArgb(), row.Icon);
        if (item.VersionStatus is { } status && !ShowingOlder && item.PendingVersion == null)
            yield return new EvidenceField("Release", status.Detail);
        if (ShowingOlder && item.Older is { } older)
        {
            yield return new EvidenceField("Official release", older.Family + " " + older.Version);
            yield return new EvidenceField(
                "Newest stable",
                older.NewestThree,
                Note: "Betas don’t count. Hotfixes count once per version number."
            );
            yield return new EvidenceField("From", item.Map.Path, true);
            yield return new EvidenceField("Move to", older.Destination, true);
        }
        else if (item.Finding == Duplicate)
        {
            string keep = item.Keep!.Path;
            yield return new EvidenceField("Comparison", CompareNames(keep, item.Map.Path));
            foreach (var field in FilePair(keep, item.Map.Path))
                yield return field;
        }
        else
        {
            if (item.Finding is Rename or NameTaken)
                yield return new EvidenceField(
                    "Official name",
                    Path.GetFileName(item.Destination),
                    Note: item.Finding == NameTaken
                        ? "Another file already has this name. Nothing will be overwritten."
                        : "The file matches the publisher’s SHA-256."
                );
            else if (item.Mismatch == null && item.Finding != KnownCheat && item.PendingVersion == null)
                yield return new EvidenceText(item.Reputation?.Detail ?? item.Map.Error);
            if (expanded || item.Map.File == null)
                yield return new EvidenceField(item.Mismatch != null ? "Selected file" : "Path", item.Map.Path, true);
        }
        if (!expanded && item.PendingVersion == null)
            yield break;
        if (advancedMode && item.Finding != Duplicate && LocalMapsForm.HeaderField(item.Map.Metadata) is { } header)
            yield return header;
        foreach (var hash in LocalMapsForm.Digests(item.Map.File))
            yield return new EvidenceField(hash.Label, hash.Value, true);
    }

    const string CollisionHint = "Same filename. Move this copy first or save the download in another folder.";

    static bool SameFilename(MapReviewItem item) =>
        item.Replacement?.Release is { } release
        && MapFileNames.Leaf(item.Map.Path).Equals(release.Name, StringComparison.OrdinalIgnoreCase);

    static string? VersionConflict(MapReviewItem item)
    {
        if (item.Mismatch is not { By: "file name and map name" } warning)
            return null;
        var names = warning
            .Files.Where(f => !f.Superseded)
            .GroupBy(f => f.Name.Equals(MapFileNames.Released(item.Map.Path), StringComparison.OrdinalIgnoreCase));
        string[] Versions(bool filename) =>
            names
                .Where(g => g.Key == filename)
                .SelectMany(g => g)
                .Select(f => f.Version.TrimStart('v', 'V'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        return Versions(true) is [var file] && Versions(false) is [var title] && file != title
            ? $"The filename says {file}. The in-game name says {title}."
            : null;
    }

    static IEnumerable<EvidenceField> FilePair(string keep, string recycle)
    {
        string folder = Path.GetDirectoryName(keep)!;
        bool shared = folder.Equals(Path.GetDirectoryName(recycle), StringComparison.Ordinal);
        string a = shared ? MapFileNames.Leaf(keep) : keep;
        string b = shared ? MapFileNames.Leaf(recycle) : recycle;
        yield return new EvidenceField("Keep", a, Runs: Difference(a, b, TextRole.Good));
        yield return new EvidenceField("Recycle", b, Runs: Difference(b, a, TextRole.Alarm));
        if (shared)
            yield return new EvidenceField("Folder", folder, true);
    }

    // Split at text element boundaries so an accented letter or emoji stays intact.
    static TextRun[] Difference(string value, string other, TextRole emphasis)
    {
        var offsets = System.Globalization.StringInfo.ParseCombiningCharacters(value);
        int prefix = value.AsSpan().CommonPrefixLength(other.AsSpan());
        int start = prefix == value.Length ? prefix : offsets.LastOrDefault(i => i <= prefix);
        int end = value.Length;
        foreach (int i in offsets.Reverse())
        {
            if (
                i < start
                || other.Length - (value.Length - i) < start
                || !other.AsSpan().EndsWith(value.AsSpan(i), StringComparison.Ordinal)
            )
                break;
            end = i;
        }
        return
        [
            new(value[..start], TextRole.Strong),
            new(value[start..end], emphasis),
            new(value[end..], TextRole.Strong),
        ];
    }

    static string CompareNames(string keep, string recycle)
    {
        const string same = "Both files have the same SHA-256.";
        string a = MapFileNames.Leaf(keep),
            b = MapFileNames.Leaf(recycle);
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase))
            return same + " The names match in different folders.";
        if (a.Length != b.Length)
            return same;
        int i = a.AsSpan().CommonPrefixLength(b.AsSpan());
        if (
            i == a.Length
            || !a.AsSpan(i + 1).SequenceEqual(b.AsSpan(i + 1))
            || char.IsSurrogate(a[i])
            || char.IsSurrogate(b[i])
        )
            return same;
        static string Describe(char c) =>
            c switch
            {
                '.' => "a period",
                '_' => "an underscore",
                '-' => "a hyphen",
                ' ' => "a space",
                _ => $"“{c}”",
            };
        int position = System.Globalization.StringInfo.ParseCombiningCharacters(a[..i]).Length + 1;
        return $"Same SHA-256. At character {position}, Keep has {Describe(a[i])} and Recycle has {Describe(b[i])}.";
    }

    static EvidenceBadge WarningBadge(OfficialNameCheck warning) =>
        warning.Result == OfficialNameResult.UnrecognizedFile
            ? new(
                "Unlisted file",
                AppTheme.Warning.ToArgb(),
                WardIcon.Warning,
                warning.Conclusion + " The release list may be incomplete."
            )
            : new(MapFlagText.Fraudulent, AppTheme.FakeMap.ToArgb(), WardIcon.Warning, WarningText(warning));

    static string WarningText(OfficialNameCheck warning) =>
        warning.Result == OfficialNameResult.DifferentHash
            ? "The contents differ from the publisher’s release. This alone doesn’t prove cheating."
            : warning.Conclusion;

    internal bool ConfirmArchive(List<MapReviewItem> targets) =>
        Confirm(
            "Which older files should move?",
            "Move selected",
            [
                new EvidenceField("Move to", Path.Combine(review.Root, "older"), true),
                new EvidenceText(
                    "Only checked files will move. Subfolders stay intact and existing files won’t be replaced."
                ),
            ],
            archive: targets
        )
        && targets.Count > 0;

    Control ArchivePicker(Form dialog, List<MapReviewItem> archive, WardButton confirm)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
        };
        panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.Percent, 100));
        var tools = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        var all = new WardButton
        {
            Name = "ArchiveAll",
            Text = "Select all",
            AutoSize = true,
        };
        var clear = new WardButton
        {
            Name = "ArchiveClear",
            Text = "Clear all",
            AutoSize = true,
        };
        var total = AppTheme.Label("", AppTheme.Strong, AppTheme.Info);
        total.Name = "ArchiveCount";
        total.AutoSize = true;
        total.Anchor = AnchorStyles.Left;
        total.Margin = new(12, 0, 0, 0);
        tools.Controls.AddRange([all, clear]);
        var choices = new CheckedListBox
        {
            Name = "ArchiveFiles",
            AccessibleName = "Files to move to older",
            CheckOnClick = true,
            HorizontalScrollbar = true,
            IntegralHeight = false,
            Dock = DockStyle.Fill,
            BackColor = AppTheme.Surface,
            ForeColor = AppTheme.Ink,
            BorderStyle = BorderStyle.FixedSingle,
            Font = AppTheme.Body,
        };
        // Keep a single index order for display, selection and the confirmed operations.
        var numeric = StringComparer.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering
        );
        var ordered = archive
            .OrderBy(f => f.Older!.Family, numeric)
            .ThenBy(f => f.Older!.Version, numeric)
            .ThenBy(f => f.Map.Path, numeric)
            .ToArray();
        foreach (var file in ordered)
            choices.Items.Add(
                $"{file.Older!.Family} {file.Older.Version}   ·   {Path.GetRelativePath(review.Root, file.Map.Path)}",
                true
            );

        int selected = ordered.Length;
        void ShowCount()
        {
            total.Text = $"{selected:N0} of {ordered.Length:N0} selected";
            confirm.Text = $"Move selected ({selected:N0})";
            confirm.Enabled = selected > 0;
        }
        ShowCount();
        bool updating = false;
        choices.ItemCheck += (_, e) =>
        {
            if (e.NewValue == e.CurrentValue)
                return;
            selected += e.NewValue == CheckState.Checked ? 1 : -1;
            if (!updating)
                ShowCount();
        };
        void SelectFiles(Func<MapReviewItem, bool> include)
        {
            updating = true;
            choices.BeginUpdate();
            try
            {
                int first = -1;
                for (int i = 0; i < ordered.Length; i++)
                {
                    bool check = include(ordered[i]);
                    if (check && first < 0)
                        first = i;
                    if (choices.GetItemChecked(i) != check)
                        choices.SetItemChecked(i, check);
                }
                if (first >= 0)
                    choices.TopIndex = first;
            }
            finally
            {
                choices.EndUpdate();
                updating = false;
                ShowCount();
            }
        }
        all.Click += (_, _) => SelectFiles(_ => true);
        clear.Click += (_, _) => SelectFiles(_ => false);
        var families = ordered.Select(f => f.Older!.Family).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (families.Length > 1)
        {
            var series = new WardComboBox
            {
                Name = "ArchiveSeries",
                AccessibleName = "Select only one map series",
                Width = 205,
                Anchor = AnchorStyles.Left,
            };
            series.Items.Add("Select one series…");
            series.Items.AddRange(families);
            series.SelectedIndex = 0;
            series.ChosenChanged += (_, _) =>
            {
                if (series.ChosenIndex <= 0)
                    return;
                string family = families[series.ChosenIndex - 1];
                SelectFiles(f => f.Older!.Family.Equals(family, StringComparison.OrdinalIgnoreCase));
                series.SelectedIndex = 0;
            };
            tools.Controls.Add(series);
        }
        tools.Controls.Add(total);
        panel.Controls.Add(tools, 0, 0);
        panel.Controls.Add(choices, 0, 1);
        dialog.FormClosing += (_, _) =>
        {
            if (dialog.DialogResult != DialogResult.OK)
                return;
            archive.Clear();
            foreach (int index in choices.CheckedIndices)
                archive.Add(ordered[index]);
        };
        return panel;
    }

    bool Confirm(
        string title,
        string verb,
        IEnumerable<EvidenceBlock> facts,
        bool afterMove = false,
        List<MapReviewItem>? archive = null,
        IReadOnlyList<IEnumerable<EvidenceBlock>>? changes = null
    )
    {
        using var dialog = new Form
        {
            Name = "ReviewConfirmation",
            Text = afterMove ? "LobbyWatch · " + title : "LobbyWatch · Confirm",
            StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false,
            MinimizeBox = false,
            MaximizeBox = false,
        };
        AppTheme.Window(dialog);
        dialog.ClientSize = new(
            700,
            archive == null ? 320
                : archive.Count > 5 ? 500
                : 380
        );
        dialog.MinimumSize = dialog.Size;
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new(18, 14, 18, 12),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        var question = AppTheme.Label(title, AppTheme.Brand);
        question.AutoSize = true;
        question.Margin = new(0, 0, 0, 10);
        layout.Controls.Add(question, 0, 0);
        var scroll = new WardScrollPanel
        {
            AutoScroll = true,
            Dock = DockStyle.Fill,
            BackColor = AppTheme.Surface,
        };
        var body = new WardEvidence
        {
            Name = "ReviewFacts",
            Dock = DockStyle.Top,
            Compact = true,
            AlignFieldLabels = true,
        };
        scroll.Controls.Add(body);
        layout.Controls.Add(WardScrollTrack.Wrap(scroll), 0, 1);
        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            Margin = new(0, 10, 0, 0),
        };
        var cancel = new WardButton
        {
            Name = "ReviewCancel",
            Text = afterMove ? "Skip download" : "Cancel",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
        };
        var confirm = new WardButton
        {
            Name = "ReviewConfirm",
            Text = verb,
            AutoSize = true,
            DialogResult = DialogResult.OK,
        };
        // Bound the height and number of copy controls in a Select all preview.
        // Paging only changes the visible facts, never the scope of the confirmation.
        const int pageSize = 10;
        int first = 0;
        void ShowPage()
        {
            scroll.AutoScrollPosition = Point.Empty;
            body.SetDocument(
                changes == null ? facts : facts.Concat(changes.Skip(first).Take(pageSize).SelectMany(blocks => blocks))
            );
            body.AccessibleName = body.PlainText();
        }
        if (changes is { Count: > pageSize })
        {
            var back = new WardButton
            {
                Name = "PreviewBack",
                Text = "←",
                AccessibleName = "Previous page",
                AutoSize = true,
                Enabled = false,
            };
            var forward = new WardButton
            {
                Name = "PreviewNext",
                Text = "→",
                AccessibleName = "Next page",
                AutoSize = true,
            };
            var page = AppTheme.Label("", AppTheme.Strong);
            page.Anchor = AnchorStyles.Left;
            page.AutoSize = true;
            void Navigate(int start)
            {
                first = start;
                back.Enabled = first > 0;
                forward.Enabled = first + pageSize < changes.Count;
                page.Text =
                    first + 1 == changes.Count
                        ? $"{changes.Count:N0} of {changes.Count:N0}"
                        : $"{first + 1:N0}–{Math.Min(first + pageSize, changes.Count):N0} of {changes.Count:N0}";
                ShowPage();
            }
            back.Click += (_, _) => Navigate(first - pageSize);
            forward.Click += (_, _) => Navigate(first + pageSize);
            actions.Controls.AddRange([back, page, forward]);
            dialog.Load += (_, _) => Navigate(0);
        }
        actions.Controls.AddRange([cancel, confirm]);
        if (archive != null)
        {
            layout.RowStyles[1].SizeType = SizeType.Absolute;
            layout.RowStyles[1].Height = 130;
            layout.RowStyles[2].SizeType = SizeType.Percent;
            layout.RowStyles[2].Height = 100;
            layout.Controls.Add(ArchivePicker(dialog, archive, confirm), 0, 2);
        }
        layout.Controls.Add(actions, 0, 3);
        dialog.Controls.Add(layout);
        AppTheme.Apply(dialog);
        bool destructiveConfirm =
            verb.StartsWith("Recycle", StringComparison.OrdinalIgnoreCase)
            || verb.Contains("Recycle Bin", StringComparison.OrdinalIgnoreCase);
        AppTheme.Button(confirm, primary: !destructiveConfirm, danger: destructiveConfirm);
        ShowPage();
        dialog.Load += (_, _) =>
        {
            int growth = body.Height - scroll.ClientSize.Height + dialog.LogicalToDeviceUnits(10);
            int limit = Math.Min(
                dialog.LogicalToDeviceUnits(520),
                Screen.FromControl(this).WorkingArea.Height - dialog.LogicalToDeviceUnits(60)
            );
            if (growth > 0 && limit > dialog.Height)
                dialog.Height = Math.Min(dialog.Height + growth, limit);
        };
        dialog.AccessibleName = title;
        dialog.CancelButton = dialog.AcceptButton = cancel;
        dialog.ActiveControl = cancel;
        return dialog.ShowDialog(this) == DialogResult.OK;
    }

    void OpenPublisher(
        string url,
        bool direct,
        OfficialRelease? release,
        bool collision = false,
        MapReviewItem? moved = null
    )
    {
        if (
            !Uri.TryCreate(url, UriKind.Absolute, out var address)
            || address.Scheme != Uri.UriSchemeHttps
            || address.UserInfo.Length != 0
        )
            return;
        var facts = new List<EvidenceBlock>();
        if (moved != null)
        {
            string result = moved.Finding == Review ? "Moved fake copy to Recycle Bin" : "Moved file to Recycle Bin";
            facts.Add(
                new EvidenceBadge(result, AppTheme.Good.ToArgb(), WardIcon.Check, MapFileNames.Leaf(moved.Map.Path))
            );
        }
        if (release != null)
        {
            facts.Add(new EvidenceTitle($"Official {release.Version}   ·   {address.Host}"));
            facts.Add(new EvidenceField(direct ? "Download" : "Release file", release.Name));
        }
        else
            facts.Add(new EvidenceField("Website", address.Host));
        facts.Add(new EvidenceField("Link", url, true));
        if (release != null)
            facts.Add(new EvidenceField("SHA-256", release.Sha256, true));
        if (collision)
            facts.Add(new EvidenceText(CollisionHint));
        facts.Add(new EvidenceField("Map folder", review.Root, true));
        bool hive = HiveMapBrowser.Supports(address);
        facts.Add(
            new EvidenceText(
                hive
                    ? "Hive opens in LobbyWatch. Download a map there to check it before adding it to this folder. If Hive doesn’t load, use Open in browser."
                    : "Your browser will open. Save the map in Downloads, then choose Check download… here. "
                        + "If you saved it in this folder, use Re-check folder."
            )
        );
        string question =
            !direct ? "Open the publisher’s page?"
            : moved != null ? "Download the official copy?"
            : "Open the official download?";
        if (!Confirm(question, hive ? "Open Hive" : "Open in browser", facts, afterMove: moved != null))
            return;
        try
        {
            if (hive)
            {
                using var browser = new HiveMapBrowser(address, service, review, release?.Sha256);
                browser.ShowDialog(this);
                if (browser.InstalledHash is { } hash)
                {
                    progress.FileImported();
                    downloadTarget = hash;
                    // A replacement can be offered in the middle of another action. Let it finish first.
                    BeginInvoke(
                        new Action(async () =>
                        {
                            if (!IsDisposed && !closing.IsCancellationRequested)
                                await Act(recheckOnly: true);
                        })
                    );
                    return;
                }
                downloadTarget = release?.Sha256;
                status.Text = browser.CatalogChanged
                    ? "Saved the Hive download in My catalog. Nothing was copied."
                    : "For a file saved in your browser, choose Check download…";
                return;
            }
            Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
            downloadTarget = release?.Sha256;
            status.Text = "After saving, choose Check download… or Re-check folder.";
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(
                this,
                error.Message,
                "Could not open the browser",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning
            );
        }
    }

    bool ConfirmChange(MapReviewItem item, bool older, string? quarantineTo)
    {
        var title = new EvidenceTitle(MapFileNames.Leaf(item.Map.Path), item.Map.Title);
        var path = new EvidenceField("File", item.Map.Path, true);
        if (older)
            return Confirm(
                "Move this older release?",
                "Move to older",
                [title, path, new EvidenceField("Move to", item.Older!.Destination, true)]
            );
        if (item.Finding == Rename)
            return Confirm(
                "Restore the official filename?",
                "Rename",
                [
                    title,
                    path,
                    new EvidenceField("New name", Path.GetFileName(item.Destination)),
                    new EvidenceText(
                        "Only the filename changes. Contents stay the same and existing files won’t be replaced."
                    ),
                ]
            );
        if (!item.CanRecycle)
            return false;
        var facts = new List<EvidenceBlock>();
        if (item.Finding == KnownCheat)
            facts.Add(
                new EvidenceBadge("Known cheat", AppTheme.Danger.ToArgb(), WardIcon.Warning, item.Reputation!.Detail)
            );
        if (item.Mismatch != null)
            facts.Add(WarningBadge(item.Mismatch));
        if (item.Keep != null)
            facts.Add(new EvidenceText(CompareNames(item.Keep.Path, item.Map.Path)));
        string? keep = item.Keep?.Path ?? item.Replacement?.LocalPath;
        if (quarantineTo != null)
        {
            if (!string.IsNullOrEmpty(keep))
                facts.Add(new EvidenceField("Keep", keep, true));
            facts.Add(new EvidenceField("From", item.Map.Path, true));
            facts.Add(new EvidenceField("Move to", quarantineTo, true));
            facts.Add(
                new EvidenceText(
                    "The .disabled extension keeps this copy out of map lists. To restore it, move it back and remove the final .disabled extension."
                )
            );
            return Confirm("Move this file to Quarantine?", "Move to Quarantine", facts);
        }
        if (!string.IsNullOrEmpty(keep))
            facts.AddRange(FilePair(keep, item.Map.Path));
        else
        {
            facts.Add(title);
            facts.Add(new EvidenceField("Recycle", item.Map.Path, true));
            facts.Add(new EvidenceText("Only this file will move. No replacement will be installed."));
        }
        return Confirm("Move this file to the Recycle Bin?", "Move to Recycle Bin", facts);
    }

    string? downloadTarget;

    async Task CheckDownload()
    {
        if (busy)
            return;
        bool batch = marked.Count > 0;
        using var chooser = new OpenFileDialog
        {
            Title = batch ? "Choose downloaded maps for the checked releases" : "Choose the downloaded map",
            Multiselect = batch,
            Filter = "Warcraft III maps|*.w3x;*.w3m",
            CheckFileExists = true,
            RestoreDirectory = true,
        };
        if (chooser.ShowDialog(this) != DialogResult.OK)
            return;
        if (batch)
            await Act(imports: chooser.FileNames);
        else
            await Act(recheckOnly: true, import: chooser.FileName);
    }

    string RecheckResult(MapReviewItem? replacement, bool expectedRelease)
    {
        if (replacement != null)
        {
            string file = MapFileNames.Leaf(replacement.Map.Path);
            return replacement.Reputation?.TrustedFromHive == true
                ? $"Trusted from Hive on this PC · {file}"
                : $"Verified the publisher’s copy · {file}";
        }
        if (expectedRelease)
            return "The selected release wasn’t found. Use Check download… to verify a file from Downloads.";
        return $"Checked {review.Files.Count - unreadable:N0} of {review.Files.Count:N0} files. Flagged: {flaggedCount:N0}.";
    }

    async Task Act(
        bool all = false,
        bool recheckOnly = false,
        string? import = null,
        bool setAside = false,
        string[]? imports = null
    )
    {
        if (busy)
            return;
        var selected = Selected;
        var item = selected?.Item;
        bool inGuide = guiding;
        bool batch = inGuide && !recheckOnly && marked.Count > 0;
        if (imports != null && !batch)
            return;
        string? expectedHash = View == Category.Missing ? selected?.Offer?.Release.Sha256 : downloadTarget;
        string? quarantineTo = null;
        int completed = 0;
        bool restoreFocus =
            grid.ContainsFocus || action.ContainsFocus || quarantine.ContainsFocus || skip.ContainsFocus;
        bool refreshStarted = false;
        string? imported = null;
        try
        {
            if (!batch && !recheckOnly && selected?.Offer is { } offer)
            {
                OpenPublisher(
                    offer.Url,
                    offer.Direct,
                    offer.Release,
                    collision: review.Files.Any(f =>
                        MapFileNames.Leaf(f.Map.Path).Equals(offer.Release.Name, StringComparison.OrdinalIgnoreCase)
                    )
                );
                return;
            }
            bool older = ShowingOlder;
            var targets = new List<MapReviewItem>();
            if (!batch && !recheckOnly)
            {
                if (item == null)
                    return;
                if (all)
                {
                    if (!advancedMode || !older)
                        return;
                    targets.AddRange(rows.Select(r => r.Item!));
                    if (!ConfirmArchive(targets))
                        return;
                }
                else
                {
                    if (setAside)
                    {
                        quarantineTo = MapFolderReview.QuarantinePath(review, item);
                        if (Path.Exists(quarantineTo))
                        {
                            status.Text = "That name is already in Quarantine. No files were changed.";
                            ControlHelp.SetDetail(status, quarantineTo);
                            return;
                        }
                    }
                    if (!ConfirmChange(item, older, quarantineTo))
                        return;
                    targets.Add(item);
                }
            }
            int positionBeforeChange = grid.CurrentCellAddress.Y;
            busy = true;
            filters.Enabled = catalogSearch.Enabled = technical.Enabled = returnToFiles.Enabled = false;
            grid.Enabled =
                reveal.Enabled =
                action.Enabled =
                quarantine.Enabled =
                publisher.Enabled =
                moveAll.Enabled =
                recheck.Enabled =
                    false;
            UpdateSteps();
            close.Text = "Cancel";
            int pages = 0;
            if (batch)
            {
                var plan = await PrepareBatch(setAside, imports);
                if (plan.Count == 0)
                    return;
                int before = progress.Changed;
                pages = await ApplyBatch(plan, setAside);
                completed = progress.Changed - before;
                downloadTarget = null;
            }
            else
                batchErrors.Clear();
            if (import != null)
            {
                status.Text = "Checking the download against publisher hashes…";
                string? expected = selected?.Offer?.Release.Sha256 ?? downloadTarget;
                var checkedFile = await Task.Run(() =>
                    service.CheckDownloadAsync(review, import, expected, closing.Token)
                );
                closing.Token.ThrowIfCancellationRequested();
                if (Path.Exists(checkedFile.Destination))
                {
                    status.Text =
                        "That name is already in use. Nothing was copied. Re-check the folder to compare files.";
                    return;
                }
                if (
                    !Confirm(
                        "Add this verified map?",
                        "Copy to folder",
                        [
                            new EvidenceTitle(checkedFile.Name),
                            new EvidenceBadge("Matches publisher SHA-256", AppTheme.Good.ToArgb(), WardIcon.Shield),
                            new EvidenceField("From", checkedFile.File.Path, true),
                            new EvidenceField("Copy to", checkedFile.Destination, true),
                            new EvidenceField("File SHA-1", checkedFile.File.Sha1, true),
                            new EvidenceField("File SHA-256", checkedFile.File.Sha256, true),
                            new EvidenceText("Keep the original download. No existing file will be replaced."),
                        ]
                    )
                )
                {
                    status.Text = "Nothing was copied.";
                    return;
                }
                status.Text = "Verifying and copying the map…";
                await Task.Run(() => service.CopyDownloadAsync(review, checkedFile, closing.Token));
                imported = checkedFile.Destination;
                progress.FileImported();
                completed++;
            }
            foreach (var target in targets)
            {
                status.Text = all ? $"Rechecking {completed + 1:N0} of {targets.Count:N0}…" : "Rechecking files…";
                await service.ApplyAsync(
                    review,
                    target,
                    recycle,
                    closing.Token,
                    moveToOlder: older,
                    quarantineTo: quarantineTo
                );
                progress.FileChanged(target, older, setAside);
                completed++;
            }
            status.Text = "Checking the folder…";
            refreshStarted = true;
            var updates = new Progress<(int Done, int Total)>(p =>
            {
                if (busy && !IsDisposed && refreshStarted && !closing.IsCancellationRequested)
                    status.Text = $"Checking maps   {p.Done:N0} of {p.Total:N0}";
            });
            review = await Task.Run(() => service.ScanAsync(review.Root, recursive, closing.Token, updates));
            closing.Token.ThrowIfCancellationRequested();
            bool fromStartup = startupUpdates;
            if (fromStartup)
            {
                startupUpdates = false;
                headingLabel.Text = "Folder check";
                Text = "LobbyWatch · " + headingLabel.Text;
                View = Category.All;
                sortColumn = 0;
                descending = false;
            }
            SetCategories();
            Bind(
                sorting: recheckOnly && !fromStartup,
                startAt: fromStartup ? 0 : positionBeforeChange,
                advance: !fromStartup && (!recheckOnly || guiding)
            );
            if (fromStartup && selected?.Offer is { } offered)
            {
                int match = rows.ToList()
                    .FindIndex(r =>
                        string.Equals(
                            r.Item?.Map.File?.Sha256,
                            offered.Release.Sha256,
                            StringComparison.OrdinalIgnoreCase
                        )
                    );
                if (match >= 0)
                    grid.CurrentCell = grid.Rows[match].Cells[0];
            }
            var replacement =
                expectedHash == null
                    ? null
                    : review.Files.FirstOrDefault(f =>
                        expectedHash.Equals(f.Map.File?.Sha256, StringComparison.OrdinalIgnoreCase)
                        && f.Reputation is { VerifiedPublisher: true } or { TrustedFromHive: true }
                    );
            if (batch)
            {
                string result = $"{completed:N0} {(completed == 1 ? "change" : "changes")} applied.";
                if (pages > 0)
                    result +=
                        $" Opened {pages:N0} publisher {(pages == 1 ? "page" : "pages")}. Check saved downloads to add them.";
                ReportBatch(result);
            }
            else if (imported != null)
                status.Text = $"Added {MapFileNames.Leaf(imported)}. Folder checked again.";
            else if (recheckOnly)
                status.Text = RecheckResult(replacement, expectedHash != null);
            else if (older)
                status.Text = $"Moved to older · {completed:N0}";
            else if (setAside && !inGuide && progress.Missing.Count > 0)
                status.Text = "Moved to Quarantine. Choose More views → Missing maps for official copies.";
            else
            {
                string file = MapFileNames.Leaf(item!.Map.Path);
                if (setAside)
                    status.Text = $"Moved {file} to Quarantine.";
                else if (item.Finding == Rename)
                    status.Text = $"Renamed {file}.";
                else
                    status.Text = $"Recycled {file}";
            }

            if (replacement != null || imported != null)
                downloadTarget = null;
            if (
                !inGuide
                && !setAside
                && !recheckOnly
                && !older
                && item is { CanRecycle: true, Replacement: { Url.Length: > 0, LocalPath.Length: 0 } option }
                && !closing.IsCancellationRequested
            )
            {
                if (option.Release == null)
                    OpenPublisher(option.Url, option.Direct, null, moved: item);
                else if (
                    progress.Missing.FirstOrDefault(o =>
                        o.Release.Sha256.Equals(option.Release.Sha256, StringComparison.OrdinalIgnoreCase)
                    ) is
                    { } missing
                )
                    OpenPublisher(missing.Url, missing.Direct, missing.Release, moved: item);
            }
        }
        catch (OperationCanceledException)
        {
            status.Text = "Cancelled.";
            if (closing.IsCancellationRequested)
            {
                NeedsRecheck = true;
                BeginInvoke(Close);
            }
            else if (batch)
                BeginInvoke(new Action(async () => await Act(recheckOnly: true)));
        }
        catch (Exception e)
        {
            if ((import != null || imports != null) && !refreshStarted && completed == 0)
            {
                downloadTarget = null;
                status.Text = e.Message;
                ControlHelp.SetDetail(status, e.Message);
                return;
            }
            string applied = completed == 0 ? "" : $"Completed changes: {completed:N0}. The folder will refresh.\n\n";
            MessageBox.Show(
                this,
                applied + e.Message,
                "Could not complete the action",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning
            );
            if (inGuide && !refreshStarted && completed == 0)
                status.Text = "Re-check the folder before trying again, or skip this suggestion.";
            else if (busy)
            {
                NeedsRecheck = true;
                BeginInvoke(Close); // The parent reloads the folder, including any completed moves.
            }
        }
        finally
        {
            busy = false;
            filters.Enabled = catalogSearch.Enabled = technical.Enabled = returnToFiles.Enabled = true;
            grid.Enabled =
                reveal.Enabled =
                action.Enabled =
                quarantine.Enabled =
                publisher.Enabled =
                moveAll.Enabled =
                recheck.Enabled =
                    true;
            UpdateSteps();
            close.Text = finished ? "Done" : "Close";
            if (restoreFocus && !finished && !closing.IsCancellationRequested)
                grid.Focus();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            otherViews.Dispose();
            closing.Dispose();
        }
        base.Dispose(disposing);
    }
}
