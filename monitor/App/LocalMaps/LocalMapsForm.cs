using LobbyWatch;

internal sealed partial class LocalMapsForm : WorkspaceForm
{
    sealed record MapItem(
        string Path,
        string RelativePath,
        LocalMapMetadata? Metadata = null,
        FileFingerprint? File = null,
        Assessment? Analysis = null,
        string Error = ""
    )
    {
        static string PlainTitle(LocalMapMetadata? meta) =>
            meta == null ? "" : CompactMapStatus.SafeText(meta.Title, 256);

        static string WithoutSpaces(string value) => new(value.Where(c => !char.IsWhiteSpace(c)).ToArray());

        public string SortTitle { get; } = PlainTitle(Metadata);
        public string CompactTitle { get; } = WithoutSpaces(PlainTitle(Metadata));
        public string CompactFileName { get; } = WithoutSpaces(System.IO.Path.GetFileName(Path));
        public string Title =>
            Metadata == null ? ""
            : SortTitle.Length == 0 ? "Name unavailable"
            : SortTitle;
    }

    readonly Catalog catalog;
    readonly ScanService scanner;
    readonly OfficialSources official;
    readonly MapReputationLookup reputation;
    readonly Action evidenceChanged;
    readonly Dictionary<string, MapItem> inventory = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> listedPaths = [];
    readonly List<string> visiblePaths = [];
    readonly IComparer<string> listOrder;
    int sortColumn = FileNameColumn;
    bool descending,
        listedOrderChanged;
    bool updatingGrid;
    string[] filterTerms = [];
    bool splitSearch;
    const int TitleColumn = 0,
        FileNameColumn = 1,
        HashColumn = 2,
        AnalysisColumn = 3;
    readonly WardGrid grid = new()
    {
        Name = "LocalMapsGrid",
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
        VirtualMode = true,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = true,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
    };
    readonly StatusFact folderLabel = new("Folder", WardIcon.Folder)
    {
        Name = "LocalMapsFolder",
        MiddleEllipsis = true,
    };
    readonly Label status = AppTheme.Label("", color: AppTheme.Muted);
    readonly WardButton readerStats = Command("LocalReaderStats", "Reader stats");
    readonly WardButton rereadTitles = Command("LocalRereadTitles", "Re-read titles");
    readonly Label readerReport = AppTheme.Label("", AppTheme.Small, AppTheme.Ink);
    string folderReport = "Refresh the folder to measure title reads.",
        selectionReport = "Select a map to measure details.";
    readonly WardEvidence selected = new()
    {
        Name = "LocalMapsSelection",
        Dock = DockStyle.Top,
        AlignFieldLabels = true,
        FileDetailsBesideSummary = true,
        Compact = true,
    };
    readonly WardScrollPanel detailScroll = new()
    {
        Dock = DockStyle.Fill,
        AutoScroll = true,
        BackColor = AppTheme.Surface,
        Margin = Padding.Empty,
    };
    readonly Label countLabel = AppTheme.Label("", AppTheme.Small, AppTheme.Muted);
    readonly PictureBox previewImage = new()
    {
        Name = "LocalMapPreview",
        Dock = DockStyle.Fill,
        SizeMode = PictureBoxSizeMode.Zoom,
        BackColor = AppTheme.Inset,
    };
    readonly Label previewNote = AppTheme.Label("Map preview", AppTheme.Small, AppTheme.Muted);
    readonly WardButton loadImage = Command("LoadMapImage", "Load image");
    MapArtworkMode imageMode;
    bool autoImage;
    readonly WardComboBox artwork = new()
    {
        Name = "LocalMapArtwork",
        AccessibleName = "Map image",
        Dock = DockStyle.Fill,
        Margin = new(0, 0, 4, 0),
    };
    readonly WardButton enlarge = new()
    {
        Name = "EnlargeMapImage",
        AccessibleName = "Enlarge map image",
        Symbol = WardIcon.PopOut,
        AutoSize = true,
        Enabled = false,
        Margin = Padding.Empty,
    };
    CancellationTokenSource? previewRead;
    LocalMapMetadata? previewed;
    Wc3.Mpq.MpqMapInfo? mapInfo;
    readonly ProgressBar progress = new()
    {
        Name = "LocalMapsProgress",
        Dock = DockStyle.Fill,
        Minimum = 0,
        Maximum = 100,
    };
    readonly WardButton reviewFolder = Command("ReviewFolder", "Check entire folder…");
    readonly WardButton browse = Command("LocalMapsBrowse", "Browse…"),
        read = Command("LocalMapsRead", "Refresh"),
        cancel = Command("LocalMapsCancel", "Cancel");
    readonly CheckBox recursive = new()
    {
        Name = "LocalMapsRecursive",
        Text = "Include subfolders",
        AutoSize = true,
        Anchor = AnchorStyles.Left,
    };
    readonly CheckBox ignoreSpaces = new()
    {
        Name = "LocalMapsIgnoreSpaces",
        Text = "Ignore spaces when sorting",
        AutoSize = true,
        Anchor = AnchorStyles.Left,
    };
    readonly FlowLayoutPanel confirmation = new()
    {
        Name = "LocalMapsConfirmation",
        Visible = false,
        Dock = DockStyle.Fill,
        AutoSize = true,
        BackColor = AppTheme.Surface,
        Margin = new(0, 0, 0, 6),
        Padding = new(8, 2, 8, 2),
    };
    readonly Label question = AppTheme.Label("", AppTheme.Strong, AppTheme.Warning);
    readonly CheckBox remember = new()
    {
        Name = "LocalMapsRemember",
        Text = "Don’t ask again for this folder and scope",
        AutoSize = true,
        Anchor = AnchorStyles.Left,
    };
    readonly WardButton proceed = Command("LocalMapsContinue", "Continue");
    TaskCompletionSource<bool>? confirmationReply;

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal Func<MapFolderScope, bool> IsConfirmed { get; init; } = _ => false;

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal Action<MapFolderScope> RememberFolder { get; init; } = _ => { };
    readonly TextBox filter = new()
    {
        Name = "LocalMapFilter",
        AccessibleName = "Filter local maps",
        PlaceholderText = "Filter by map name, filename, hash or verdict…",
        Dock = DockStyle.Fill,
    };
    internal override Control ActiveSearch => filter;
    readonly WardButton clearFilter = Command("LocalMapClearFilter", "Clear");
    string folder,
        displayedFolder = "";
    CancellationTokenSource? active;
    internal bool IsProcessing => active != null;

