using System.ComponentModel;
using System.Text;
using LobbyWatch;
using Wc3.SimpleApi;
using Row = ListingDisplayRow;
using RowKey = ListingDisplayKey;

internal sealed class ListingsForm : WorkspaceForm
{
    readonly MenuObserver observer;
    PresentationSettings presentation;
    bool identityAllowed;
    readonly WardToggle resolveIdentities = new()
    {
        Name = "ResolveListingHashes",
        Text = "Read map hashes (experimental)",
        AutoSize = true,
    };
    readonly AdvertisedVerdicts verdicts;

    EvidencePresentation Present(AdvertisedMapReputation? prior) => verdicts.Get(prior, presentation);

    readonly Func<string, AdvertisedMapReputation>? lookup;
    readonly Func<string, string, string, MapIdentityReport>? resolveFiles;
    readonly Func<string, string, string, MapFlags>? resolveFlags;
    readonly Func<ListingAssociation, ListingProofForDisplay, LobbyRowMark>? markFor;
    readonly Func<string, HostSummary>? hostingFor;
    readonly Dictionary<RowKey, ListingProofForDisplay> proofs = [];
    DataGridViewColumn? verdictColumn;
    readonly Action<ListingFileVerification>? acceptVerification;
    readonly string? evidenceDirectory;
    readonly CancellationTokenSource closing = new();
    readonly DataGridView grid = new WardGrid()
    {
        Dock = DockStyle.Fill,
        AutoGenerateColumns = false,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        RowHeadersVisible = false,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
    };
    readonly StatusFacts status = new(
        ("Connection", WardIcon.Source),
        ("Listings", WardIcon.Map),
        ("Monitoring", WardIcon.Guard)
    );
    readonly StatusFacts pinStatus = new(
        ("Pin", WardIcon.File),
        ("Listing", WardIcon.Matches),
        ("Pin time", WardIcon.Clock),
        ("Advertisement", WardIcon.Source)
    );
    readonly TextBox details = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        Multiline = true,
        ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None,
        BackColor = AppTheme.Surface,
    };
    readonly TextBox verification = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        Multiline = true,
        ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None,
        BackColor = AppTheme.Surface,
    };
    readonly LobbyWatchTabs evidenceTabs = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    readonly TabPage verificationTab = new("File check") { BackColor = AppTheme.Surface, Padding = new(10) };
    readonly TextBox filter = new()
    {
        Name = "ListingSearch",
        AccessibleName = "Filter lobby or map",
        PlaceholderText = "Filter lobby or map",
    };
    internal override Control ActiveSearch => filter;
    readonly WardButton copy = new()
    {
        Name = "CopyListing",
        Text = "Copy evidence",
        Symbol = WardIcon.Copy,
        AutoSize = true,
        Enabled = false,
    };
    readonly WardToggle follow = new()
    {
        Text = "Follow Warcraft highlight",
        AutoSize = true,
        Checked = true,
    };
    readonly WardButton pause = new()
    {
        Name = "PauseListings",
        Text = "Pause view",
        AutoSize = true,
    };
    bool paused;
    ListingAssociation[] frozenListings = [];
    readonly WardButton verify = new() { Text = "Verify downloaded file…", AutoSize = true };
    readonly WardButton pin = new() { Text = "Pin before download", AutoSize = true };
    readonly WardButton clearPin = new() { Text = "Clear pin", AutoSize = true };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    ListingEvidence viewEvidence = new(),
        nextEvidence = new();
    Row[] displayed = [];
    RowKey? detailsKey;

    // One list for the life of the page. Updates edit it in place (SyncRows).
    readonly BindingList<Row> shownRows = new();
    AdvertisedMapReference? pinned;
    string? pinReceipt;
    DateTimeOffset? pinSavedUtc;
    bool verifying,
        rebinding;
    bool previousIdentityEnabled;
    bool resourcesDisposed;

    readonly record struct LocalKnowledge(AdvertisedMapReputation? Reputation, string? Error);

    sealed class ListingEvidence
    {
        // Retain filtered-out listings too, so the search can change while paused.
        public readonly Dictionary<RowKey, ListingAssociation> Listings = [];
        public readonly Dictionary<RowKey, LocalKnowledge> Knowledge = [];
        public readonly Dictionary<RowKey, LobbyRowMark> Marks = [];

        public void Clear()
        {
            Listings.Clear();
            Knowledge.Clear();
            Marks.Clear();
        }
    }

    public ListingsForm(
        MenuObserver observer,
        Func<string, AdvertisedMapReputation>? lookup = null,
        Action<ListingFileVerification>? acceptVerification = null,
        string? evidenceDirectory = null,
        bool identityAllowed = true,
        PresentationSettings? presentation = null,
        Func<string, string, string, MapIdentityReport>? resolveFiles = null,
        Func<string, string, string, MapFlags>? resolveFlags = null,
        AdvertisedVerdicts? verdicts = null,
        Func<ListingAssociation, ListingProofForDisplay, LobbyRowMark>? markFor = null,
        Func<string, HostSummary>? hostingFor = null
    )
    {
        this.verdicts = verdicts ?? new();
        this.markFor = markFor;
        this.hostingFor = hostingFor;
        this.resolveFiles = resolveFiles;
        this.resolveFlags = resolveFlags;
        this.identityAllowed = identityAllowed;
        previousIdentityEnabled = observer.IdentityEnabled;
        follow.Checked = observer.FollowSelectionEnabled;
        follow.Enabled = observer.FollowSelectionEnabled;
        this.observer = observer;
        this.lookup = lookup;
        this.presentation = presentation ?? new();
        this.acceptVerification = acceptVerification;
        this.evidenceDirectory = evidenceDirectory;
        Text = "Custom games and map verification";
        Size = new(1280, 850);
        MinimumSize = new(1080, 700);
        StartPosition = FormStartPosition.CenterParent;
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new(20, 12, 20, 12),
            RowCount = 4,
            ColumnCount = 1,
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        var options = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        var enabled = resolveIdentities;
        enabled.Checked = enabled.Enabled = identityAllowed;
        enabled.CheckedChanged += (_, _) =>
        {
            observer.IdentityEnabled = this.identityAllowed && enabled.Checked;
            if (!enabled.Checked)
                proofs.Clear();
        };
        options.Controls.Add(enabled);
        options.Controls.Add(follow);
        layout.Controls.Add(TitleRow("Custom games", options), 0, 0);
        layout.Controls.Add(CommandRow(AppTheme.ClearableSearchField(filter, "ClearListingSearch"), pause), 0, 1);
        ControlHelp.Set(
            pause,
            "Pause or resume this view",
            "Freeze the listings while Warcraft continues sending updates. Resume to see the current list."
        );
        pause.Click += (_, _) =>
        {
            paused = !paused;
            frozenListings = paused ? viewEvidence.Listings.Values.ToArray() : [];
            pause.Text = paused ? "Resume view" : "Pause view";
            if (!paused)
                TryRefreshRows();
        };
        ControlHelp.Set(
            enabled,
            "Read map hashes",
            "On supported versions of Warcraft, read the map hash each lobby advertises. Check the downloaded file separately.",
            () => "Turn on listing hash checks in Settings → Monitoring first."
        );
        ControlHelp.Set(
            follow,
            "Follow Warcraft highlight",
            "Follow the lobby highlighted in Warcraft. Selecting a row here turns following off.",
            () => "In Settings → Monitoring, turn on “Follow the lobby highlighted in the game list” first."
        );
        ControlHelp.Set(
            copy,
            "Copy listing evidence",
            "Copy the selected lobby's map details and check times to the clipboard. This does not copy or download a map."
        );
        ControlHelp.Set(
            pin,
            "Pin before download",
            "Save the map hash this lobby advertises before you download the map in Warcraft. The pin stays available if the lobby disappears.",
            () =>
                verifying
                    ? "Wait for file verification to finish."
                    : "Select a current listing with an advertised hash and an available evidence folder."
        );
        ControlHelp.Set(
            verify,
            "Verify a downloaded file",
            "Choose the downloaded map to compare its hash with the pinned hash. If nothing is pinned, LobbyWatch uses the selected listing.",
            () =>
                verifying
                    ? "Wait for the current verification to finish."
                    : "Pin a listing or select one with an advertised hash. Local verification must be available."
        );
        ControlHelp.Set(
            clearPin,
            "Clear the pin",
            "Stop using the pinned advertisement in this window. Saved evidence receipts and downloaded files are kept.",
            () => verifying ? "Wait for file verification to finish." : "Pin a listing first."
        );
        copy.Click += (_, _) =>
        {
            try
            {
                if (LiveSelectedAssociation() is { } evidence)
                    Clipboard.SetText(LobbyWatch.Json.Write(evidence));
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                MessageBox.Show(this, "The clipboard is busy. Please try copying again.", Text);
            }
        };
        pin.Click += (_, _) => PinSelected();
        clearPin.Click += (_, _) =>
        {
            pinned = null;
            pinReceipt = null;
            pinSavedUtc = null;
            RefreshDetails();
            RefreshPinStatus();
        };
        verify.Click += async (_, _) => await VerifySelected();
        status.AutoSize = pinStatus.AutoSize = true;
        status.Margin = new(0, 2, 0, 6);
        layout.Controls.Add(status, 0, 2);
        AppTheme.Grid(grid);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(4);
        grid.DefaultCellStyle.Padding = new Padding(4);
        foreach (
            var (title, property, weight, minimum) in new[]
            {
                ("ID", nameof(Row.Id), 0f, 46),
                ("Icons", nameof(Row.Verdict), 0f, 56),
                ("Lobby", "Lobby", 35f, 128),
                ("Map", "Map", 28f, 94),
                ("Host", "Host", 30f, 110),
                ("Players", "Players", 0f, 64),
                ("Ping", nameof(Row.Ping), 0f, 54),
                ("Hash status", "Association", 0f, 96),
                ("SHA-1", "Sha1", 17f, 60),
                ("Verdict", "Known", 22f, 82),
            }
        )
        {
            if (property == nameof(Row.Verdict) && markFor == null)
                continue;
            var column = new DataGridViewTextBoxColumn
            {
                HeaderText = title,
                DataPropertyName = property,
                AutoSizeMode = weight > 0 ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
                FillWeight = Math.Max(1, weight),
                MinimumWidth = minimum,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            };
            grid.Columns.Add(column);
            if (property == nameof(Row.Verdict))
                verdictColumn = column;
            void FitHeader(object? sender, EventArgs args)
            {
                int width = Math.Max(
                    LogicalToDeviceUnits(minimum),
                    column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, fixedHeight: false)
                );
                column.MinimumWidth = width;
                // Leave room for four digits and the cell margins without sizing to each broadcast.
                if (property == nameof(Row.Id))
                    width = Math.Max(
                        width,
                        TextRenderer.MeasureText("8888", grid.DefaultCellStyle.Font).Width
                            + grid.DefaultCellStyle.Padding.Horizontal
                            + LogicalToDeviceUnits(4)
                    );
                if (weight == 0)
                    column.Width = width;
            }
            grid.HandleCreated += FitHeader;
            grid.DpiChangedAfterParent += FitHeader;
        }
        PositionVerdictColumn();
        grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not Row row)
                return;
            if (grid.Columns[e.ColumnIndex] == verdictColumn && viewEvidence.Marks.TryGetValue(row.Key, out var mark))
                mark.Paint(e, Math.Min(LogicalToDeviceUnits(18), e.CellBounds.Height - 4));
            else if (grid.Columns[e.ColumnIndex].DataPropertyName == nameof(Row.Host))
            {
                bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
                MainForm.PaintPlayerName(
                    e,
                    row.Host,
                    null,
                    false,
                    hostMark: selected && verdictColumn?.Visible == true ? row.Hosting.Warning : HostWarning.None
                );
            }
        };
        ControlHelp.SetGridDetail(grid, (index, column) =>
        {
            if (column < 0 || index < 0 || index >= grid.Rows.Count || grid.Rows[index].DataBoundItem is not Row row)
                return null;
            return grid.Columns[column].DataPropertyName switch
            {
                nameof(Row.Host) => (row.Host + "\r\n" + row.Hosting.Detail).TrimEnd(),
                nameof(Row.Verdict) => row.Verdict
                    + (row.Hosting.Warning == HostWarning.None ? "" : "\r\n" + row.Hosting.Detail),
                nameof(Row.Sha1) when row.Sha1.Length > 0 => (
                    viewEvidence.Listings.GetValueOrDefault(row.Key)?.NativeBindingVerified == true
                        ? "Advertised SHA-1: "
                        : "Candidate SHA-1: "
                ) + row.Sha1,
                _ => null,
            };
        });
        grid.CellFormatting += (_, e) =>
        {
            if (
                e.RowIndex < 0
                || e.ColumnIndex < 0
                || grid.Columns[e.ColumnIndex].DataPropertyName != nameof(Row.Known)
                || grid.Rows[e.RowIndex].DataBoundItem is not Row row
            )
                return;
            if (viewEvidence.Listings.GetValueOrDefault(row.Key)?.NativeBindingVerified != true)
                e.CellStyle!.ForeColor = AppTheme.Muted;
            else
            {
                var display = Present(viewEvidence.Knowledge.GetValueOrDefault(row.Key).Reputation);
                e.CellStyle!.ForeColor = row.Suspicious ? AppTheme.FakeMap : ColorTranslator.FromHtml(display.ColorRgb);
            }
        };
        grid.DataSource = shownRows;
        grid.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                follow.Checked = false;
        };
        grid.KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End)
                follow.Checked = false;
        };
        grid.CurrentCellChanged += (_, _) =>
        {
            if (!rebinding)
                RefreshDetails();
        };
        var gridCard = new WardCard { Padding = new(8) };
        gridCard.Controls.Add(grid);
        var listingTab = new TabPage("Lobby details") { BackColor = AppTheme.Surface, Padding = new(10) };
        listingTab.Controls.Add(details);
        // Establish a caret before the first keyboard focus. WinForms otherwise
        // selects the entire read-only report when the tab opens.
        verification.Enter += (_, _) => verification.Select(verification.SelectionStart, 0);
        verificationTab.Controls.Add(verification);
        evidenceTabs.TabPages.Add(listingTab);
        evidenceTabs.TabPages.Add(verificationTab);
        verification.Text =
            "Select a lobby with an advertised SHA-1 and choose Pin before download. After downloading the map in Warcraft, choose Verify pinned file… and select the map.\r\n\r\nAlready have the map? Select a lobby and choose Verify downloaded file… if nothing is pinned.\r\n\r\nLobbyWatch checks only the file you choose. It calculates SHA-1 and SHA-256 and checks that the file stays unchanged. A match does not mark the map as trusted or prove it is safe.";
        var inspector = new TableLayoutPanel
        {
            Name = "ListingEvidence",
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = AppTheme.Surface,
            Padding = new(8, 4, 8, 6),
        };
        inspector.ColumnStyles.Add(new(SizeType.Percent, 100));
        inspector.RowStyles.Add(new(SizeType.AutoSize));
        inspector.RowStyles.Add(new(SizeType.AutoSize));
        inspector.RowStyles.Add(new(SizeType.Percent, 100));
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = Padding.Empty,
        };
        actions.Controls.AddRange([pin, verify, clearPin, copy]);
        pinStatus.Visible = clearPin.Visible = false;
        inspector.Controls.Add(actions, 0, 0);
        inspector.Controls.Add(pinStatus, 0, 1);
        inspector.Controls.Add(evidenceTabs, 0, 2);
        var split = new WardSplit(stacked: true, label: "Resize listings and evidence")
        {
            Name = "ListingsSplit",
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            PreferredFirstSize = room =>
                GridPaneHeight(grid, gridCard, (int)(room * 0.55) + grid.RowTemplate.Height / 2),
            FirstMinimum = grid.ColumnHeadersHeight + grid.RowTemplate.Height * 2 + gridCard.Padding.Vertical,
            SecondMinimum = AppTheme.Body.Height * 10,
        };
        split.SetPanes(gridCard, inspector);
        layout.Controls.Add(split, 0, 3);
        Controls.Add(layout);
        AppTheme.Window(this);
        AppTheme.Apply(this);
        filter.TextChanged += (_, _) => TryRefreshRows(filterChanged: true);
        timer.Tick += (_, _) =>
        {
            if (Visible)
                RefreshTick();
        };
        Shown += (_, _) =>
        {
            timer.Start();
            TryRefreshRows();
        };
        VisibleChanged += (_, _) =>
            observer.IdentityEnabled = Visible ? this.identityAllowed && enabled.Checked : previousIdentityEnabled;
        FormClosing += (_, _) => closing.Cancel();
    }

    void PositionVerdictColumn()
    {
        if (verdictColumn == null)
            return;
        verdictColumn.Visible = presentation.LobbyRows != LobbyRowPlacement.Off;
        if (!verdictColumn.Visible)
            return;
        var anchor = grid
            .Columns.Cast<DataGridViewColumn>()
            .Single(c =>
                c.DataPropertyName
                == (presentation.LobbyRows == LobbyRowPlacement.AfterPing ? nameof(Row.Ping) : nameof(Row.Lobby))
            );
        int index = anchor.DisplayIndex - (verdictColumn.DisplayIndex < anchor.DisplayIndex ? 1 : 0);
        verdictColumn.DisplayIndex = presentation.LobbyRows == LobbyRowPlacement.AfterPing ? index + 1 : index;
    }

    internal void UpdatePreferences(bool identityAllowed, bool followAllowed, PresentationSettings presentation)
    {
        bool identityPermissionChanged = this.identityAllowed != identityAllowed;
        this.identityAllowed = identityAllowed;
        this.presentation = presentation;
        PositionVerdictColumn();
        if (!identityAllowed)
            proofs.Clear();
        previousIdentityEnabled = identityAllowed;
        resolveIdentities.Enabled = identityAllowed;
        if (identityPermissionChanged)
            resolveIdentities.Checked = identityAllowed;
        follow.Enabled = followAllowed;
        if (!followAllowed)
            follow.Checked = false;
        observer.IdentityEnabled = Visible ? identityAllowed && resolveIdentities.Checked : previousIdentityEnabled;
        TryRefreshRows();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !resourcesDisposed)
        {
            resourcesDisposed = true;
            closing.Cancel();
            timer.Stop();
            timer.Dispose();
            observer.IdentityEnabled = previousIdentityEnabled;
            viewEvidence.Clear();
            nextEvidence.Clear();
            if (!verifying)
                closing.Dispose();
        }
        base.Dispose(disposing);
    }

    static string Bytes(long value) =>
        value switch
        {
            < 1024 => $"{value:N0} B",
            < 1048576 => $"{value / 1024d:0.0} KiB",
            _ => $"{value / 1048576d:0.00} MiB",
        };

    ListingAssociation? LiveSelectedAssociation()
    {
        if (grid.CurrentRow?.DataBoundItem is not Row row)
            return null;
        // Actions use a fresh snapshot, not the object used to bind the grid.
        return observer.Listings.FirstOrDefault(x => Row.KeyFor(x.Listing) == row.Key);
    }

    static bool CanCapture(ListingAssociation? item)
    {
        if (
            item?.Sha1 is not { Length: 40 } hash
            || !hash.All(char.IsAsciiHexDigit)
            || item.EvidenceUtc is not { } observed
            || observed == default
            || observed > DateTimeOffset.UtcNow
            || string.IsNullOrWhiteSpace(item.Listing.ConnectionId)
            || item.Listing.Id < 0
            || item.Listing.Generation < 0
            || string.IsNullOrWhiteSpace(item.Listing.Host)
            || !PathPolicy.IsMap(item.Listing.MapFile)
        )
            return false;
        return true;
    }

    AdvertisedMapReference? Reference(ListingAssociation? item)
    {
        if (item == null || !CanCapture(item))
            return null;
        var expected = lookup?.Invoke(item.Sha1!)?.Matches.Select(match => match.Sha256).ToArray();
        if (expected is { Length: > 128 })
            throw new InvalidOperationException(
                "This SHA-1 has more than 128 known file identities; no incomplete candidate set was pinned."
            );
        if (expected?.Any(hash => hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigit)) == true)
            throw new InvalidDataException("The prior file identities contain an invalid SHA-256; no pin was created.");
        return new(
            item.Listing.ConnectionId,
            item.Listing.Id,
            item.Listing.Generation,
            item.Listing.MapFile,
            item.Listing.Host,
            item.Sha1!,
            item.EvidenceUtc!.Value,
            item.NativeBindingVerified,
            expected,
            item.NativeBinding?.Profile
        );
    }

    bool IsCurrent(AdvertisedMapReference reference) =>
        observer.Listings.Any(x =>
            x.Listing.ConnectionId == reference.ConnectionId
            && x.Listing.Id == reference.ListingId
            && x.Listing.Generation == reference.Generation
            && string.Equals(x.Sha1, reference.Sha1, StringComparison.OrdinalIgnoreCase)
            && x.NativeBindingVerified == reference.NativeBindingVerified
        );

    internal override void RefreshTick()
    {
        if (!paused)
            TryRefreshRows();
    }

    void TryRefreshRows(bool filterChanged = false)
    {
        if (IsDisposed || closing.IsCancellationRequested)
            return;
        try
        {
            if (paused)
            {
                if (filterChanged)
                    RenderListings(frozenListings, null);
                else
                {
                    RefreshDetails();
                    RefreshPinStatus();
                }
            }
            else
                RefreshRows(observer.Listings, observer.Selected);
        }
        catch (Exception error)
        {
            pin.Enabled = false;
            status.ShowFacts("List refresh unavailable", "", "");
            status.SetDetail(0, error.Message);
            RefreshPinStatus();
        }
    }

    internal void RefreshRows(IEnumerable<ListingAssociation> listings, SelectedListing? selectedInGame)
    {
        if (!paused)
            RenderListings(listings, selectedInGame);
    }

    void RenderListings(IEnumerable<ListingAssociation> listings, SelectedListing? selectedInGame)
    {
        RowKey? selected = (grid.CurrentRow?.DataBoundItem as Row)?.Key;
        // Reuse the staging storage and publish evidence only after all rows are built.
        var rows = BuildRows(listings, nextEvidence);
        (viewEvidence, nextEvidence) = (nextEvidence, viewEvidence);
        BindRows(rows, selected);
        if (verdictColumn is { Visible: true } column)
            foreach (DataGridViewRow gridRow in grid.Rows)
                if (
                    gridRow.DataBoundItem is Row row
                    && viewEvidence.Marks.GetValueOrDefault(row.Key) != nextEvidence.Marks.GetValueOrDefault(row.Key)
                )
                    grid.InvalidateCell(column.Index, gridRow.Index);
        FollowHighlight(selectedInGame);
        RefreshDetails();
        RefreshPinStatus();
        status.ShowFacts(
            observer.Connected ? observer.TransportLabel + " connected" : "Waiting for connection",
            rows.Length.ToString(),
            "Game broadcasts only"
        );
        status.SetDetail(
            2,
            $"{observer.IdentityDetail}\n{observer.BrowserViewportDetail}\nMemory requested: socket {Bytes(observer.DiscoveryAttemptedBytes)}; listings {Bytes(observer.IdentityAttemptedBytes)}. Read: {Bytes(observer.DiscoveryBytes)} / {Bytes(observer.IdentityBytes)}."
                + "\nIncludes maps you have not downloaded. Selecting a row here turns off Follow Warcraft highlight."
        );
    }

    Row[] BuildRows(IEnumerable<ListingAssociation> listings, ListingEvidence evidence)
    {
        evidence.Clear();
        var rows = new List<Row>();
        string search = filter.Text;
        // Share work only within this refresh. Local knowledge and retryable errors can change on the next tick.
        Dictionary<string, LocalKnowledge>? lookups = null;
        foreach (var item in listings.OrderBy(x => x.Listing.Id).ThenBy(x => x.Listing.Generation))
        {
            var listing = item.Listing;
            evidence.Listings[Row.KeyFor(listing)] = item;
            if (Row.CreateIfMatches(item, search) is not { } row)
                continue;
            LocalKnowledge local = default;
            if (item.Sha1 is { } hash && lookup != null)
            {
                lookups ??= new(StringComparer.OrdinalIgnoreCase);
                if (!lookups.TryGetValue(hash, out local))
                {
                    try
                    {
                        local = new(lookup(hash), null);
                    }
                    catch (Exception error)
                    {
                        local = new(null, "Prior local knowledge unavailable: " + error.Message);
                    }
                    lookups.Add(hash, local);
                }
            }
            evidence.Knowledge[row.Key] = local;
            var prior = local.Reputation;
            var flags =
                prior != null && item.NativeBindingVerified && resolveFlags != null
                    ? resolveFlags(listing.MapFile, item.Sha1!, listing.MapName)
                    : MapFlags.None;
            var compact = prior == null ? null : CompactMapStatus.From(Present(prior), flags: flags);
            string known = "";
            if (compact?.Caption is { } caption)
                known = item.NativeBindingVerified ? caption : "Candidate · " + caption;
            else if (local.Error != null)
                known = "Prior knowledge unavailable";
            else if (item.Sha1 != null && lookup == null)
                known = "Local lookup unavailable in this diagnostic view";
            if (markFor != null && presentation.LobbyRows != LobbyRowPlacement.Off)
            {
                if (!proofs.TryGetValue(row.Key, out var proof))
                    proofs[row.Key] = proof = new();
                var mark = markFor(item, proof);
                evidence.Marks[row.Key] = mark;
                row = row with { Verdict = mark.Label };
            }
            rows.Add(
                row with
                {
                    Known = known,
                    Suspicious = compact?.Suspicious == true,
                    Hosting = hostingFor?.Invoke(listing.Host) ?? default,
                }
            );
        }
        foreach (var key in proofs.Keys.Where(k => !evidence.Marks.ContainsKey(k)).ToArray())
            proofs.Remove(key);
        return rows.ToArray();
    }

    void BindRows(Row[] next, RowKey? selected)
    {
        if (displayed.SequenceEqual(next))
            return;
        rebinding = true;
        try
        {
            displayed = next;
            // The game re-sends this list constantly. Only the rows that
            // differ are touched; the selection and scroll position stay.
            grid.SyncRows(shownRows, next, row => row.Key);
            // Clear the selection when the selected game leaves the list.
            if (selected != null && !next.Any(row => row.Key == selected))
            {
                grid.ClearSelection();
                grid.CurrentCell = null;
            }
        }
        finally
        {
            rebinding = false;
        }
    }

    void FollowHighlight(SelectedListing? selectedInGame)
    {
        if (!follow.Checked || selectedInGame == null)
            return;
        var key = Row.KeyFor(selectedInGame.Listing);
        var match = grid
            .Rows.Cast<DataGridViewRow>()
            .FirstOrDefault(row => row.DataBoundItem is Row view && view.Key == key);
        if (match == null || match == grid.CurrentRow)
            return;
        rebinding = true;
        try
        {
            grid.CurrentCell = match.Cells[0];
        }
        finally
        {
            rebinding = false;
        }
    }

    void RefreshDetails()
    {
        if (grid.CurrentRow?.DataBoundItem is not Row row || !viewEvidence.Listings.TryGetValue(row.Key, out var item))
        {
            copy.Enabled = false;
            pin.Enabled = false;
            verify.Enabled = !verifying && pinned != null && acceptVerification != null && evidenceDirectory != null;
            ShowDetails(
                null,
                displayed.Length == 0
                    ? "Open Custom Games in Warcraft to see lobbies here. LobbyWatch can read map hashes only on supported versions of Warcraft."
                    : "Highlight a lobby in Warcraft or select a row here. You can do this before downloading the map."
            );
            return;
        }
        copy.Enabled = true;
        var local = viewEvidence.Knowledge.GetValueOrDefault(row.Key);
        bool available = CanCapture(item) && local.Error == null;
        pin.Enabled = !verifying && available && evidenceDirectory != null;
        verify.Enabled =
            !verifying && (pinned != null || available) && acceptVerification != null && evidenceDirectory != null;
        var text = new StringBuilder();
        text.AppendLine($"Listing {item.Listing.Id} · {Row.DisplayText(item.Listing.Name)}");
        text.AppendLine($"Host: {Row.DisplayText(item.Listing.Host)}");
        text.AppendLine("Listing: " + Row.ActivityText(item.Listing.Activity));
        if (row.Hosting.Detail.Length > 0)
            text.AppendLine(row.Hosting.Detail);
        // A hash that is not bound to this listing is not this listing's hash:
        // the report is then built from the file name alone.
        if (
            resolveFiles?.Invoke(
                item.Listing.MapFile,
                item.NativeBindingVerified ? item.Sha1 ?? "" : "",
                item.Listing.MapName
            )
                is { } files
            && !ReferenceEquals(files, MapIdentityReport.Empty)
        )
        {
            foreach (string flag in MapFlagText.Labels(MapFlagText.Primary(files.Flags)))
                text.AppendLine("Warning: " + flag);
            text.AppendLine();
            text.AppendLine(files.Describe("\r\n"));
            text.AppendLine();
        }
        else
        {
            text.AppendLine("Advertised file name: " + Row.DisplayText(MapFileNames.Leaf(item.Listing.MapFile)));
            text.AppendLine($"Advertised SHA-1: {item.Sha1 ?? "Unavailable"}");
        }
        text.AppendLine(item.Detail);
        text.AppendLine($"Hash linked to this listing: {(item.NativeBindingVerified ? "Confirmed" : "Unconfirmed")}");
        text.AppendLine(
            $"Listing generation: {item.Listing.Generation} · Connection: {Row.DisplayText(item.Listing.ConnectionId)}"
        );
        if (item.NativeBinding is { } binding)
            text.AppendLine($"Build profile: {Row.DisplayText(binding.Profile)}");
        text.AppendLine($"Last listing update: {item.Listing.LastSeenUtc.LocalDateTime:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine(
            $"Hash read: {item.EvidenceUtc?.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss") ?? "Unavailable"}"
        );
        if (local.Error is { } error)
            text.AppendLine(error);
        if (local.Reputation is { } prior)
        {
            text.AppendLine();
            text.AppendLine(prior.Summary);
            text.AppendLine(prior.Scope);
            foreach (var known in prior.Matches.Take(10))
            {
                text.AppendLine();
                text.AppendLine($"SHA-256: {known.Sha256}");
                text.AppendLine(known.Label + ": " + known.Detail);
                if (known.ScanVerdict != null)
                    text.AppendLine(
                        $"Saved scan: {known.ScanVerdict} · {known.ScanCoverage} · {known.ScannedUtc?.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
                    );
                if (known.OfficialSource?.Source is { Length: > 0 } source)
                    text.AppendLine("Publisher source: " + source);
                foreach (var entry in known.CatalogEntries)
                    text.AppendLine(
                        $"Catalog: {Row.DisplayText(entry.Name)} {Row.DisplayText(entry.Version)} · {entry.Classification}\r\nSource: {entry.Source}"
                    );
            }
            if (prior.Matches.Count > 10)
                text.AppendLine(
                    $"{prior.Matches.Count - 10} additional SHA-256 identities omitted from this view; no single identity selected."
                );
        }
        text.AppendLine();
        text.AppendLine(
            "Check the downloaded file separately. The result applies to the listing at the time it was saved. A matching hash alone cannot prove the map is safe."
        );
        ShowDetails(row.Key, GameText.Plain(text.ToString()));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    void ShowDetails(RowKey? key, string value)
    {
        bool sameListing = key != null && key == detailsKey;
        detailsKey = key;
        if (details.Text == value)
            return;
        if (!sameListing || !details.IsHandleCreated)
        {
            details.Text = value;
            return;
        }

        // Replacing the native edit text scrolls it to the start. The observation
        // clock can also change length above a selection, so keep its line and column.
        const int WM_SETREDRAW = 0x000B,
            EM_GETFIRSTVISIBLELINE = 0x00CE,
            EM_LINESCROLL = 0x00B6;
        int FirstLine() => (int)SendMessage(details.Handle, EM_GETFIRSTVISIBLELINE, 0, 0);
        int top = FirstLine();
        int start = details.SelectionStart;
        int line = details.GetLineFromCharIndex(start);
        int column = start - details.GetFirstCharIndexFromLine(line);
        string selected = details.SelectedText;
        bool redraw = details.Visible;
        if (redraw)
            SendMessage(details.Handle, WM_SETREDRAW, 0, 0);
        try
        {
            details.Text = value;
            int first = details.GetFirstCharIndexFromLine(line);
            int position = first + column;
            if (
                first >= 0
                && position <= value.Length
                && value.AsSpan(position).StartsWith(selected, StringComparison.Ordinal)
            )
                details.Select(position, selected.Length);
            int delta = top - FirstLine();
            if (delta != 0)
                SendMessage(details.Handle, EM_LINESCROLL, 0, delta);
        }
        finally
        {
            if (redraw)
            {
                SendMessage(details.Handle, WM_SETREDRAW, 1, 0);
                details.Invalidate();
            }
        }
    }

    void RefreshPinStatus()
    {
        verify.Text = pinned == null ? "Verify downloaded file…" : "Verify pinned file…";
        pinStatus.SetVisible(pinned != null);
        clearPin.SetVisible(pinned != null);
        clearPin.Enabled = pinned != null && !verifying;
        int knownCount = pinned?.KnownSha256?.Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 0;
        string known = knownCount switch
        {
            0 => "No known SHA-256 hash was saved.",
            1 => "One known SHA-256 hash was saved.",
            _ => $"{knownCount} possible SHA-256 hashes saved. Check the file to see which one matches.",
        };
        if (pinned == null)
        {
            pinStatus.ShowFacts("No saved pin", "", "", "");
            pinStatus.SetDetail(
                0,
                "Pin a lobby before downloading to save its advertised hash for a later file check."
            );
            return;
        }
        string name = "Pinned " + Row.DisplayText(MapFileNames.Leaf(pinned.MapFile));
        pinStatus.ShowFacts(
            name,
            pinned.ListingId.ToString(),
            $"{pinSavedUtc?.LocalDateTime:HH:mm:ss}",
            IsCurrent(pinned) ? "Matches" : "Changed or unavailable"
        );
        pinStatus.SetDetail(0, name + "\nHistorical snapshot. " + known);
        pinStatus.SetDetail(1, $"Listing {pinned.ListingId}, generation {pinned.Generation}");
    }

    void PinSelected()
    {
        if (verifying || evidenceDirectory == null || closing.IsCancellationRequested)
            return;
        try
        {
            var captured = Reference(LiveSelectedAssociation());
            if (captured == null)
            {
                TryRefreshRows();
                return;
            }
            DateTimeOffset savedUtc = DateTimeOffset.UtcNow;
            string path = SavePin(captured, savedUtc, evidenceDirectory);
            pinned = captured;
            pinReceipt = path;
            pinSavedUtc = savedUtc;
            RefreshDetails();
            RefreshPinStatus();
        }
        catch (Exception error)
        {
            MessageBox.Show(this, "The advertisement could not be pinned: " + error.Message, Text);
        }
    }

    static string SavePin(AdvertisedMapReference reference, DateTimeOffset savedUtc, string directory)
    {
        Directory.CreateDirectory(directory);
        string identifier = Guid.NewGuid().ToString("N");
        string output = Path.Combine(
            directory,
            $"listing-pin-{savedUtc.UtcDateTime:yyyyMMddTHHmmssfffZ}-{identifier}.json"
        );
        string temporary = Path.Combine(directory, ".listing-pin-" + identifier + ".partial");
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(
                LobbyWatch.Json.Write(
                    new
                    {
                        schema_version = 1,
                        kind = "wc3_listing_advertisement_pin",
                        pinned_utc = savedUtc,
                        advertisement = reference,
                        scope = "Historical listing advertisement saved by the explicit pin action for comparison with a later selected file. This receipt neither starts a download nor proves when or whether a download occurred.",
                    }
                ) + "\n"
            );
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(true);
            }
            File.Move(temporary, output, false);
            return output;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    async Task VerifySelected()
    {
        if (verifying || closing.IsCancellationRequested || acceptVerification == null || evidenceDirectory == null)
            return;
        AdvertisedMapReference? captured;
        try
        {
            captured = pinned ?? Reference(LiveSelectedAssociation());
        }
        catch (Exception error)
        {
            MessageBox.Show(this, "Known file identities could not be captured: " + error.Message, Text);
            return;
        }
        if (captured == null)
        {
            TryRefreshRows();
            return;
        }
        string? capturedPinReceipt = pinned == null ? null : pinReceipt;
        // Deliberately do not initialize the picker from the advertised path.
        using var picker = new OpenFileDialog
        {
            Filter = "Warcraft III maps|*.w3x;*.w3m",
            CheckFileExists = true,
            Title = $"Choose a local map for captured listing {captured.ListingId}, generation {captured.Generation}",
        };
        if (
            captured.NativeBindingVerified
            && resolveFiles?.Invoke(captured.MapFile, captured.Sha1, "").Match is { } local
        )
        {
            picker.InitialDirectory = Path.GetDirectoryName(local.Path);
            picker.FileName = Path.GetFileName(local.Path);
        }
        if (picker.ShowDialog(this) != DialogResult.OK || closing.IsCancellationRequested)
            return;
        verifying = true;
        verify.Enabled = false;
        pin.Enabled = false;
        clearPin.Enabled = false;
        evidenceTabs.SelectedTab = verificationTab;
        verification.Text =
            $"Hashing your selected file…\r\n{picker.FileName}\r\n\r\nCaptured listing {captured.ListingId}, generation {captured.Generation}. Closing this window cancels verification.";
        CancellationToken token = closing.Token;
        try
        {
            var result = await ListingFileVerifier.VerifyAsync(captured, picker.FileName, token);
            token.ThrowIfCancellationRequested();
            string? saved = null;
            var notices = new List<string>();
            try
            {
                saved = ListingFileVerifier.SaveEvidence(result, evidenceDirectory);
            }
            catch (Exception error)
            {
                notices.Add("Evidence could not be saved: " + error.Message);
            }
            try
            {
                acceptVerification(result);
            }
            catch (Exception error)
            {
                notices.Add("Local fingerprint could not be recorded: " + error.Message);
            }
            string outcome = result.Status switch
            {
                ListingFileVerificationStatus.Mismatch => "SHA-1 mismatch: different file bytes",
                ListingFileVerificationStatus.KnownIdentityMismatch =>
                    "SHA-1 matches, but SHA-256 differs from every pinned known identity",
                _ when result.KnownIdentityMatched == true =>
                    "Selected file matches the advertised SHA-1 and a pinned SHA-256 identity",
                _ => "SHA-1 matches the advertisement; no known SHA-256 identity was pinned",
            };
            verification.Text =
                outcome
                + $"\r\n\r\nSelected file: {result.Fingerprint.Path}\r\nSHA-1: {result.Fingerprint.Sha1}\r\nSHA-256: {result.Fingerprint.Sha256}"
                + $"\r\nAdvertised SHA-1: {captured.Sha1}\r\nListing: {captured.ListingId} · generation {captured.Generation} · connection {captured.ConnectionId}"
                + $"\r\nPinned known SHA-256 candidates: {result.KnownIdentityCandidates}"
                + (captured.KnownSha256 is { Length: > 0 } expected ? "\r\n" + string.Join("\r\n", expected) : "")
                + $"\r\nAdvertisement observed: {captured.ObservedUtc:O}\r\nFile checked: {result.CompletedUtc:O}\r\n\r\n{result.Scope}"
                + (
                    IsCurrent(captured)
                        ? ""
                        : "\r\n\r\nThe captured advertisement is no longer current; this result applies only to the saved snapshot."
                )
                + (
                    capturedPinReceipt == null
                        ? "\r\n\r\nNo pre-download pin was used; the advertisement was captured when this file check was requested."
                        : "\r\n\r\nPre-download pin receipt: " + capturedPinReceipt
                )
                + (saved == null ? "" : "\r\nVerification evidence saved: " + saved)
                + (notices.Count == 0 ? "" : "\r\n\r\n" + string.Join("\r\n", notices));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!IsDisposed)
                verification.Text = "Verification cancelled; no new result accepted.";
        }
        catch (Exception error)
        {
            if (!IsDisposed)
                verification.Text =
                    "Verification unavailable: "
                    + error.Message
                    + "\r\nNo listing match was accepted. Retry after the download has finished and closed its file.";
        }
        finally
        {
            verifying = false;
            if (IsDisposed)
                closing.Dispose();
            else
                TryRefreshRows();
        }
    }
}
