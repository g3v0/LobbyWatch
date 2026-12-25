using System.Diagnostics;
using System.Text.Json;
using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    const string LongFooterFeed =
        "Connection needs confirmation. Open Warcraft III, go to Custom Games and highlight a lobby. "
        + "The game feed will resume after the connection is confirmed. Automatic checks are paused while the game connection is retrying.";

    static ListingAssociation[] FixtureListings(int offset, int count)
    {
        var now = DateTimeOffset.UtcNow;
        return Enumerable
            .Range(offset, count)
            .Select(i => new ListingAssociation(
                new GameListing(
                    i,
                    "Sample Lobby " + i,
                    "Sample map",
                    "Sample.w3x",
                    "SampleHost",
                    2,
                    4,
                    8,
                    now,
                    now,
                    "sample",
                    1
                ),
                AssociationStatus.Missing,
                null,
                "No hash was available for this listing.",
                null
            ))
            .ToArray();
    }

    // A fresh, paused list follows a different resize path from an already
    // embedded workspace. Check both with the vertical scrollbar present.
    static void CheckPausedListingWidths(string state, Action<bool, string> check)
    {
        using var owner = new MainForm(true, state, false);
        owner.Show();
        ((Button)owner.Controls.Find("MenuAction.Recent", true).Single()).PerformClick();
        ((CheckBox)owner.Controls.Find("AdvancedMode", true).Single()).Checked = true;
        ((Button)owner.Controls.Find("MenuAction.Listings", true).Single()).PerformClick();
        var page = (ListingsForm)owner.DiagnosticWorkspace("Listings")!;
        var grid = Descendants(page).OfType<WardGrid>().Single();
        page.RefreshRows(FixtureListings(1, 12), null);
        grid.CurrentCell = grid.Rows[6].Cells[0];
        grid.DiagnosticClickCell(0, 6);
        grid.FirstDisplayedScrollingRowIndex = 5;
        ((Button)page.Controls.Find("PauseListings", true).Single()).PerformClick();
        owner.Size = owner.MinimumSize;
        grid.FirstDisplayedScrollingRowIndex = 5;
        CheckListingWidths(grid, check);
    }

    static void CheckListingWidths(DataGridView grid, Action<bool, string> check)
    {
        foreach (DataGridViewColumn column in grid.Columns)
        {
            int visible = grid.GetColumnDisplayRectangle(column.Index, true).Width;
            int header = column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, false);
            check(
                visible == column.Width && column.Width >= header,
                $"Minimum Custom games width: {column.HeaderText} needs {header}px, width {column.Width}px, visible {visible}px, grid {grid.ClientSize.Width}px, columns {grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible)}px"
            );
        }
    }

    static void CheckListingUpdates(ListingsForm page, Action<bool, string> check)
    {
        var grid = Descendants(page).OfType<WardGrid>().Single();
        var follow = Descendants(page).OfType<CheckBox>().Single(c => c.Text == "Follow Warcraft highlight");
        follow.Checked = true;
        var initial = FixtureListings(0, 90);
        page.RefreshRows(initial, new(initial[0].Listing, DateTimeOffset.UtcNow));
        var window = (Form)page.TopLevelControl!;
        var size = window.Size;
        window.Size = window.MinimumSize;
        CheckListingWidths(grid, check);
        window.Size = size;
        grid.CurrentCell = grid.Rows[52].Cells[0];
        grid.DiagnosticClickCell(0, 52);
        grid.FirstDisplayedScrollingRowIndex = 50;
        var source = grid.DataSource;
        DataGridViewColumn Column(string name) =>
            grid.Columns.Cast<DataGridViewColumn>().Single(c => c.DataPropertyName == name);
        var mark = Column(nameof(ListingDisplayRow.Verdict));
        check(
            new[] { mark, Column(nameof(ListingDisplayRow.Ping)), Column(nameof(ListingDisplayRow.Association)) }.All(
                c => c.Width >= c.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, false)
            ),
            "The verdict, ping and association headers fit beside the lobby names"
        );
        check(
            mark.Visible && mark.DisplayIndex + 1 == Column(nameof(ListingDisplayRow.Lobby)).DisplayIndex,
            "Lobby marks start beside the lobby name in LobbyWatch"
        );
        var options = new PresentationSettings { LobbyRows = LobbyRowPlacement.AfterPing };
        page.UpdatePreferences(true, true, options);
        check(
            mark.DisplayIndex == Column(nameof(ListingDisplayRow.Ping)).DisplayIndex + 1,
            "The verdict column moves after Ping"
        );
        options.LobbyRows = LobbyRowPlacement.Off;
        page.UpdatePreferences(true, true, options);
        check(!mark.Visible, "Turning marks off hides their column");
        options.LobbyRows = LobbyRowPlacement.BeforeGameName;
        page.UpdatePreferences(true, true, options);
        page.RefreshRows(initial, null);
        grid.CurrentCell = grid.Rows[52].Cells[0];
        grid.FirstDisplayedScrollingRowIndex = 50;
        int top = ((ListingDisplayRow)grid.Rows[grid.FirstDisplayedScrollingRowIndex].DataBoundItem!).Id;
        for (int i = 1; i <= 20; i++)
        {
            var rows = FixtureListings(i, 90);
            page.RefreshRows(rows, new(rows[0].Listing, DateTimeOffset.UtcNow));
            check(
                ReferenceEquals(source, grid.DataSource)
                    && ((ListingDisplayRow?)grid.CurrentRow?.DataBoundItem)?.Id == 52
                    && ((ListingDisplayRow)grid.Rows[grid.FirstDisplayedScrollingRowIndex].DataBoundItem!).Id == top,
                "manual listing selection and scroll anchor survive update " + i
            );
        }
        var pause = (Button)page.Controls.Find("PauseListings", true).Single();
        pause.PerformClick();
        page.RefreshRows([], null);
        check(grid.Rows.Count == 90 && pause.Text == "Resume view", "paused listing view retains its rows");
        pause.PerformClick();
        CheckListingDetails(page, grid, check);
    }

    static void CheckListingDetails(ListingsForm page, WardGrid grid, Action<bool, string> check)
    {
        var details = Descendants(page)
            .OfType<TabPage>()
            .Single(tab => tab.Text == "Lobby details")
            .Controls.OfType<TextBox>()
            .Single();
        int TopLine() =>
            (int)SendWindowMessage(
                details.Handle,
                0x00CE /* EM_GETFIRSTVISIBLELINE */
                ,
                0,
                0
            );
        var rows = FixtureListings(999, 2);
        string evidence = string.Join("\r\n", Enumerable.Range(1, 50).Select(i => $"Fixture evidence line {i}"));
        rows[0] = rows[0] with { Detail = evidence };
        rows[1] = rows[1] with { Detail = evidence };
        page.RefreshRows(rows, null);
        grid.CurrentCell = grid.Rows[1].Cells[0];
        var id = grid
            .Columns.Cast<DataGridViewColumn>()
            .Single(c => c.DataPropertyName == nameof(ListingDisplayRow.Id));
        int needed = id.GetPreferredWidth(DataGridViewAutoSizeColumnMode.AllCellsExceptHeader, false);
        check(id.Width >= needed, $"Three- and four-digit IDs fit by default ({id.Width}px, needs {needed}px)");
        const string selection = "Fixture evidence line 16";
        details.Focus();
        details.Select(details.Text.IndexOf(selection, StringComparison.Ordinal), selection.Length);
        SendWindowMessage(
            details.Handle,
            0x00B6 /* EM_LINESCROLL */
            ,
            0,
            20 - TopLine()
        );
        check(TopLine() == 20, "The advertised listing is scrolled into the evidence");
        foreach (int seconds in new[] { 9, 10, 59, 60, 61 })
        {
            var listing = rows[1].Listing;
            rows[1] = rows[1] with
            {
                Listing = listing with { LastSeenUtc = listing.FirstSeenUtc.AddSeconds(seconds) },
            };
            page.RefreshRows(rows, null);
            check(
                TopLine() == 20
                    && details.SelectedText == selection
                    && details.Text.Contains(ListingDisplayRow.ActivityText(rows[1].Listing.Activity)),
                $"Updating the same advertisement at {seconds}s keeps line 20 and selected evidence (line {TopLine()}, selection '{details.SelectedText}')"
            );
        }
        grid.CurrentCell = grid.Rows[0].Cells[0];
        check(
            TopLine() == 0 && details.SelectionLength == 0 && details.Text.Contains("Listing 999 "),
            "Selecting another listing starts at the top without the previous selection"
        );
        grid.Focus();
        SendWindowMessage(
            details.Handle,
            0x00B6 /* EM_LINESCROLL */
            ,
            0,
            12
        );
        rows[0] = rows[0] with { Sha1 = new string('a', 40), Status = AssociationStatus.Candidate };
        page.RefreshRows(rows, null);
        check(
            TopLine() == 12
                && details.Text.Contains("No previously hashed local file")
                && !details.Text.Contains(rows[0].Sha1!),
            $"A candidate lookup updates the unfocused details without claiming an advertised hash or moving line 12 (line {TopLine()})"
        );
    }

    static void CheckListingLookupWork(Action<bool, string> check)
    {
        using var observer = new MenuObserver(MenuTransports.Create(MenuTransportKind.Disabled));
        string shared = new('a', 40),
            other = new('b', 40),
            filtered = new('c', 40);
        var calls = new List<string>();
        bool knownCheat = false,
            unavailable = false;
        using var page = new ListingsForm(observer, hash =>
        {
            calls.Add(hash);
            if (unavailable && hash == other)
                throw new IOException("Fixture lookup unavailable");
            return new(
                hash,
                knownCheat && hash == shared
                    ?
                    [
                        new(
                            new string('d', 64),
                            MapReputationKind.KnownCheat,
                            "Known cheat",
                            "Fixture lookup result",
                            null,
                            null,
                            null,
                            null,
                            []
                        ),
                    ]
                    : []
            );
        });
        page.ShowInTaskbar = false;
        page.Size = page.MinimumSize;
        page.Show();
        Application.DoEvents();
        var filter = Descendants(page).OfType<TextBox>().Single(box => box.PlaceholderText == "Filter lobby or map");
        var grid = Descendants(page).OfType<WardGrid>().Single();
        filter.Text = "Visible sample lobby";
        var listings = FixtureListings(0, 90)
            .Select(
                (item, i) =>
                    item with
                    {
                        Listing = item.Listing with
                        {
                            Name = (i < 10 ? "Visible sample lobby " : "Filtered sample lobby ") + i,
                        },
                        Status = AssociationStatus.Candidate,
                        EvidenceUtc = item.Listing.LastSeenUtc,
                        Sha1 = i switch
                        {
                            < 8 => shared,
                            < 10 => other,
                            _ => filtered,
                        },
                    }
            )
            .ToArray();
        ListingDisplayRow[] Rows() =>
            grid.Rows.Cast<DataGridViewRow>().Select(row => (ListingDisplayRow)row.DataBoundItem!).ToArray();
        bool LookedUpVisibleDigests() => calls.Count == 2 && calls.Contains(shared) && calls.Contains(other);
        page.RefreshRows(listings, null);
        check(
            LookedUpVisibleDigests(),
            $"A filtered 90-listing refresh looks up each visible digest once (observed {calls.Count} calls)"
        );
        var ids = Rows().Select(row => row.Id).ToArray();
        check(
            ids.SequenceEqual(Enumerable.Range(0, 10)),
            $"Only the ten matching advertisements are bound (row IDs {string.Join(", ", ids)})"
        );

        calls.Clear();
        knownCheat = unavailable = true;
        page.RefreshRows(listings, null);
        check(
            LookedUpVisibleDigests()
                && Rows().Count(row => row.Known.StartsWith("Candidate · Known cheat")) == 8
                && Rows().Count(row => row.Known == "Prior knowledge unavailable") == 2,
            "The next refresh still applies new verdicts and surfaces a failed lookup on every visible row with that digest"
        );

        calls.Clear();
        unavailable = false;
        page.RefreshRows(listings, null);
        check(
            LookedUpVisibleDigests() && Rows().All(row => row.Known != "Prior knowledge unavailable"),
            "A transient digest lookup failure is retried on the next refresh"
        );

        var players = grid
            .Columns.Cast<DataGridViewColumn>()
            .Single(column => column.DataPropertyName == nameof(ListingDisplayRow.Players));
        int headerWidth = players.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, fixedHeight: false);
        check(
            players.Width >= headerWidth
                && grid.Columns.Cast<DataGridViewColumn>()
                    .All(column =>
                        grid.GetColumnDisplayRectangle(column.Index, cutOverflow: true).Width == column.Width
                    ),
            $"Minimum Custom Games width shows the entire Players header and all columns (Players {players.Width}px, needs {headerWidth}px)"
        );
    }

    static void CheckListingRefreshFailure(Action<bool, string> check)
    {
        const string failure = "Fixture listing flags unavailable";
        using var observer = new MenuObserver(MenuTransports.Create(MenuTransportKind.Disabled));
        using var page = new ListingsForm(
            observer,
            hash => new(hash, []),
            resolveFlags: (_, _, _) => throw new IOException(failure)
        );
        page.ShowInTaskbar = false;
        page.Show();
        Application.DoEvents();
        var grid = Descendants(page).OfType<WardGrid>().Single();
        var details = Descendants(page)
            .OfType<TabPage>()
            .Single(tab => tab.Text == "Lobby details")
            .Controls.OfType<TextBox>()
            .Single();
        var filter = Descendants(page).OfType<TextBox>().Single(box => box.PlaceholderText == "Filter lobby or map");
        var previous = FixtureListings(1, 2);
        previous[1] = previous[1] with { Sha1 = new string('a', 40), Status = AssociationStatus.Candidate };
        page.RefreshRows(previous, null);
        grid.CurrentCell = grid.Rows[0].Cells[0];

        var replacement = previous[1] with
        {
            Listing = previous[1].Listing with { Name = "Incomplete replacement" },
            Sha1 = null,
        };
        var unavailable = new IdentityFixture("").Highlighted(IdentityFixture.OtherSha1).Highlight.Association!;
        bool failed = false;
        try
        {
            page.RefreshRows([replacement, unavailable], null);
        }
        catch (IOException error) when (error.Message == failure)
        {
            failed = true;
        }
        check(failed, "The listing refresh encounters a flag failure after building the first row");

        grid.CurrentCell = grid.Rows[1].Cells[0];
        bool retainedDetails =
            details.Text.Contains(previous[1].Listing.Name) && details.Text.Contains("No previously hashed local file");
        ((Button)page.Controls.Find("PauseListings", true).Single()).PerformClick();
        filter.Text = previous[0].Listing.Name;
        bool retainedFilteredRows =
            grid.Rows.Count == 1
            && grid.Rows[0].DataBoundItem is ListingDisplayRow row
            && row.Id == previous[0].Listing.Id;
        check(
            retainedDetails && retainedFilteredRows,
            $"A failed listing refresh keeps the previous details ({retainedDetails}) and paused filter source ({retainedFilteredRows})"
        );
    }

    static MenuMessage FixtureMessage(int i) =>
        new(
            i,
            DateTime.UnixEpoch.AddSeconds(i),
            "Sample",
            "SampleMessage",
            "Sample update " + i,
            "Sample message " + i,
            false,
            false
        );

    static void CheckMessageUpdates(MenuMessagesForm page, Action<bool, string> check)
    {
        var grid = Descendants(page).OfType<WardGrid>().Single();
        var details = Descendants(page).OfType<TextBox>().Single(t => t.Multiline);
        var exitAction = page.Controls.Find("LastExitDetails", true).Single();
        check(
            exitAction.Visible
                && !exitAction.Enabled
                && page.Controls.Find("Last Warcraft exit", true).Single().AccessibleDescription
                    == "No exit recorded yet",
            "Game status explains an empty exit history without enabling an empty report"
        );
        var all = Enumerable.Range(1, 5).Select(FixtureMessage).ToList();
        page.RenderMessages(all);
        grid.CurrentCell = grid.Rows[2].Cells[0];
        grid.DiagnosticClickCell(0, 2);
        string text = details.Text;
        for (int i = 6; i < 26; i++)
        {
            all.Add(FixtureMessage(i));
            page.RenderMessages(all);
            check(
                ((MenuMessage?)grid.CurrentRow?.DataBoundItem)?.Sequence == 3
                    && text.Contains("Sample message 3")
                    && details.Text == text,
                "game status retains selected message and body on arrival " + i
            );
        }
        page.RenderMessages(all.Skip(4).ToArray());
        check(
            grid.CurrentCell == null
                && details.Text.Contains(text)
                && details.Text.Contains("no longer in the retained history"),
            "retired message remains readable and clearly identified"
        );
        grid.CurrentCell = grid.Rows[0].Cells[0];
        check(
            details.Text.Contains("Sample message 25") && !details.Text.Contains("no longer"),
            "selecting a new message releases the retained body"
        );
        var exitTime = DateTime.UnixEpoch.AddDays(10);
        string copied = WardEvidence.PlainText(
            MenuMessagesForm.ExitDetails(
                new(
                    exitTime,
                    [
                        new(exitTime.AddSeconds(-1), ShutdownStep.CloseAcknowledged),
                        new(exitTime, ShutdownStep.ExitObserved),
                        new(exitTime.AddMilliseconds(50), ShutdownStep.TrackingStopped),
                    ],
                    false
                )
            )
        );
        check(
            copied.Contains("Socket close acknowledged")
                && copied.Contains("Stopped tracking lobby overlay icons")
                && copied.Contains(exitTime.ToLocalTime().ToString("HH:mm:ss.fff"))
                && !copied.Contains("Sample message"),
            "the copyable exit report uses local time and omits the message buffer"
        );
    }

    sealed record DragSample(
        string Split,
        int Moves,
        int Layouts,
        int GripPaints,
        int PanePaints,
        double MeanMoveMs,
        double MaxMoveMs
    );

    // Exercise the actual grip without native mouse input or a column drag.
    static DragSample CheckWorkspaceDivider(MainForm host, string name, bool stacked, Action<bool, string> check)
    {
        var split = (WardSplit)host.Controls.Find(name, true).Single();
        var grip = split.Controls.Cast<Control>().Single(c => c.AccessibleRole == AccessibleRole.Separator);
        int Position() => stacked ? grip.Top : grip.Left;
        int Remaining() => stacked ? split.ClientSize.Height - grip.Bottom : split.ClientSize.Width - grip.Right;
        void Press(Keys key) =>
            SendWindowMessage(
                grip.Handle,
                0x0100 /* WM_KEYDOWN */
                ,
                (nint)key,
                0
            );
        int initial = Position();
        check(
            grip.Visible
                && grip.TabStop
                && (stacked ? grip.Width == split.ClientSize.Width : grip.Height == split.ClientSize.Height),
            name + " has a keyboard-accessible grip spanning the panes"
        );
        Press(initial > split.FirstMinimum ? (stacked ? Keys.Up : Keys.Left) : (stacked ? Keys.Down : Keys.Right));
        check(
            Position() != initial
                && Position() >= split.FirstMinimum
                && Remaining() >= split.SecondMinimum
                && host.DiagnosticSettings.Presentation.WorkspaceSplits.GetValueOrDefault(name) == split.Share,
            name
                + " resizes within its limits and remembers its own proportion"
                + $" (first {initial} → {Position()}, minimum {split.FirstMinimum}, remaining {Remaining()}"
                + $", minimum {split.SecondMinimum}, chosen {split.HasChosenShare}, modifiers {Control.ModifierKeys})"
        );
        int target = Position();
        Press(Keys.Home);
        check(
            Position() == initial
                && !split.HasChosenShare
                && !host.DiagnosticSettings.Presentation.WorkspaceSplits.ContainsKey(name),
            name + " resets to its default without a saved override"
        );

        // Send messages to the pane grip alone. No cursor motion or grid capture.
        bool Composited() => (GetWindowLongPtr(split.Handle, -20).ToInt64() & 0x02000000) != 0;
        Size buffer = BufferedGraphicsManager.Current.MaximumBuffer;
        int CursorAt(int position)
        {
            int x = grip.Width / 2,
                y = grip.Height / 2;
            if (stacked)
                y += position - Position();
            else
                x += position - Position();
            return (y << 16) | (x & 0xffff);
        }
        void Down() =>
            SendWindowMessage(
                grip.Handle,
                0x0201 /* WM_LBUTTONDOWN */
                ,
                1,
                CursorAt(initial)
            );
        void Move(int position) =>
            SendWindowMessage(
                grip.Handle,
                0x0200 /* WM_MOUSEMOVE */
                ,
                1,
                CursorAt(position)
            );
        Down();
        check(
            !Composited() && BufferedGraphicsManager.Current.MaximumBuffer == buffer,
            name + " waits for movement before preparing a composed frame"
        );
        Move(target);
        check(
            grip.Capture
                && Composited()
                && Position() == target
                && !host.DiagnosticSettings.Presentation.WorkspaceSplits.ContainsKey(name),
            name + " moves immediately with buffered children and no intermediate save"
        );
        int middle = initial + (target - initial) / 2;
        Move(middle);
        Thread.Sleep(40);
        Application.DoEvents();
        check(Position() == middle && grip.Capture, name + " catches up when the pointer pauses");
        Move(target);
        Move(middle);
        grip.Capture = false;
        Thread.Sleep(40);
        Application.DoEvents();
        check(
            !Composited() && Position() == initial && !split.HasChosenShare,
            name + " discards any pending frame and restores the original size on capture loss"
        );
        check(
            BufferedGraphicsManager.Current.MaximumBuffer == buffer,
            name + " restores the buffer limit after capture loss"
        );

        // Keep input pending. Pumping the queue between moves would hide a drag
        // that never paints until the pointer stops or the button comes up.
        var gripPositions = new HashSet<int>();
        var panePositions = new HashSet<int>();
        int layouts = 0;
        void Painted(object? sender, PaintEventArgs e) =>
            (sender == grip ? gripPositions : panePositions).Add(Position());
        void Moved(object? sender, EventArgs e) => layouts++;
        var watched = Descendants(split).Where(c => c != split && c.Visible).ToArray();
        foreach (var c in watched)
            c.Paint += Painted;
        grip.LocationChanged += Moved;
        // Sweep out and back. A grid can shrink by clipping alone, so include
        // several positions where it has to paint newly exposed content too.
        int left = initial - split.FirstMinimum,
            right = Remaining() - split.SecondMinimum;
        int travel = left > right ? -Math.Min(left, 120) : Math.Min(right, 120);
        const int moves = 24;
        double total = 0,
            max = 0;
        Down();
        try
        {
            for (int i = 1; i <= moves; ++i)
            {
                long start = Stopwatch.GetTimestamp();
                Move(initial + travel * Math.Min(i, moves - i) / (moves / 2));
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                total += ms;
                max = Math.Max(max, ms);
                if (i % 4 == 0 && i != moves)
                    Thread.Sleep(18);
            }
        }
        finally
        {
            foreach (var c in watched)
                c.Paint -= Painted;
            grip.LocationChanged -= Moved;
        }
        check(
            grip.Capture && !host.DiagnosticSettings.Presentation.WorkspaceSplits.ContainsKey(name),
            name + " keeps a sustained drag unsaved"
        );
        // Release somewhere the move stream didn't end, before its timer can run.
        Move(initial);
        Move(target);
        SendWindowMessage(
            grip.Handle,
            0x0202 /* WM_LBUTTONUP */
            ,
            0,
            CursorAt(middle)
        );
        Application.DoEvents();
        check(BufferedGraphicsManager.Current.MaximumBuffer == buffer, name + " restores the buffer limit on release");
        check(
            !Composited()
                && Position() == middle
                && !grip.Capture
                && host.DiagnosticSettings.Presentation.WorkspaceSplits.GetValueOrDefault(name) == split.Share,
            name + " saves the exact release position even between frames"
        );
        Press(Keys.Home);
        return new(
            name,
            moves,
            layouts,
            gripPositions.Count,
            panePositions.Count,
            Math.Round(total / moves, 2),
            Math.Round(max, 2)
        );
    }

    static void WorkspaceSmoke(string destination)
    {
        string output = Path.GetFullPath(destination),
            root = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(root);
        int checks = 0;
        double refreshMs = 0;
        List<DragSample> drags = [];
        void Check(bool ok, string message)
        {
            if (!ok)
                throw new Exception(message);
            checks++;
        }
        void Picture(Form form, string name)
        {
            form.PerformLayout();
            Application.DoEvents();
            using var picture = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(picture, new(Point.Empty, form.Size));
            picture.Save(Path.Combine(root, name + ".png"));
        }
        try
        {
            string state = Path.Combine(root, "isolated-state");
            Directory.CreateDirectory(state);
            CheckPausedListingWidths(Path.Combine(root, "paused-listings"), Check);
            CheckGettingStarted(state, Check);
            string mapsFolder = Path.Combine(state, "Fixture maps", new string('A', 85), "Download");
            var settings = new Settings
            {
                MapsFolder = mapsFolder,
                Observation = new()
                {
                    MenuTransport = MenuTransportKind.Disabled,
                    ListingIdentityEnabled = false,
                    FollowHighlightedLobby = false,
                },
            };
            new SettingsStore(Path.Combine(state, "settings.json")).Save(settings);
            string[] names = ["SampleBirch#4100", "SampleWren#4101", "SampleElm#4102", "SampleReed#4103"];
            var notes = new PlayerNotesStore(Path.Combine(state, "players.json"));
            foreach (string name in names)
            {
                BattleTag.TryParse(name, out var tag);
                notes.Save(tag!, "Private fixture note", name == names[1], null);
            }
            var history = new MatchHistoryStore(Path.Combine(state, "match-history.json"));
            var match = new RecordedMatch(
                new string('a', 64),
                new string('a', 64),
                "Fixture.w3g",
                DateTimeOffset.UtcNow.AddDays(-1),
                DateTimeOffset.UtcNow,
                "Legion TD 11.4c-hf9",
                new string('b', 40),
                "Legion TD 11.4c-hf9",
                "fixture",
                1800000,
                true,
                "Fixture teams",
                names.Select((n, i) => new MatchPlayer(n, i + 1, i / 2, i, 2200, 100, 50, 0, false)).ToArray(),
                0,
                "Synthetic result"
            )
            {
                ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
            };
            match = match with
            {
                Players = match
                    .Players.Select(
                        (p, i) =>
                            i == 1
                                ? p with
                                {
                                    ReportedElo = null,
                                    ReportedGames = null,
                                    ReportedWins = null,
                                    ReportedLeaves = null,
                                }
                                : p
                    )
                    .ToArray(),
            };
            var date = match.SavedUtc.AddDays(-2);
            new PlayerRatingHistoryStore(Path.Combine(state, "player-ratings.json")).Import(
                new(
                    new string('e', 64),
                    "fixture-provider",
                    "Fixture",
                    "1",
                    new string('f', 64),
                    "fixture-schema",
                    "fixture-mode",
                    "fixture-season",
                    "replay-startup-reported",
                    date.AddHours(1),
                    date,
                    [new(names[1], 2, 2222, 17)],
                    []
                )
            );
            var earlier = match with
            {
                Id = new string('c', 64),
                ReplaySha256 = new string('d', 64),
                SavedUtc = date,
                FileName = "Older.w3g",
                ExplicitWinnerTeam = null,
                Players =
                [
                    match.Players[1] with
                    {
                        ReportedElo = 1931,
                        ReportedGames = 17,
                        ReportedWins = 9,
                        ReportedLeaves = 0,
                    },
                    match.Players[3],
                ],
            };
            match = match with
            {
                OpenSlots = [new(2, 0) { ColorIndex = 7 }, new(5, 1)],
                Players = match.Players.Select((p, i) => p with { Slot = i < 2 ? i : i + 1 }).ToArray(),
            };
            history.Import([earlier, match]);
            history.SavePreferences(new() { OwnBattleTag = names[0], Folder = @"C:\Fixtures\Replays" });
            using var host = new MainForm(true, state, false) { ShowInTaskbar = false };
            void TestDrag(string name, bool stacked) => drags.Add(CheckWorkspaceDivider(host, name, stacked, Check));
            host.Show();
            Application.DoEvents();
            Button Nav(string name) => (Button)host.Controls.Find("MenuAction." + name, true).Single();
            void Navigate(string name)
            {
                Nav(name).PerformClick();
                Application.DoEvents();
                Check(host.DiagnosticActiveWorkspace == name, "Sidebar selects workspace: " + name);
                Check(((WardButton)Nav(name)).Selected, "Sidebar selection follows content: " + name);
                Check(host.Enabled, "Navigation leaves the main window usable");
                Check(
                    Application.OpenForms.Cast<Form>().Count(f => f.TopLevel && f.Visible) == 1,
                    "Navigation opens no additional top-level window"
                );
            }
            var played = new LobbyVisit(
                "fixture-played",
                "Fixture recorded game",
                "",
                "Fixture map",
                "Fixture.w3x",
                "",
                "Played",
                DateTimeOffset.UtcNow
            )
            {
                ReplayId = match.Id,
            };
            var highlight = played with
            {
                Id = "fixture-highlight",
                LobbyName = "Fixture highlight",
                Stage = "Selected",
                ReplayId = "",
            };
            host.DiagnosticLobbyArrives(played);
            host.DiagnosticLobbyArrives(highlight);
            var visits = (DataGridView)host.Controls.Find("RecentLobbies", true).Single();
            var quick = (WardGrid)host.Controls.Find("QuickPlayers", true).Single();
            var side = (TabControl)host.Controls.Find("MonitorSideTabs", true).Single();
            var compact = host.Size;
            Nav("Recent").PerformClick();
            Check(
                visits.Visible && !side.Visible && ((WardButton)Nav("Recent")).Selected,
                "History uses the whole monitor"
            );
            visits.CurrentCell = visits
                .Rows.Cast<DataGridViewRow>()
                .Single(r => ((LobbyVisit)r.DataBoundItem!).Id == played.Id)
                .Cells[0];
            var bounds = host.Bounds;
            void VisitAction(string name) => ((Button)host.Controls.Find(name, true).Single()).PerformClick();
            var lookup = (TextBox)host.Controls.Find("QuickPlayerSearch", true).Single();
            lookup.Text = names[1];
            VisitAction("ViewVisitPlayers");
            Check(
                quick.PointToScreen(Point.Empty).Y == quick.Parent!.Parent!.PointToScreen(Point.Empty).Y,
                "Simple uses the first line for column headings with no separate action bar"
            );
            Check(
                !lookup.Visible
                    && lookup.Text == names[1]
                    && quick.RowCount == 6
                    && quick.Columns[0].HeaderText == "Players (4/6), My rating, Game ELO, Notes",
                "Simple History shows all players with a Notes column and leaves the Advanced search alone"
            );
            var monitorHeading = host.Controls.Find("MonitorHeading", true).Single();
            Check(
                quick.Visible
                    && quick.RowCount == 6
                    && !visits.Visible
                    && host.Bounds == bounds
                    && quick.Rows[1].Cells[0].ToolTipText.Contains(names[1]),
                "View players opens the selected replay in the same Simple window"
            );
            Check(
                quick.Rows[0].Height == quick.Rows[3].Height
                    && quick.Rows[1].Height == quick.Rows[4].Height
                    && quick.Rows[1].Cells[0].ToolTipText.Contains("Last ELO 1931")
                    && quick.Rows[1].Cells[0].ToolTipText.Contains("Private fixture note"),
                "Team headers add the same space and notes and last-known ELO never stretch individual Simple rows"
            );
            var quickNote = (TextBox)host.Controls.Find("QuickNote", true).Single();
            Check(
                quick.Rows[2].Height == quick.Rows[1].Height
                    && quick.Rows[2].Cells[0].ToolTipText.StartsWith("Empty\n")
                    && quick.Rows[2].Cells[0].ToolTipText.EndsWith("Pink")
                    && quick.Rows[5].Cells[0].ToolTipText.StartsWith("Empty\n")
                    && !quick.Rows[5].Cells[0].ToolTipText.Contains("Orange")
                    && quick.Rows[3].Cells[0].ToolTipText.Contains(names[2]),
                "Empty seats keep recorded colors without deriving a color from the slot number"
            );
            quick.DiagnosticClickCell(0, 2, .98);
            quick.DiagnosticClickCell(0, 5, twice: true);
            quick.DiagnosticClickCell(0, 0, .98);
            quick.DiagnosticClickCell(0, 1, .5);
            Check(
                !quickNote.Visible,
                "Empty seats, the owner's row and ordinary row clicks cannot open the pencil editor"
            );
            quick.DiagnosticClickCell(0, 1, .98);
            Check(
                quickNote.Visible && quickNote.Text == "Private fixture note" && host.Bounds == bounds,
                "One click at the end of a player row opens that player's note"
            );
            Descendants(host.Controls.Find("SimpleRoster", true).Single())
                .OfType<Button>()
                .Single(b => b.Text == "Cancel")
                .PerformClick();
            visits.CurrentCell = visits
                .Rows.Cast<DataGridViewRow>()
                .Single(r => ((LobbyVisit)r.DataBoundItem!).Id == highlight.Id)
                .Cells[0];
            host.DiagnosticIdleTick();
            Check(
                monitorHeading.Text == "Players"
                    && quick.RowCount == 6
                    && quick.Rows[1].Cells[0].ToolTipText.Contains(names[1]),
                "A different lobby selection cannot replace the open roster"
            );
            VisitAction("BackToHistory");
            Check(
                monitorHeading.Text == "History"
                    && visits.CurrentRow?.DataBoundItem is LobbyVisit chosen
                    && chosen.Id == played.Id,
                "Back restores the reviewed game"
            );
            visits.CurrentCell = visits
                .Rows.Cast<DataGridViewRow>()
                .Single(r => ((LobbyVisit)r.DataBoundItem!).Id == highlight.Id)
                .Cells[0];
            VisitAction("ViewVisitPlayers");
            Check(
                quick.RowCount == 0 && !visits.Visible,
                "A highlight without a replay never borrows another game's players"
            );
            VisitAction("BackToHistory");
            Check(visits.Visible && host.Bounds == bounds, "Back returns to history with the same window bounds");
            visits.CurrentCell = visits
                .Rows.Cast<DataGridViewRow>()
                .Single(r => ((LobbyVisit)r.DataBoundItem!).Id == played.Id)
                .Cells[0];
            Navigate("Monitor");
            Check(
                !visits.Visible && !side.Visible && quick.RowCount == 0 && host.Size == compact,
                "Current stays empty instead of inheriting a selected historical roster"
            );
            host.DiagnosticAdvanced(true);
            side.SelectedIndex = 1;
            void Pick(LobbyVisit visit)
            {
                visits.CurrentCell = visits
                    .Rows.Cast<DataGridViewRow>()
                    .Single(r => ((LobbyVisit)r.DataBoundItem!).Id == visit.Id)
                    .Cells[0];
                host.DiagnosticIdleTick();
            }
            Pick(played);
            Check(
                lookup.Visible
                    && lookup.Text == names[1]
                    && quick.RowCount == 1
                    && quick.Rows[0].Cells[0].ToolTipText.Contains(names[1]),
                "Advanced restores its BattleTag filter"
            );
            lookup.Clear();
            var quickSource = quick.DataSource;
            Check(
                side.SelectedTab is { Text: "Players", AccessibleDescription: "Selected game" }
                    && quick.RowCount == 4
                    && quick.Rows[0].Cells[0].ToolTipText.Contains("Win")
                    && quick.Rows[3].Cells[0].ToolTipText.Contains("Loss"),
                "selected replay supplies both rosters and their side results"
            );
            Check(
                quick.Rows[0].Cells[0].ToolTipText.Contains("Game ELO 2200")
                    && quick.Rows[0].Cells[0].ToolTipText.Contains("Starting ELO from this replay")
                    && quick.Rows[1].Cells[0].ToolTipText.Contains("Last ELO 1931")
                    && quick.Rows[1].Cells[0].ToolTipText.Contains(date.ToLocalTime().ToString("g")),
                "a saved game's players distinguish their starting ELO from a dated earlier rating"
            );
            quick.CurrentCell = quick.Rows[1].Cells[0];
            using (var monitor = new UiStabilityProbe(quick))
            {
                for (int i = 0; i < 60; i++)
                    host.DiagnosticIdleTick();
                Check(
                    monitor.Changes.Count == 0
                        && ReferenceEquals(quickSource, quick.DataSource)
                        && quick.CurrentCellAddress.Y == 1,
                    "sixty idle ticks leave the selected history roster untouched"
                );
            }
            quick.DiagnosticClickCell(0, 1, twice: true);
            var draft = (TextBox)host.Controls.Find("QuickNote", true).Single();
            draft.Text = "Private fixture draft";
            draft.Select(4, 3);
            for (int i = 0; i < 60; i++)
                host.DiagnosticIdleTick();
            Check(
                ReferenceEquals(quickSource, quick.DataSource)
                    && quick.CurrentCellAddress.Y == 1
                    && draft.Visible
                    && draft.Text == "Private fixture draft"
                    && draft.SelectionStart == 4
                    && draft.SelectionLength == 3,
                "sixty monitor ticks preserve the selected game, player and active note edit"
            );
            Pick(highlight);
            Check(
                quick.RowCount == 0
                    && Descendants(side.SelectedTab!)
                        .OfType<Label>()
                        .Any(l => l.Visible && l.Text == "No players were recorded for this game."),
                "highlight-only card has just its empty roster message"
            );
            Pick(played);
            quick.DiagnosticClickCell(0, 1, twice: true);
            var rating = (WardComboBox)host.Controls.Find("QuickRating", true).Single();
            var avoid = (CheckBox)host.Controls.Find("QuickAvoid", true).Single();
            Check(draft.Text == "Private fixture draft", "returning to the player restores their unsaved note");
            rating.SelectedIndex = 3;
            avoid.Checked = true;
            Descendants(side.SelectedTab!).OfType<Button>().Single(b => b.Text == "Save player").PerformClick();
            BattleTag.TryParse(names[1], out var savedTag);
            Check(
                new PlayerNotesStore(Path.Combine(state, "players.json")).Find(savedTag!)
                    is { PersonalRating: 3, Avoid: true, Note: "Private fixture draft" },
                "history roster saves all three fields for the selected identity"
            );
            side.SelectedIndex = 0;
            void CheckReviewElo()
            {
                Navigate("History");
                var matches = (MatchHistoryForm)host.DiagnosticWorkspace("History")!;
                var optionsButton = (Button)matches.Controls.Find("ReplayOptions", true).Single();
                var replayPanel = matches.Controls.Find("ReplayPreferences", true).Single();
                var online = replayPanel.Controls.Find("LegionRecoveryOptions", true).Single();
                bool initiallyOpen = replayPanel.Visible;
                for (int change = 0; change < 2; change++)
                {
                    optionsButton.PerformClick();
                    Check(
                        replayPanel.Visible == (change == 0 ? !initiallyOpen : initiallyOpen)
                            && online.Visible == replayPanel.Visible
                            && new[] { "ImportReplayFile", "ScanRecentReplays" }.All(key =>
                                matches.Controls.Find(key, true).Single().Visible
                            ),
                        "Replay options toggles online Legion recovery while both offline imports remain visible"
                    );
                }
                matches.SelectMatch(match.Id);
                ((Button)matches.Controls.Find("ReviewMatchPlayers", true).Single()).PerformClick();
                Application.DoEvents();
                var review = Application.OpenForms.OfType<PostGameReviewForm>().Single();
                bool Pinned(Form window) => (GetWindowLongPtr(window.Handle, -20).ToInt64() & 8) != 0;
                Check(
                    Pinned(review) && !Pinned(host),
                    "Match review defaults above other windows and the main window defaults to normal"
                );
                review.Hide();
                SetFixtureActiveWindow(host.Handle);
                int activations = 0;
                void CountActivation(object? sender, EventArgs e) => activations++;
                review.Activated += CountActivation;
                host.OpenPostGameReview(automatic: true);
                for (int i = 0; i < 12; i++)
                    review.RefreshReview();
                Check(
                    review.Visible && FixtureActiveWindow() == host.Handle && activations == 0,
                    "An automatic review reopens above ordinary windows without taking focus on open or refresh"
                );
                using (var pinEditor = new SettingsForm(host.DiagnosticSettings))
                {
                    var mainPin = (CheckBox)pinEditor.Controls.Find("MainAlwaysOnTopSetting", true).Single();
                    var reviewPin = (CheckBox)pinEditor.Controls.Find("ReviewAlwaysOnTopSetting", true).Single();
                    Check(
                        !mainPin.Checked && reviewPin.Checked,
                        "General has independent defaults for the main and review windows"
                    );
                    mainPin.Checked = true;
                    reviewPin.Checked = false;
                    host.DiagnosticApplySettings(pinEditor.DiagnosticDraftSnapshot).GetAwaiter().GetResult();
                    Check(
                        Pinned(host) && !Pinned(review) && FixtureActiveWindow() == host.Handle && activations == 0,
                        "Changing settings updates both open windows independently without activating the review"
                    );
                    using var saved = new SettingsForm(
                        new SettingsStore(Path.Combine(state, "settings.json")).Load().Value
                    );
                    Check(
                        ((CheckBox)saved.Controls.Find("MainAlwaysOnTopSetting", true).Single()).Checked
                            && !((CheckBox)saved.Controls.Find("ReviewAlwaysOnTopSetting", true).Single()).Checked,
                        "Both window pins survive saving, loading and opening Settings again"
                    );
                    string restartState = Path.Combine(root, "pin-restart");
                    Directory.CreateDirectory(restartState);
                    new SettingsStore(Path.Combine(restartState, "settings.json")).Save(saved.DiagnosticDraftSnapshot);
                    using var restarted = new MainForm(true, restartState, false);
                    Check(
                        Pinned(restarted) && !restarted.Visible,
                        "The saved main-window pin is applied when its handle first opens"
                    );
                    mainPin.Checked = false;
                    reviewPin.Checked = true;
                    host.DiagnosticApplySettings(pinEditor.DiagnosticDraftSnapshot).GetAwaiter().GetResult();
                }
                review.Activated -= CountActivation;
                var team = (WardGrid)review.Controls.Find("ReviewTeam0", true).Single();
                var row = team.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells[0].Value, names[1]));
                team.DiagnosticClickCell(0, row.Index);
                var elo = (StatusFact)review.Controls.Find("Game ELO", true).Single();
                Check(
                    elo.Visible
                        && elo.Text == "Last known ELO: 1931"
                        && ((StatusFacts)elo.Parent!).DetailAt(2).Contains(date.ToLocalTime().ToString("g")),
                    "opening a review from Matches resolves the stored ELO and its date"
                );
                var done = Descendants(review).OfType<Button>().Single(b => b.Text == "Done");
                var open = review.Controls.Find("OpenMatchEvidence", true).OfType<Button>().Single();
                Check(
                    done.Width >= 130 * review.DeviceDpi / 96
                        && done.BackColor.G > done.BackColor.R
                        && done.BackColor.G > done.BackColor.B
                        && open.Text == "Match History",
                    "Done and Match History are distinct review actions"
                );
                var draftNote = (TextBox)review.Controls.Find("ReviewPlayerNote", true).Single();
                draftNote.Text += " · navigation fixture";
                string unsaved = draftNote.Text;
                host.DiagnosticAdvanced(true);
                var reviewGrid = (WardGrid)review.Controls.Find("ReviewTeam0", true).Single();
                var selectedRow = reviewGrid.CurrentRow!;
                string Value(string property) =>
                    (string)
                        selectedRow
                            .Cells[
                                reviewGrid
                                    .Columns.Cast<DataGridViewColumn>()
                                    .Single(c => c.DataPropertyName == property && c.Visible)
                                    .Index
                            ]
                            .Value!;
                var expected = history.Snapshot.PlayerRecord(
                    savedTag!,
                    BattleTag.TryParse(names[0], out var ownTag) ? ownTag : null
                );
                Check(
                    Value("Name") == names[1]
                        && Value("Overall") == expected.Overall.ToString()
                        && Value("WithYou") == expected.WithOwner!.ToString()
                        && Value("AgainstYou") == expected.AgainstOwner!.ToString()
                        && Value("Elo") == "1931 (last)"
                        && draftNote.Text == unsaved,
                    "Advanced mode updates the open roster, including sourced ELO and personal splits"
                );
                host.DiagnosticAdvanced(false);
                reviewGrid = (WardGrid)review.Controls.Find("ReviewTeam0", true).Single();
                selectedRow = reviewGrid.CurrentRow!;
                Check(
                    Value("Overall") == expected.Overall.ToString()
                        && reviewGrid
                            .Columns.Cast<DataGridViewColumn>()
                            .Where(c => c.DataPropertyName is "WithYou" or "AgainstYou" or "Elo")
                            .All(c => !c.Visible),
                    "Standard review keeps overall W/L and hides advanced roster columns"
                );
                Descendants(matches)
                    .OfType<TabControl>()
                    .Single(t => t.TabPages.Cast<TabPage>().Any(p => p.Text == "Result evidence"))
                    .SelectedIndex = 2;
                open.PerformClick();
                Application.DoEvents();
                Check(
                    review.Visible
                        && !Pinned(review)
                        && review.HasUnsavedEdits
                        && draftNote.Text == unsaved
                        && host.DiagnosticActiveWorkspace == "History"
                        && Descendants(matches).OfType<TabControl>().Any(t => t.SelectedTab?.Text == "Overview")
                        && Descendants(matches).OfType<TextBox>().Any(box => box.Text.Contains(match.OutcomeEvidence)),
                    "Match History opens this game's Overview and leaves the player review and draft open"
                );
                var participants = (DataGridView)matches.Controls.Find("MatchParticipants", true).Single();
                var participant = participants
                    .Rows.Cast<DataGridViewRow>()
                    .Single(r => Equals(r.Cells[0].Value, names[1]));
                var reading = participant.Cells[
                    participants.Columns.Cast<DataGridViewColumn>().Single(c => c.DataPropertyName == "GameElo").Index
                ];
                Check(
                    Equals(reading.Value, "1931 (last)")
                        && reading.ToolTipText.Contains(date.ToLocalTime().ToString("g")),
                    "Match History participants show the same dated ELO as the monitor and post-game review"
                );
                ((Button)matches.Controls.Find("ReviewMatchPlayers", true).Single()).PerformClick();
                Check(
                    review.Visible
                        && Pinned(review)
                        && review.HasUnsavedEdits
                        && draftNote.Text == unsaved
                        && review.DiagnosticSavePlayer(),
                    "Review players returns to the same window with its unsaved draft"
                );
                review.Close();
            }
            Check(host.DiagnosticWorkspace("Players") == null, "first review precedes the Players page");
            CheckReviewElo();
            Navigate("Players");
            CheckReviewElo();
            Navigate("Players");
            var players = (PlayersForm)host.DiagnosticWorkspace("Players")!;
            // names[0] is the owner here, who has no note of their own; the editor is for someone else.
            BattleTag.TryParse(names[1], out var selected);
            players.SelectIdentity(selected!);
            var note = (TextBox)players.Controls.Find("PlayerNote", true).Single();
            var rosterQuery = (TextBox)players.Controls.Find("PlayerSearch", true).Single();
            var addPlayer = (WardButton)players.Controls.Find("OpenBattleTag", true).Single();
            string originalNote = note.Text;
            int originalCount = players.DiagnosticSnapshot.Saved;
            rosterQuery.Text = "  SampleHarbor#4821  ";
            addPlayer.PerformClick();
            Check(
                note.Focused
                    && note.Text.Length == 0
                    && rosterQuery.Text.Length == 0
                    && !addPlayer.Enabled
                    && players.DiagnosticSnapshot.Saved == originalCount,
                "Add opens a new draft without writing a blank note or leaving a filter behind"
            );
            note.Text = "New fixture note";
            players.Save();
            rosterQuery.Text = "SampleHarbor#4821";
            Check(addPlayer.Enabled && addPlayer.Text == "Edit player", "A newly saved tag switches to Edit player");
            rosterQuery.Text = names[1];
            SendWindowMessage(
                rosterQuery.Handle,
                0x0100 /* WM_KEYDOWN */
                ,
                (nint)Keys.Enter,
                0
            );
            Check(
                note.Text == originalNote
                    && rosterQuery.Text.Length == 0
                    && players.DiagnosticSnapshot.Saved == originalCount + 1,
                "Enter finds the exact saved player without replacing their note or creating a duplicate"
            );
            // The grid count follows the active filter. Check persistence independently,
            // then check the complete roster when the filter is cleared.
            var savedPlayersPath = Path.Combine(state, "players.json");
            var savedPlayersBeforeWarning = File.ReadAllBytes(savedPlayersPath);
            rosterQuery.Text = "SampleHarbor#";
            // Exercise the real Enter handler without sounding a Windows warning
            // or sending WM_CLOSE to a guessed native dialog.
            var warnings = new List<string>();
            players.DiagnosticWarning = warnings.Add;
            try
            {
                SendWindowMessage(
                    rosterQuery.Handle,
                    0x0100 /* WM_KEYDOWN */
                    ,
                    (nint)Keys.Enter,
                    0
                );
            }
            finally
            {
                players.DiagnosticWarning = null;
            }
            Check(
                warnings is ["Enter a complete BattleTag, including the number after #, for example Name#1234."]
                    && note.Text == originalNote
                    && !addPlayer.Enabled
                    && rosterQuery.Text == "SampleHarbor#"
                    && savedPlayersBeforeWarning.SequenceEqual(File.ReadAllBytes(savedPlayersPath)),
                "Submitting an incomplete tag reports the validation warning once and preserves the editor and saved players"
            );
            ((Button)players.Controls.Find("ClearPlayerSearch", true).Single()).PerformClick();
            Check(
                rosterQuery.Text.Length == 0
                    && rosterQuery.Focused
                    && players.DiagnosticSnapshot.Saved == originalCount + 1,
                "Clear restores the full saved list and leaves focus in player search"
            );
            note.Text = "Unsaved workspace draft";
            note.SelectionStart = 7;
            int caret = note.SelectionStart;
            Navigate("History");
            Navigate("Monitor");
            Navigate("Players");
            Check(
                ReferenceEquals(players, host.DiagnosticWorkspace("Players"))
                    && note.Text == "Unsaved workspace draft"
                    && note.SelectionStart == caret,
                "Navigation preserves the same player editor and its unsaved text/caret"
            );
            TestDrag("PlayersSplit", false);
            Check(
                note.Text == "Unsaved workspace draft" && note.SelectionStart == caret,
                "Resizing keeps the draft and caret"
            );
            var rosterTabs = (TabControl)players.Controls.Find("PlayerTabs", true).Single();
            var previousTab = rosterTabs.SelectedTab;
            rosterTabs.SelectedTab = rosterTabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "Replay archive");
            var playerSplit = (WardSplit)players.Controls.Find("PlayersSplit", true).Single();
            Check(
                !players.Controls.Find("PlayerEditor", true).Single().Visible
                    && rosterTabs.Parent!.Width == playerSplit.ClientSize.Width,
                "The replay archive takes the full width without the note editor"
            );
            TestDrag("RatingHistorySplit", true);
            rosterTabs.SelectedTab = previousTab;
            Check(
                note.Visible && note.Text == "Unsaved workspace draft" && note.SelectionStart == caret,
                "Leaving the archive restores the editor with the unsaved draft and caret"
            );
            void CheckFilteredDraft()
            {
                rosterTabs.SelectedIndex = 1;
                rosterQuery.Text = "AbsentFixture";
                var reveal = players.Controls.Find("RevealEditedPlayer", true).OfType<Button>().SingleOrDefault();
                Check(
                    reveal is { Visible: true, Enabled: true },
                    "A filtered editor offers a way back to the same player"
                );
                reveal!.PerformClick();
                Check(
                    rosterQuery.Text.Length == 0
                        && !reveal.Visible
                        && note.Text == "Unsaved workspace draft"
                        && note.SelectionStart == caret,
                    "Show player restores the edited row without losing text or caret"
                );
            }
            void OpenCurrentRoster()
            {
                rosterTabs.SelectedIndex = 1;
                rosterQuery.Text = "AbsentFixture";
                ((Button)host.Controls.Find("CurrentLobbyPlayers", true).Single()).PerformClick();
                Application.DoEvents();
                Check(
                    players.Visible
                        && rosterTabs.SelectedIndex == 0
                        && rosterQuery.Text.Length == 0
                        && note.Text == "Unsaved workspace draft"
                        && note.SelectionStart == caret,
                    "Lobby players opens the unfiltered current roster and preserves an unsaved note and caret"
                );
                Check(
                    players.Controls.Find("CurrentPlayersEmpty", true).Single() is Label { Visible: true } empty
                        && empty.Text.StartsWith("No current lobby"),
                    "The roster explains that no lobby is open"
                );
            }
            CheckFilteredDraft();
            Navigate("Monitor");
            host.DiagnosticAdvanced(true);
            OpenCurrentRoster();
            foreach (Size size in new[] { new Size(1320, 880), host.MinimumSize })
            {
                host.Size = size;
                Application.DoEvents();
                Picture(host, "players-" + size.Width);
                var heading = Descendants(players).OfType<Label>().Single(label => label.Text == "Players");
                var rosterStatus = players.Controls.Find("Roster", true).Single();
                Check(
                    heading.Parent!.ClientRectangle.Contains(heading.Bounds)
                        && heading.Width >= TextRenderer.MeasureText(heading.Text, heading.Font).Width
                        && heading.Height >= heading.Font.Height
                        && rosterStatus.Height >= rosterStatus.Font.Height
                        && SelectionScreenBounds(rosterStatus).Bottom <= SelectionScreenBounds(rosterQuery).Top,
                    "Players title and roster status fit above the combined field"
                );
                Check(
                    note.Height >= 100 && note.Width >= 200,
                    $"Inline private-note editor remains usable at {size}: note {note.Bounds} visible={note.Visible} parent {note.Parent!.Bounds}"
                );
                var save = players
                    .Controls.Cast<Control>()
                    .SelectMany(Descendants)
                    .OfType<Button>()
                    .Single(b => b.Name == "SavePlayer");
                Check(
                    Nav("Players").AccessibilityObject.State.HasFlag(AccessibleStates.Selected)
                        && !Nav("Monitor").AccessibilityObject.State.HasFlag(AccessibleStates.Selected),
                    "The active workspace is exposed to accessibility tools"
                );
                Check(MenuActionUnobscured(host, save), "Inline save action fits: " + hitTestFailure);
                foreach (
                    var button in new[]
                    {
                        Nav("Monitor"),
                        Nav("Players"),
                        Nav("History"),
                        Nav("LocalMaps"),
                        (Button)host.Controls.Find("CheckMapFolder", true).Single(),
                        Nav("Catalog"),
                        Nav("Sources"),
                        Nav("Listings"),
                        Nav("Status"),
                        Nav("Settings"),
                        (Button)host.Controls.Find("WorkspaceWindow", true).Single(),
                    }
                )
                    Check(
                        button.Visible
                            && button.Parent!.ClientRectangle.Contains(button.Bounds)
                            && ((WardButton)button).CanShowText(button.Text, button.Width)
                            && MenuActionUnobscured(host, button),
                        $"Advanced {button.Name} at {button.Bounds} needs {button.GetPreferredSize(Size.Empty)} at {size}. {hitTestFailure}"
                    );
                host.DiagnosticAdvanced(false);
                Check(
                    host.Size == compact
                        && Nav("Recent").Visible
                        && !Nav("Players").Visible
                        && !Nav("History").Visible
                        && !Nav("LocalMaps").Visible
                        && host.DiagnosticActiveWorkspace == "Monitor",
                    "Leaving a full page restores the original Simple size and two destinations"
                );
                host.DiagnosticAdvanced(true);
                Check(
                    !Nav("Recent").Visible
                        && host.MinimumSize == new Size(1160, 710)
                        && host.Size == size
                        && note.Text == "Unsaved workspace draft",
                    "Switching modes preserves the draft and the Advanced size"
                );
                Navigate("History");
                Picture(host, "matches-" + size.Width);
                Check(
                    MenuActionUnobscured(host, (Button)host.Controls.Find("SaveMatchResult", true).Single()),
                    "Inline review action fits: " + hitTestFailure
                );
                Navigate("Players");
            }
            host.Size = new(1320, 880);
            var windowButton = (Button)host.Controls.Find("WorkspaceWindow", true).Single();
            windowButton.PerformClick();
            Application.DoEvents();
            Check(
                players.TopLevel && players.Visible && note.Text == "Unsaved workspace draft",
                "Pop-out moves the existing workspace without discarding its draft"
            );
            CheckFilteredDraft();
            Nav("Monitor").PerformClick();
            host.DiagnosticAdvanced(true);
            OpenCurrentRoster();
            host.DiagnosticAdvanced(false);
            players.Close();
            Application.DoEvents();
            Application.DoEvents();
            Check(
                !players.IsDisposed && !players.TopLevel && note.Text == "Unsaved workspace draft",
                "Closing the workspace window returns it without a save/discard prompt"
            );
            Check(
                ReferenceEquals(players.Parent?.Parent?.Parent, host.Controls.Find("WorkspaceHost", true).Single()),
                "Returned workspace belongs to the main shell"
            );
            Check(
                host.DiagnosticActiveWorkspace == "Monitor" && host.Size == compact,
                "Closing a detached Players window cannot reopen a hidden workspace in Simple"
            );
            host.DiagnosticAdvanced(true);
            Navigate("Players");
            players.Save();
            ((Button)players.Controls.Find("OpenPlayerHistory", true).Single()).PerformClick();
            Application.DoEvents();
            Check(
                host.DiagnosticActiveWorkspace == "History"
                    && ((ComboBox)host.Controls.Find("HistoryPlayer", true).Single()).Text == names[1],
                "Player history navigates in place with the selected identity"
            );
            var resultChoice = (WardComboBox)host.Controls.Find("MatchResultChoice", true).Single();
            var choiceBeforeResize = resultChoice.ChosenItem;
            TestDrag("MatchesSplit", false);
            Check(
                Equals(choiceBeforeResize, resultChoice.ChosenItem),
                "Resizing the inspector preserves the chosen match result"
            );
            ((CheckBox)host.Controls.Find("AdvancedMode", true).Single()).Checked = true;
            foreach (string key in new[] { "Listings", "Catalog", "Sources", "Status" })
                Navigate(key);
            Check(
                host.Controls.Find("CatalogSearch", true).Length == 1
                    && host.Controls.Find("CatalogSources", true).Length == 1,
                "Catalog browsing and subscription management are available together"
            );
            Navigate("Sources");
            var feeds = (DataGridView)host.Controls.Find("CatalogSources", true).Single();
            TestDrag("CatalogSourcesSplit", false);
            Check(
                host.Controls.Find("CatalogUpdateTabs", true).Length == 1
                    && host.Controls.Find("SupportedMaps", true).Length == 1,
                "Catalog updates separates sources from map coverage"
            );
            var feedsBinding = feeds.DataSource;
            var toggleCatalog = (Button)host.Controls.Find("ToggleCatalog", true).Single();
            DataGridViewRow Feed(string label) =>
                feeds.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells["Label"].Value, label));
            Check(
                feeds.CurrentRow == Feed("LobbyWatch")
                    && Equals(feeds.CurrentRow.Cells["Schedule"].Value, "Every 30 min")
                    && feeds
                        .Rows.Cast<DataGridViewRow>()
                        .All(r => (string)r.Cells["Label"].Value! is "LobbyWatch" or "My catalog"),
                "Only actual catalogs appear in the subscription list, starting with the signed feed"
            );
            feeds.CurrentCell = Feed("My catalog").Cells[0];
            toggleCatalog.PerformClick();
            Check(
                ReferenceEquals(feedsBinding, feeds.DataSource)
                    && Equals(feeds.CurrentRow!.Cells["State"].Value, "Off"),
                "Toggling the personal list retains its binding and selected row"
            );
            toggleCatalog.PerformClick();
            Check(
                !host.Controls.Find("SignedFeed", true).Single().Visible
                    && !host.Controls.Find("CheckCatalog", true).Single().Visible,
                "Local lists hide link and update actions"
            );
            feeds.CurrentCell = Feed("LobbyWatch").Cells[0];
            Check(
                ((WardEvidence)host.Controls.Find("SubscriptionDetails", true).Single())
                    .PlainText()
                    .Contains("signed list"),
                "The update pane describes the newly selected list as soon as the current row changes"
            );
            var catalogFrequency = (WardComboBox)host.Controls.Find("CatalogFrequency", true).Single();
            catalogFrequency.SelectedItem = CheckSchedule.Signed.Select(60);
            Check(
                Equals(feeds.CurrentRow!.Cells["Schedule"].Value, "Every hour")
                    && ((WardEvidence)host.Controls.Find("SubscriptionDetails", true).Single())
                        .PlainText()
                        .Contains("Next check"),
                "the signed schedule and next check reflect the committed choice"
            );
            catalogFrequency.SelectedItem = CheckSchedule.Signed;
            var updateTabs = (TabControl)host.Controls.Find("CatalogUpdateTabs", true).Single();
            Check(
                updateTabs.TabPages[0].Text == "Catalogs" && updateTabs.TabPages[1].Text == "Map sources",
                "Subscriptions and map publishers have separate tabs"
            );
            updateTabs.SelectedIndex = 1;
            var coverage = (DataGridView)host.Controls.Find("SupportedMaps", true).Single();
            TestDrag("SupportedMapsSplit", false);
            var coverageDetails = (WardEvidence)host.Controls.Find("CoverageDetails", true).Single();
            DataGridViewRow Family(string label) =>
                coverage.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells["Series"].Value, label));
            coverage.CurrentCell = Family("Tower Survivors").Cells[0];
            var hive = host.Controls.Find("CheckHive", true).Single();
            Check(
                hive.Visible
                    && coverageDetails.PlainText().Contains("30 minutes")
                    && coverageDetails
                        .Document.OfType<EvidenceField>()
                        .Any(f => f.Label == "Latest with hash" && f.Value == "1.95"),
                "The Hive version action belongs to Tower Survivors and a known cheat cannot set the newest release"
            );
            coverage.CurrentCell = Family("Direct Strike").Cells[0];
            Check(
                !hive.Visible
                    && host.Controls.Find("CheckPatch", true).Single().Visible
                    && coverageDetails.PlainText().Contains("Manual")
                    && Equals(coverage.CurrentRow!.Cells["Coverage"].Value, "1 release")
                    && host.Controls.Find("OpenSeriesSource", true).Single().Text == "Download on Hive…",
                "Direct Strike separates the Hive file, signed release and patch announcement"
            );
            var schedule = (WardComboBox)host.Controls.Find("PublisherFrequency", true).Single();
            schedule.SelectedItem = CheckSchedule.Patch.Select(360);
            Check(
                coverage.CurrentRow == Family("Direct Strike") && coverageDetails.PlainText().Contains("Every 6 hours"),
                "a scheduled advisory check updates the selected map source"
            );
            schedule.SelectedItem = CheckSchedule.Patch;
            coverage.CurrentCell = Family("DBZ Tribute Reforged").Cells[0];
            Check(
                Equals(schedule.ChosenItem, CheckSchedule.GitHub),
                "switching series restores its independent schedule"
            );
            Check(
                !hive.Visible
                    && host.Controls.Find("OpenSeriesSource", true).Single().Visible
                    && coverageDetails.PlainText().Contains("GitHub")
                    && coverageDetails.PlainText().Contains("Auto-eligible")
                    && Equals(coverage.CurrentRow!.Cells["Updates"].Value, "Signed · every 30 min"),
                "Reforged distinguishes publisher approval from this PC's signed feed"
            );
            var gitCheck = host.Controls.Find("CheckGitHub", true).Single();
            var publisherToggle = (Button)host.Controls.Find("TogglePublisher", true).Single();
            Check(
                gitCheck.Visible
                    && gitCheck.Enabled
                    && coverageDetails.PlainText().Contains("Every 30 min")
                    && publisherToggle.Text == "Disable GitHub",
                "Reforged offers the automatic GitHub check"
            );
            publisherToggle.PerformClick();
            Check(
                !gitCheck.Enabled
                    && publisherToggle.Text == "Enable GitHub"
                    && coverageDetails.PlainText().Contains("Paused"),
                "Disabling Reforged pauses only the selected publisher"
            );
            coverage.CurrentCell = Family("Legion TD").Cells[0];
            Check(
                gitCheck.Enabled
                    && publisherToggle.Text == "Disable GitHub"
                    && coverageDetails.PlainText().Contains("Team OZE"),
                "Legion TD keeps its own GitHub schedule and team"
            );
            coverage.CurrentCell = Family("DBZ Tribute Reforged").Cells[0];
            publisherToggle.PerformClick();
            coverage.CurrentCell = Family("DBZ Tribute Hollow").Cells[0];
            Check(
                !gitCheck.Visible
                    && !publisherToggle.Visible
                    && host.Controls.Find("SeriesDiscord", true).Single().Visible
                    && coverageDetails.PlainText().Contains("https://discord.gg/")
                    && coverageDetails.PlainText().Contains("Manual approval")
                    && !coverageDetails.PlainText().Contains("Review required"),
                "Hollow offers the signed community link and explains maintainer approval"
            );
            coverage.CurrentCell = Family("DBZ Tribute Reforged").Cells[0];
            ((Button)host.Controls.Find("ViewSeries", true).Single()).PerformClick();
            Check(
                Equals(
                    ((DataGridView)host.Controls.Find("CatalogSeries", true).Single()).CurrentRow?.Cells["Label"].Value,
                    "DBZ Tribute Reforged"
                ),
                "View maps opens the chosen series in the signed list"
            );
            Navigate("Sources");
            Check(
                coverage.CurrentRow == Family("DBZ Tribute Reforged"),
                "Returning to updates keeps the map selection"
            );
            updateTabs.SelectedIndex = 0;
            ((Button)host.Controls.Find("ViewCatalog", true).Single()).PerformClick();
            var catalogSearch = (TextBox)host.Controls.Find("CatalogSearch", true).Single();
            var catalogMaps = (DataGridView)host.Controls.Find("CatalogMaps", true).Single();
            TestDrag("CatalogSeriesSplit", false);
            TestDrag("CatalogBrowserSplit", true);
            var entryActions = host.Controls.Find("CatalogEntryActions", true).Single();
            Check(
                entryActions.Controls.Find("OpenCatalogSource", false).Length == 1
                    && entryActions.Controls.Find("DownloadCatalogEntry", false).Length == 1
                    && !entryActions.Controls.Find("RemoveCatalogEntry", false).Single().Visible
                    && host.Controls.Find("PersonalCatalogMenu", true).Single().Visible
                    && host.Controls.Find("RecheckCatalogFiles", true).Single().Parent == catalogSearch.Parent!.Parent,
                "Signed releases keep link actions with details and personal and local actions outside the inspector"
            );
            var mapBinding = catalogMaps.DataSource;
            int signedEntries = catalogMaps.Rows.Count;
            catalogMaps.CurrentCell = catalogMaps.Rows[1].Cells[0];
            Check(
                ((WardEvidence)host.Controls.Find("CatalogDetails", true).Single())
                    .PlainText()
                    .Contains((string)catalogMaps.Rows[1].Cells["Name"].Value!),
                "Map details follow keyboard and mouse selection before a filter runs"
            );
            catalogSearch.Text = "b365186f858e";
            Check(
                signedEntries > 1
                    && catalogMaps.Rows.Count == 1
                    && Equals(catalogMaps.Rows[0].Cells["Claim"].Value, "Known cheat")
                    && ((WardEvidence)host.Controls.Find("CatalogDetails", true).Single())
                        .PlainText()
                        .Contains("8a37d91a65c047e1"),
                "The signed browser includes known cheats and finds a SHA-1 prefix with the associated SHA-256"
            );
            catalogSearch.Clear();
            Check(
                ReferenceEquals(mapBinding, catalogMaps.DataSource) && catalogMaps.Rows.Count == signedEntries,
                "Clearing a hash search restores entries without replacing the grid binding"
            );
            var series = (DataGridView)host.Controls.Find("CatalogSeries", true).Single();
            series.CurrentCell = series
                .Rows.Cast<DataGridViewRow>()
                .Single(r => Equals(r.Cells["Label"].Value, "Legion TD"))
                .Cells[0];
            var legionVersions = catalogMaps
                .Rows.Cast<DataGridViewRow>()
                .Select(r => r.Cells["Version"].Value?.ToString())
                .ToArray();
            int hotfix = Array.IndexOf(legionVersions, "11.5-hf1");
            int stable = Array.IndexOf(legionVersions, "11.5");
            int beta = Array.IndexOf(legionVersions, "11.5-beta5");
            Check(
                hotfix >= 0
                    && stable > hotfix
                    && beta > stable
                    && catalogMaps.Rows.Count < signedEntries
                    && catalogMaps.CurrentCell?.RowIndex == 0,
                "The Legion series opens on the first row and lists the 11.5 hotfix, final and beta in order"
            );
            var filter = (WardComboBox)host.Controls.Find("CatalogVerdict", true).Single();
            filter.SelectedIndex = filter.Items.IndexOf("Known cheat");
            Check(
                catalogMaps.Rows.Count > 0
                    && catalogMaps.Rows.Cast<DataGridViewRow>().All(r => Equals(r.Cells["Claim"].Value, "Known cheat")),
                "Verdict filters narrow the selected series"
            );
            var split = (WardSplit)host.Controls.Find("CatalogBrowserSplit", true).Single();
            int priorTop = split.BarBounds.Top;
            split.Share = 0.4;
            Check(
                split.BarBounds.Top < priorTop
                    && split.BarBounds.Width == split.ClientSize.Width
                    && split.ClientSize.Height - split.BarBounds.Bottom >= split.SecondMinimum,
                "Catalog details resize while both panes remain usable"
            );
            split.Share = double.NaN;
            filter.SelectedIndex = 0;
            series.CurrentCell = series.Rows[0].Cells[0];
            Navigate("Status");
            TestDrag("MessagesSplit", true);
            CheckMessageUpdates((MenuMessagesForm)host.DiagnosticWorkspace("Status")!, Check);
            var fullBodies = (CheckBox)host.Controls.Find("FullMessageBodies", true).Single();
            fullBodies.Checked = true;
            Navigate("Players");
            Check(!fullBodies.Checked, "Leaving Game status turns off full message bodies");
            var preferences = host.DiagnosticSettings.DeepClone();
            preferences.Observation.ListingIdentityEnabled = true;
            preferences.Observation.FollowHighlightedLobby = true;
            host.DiagnosticApplySettings(preferences).GetAwaiter().GetResult();
            Navigate("Listings");
            TestDrag("ListingsSplit", true);
            CheckListingUpdates((ListingsForm)host.DiagnosticWorkspace("Listings")!, Check);
            CheckListingLookupWork(Check);
            CheckListingRefreshFailure(Check);
            var resolve = (CheckBox)host.Controls.Find("ResolveListingHashes", true).Single();
            Check(resolve.Enabled && resolve.Checked, "Existing listings workspace receives enabled permission");
            preferences = host.DiagnosticSettings.DeepClone();
            preferences.Observation.ListingIdentityEnabled = false;
            host.DiagnosticApplySettings(preferences).GetAwaiter().GetResult();
            Check(
                !resolve.Enabled && !resolve.Checked,
                "Settings revoke permission in an already-open listings workspace"
            );
            bool Skill(string grid, string property) =>
                ((DataGridView)host.Controls.Find(grid, true).Single())
                    .Columns.Cast<DataGridViewColumn>()
                    .Any(c => c.DataPropertyName == property && c.Visible);
            Check(
                !Skill("SavedPlayers", "Skill") && !Skill("MatchParticipants", "LocalSkill"),
                "Local skill is hidden in the open workspaces by default"
            );
            preferences = host.DiagnosticSettings.DeepClone();
            preferences.Presentation.LocalSkill = true;
            host.DiagnosticApplySettings(preferences).GetAwaiter().GetResult();
            Check(
                Skill("SavedPlayers", "Skill") && Skill("MatchParticipants", "LocalSkill"),
                "Settings show local skill in already-open workspaces"
            );
            preferences = host.DiagnosticSettings.DeepClone();
            preferences.Presentation.LocalSkill = false;
            host.DiagnosticApplySettings(preferences).GetAwaiter().GetResult();
            Check(
                !Skill("SavedPlayers", "Skill") && !Skill("MatchParticipants", "LocalSkill"),
                "Turning the setting off hides it again in open workspaces"
            );
            Navigate("Status");
            ((CheckBox)host.Controls.Find("AdvancedMode", true).Single()).Checked = false;
            Check(
                host.DiagnosticActiveWorkspace == "Monitor",
                "Leaving Advanced mode returns hidden specialist pages to Monitor"
            );
            var connect = Nav("Connect");
            Check(!connect.Visible && !connect.Enabled, "Idle connection confirmation is hidden");
            foreach (bool advanced in new[] { false, true })
            {
                host.DiagnosticAdvanced(advanced);
                host.Size = host.MinimumSize;
                connect.Enabled = true;
                Application.DoEvents();
                Check(
                    MenuActionUnobscured(host, connect),
                    "Connection action is fully clickable at minimum size: " + hitTestFailure
                );
                Check(
                    host.Controls.Find("ConnectionExplanation", true).Single().Visible,
                    "Required confirmation has an adjacent explanation"
                );
                var technical = host.Controls.Find("TechnicalStatus", true).Single();
                Check(technical.Visible == advanced, "Technical facts appear together only in Advanced mode");
                if (advanced)
                {
                    var fields = technical.Controls.OfType<StatusFact>().ToArray();
                    Check(
                        fields.Length == 2
                            && fields.All(f => f.Runs.Length >= 2 && f.Runs[0].Role == TextRole.Label)
                            && fields[0].AccessibleName == "Game feed"
                            && fields[1].Runs[1] == new TextRun(mapsFolder, TextRole.Mono),
                        "The game feed and maps folder have distinct labeled values and a monospace path"
                    );
                    Check(
                        fields.All(f => technical.ClientRectangle.Contains(f.Bounds))
                            && !fields[0].Bounds.IntersectsWith(fields[1].Bounds)
                            && ControlHelp.DetailFor(fields[1]) == mapsFolder
                            && fields[1].VisibleRuns().Last().Text.EndsWith("Download"),
                        "Both technical facts fit with the full folder available on right-click"
                    );
                    var (feed, folder) = (fields[0], fields[1]);
                    string previousFeed = feed.AccessibleDescription ?? "";
                    var previousBounds = (technical.Bounds, feed.Bounds, folder.Bounds);
                    feed.ShowValue(LongFooterFeed);
                    Application.DoEvents();
                    Check(
                        feed.Bottom <= folder.Top
                            && feed.Left == folder.Left
                            && feed.Right == folder.Right
                            && feed.Width == technical.ClientSize.Width - technical.Padding.Horizontal
                            && technical.ClientRectangle.Contains(feed.Bounds)
                            && technical.ClientRectangle.Contains(folder.Bounds),
                        $"Advanced technical values occupy distinct full-width rows at minimum size (feed {feed.Bounds}, folder {folder.Bounds})"
                    );
                    Check(
                        feed.NaturalWidth > feed.Width
                            && folder.NaturalWidth > folder.Width
                            && feed.AccessibleDescription == LongFooterFeed
                            && ControlHelp.DetailFor(feed) == LongFooterFeed
                            && folder.AccessibleDescription == mapsFolder
                            && ControlHelp.DetailFor(folder) == mapsFolder,
                        "Both clipped values keep their complete text in accessibility and right-click help"
                    );
                    Check(
                        (technical.Bounds, feed.Bounds, folder.Bounds) == previousBounds,
                        "A longer game-feed message leaves the technical rows and footer in place"
                    );
                    feed.ShowValue(previousFeed);
                }
                Picture(host, "connection-" + advanced);
                connect.Enabled = false;
                Check(!connect.Visible, "Confirmation disappears when it is no longer required");
            }
            host.DiagnosticTray(true);
            host.DiagnosticMinimizeToTray(false);
            host.WindowState = FormWindowState.Minimized;
            Application.DoEvents();
            Check(
                host.Visible && host.WindowState == FormWindowState.Minimized,
                "Taskbar minimize stays visible even when close-to-tray is enabled"
            );
            host.WindowState = FormWindowState.Normal;
            host.DiagnosticMinimizeToTray(true);
            host.WindowState = FormWindowState.Minimized;
            Application.DoEvents();
            Check(!host.Visible && !host.IsDisposed, "Explicit minimize-to-tray hides without exiting");
            host.Show();
            host.WindowState = FormWindowState.Normal;
            host.Close();
            Application.DoEvents();
            Check(!host.IsDisposed && !host.Visible, "Close-to-tray keeps the application alive");
            host.Show();
            host.DiagnosticExit();
            Application.DoEvents();
            Check(host.IsDisposed, "Explicit Exit closes even when close-to-tray is enabled");
            using (var quit = new MainForm(true, Path.Combine(root, "quit-state"), false) { ShowInTaskbar = false })
            {
                quit.Show();
                quit.DiagnosticTray(false);
                quit.DiagnosticMinimizeToTray(true);
                quit.Close();
                Check(quit.IsDisposed, "Closing quits when close-to-tray is off");
            }

            // A populated, scrolling saved-player table must stay still while live
            // roster revisions arrive, and update one edited row in place.
            string perf = Path.Combine(root, "player-performance");
            Directory.CreateDirectory(perf);
            var records = Enumerable
                .Range(0, 500)
                .Select(i => new PlayerNote(
                    $"Player{i:000}#1234",
                    "Fixture note",
                    false,
                    DateTimeOffset.UtcNow,
                    Guid.NewGuid().ToString("N")
                ))
                .ToArray();
            File.WriteAllText(
                Path.Combine(perf, "notes.json"),
                JsonSerializer.Serialize(new PlayerNotesDocument(1, records))
            );
            var largeNotes = new PlayerNotesStore(Path.Combine(perf, "notes.json"));
            var ratings = new PlayerRatingHistoryStore(Path.Combine(perf, "ratings.json"));
            var roster = PlayerRosterSnapshot.Empty;
            var playerPreferences = new Settings();
            var playerSettings = new SettingsStore(Path.Combine(perf, "column-settings.json"));
            using (
                var list = new PlayersForm(
                    () => roster,
                    largeNotes,
                    ratings,
                    saveWidth: (key, width) =>
                    {
                        playerPreferences.Presentation.PlayerColumnWidths[key] = width;
                        playerSettings.Save(playerPreferences);
                    }
                )
                {
                    ShowInTaskbar = false,
                }
            )
            {
                list.Show();
                Application.DoEvents();
                var table = (DataGridView)list.Controls.Find("SavedPlayers", true).Single();
                var nameColumn = table.Columns["BattleTag"]!;
                nameColumn.Width = list.LogicalToDeviceUnits(247);
                BattleTag.TryParse("Player250#1234", out var tag);
                list.SelectIdentity(tag!);
                table.FirstDisplayedScrollingRowIndex = 245;
                var editor = (TextBox)list.Controls.Find("PlayerNote", true).Single();
                editor.Text = "Draft survives updates";
                editor.Focus();
                editor.SelectionStart = 8;
                object? source = table.DataSource;
                int selectedRow = table.CurrentCell!.RowIndex,
                    first = table.FirstDisplayedScrollingRowIndex,
                    selectionEvents = 0;
                table.SelectionChanged += (_, _) => selectionEvents++;
                var before = list.DiagnosticRefreshWork;
                var watch = Stopwatch.StartNew();
                for (int i = 1; i <= 200; i++)
                {
                    roster = roster with { Revision = i };
                    list.RefreshRoster();
                }
                refreshMs = watch.Elapsed.TotalMilliseconds;
                Check(
                    ReferenceEquals(source, table.DataSource) && list.DiagnosticRefreshWork == before,
                    "Live roster heartbeats do not rebuild or rebind 500 saved players"
                );
                Check(
                    selectionEvents == 0
                        && table.CurrentCell!.RowIndex == selectedRow
                        && table.FirstDisplayedScrollingRowIndex == first,
                    "Background refreshes leave selection and scroll completely still"
                );
                Check(
                    editor.Text == "Draft survives updates" && editor.SelectionStart == 8 && editor.Focused,
                    "Refreshes preserve the editor draft, caret and focus"
                );
                BattleTag.TryParse("Player100#1234", out var other);
                var old = largeNotes.Find(other!)!;
                largeNotes.Save(other!, "Changed elsewhere", true, old.Version);
                list.RefreshRoster();
                Check(
                    ReferenceEquals(source, table.DataSource)
                        && list.DiagnosticRefreshWork.Updates == before.Updates + 1,
                    "One note update changes one row without rebinding the table"
                );
                Check(
                    table.FirstDisplayedScrollingRowIndex == first && selectionEvents == 0,
                    "A changed note does not jump or flash the selection"
                );
                long builds = list.DiagnosticRefreshWork.RowBuilds;
                var search = (TextBox)list.Controls.Find("PlayerSearch", true).Single();
                search.Text = "Player250";
                Check(
                    table.Rows.Count == 1 && list.DiagnosticRefreshWork.RowBuilds == builds,
                    "Search filters cached rows without recalculating player statistics"
                );
                search.Clear();
                Check(table.Rows.Count == 500, "Clearing search restores all cached players");
                list.SetAdvanced(true);
                list.Size = list.MinimumSize;
                list.RefreshRoster();
                table.HorizontalScrollingOffset = table.Columns.GetColumnsWidth(DataGridViewElementStates.Visible);
                Check(
                    table.HorizontalScrollingOffset > 0 && nameColumn.Width == list.LogicalToDeviceUnits(247),
                    "Manual width survives a search, refreshed rows and Advanced mode with horizontal scrolling"
                );
                list.Save();
                list.Close();
            }
            var storedWidths = playerSettings.Load().Value.Presentation.PlayerColumnWidths;
            ratings.Import(
                new(
                    new string('e', 64),
                    "fixture-provider",
                    "Fixture",
                    "1",
                    new string('f', 64),
                    "fixture-schema",
                    "fixture-mode",
                    "fixture-season",
                    "replay-startup-reported",
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow,
                    [new("Player250#1234", 1, 1500, 10)],
                    []
                )
            );
            using (
                var reopened = new PlayersForm(
                    () => roster,
                    largeNotes,
                    ratings,
                    advanced: true,
                    columnWidths: storedWidths
                )
            )
            {
                reopened.Show();
                Application.DoEvents();
                var reload = reopened.Controls.Find("ReloadPlayerNotes", true).Single();
                Check(reload.CanSelect, "Reload saved notes is available even without match history");
                reopened.SetAdvanced(false);
                Check(!reload.Visible, "Simple mode hides the advanced notes action");
                reopened.SetAdvanced(true);
                Check(reload.CanSelect, "Returning to Advanced restores the notes footer");
                var grids = Descendants(reopened).OfType<DataGridView>().ToDictionary(g => g.Name);
                Check(
                    storedWidths.GetValueOrDefault("SavedPlayers.BattleTag") == 247
                        && grids["SavedPlayers"].Columns["BattleTag"]!.Width == reopened.LogicalToDeviceUnits(247)
                        && !storedWidths.ContainsKey("CurrentPlayers.BattleTag")
                        && !storedWidths.ContainsKey("RatingHistory.BattleTag"),
                    "A saved width reopens on its own Players tab"
                );
                Check(
                    grids.Count == 3
                        && grids.Values.All(g =>
                            g.AllowUserToResizeColumns
                            && g.ScrollBars == ScrollBars.Both
                            && g.Columns.Cast<DataGridViewColumn>()
                                .All(c =>
                                    c.Resizable == DataGridViewTriState.True
                                    && c.InheritedAutoSizeMode == DataGridViewAutoSizeColumnMode.None
                                )
                        ),
                    "Every Players column, including the last column of the replay archive, can be dragged independently"
                );
                reopened.Close();
            }
            foreach (
                var (name, body, cue, category, color) in new[]
                {
                    ("verified", "Official release (Verified)", "", MapDisplayCategory.Trusted, "#187C5C"),
                    (
                        "advertised",
                        "Official release (Advertised)",
                        "Not on this PC yet",
                        MapDisplayCategory.Trusted,
                        "#2165AC"
                    ),
                    ("warning", "Known cheat (Verified)", "", MapDisplayCategory.KnownCheat, "#C62828"),
                    ("playing", "Official release (Verified)", "Checks paused", MapDisplayCategory.Trusted, "#187C5C"),
                    ("unknown", "Local file not verified", "Checks paused", MapDisplayCategory.Unknown, "#697C95"),
                }
            )
            {
                using var badge = new StatusDisplayForm();
                badge.Configure(new() { Corner = DisplayCorner.BottomRight });
                var initialBadge = badge.Bounds;
                badge.Render(
                    new("Fixture Crossing", body, cue, color, true)
                    {
                        Category = category,
                        Strong = name is "verified" or "playing" or "warning",
                    }
                );
                var renderedBadge = badge.Bounds;
                PreviewHandles(badge);
                badge.SetDisplayVisible(true);
                Application.DoEvents();
                Check(badge.Width <= 360 && badge.Height <= 150, "Compact badge footprint: " + name + " " + badge.Size);
                Check(
                    badge.DiagnosticSnapshot.Body == body && badge.DiagnosticSnapshot.Cue == cue,
                    "Compact badge preserves evidence scope and activity: " + name
                );
                foreach (string labelName in new[] { "BadgeMap", "BadgeVerdict", "BadgeActivity" })
                {
                    var label = badge.Controls.Find(labelName, true).Single();
                    if (label.Text.Length == 0)
                        continue;
                    var required = TextRenderer.MeasureText(
                        label.Text,
                        label.Font,
                        new(label.Width, int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix
                    );
                    Check(
                        required.Height <= label.Height && label.Parent!.ClientRectangle.Contains(label.Bounds),
                        "Badge text fits: " + name + " " + labelName
                    );
                }
                Check(
                    badge.DiagnosticBoundsWithinScreen,
                    "Compact badge remains within screen bounds: "
                        + initialBadge
                        + " -> "
                        + renderedBadge
                        + " -> "
                        + badge.Bounds
                        + " work "
                        + string.Join(";", Screen.AllScreens.Select(s => s.WorkingArea))
                );
                Picture(badge, "badge-" + name);
                badge.SetDisplayVisible(false);
            }
            foreach (var drag in drags)
            {
                Check(
                    drag.GripPaints >= 4 && drag.PanePaints >= 2,
                    drag.Split + " paints the grip and pane content at multiple positions before mouse-up"
                );
                Check(drag.Layouts < drag.Moves, drag.Split + " coalesces intermediate moves during bursts of input");
                Check(drag.MaxMoveMs < 250, drag.Split + " avoids a long stall on any individual mouse move");
            }
            File.WriteAllText(
                output,
                LobbyWatch.Json.Write(
                    new
                    {
                        passed = true,
                        checks,
                        drags,
                        refresh200TicksMs = refreshMs,
                        game_access = false,
                    }
                )
            );
        }
        catch (Exception error)
        {
            Environment.ExitCode = 1;
            File.WriteAllText(
                output,
                LobbyWatch.Json.Write(
                    new
                    {
                        passed = false,
                        checks,
                        drags,
                        error = error.ToString(),
                    }
                )
            );
        }
    }

    static IEnumerable<Control> Descendants(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
        foreach (var descendant in Descendants(child))
            yield return descendant;
    }
}