    internal LocalMapsForm(
        string initialFolder,
        Catalog catalog,
        ScanService scanner,
        OfficialSources official,
        Action evidenceChanged,
        bool splitSearch = true,
        MapArtworkMode imageMode = MapArtworkMode.VerifiedOnly
    )
    {
        this.splitSearch = splitSearch;
        this.imageMode = imageMode;
        this.catalog = catalog;
        listOrder = Comparer<string>.Create(ComparePaths);
        this.scanner = scanner;
        this.official = official;
        reputation = new(catalog, ScanService.EngineVersion, scanner.RulesVersion, official);
        this.evidenceChanged = evidenceChanged;
        folder = initialFolder;
        Text = "LobbyWatch · Local maps";
        Size = new(1040, 700);
        MinimumSize = new(760, 550);
        AppTheme.Window(this);
        BuildLayout();
        AppTheme.Apply(this);
        AppTheme.Button(reviewFolder, primary: true);
        ShowFolder();
        UpdateCount();
        status.Text = "Open Local maps to check this folder.";
        UpdateControls();
        BindActions();
        SetHelp();
    }

    void BuildLayout()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new(22, 8, 22, 8),
            RowCount = 8,
            ColumnCount = 1,
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (
            var style in new RowStyle[]
            {
                new(SizeType.Absolute, 42),
                new(SizeType.AutoSize),
                new(SizeType.AutoSize),
                new(SizeType.AutoSize),
                new(SizeType.Percent, 100),
                new(SizeType.AutoSize),
                new(SizeType.AutoSize),
                new(SizeType.AutoSize),
            }
        )
            layout.RowStyles.Add(style);
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            Margin = Padding.Empty,
        };
        header.ColumnStyles.Add(new(SizeType.Percent, 100));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.Controls.Add(AppTheme.Label("Local maps", AppTheme.Heading), 0, 0);
        header.RowStyles.Add(new(SizeType.Percent, 100));
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(CreateFolderRow(), 0, 1);
        layout.Controls.Add(CreateFilterRow(), 0, 2);
        question.AutoSize = true;
        question.Anchor = AnchorStyles.Left;
        question.UseMnemonic = false;
        confirmation.SizeChanged += (_, _) =>
        {
            int width = Math.Max(
                1,
                confirmation.ClientSize.Width - confirmation.Padding.Horizontal - question.Margin.Horizontal
            );
            question.MaximumSize = new(width, 0);
        };
        confirmation.Controls.AddRange([question, remember, proceed]);
        layout.Controls.Add(confirmation, 0, 3);
        ConfigureGrid();
        var split = new WardSplit(stacked: true, label: "Resize local maps and file details")
        {
            Name = "LocalMapsSplit",
            Dock = DockStyle.Fill,
            Margin = new(0, 0, 0, 6),
            FirstMinimum = grid.ColumnHeadersHeight + grid.RowTemplate.Height * 2,
            SecondMinimum = AppTheme.Body.Height * 7,
            PreferredFirstSize = room => GridPaneHeight(grid, null, (int)(room * 0.48) + grid.RowTemplate.Height / 2),
        };
        split.SetPanes(grid, SelectionPanel());
        layout.Controls.Add(split, 0, 4);
        var actions = new TableLayoutPanel
        {
            ColumnCount = 7,
            RowCount = 1,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        actions.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++)
            actions.ColumnStyles.Add(new(SizeType.AutoSize));
        status.Name = "LocalMapsStatus";
        status.AutoEllipsis = true;
        actions.Controls.Add(status, 0, 0);
        actions.Controls.Add(cancel, 3, 0);
        rereadTitles.Visible = false;
        actions.Controls.Add(rereadTitles, 4, 0);
        actions.Controls.Add(readerStats, 5, 0);
        actions.Controls.Add(reviewFolder, 6, 0);
        layout.Controls.Add(actions, 0, 5);
        // Reclaim the progress row for the list and file details when the folder is idle.
        progress.Height = 9;
        layout.Controls.Add(progress, 0, 6);
        readerReport.Name = "LocalReaderReport";
        readerReport.AutoSize = true;
        readerReport.Dock = DockStyle.Fill;
        readerReport.Visible = false;
        readerReport.Padding = new(8, 5, 8, 5);
        readerReport.BackColor = AppTheme.Surface;
        layout.Controls.Add(readerReport, 0, 7);
        readerStats.Click += (_, _) =>
        {
            bool show = !readerReport.Visible;
            UpdateReaderReport();
            readerReport.SetVisible(show);
            rereadTitles.SetVisible(show);
            readerStats.Text = show ? "Hide stats" : "Reader stats";
        };
        ControlHelp.Set(
            readerStats,
            "Map reader timings",
            "AppContainer runs only for uncached titles and requested details or artwork. Estimated overhead includes startup, scheduling and data transfer. Cached titles need no reader."
        );
        Controls.Add(layout);
    }

    Control CreateFolderRow()
    {
        var folderLine = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 1,
        };
        folderLine.ColumnStyles.Add(new(SizeType.Percent, 100));
        folderLine.ColumnStyles.Add(new(SizeType.AutoSize));
        folderLine.ColumnStyles.Add(new(SizeType.AutoSize));
        folderLine.Controls.Add(folderLabel, 0, 0);
        folderLine.Controls.Add(browse, 1, 0);
        folderLine.Controls.Add(read, 2, 0);
        return folderLine;
    }

    Control CreateFilterRow()
    {
        var filterLine = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new(0, 2, 0, 7),
            ColumnCount = 5,
            RowCount = 1,
        };
        filterLine.ColumnStyles.Add(new(SizeType.AutoSize));
        filterLine.ColumnStyles.Add(new(SizeType.Percent, 100));
        filterLine.ColumnStyles.Add(new(SizeType.AutoSize));
        filterLine.ColumnStyles.Add(new(SizeType.AutoSize));
        filterLine.ColumnStyles.Add(new(SizeType.AutoSize));
        recursive.Margin = new(0, 0, 12, 0);
        filterLine.Controls.Add(recursive, 0, 0);
        var filterFrame = AppTheme.SearchField(filter, WardIcon.Filter);
        filterFrame.MinimumSize = new(100, 38);
        filterLine.Controls.Add(filterFrame, 1, 0);
        filterLine.Controls.Add(clearFilter, 2, 0);
        countLabel.Width = TextRenderer.MeasureText("999,999 of 999,999", countLabel.Font).Width;
        countLabel.Anchor = AnchorStyles.Right;
        countLabel.TextAlign = ContentAlignment.MiddleRight;
        countLabel.Margin = new(10, 0, 0, 0);
        ignoreSpaces.Margin = new(10, 0, 0, 0);
        ignoreSpaces.CheckedChanged += (_, _) => ReorderMaps();
        ControlHelp.Set(
            ignoreSpaces,
            "Sort without whitespace",
            "Ignore spaces, tabs and other whitespace in filenames and in-game names. Search and displayed names stay the same."
        );
        filterLine.Controls.Add(ignoreSpaces, 3, 0);
        filterLine.Controls.Add(countLabel, 4, 0);
        return filterLine;
    }

    void ConfigureGrid()
    {
        AppTheme.Grid(grid);
        foreach (
            var (caption, weight) in new[]
            {
                ("In-game map name", 27),
                ("Filename", 29),
                ("File hashes", 18),
                ("Verdict", 26),
            }
        )
            grid.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    HeaderText = caption,
                    FillWeight = weight,
                    MinimumWidth = 80,
                    SortMode = DataGridViewColumnSortMode.NotSortable,
                }
            );
        grid.Columns[AnalysisColumn].DisplayIndex = 2;
        foreach (int index in new[] { TitleColumn, FileNameColumn })
        {
            var column = grid.Columns[index];
            column.SortMode = DataGridViewColumnSortMode.Programmatic;
            column.MinimumWidth =
                TextRenderer.MeasureText(column.HeaderText, AppTheme.Strong).Width
                + grid.ColumnHeadersDefaultCellStyle.Padding.Horizontal
                + grid.LogicalToDeviceUnits(22);
        }
        grid.Columns[sortColumn].HeaderCell.SortGlyphDirection = SortOrder.Ascending;
        grid.ShowSortHeaders();
        grid.ColumnHeaderMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && e.ColumnIndex is TitleColumn or FileNameColumn)
                SortBy(e.ColumnIndex);
        };
        grid.Columns[HashColumn].MinimumWidth =
            TextRenderer.MeasureText("SHA-256  01234567…", AppTheme.Mono).Width
            + grid.DefaultCellStyle.Padding.Horizontal
            + 4;
        grid.Columns[HashColumn].DefaultCellStyle = new()
        {
            Font = AppTheme.Mono,
            ForeColor = AppTheme.Muted,
            SelectionForeColor = AppTheme.Ink,
            WrapMode = DataGridViewTriState.True,
        };
        grid.ColumnHeadersHeight = Math.Max(
            grid.LogicalToDeviceUnits(34),
            AppTheme.Strong.Height + grid.ColumnHeadersDefaultCellStyle.Padding.Vertical
        );
        grid.RowTemplate.Height = Math.Max(
            2 * AppTheme.Mono.Height + grid.DefaultCellStyle.Padding.Vertical + 2,
            WardChip.Height(grid.DeviceDpi, compact: true) + grid.LogicalToDeviceUnits(8)
        );
        grid.ColumnWidthChanged += (_, e) =>
        {
            if (e.Column.Index == HashColumn)
                MeasureHashColumn();
        };
        void FitVerdict()
        {
            grid.Columns[AnalysisColumn].MinimumWidth =
                Math.Max(
                    WardChip.Width(verifiedRelease.Text, verifiedRelease.Icon, grid.DeviceDpi, compact: true),
                    WardChip.Width(
                        MapFlagText.Label(MapFlags.OlderUnsupported),
                        WardIcon.Clock,
                        grid.DeviceDpi,
                        compact: true
                    )
                )
                + grid.DefaultCellStyle.Padding.Horizontal
                + 4;
        }
        void FitHashes()
        {
            bool show = grid.ClientSize.Width >= grid.LogicalToDeviceUnits(980);
            if (grid.Columns[HashColumn].Visible != show)
                grid.Columns[HashColumn].Visible = show;
        }
        grid.SizeChanged += (_, _) => FitHashes();
        grid.DpiChangedAfterParent += (_, _) =>
        {
            FitVerdict();
            FitHashes();
            MeasureHashColumn();
        };
        FitVerdict();
        FitHashes();
        MeasureHashColumn();
        grid.CellValueNeeded += (_, e) =>
        {
            if (VisibleItem(e.RowIndex) is not { } row)
                return;
            e.Value = e.ColumnIndex switch
            {
                TitleColumn when row.Metadata != null => row.Title,
                TitleColumn => row.Error.Length > 0 ? "Unavailable" : "…",
                FileNameColumn => row.RelativePath,
                HashColumn => HashText(row.File),
                AnalysisColumn when row.Analysis?.First != null => row.Analysis.First.Text,
                AnalysisColumn => row.Error.Length > 0 ? "See file error" : "",
                _ => "",
            };
        };
        grid.CellPainting += PaintAnalysis;
        grid.SelectionChanged += (_, _) => UpdateSelection();
        grid.CurrentCellChanged += (_, _) => UpdateSelection();
        ControlHelp.SetGridDetail(grid, (i, column) =>
        {
            if (VisibleItem(i) is not { } row)
                return null;
            return column switch
            {
                FileNameColumn => row.Path,
                HashColumn when row.File is { } file => string.Join(
                    "\n",
                    Digests(file).Select(d => $"{d.Label}: {d.Value}")
                ),
                HashColumn => "File hashes have not been recorded.",
                _ => DetailsText(row),
            };
        });
    }

    Control SelectionPanel()
    {
        artwork.Items.AddRange(["Map preview", "Loading screen"]);
        artwork.SelectedIndex = 0;
        artwork.ChosenChanged += (_, _) => UpdatePreview(detailedItem, changeImage: true);
        loadImage.Click += (_, _) => UpdatePreview(detailedItem, manual: true);
        ControlHelp.Set(
            loadImage,
            "Load image once",
            "Read just the selected image in the isolated reader. Change automatic loading in Settings → Maps."
        );
        enlarge.Click += (_, _) => EnlargeImage();
        previewImage.Click += (_, _) => EnlargeImage();
        ControlHelp.Set(
            artwork,
            "Map artwork",
            "Switch between the map preview and the loading screen. Only images embedded in the selected map are available."
        );
        ControlHelp.Set(
            enlarge,
            "Enlarge image",
            "View the selected image in a resizable window. Press Escape to close it."
        );
        var bar = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new(0, 0, 0, 6),
            Margin = Padding.Empty,
        };
        bar.ColumnStyles.Add(new(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new(SizeType.AutoSize));
        bar.Controls.Add(artwork, 0, 0);
        bar.Controls.Add(enlarge, 1, 0);
        int minimum =
            TextRenderer.MeasureText("Loading screen", AppTheme.Body).Width
            + enlarge.PreferredSize.Width
            + LogicalToDeviceUnits(52);
        var selection = new WardSplit(label: "Resize map preview and file details")
        {
            Name = "LocalMapPreviewSplit",
            Dock = DockStyle.Fill,
            FirstMinimum = minimum,
            SecondMinimum = AppTheme.Body.Height * 20,
            PreferredFirstSize = room => Math.Min(room * 23 / 100, AppTheme.Body.Height * 18),
        };
        previewNote.TextAlign = ContentAlignment.MiddleCenter;
        previewNote.BackColor = AppTheme.Inset;
        var imageHost = new WardCard { Padding = new(6) };
        var canvas = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.Inset };
        canvas.Controls.Add(previewImage);
        var prompt = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.Inset,
            ColumnCount = 1,
            RowCount = 1,
            Visible = false,
        };
        prompt.ColumnStyles.Add(new(SizeType.Percent, 100));
        prompt.RowStyles.Add(new(SizeType.Percent, 100));
        loadImage.Anchor = AnchorStyles.None;
        prompt.Controls.Add(loadImage, 0, 0);
        canvas.Controls.Add(prompt);
        prompt.BringToFront();
        canvas.Controls.Add(previewNote);
        previewNote.BringToFront();
        imageHost.Controls.Add(canvas);
        imageHost.Controls.Add(bar);
        detailScroll.Padding = new(4, 0, 4, 0);
        detailScroll.Controls.Add(selected);
        var details = new WardCard { Padding = new(4) };
        details.Controls.Add(WardScrollTrack.Wrap(detailScroll));
        selection.SetPanes(imageHost, details);
        return selection;
    }

    void BindActions()
    {
        changeTimer.Tick += (_, _) =>
        {
            changeTimer.Stop();
            if (Visible)
                _ = RefreshSavedEvidence();
        };
        VisibleChanged += (_, _) =>
        {
            if (Visible)
                _ = displayedFolder.Length == 0 ? ReadFolder(folder) : RecheckOnReturn();
        };
        Activated += (_, _) =>
        {
            _ = RecheckOnReturn();
        };
        reviewFolder.Click += async (_, _) => await ReviewFolder();
        read.Click += async (_, _) => await ReadFolder(folder);
        rereadTitles.Click += async (_, _) => await ReadFolder(folder, rereadTitles: true);
        browse.Click += async (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                InitialDirectory = folder,
                UseDescriptionForTitle = true,
                Description = "Choose a map folder",
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                await ReadFolder(dialog.SelectedPath);
        };
        proceed.Click += (_, _) => confirmationReply?.TrySetResult(remember.Checked);
        cancel.Click += (_, _) => CancelWork();
        clearFilter.Click += (_, _) =>
        {
            ClearFilters();
            filter.Focus();
        };
        filter.TextChanged += (_, _) =>
        {
            UpdateFilter();
            clearFilter.Enabled = filter.Text.Length > 0;
        };
        clearFilter.Enabled = false;
        filter.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                ClearFilters();
                e.SuppressKeyPress = true;
            }
        };
    }

    void SetHelp()
    {
        ControlHelp.Set(
            browse,
            "Browse map folders",
            "Choose a folder to list its map names. This folder choice applies to Local maps."
        );
        ControlHelp.Set(
            reviewFolder,
            "Check the entire folder",
            "Check titles and hashes, including files hidden by search. Review flagged maps, duplicates, original names and updates. Each file change asks first."
        );
        ControlHelp.Set(
            read,
            "Refresh local maps",
            "Read map titles and check SHA-256 and SHA-1 for every file. Unchanged files reuse their saved hashes."
        );
        ControlHelp.Set(
            rereadTitles,
            "Measure uncached reads",
            "Read all titles in this folder through the sandbox once. Reuse unchanged hashes. The next Refresh uses the title cache again."
        );
        ControlHelp.Set(
            recursive,
            "Include subfolders",
            "Include maps in folders below the selected one on the next refresh or folder check."
        );
        ControlHelp.Set(
            remember,
            "Remember this folder",
            "Skip the large folder question only for this folder and the current Include subfolders choice."
        );
        ControlHelp.Set(
            cancel,
            "Cancel",
            "Stop the current folder read or selected-file operation. Completed results are kept."
        );
        ControlHelp.Set(
            filter,
            "Filter local maps",
            "Search titles, filenames, hashes and verdicts. By default every word must match. Put phrases in double quotes. Change this in Settings → Maps. Escape clears the filter."
        );
        ControlHelp.Set(clearFilter, "Clear filter", "Show all listed maps.");
        ControlHelp.Set(
            grid,
            "Local map files",
            "Click Filename or In-game map name to sort. Click again to reverse. Use Ctrl or Shift to extend your selection. Right-click a filename or hash to copy its full value."
        );
    }

    static WardButton Command(string name, string text) =>
        new()
        {
            Name = name,
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
        };

    void ClearFilters() => filter.Clear();

    void ShowFolder() => folderLabel.ShowValue(folder, TextRole.Mono);

    void UpdateControls()
    {
        bool idle = active == null;
        reviewFolder.Enabled = browse.Enabled = read.Enabled = rereadTitles.Enabled = recursive.Enabled = idle;
        cancel.Enabled = !idle && !active!.IsCancellationRequested;
        cancel.SetVisible(!idle);
        progress.SetVisible(!idle);
        UpdateSelection();
    }

    void UpdateSelection()
    {
        if (updatingGrid)
            return;
        int count = grid.Rows.GetRowCount(DataGridViewElementStates.Selected);
        int index = grid.CurrentCellAddress.Y;
        if (
            count == 1
            && (
                (uint)index >= (uint)grid.RowCount
                || (grid.Rows.GetRowState(index) & DataGridViewElementStates.Selected) == 0
            )
        )
            index = grid.SelectedRows[0].Index;
        var row = count == 1 ? VisibleItem(index) : null;
        UpdatePreview(row);
        ShowDetails(row, count);
    }

    internal void CancelWork()
    {
        if (active == null)
            return;
        cancel.Enabled = false;
        status.Text = "Cancelling…";
        active.Cancel();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            active?.Cancel();
            evidenceRead?.Cancel();
            previewRead?.Cancel();
            folderWatcher?.Dispose();
            changeTimer.Dispose();
            var image = previewImage.Image;
            previewImage.Image = null;
            image?.Dispose();
        }
        base.Dispose(disposing);
    }
}
