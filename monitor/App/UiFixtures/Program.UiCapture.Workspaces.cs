using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    static async Task CheckMapDetailScroll(WardEvidence details, Func<Task> capture)
    {
        var view = (ScrollableControl)details.Parent!;
        var visible = view.RectangleToScreen(view.ClientRectangle);
        foreach (string label in new[] { "SHA-256", "SHA-1" })
        {
            var copy = details
                .Controls.Find("CopyEvidenceValue", false)
                .Single(c => c.AccessibleName == $"Copy {label}");
            if (!copy.Visible || !visible.Contains(details.RectangleToScreen(copy.Bounds)))
                throw new InvalidOperationException($"Minimum Local maps clips {label}.");
        }
        if (details.Height <= view.ClientSize.Height)
            return;
        view.AutoScrollPosition = new(0, view.DisplayRectangle.Height - view.ClientSize.Height);
        await capture();
        var content = details.RectangleToScreen(details.ClientRectangle);
        if (content.Bottom > visible.Bottom)
            throw new InvalidOperationException(
                $"Local maps hides the last {content.Bottom - visible.Bottom} pixels of the details."
            );
        view.AutoScrollPosition = Point.Empty;
    }

    static async Task CaptureWorkspaceSizes(
        MainForm form,
        string state,
        Func<Form, string, ToolStripDropDown?, Task> shot
    )
    {
        void Click(string name) => Find<Button>(form, name).PerformClick();
        static void CheckMapsHeading(Form window)
        {
            var header = Find<TableLayoutPanel>(window, "LocalMapsHeader");
            var title = (Label)header.GetControlFromPosition(0, 0)!;
            if (
                !title.Visible
                || title.Height < title.PreferredHeight
                || !header.ClientRectangle.Contains(title.Bounds)
            )
                throw new InvalidOperationException(
                    $"Clipped Local maps heading: {title.Bounds} in {header.ClientRectangle}."
                );
        }

        async Task Both(Form window, string name)
        {
            var size = window.Size;
            await shot(window, name, null);
            if (name == "local-maps")
                CheckMapsHeading(window);
            window.Size = window.MinimumSize;
            await shot(window, name + "-minimum", null);
            if (name == "local-maps")
            {
                CheckMapsHeading(window);
                await CheckMapDetailScroll(Find<WardEvidence>(window, "LocalMapsSelection"), () =>
                    shot(window, "local-maps-details-scrolled", null)
                );
            }
            window.Size = size;
        }
        async Task Page(WorkspaceForm page, string name)
        {
            await Both(form, name);
            Click("WorkspaceWindow");
            page.Size = page.MinimumSize;
            await shot(page, name + "-detached-minimum", null);
            if (name == "local-maps")
                CheckMapsHeading(page);
            Click("WorkspaceWindow");
        }
        // Exercise the real separator, leaving native grid dividers and the pointer alone.
        async Task ResizePanes(Form window, string name)
        {
            var split = Find<WardSplit>(window, name);
            var grip = split.Controls.Cast<Control>().Single(c => c.AccessibleRole == AccessibleRole.Separator);
            var initial = grip.Bounds;
            void Press(Keys key) => SendWindowMessage(grip.Handle, 0x0100, (nint)key, 0);
            bool stacked = grip.Width > grip.Height;
            for (int i = 0; i < 12; i++)
                Press(stacked ? Keys.Down : Keys.Right);
            if (grip.Bounds == initial)
                for (int i = 0; i < 12; i++)
                    Press(stacked ? Keys.Up : Keys.Left);
            if (grip.Bounds == initial)
                throw new InvalidOperationException(name + " could not resize the inspector.");
            await shot(window, name + "-resized", null);
            Press(Keys.Home);
            if (grip.Bounds != initial)
                throw new InvalidOperationException(name + " did not reset.");
        }

        form.DiagnosticAdvanced(true);
        form.Size = new Size(1320, 880);
        await Both(form, "monitor");
        await ResizePanes(form, "MonitorSplit");

        Click("MenuAction.Players");
        var players = (PlayersForm)form.DiagnosticWorkspace("Players")!;
        var roster = Find<TabControl>(players, "PlayerTabs");
        var saved = Find<DataGridView>(players, "SavedPlayers");
        var player = saved
            .Rows.Cast<DataGridViewRow>()
            .Select(r => r.DataBoundItem)
            .OfType<PlayersForm.Row>()
            .First(r => r.Avoid);
        players.SelectIdentity(player.Identity!);
        await Page(players, "players");
        await ResizePanes(form, "PlayersSplit");
        roster.SelectedIndex = 0;
        await Both(form, "players-current");
        roster.SelectedIndex = 2;
        await Both(form, "players-hosts");
        roster.SelectedIndex = 1;
        await CaptureRatingHistory(
            players,
            state,
            async name =>
            {
                await Both(form, name);
                if (name == "players-rating-history")
                    await ResizePanes(form, "RatingHistorySplit");
            },
            null
        );

        Click("MenuAction.History");
        var matches = (MatchHistoryForm)form.DiagnosticWorkspace("History")!;
        await Page(matches, "matches");
        await ResizePanes(form, "MatchesSplit");
        Click("ReplayOptions");
        await Both(form, "matches-options");
        using (var online = matches.RecoveryDialog())
        {
            online.Show(form);
            await shot(online, "legion-recovery", null);
            online.Close();
        }
        Click("ReplayOptions");
        var matchTabs = Descendants(matches).OfType<TabControl>().Single();
        matchTabs.SelectedIndex = 1;
        await Both(form, "matches-participants");
        matchTabs.SelectedIndex = 2;
        await Both(form, "matches-evidence");
        matchTabs.SelectedIndex = 0;
        Click("ReviewMatchPlayers");
        await Task.Delay(300);
        using (var review = Application.OpenForms.OfType<PostGameReviewForm>().Single())
        {
            Descendants(review).OfType<WardGrid>().First(g => g.RowCount > 1).DiagnosticClickCell(0, 1);
            await Both(review, "match-review");
            await ResizePanes(review, "MatchReviewSplit");
            review.Close();
        }

        Click("MenuAction.LocalMaps");
        var library = (LocalMapsForm)form.DiagnosticWorkspace("LocalMaps")!;
        for (int i = 0; i < 120 && library.IsProcessing; i++)
            await Task.Delay(40);
        await library.ReadFolder(Path.Combine(state, "Sample maps", "Download"));
        var files = Find<DataGridView>(library, "LocalMapsGrid");
        files.CurrentCell = files
            .Rows.Cast<DataGridViewRow>()
            .Single(r => (string?)r.Cells[1].Value == "River_Crossing_2.0.w3x")
            .Cells[0];
        var preview = Find<PictureBox>(library, "LocalMapPreview");
        for (int i = 0; i < 100 && preview.Image == null; i++)
            await Task.Delay(20);
        if (preview.Image == null)
            throw new IOException("Missing sample map thumbnail.");
        await Page(library, "local-maps");
        await ResizePanes(form, "LocalMapsSplit");
        await ResizePanes(form, "LocalMapPreviewSplit");
        using (var review = await ReviewFixture(state, form))
        {
            review.Show(form);
            await Both(review, "folder-review");
            await ResizePanes(review, "ReviewSplit");
            review.Close();
        }

        Click("MenuAction.Listings");
        var listings = (ListingsForm)form.DiagnosticWorkspace("Listings")!;
        listings.RefreshRows(FixtureListings(1, 20), null);
        Descendants(listings).OfType<WardGrid>().Single().DiagnosticClickCell(0, 3);
        Click("PauseListings");
        await Page(listings, "custom-games");
        await ResizePanes(form, "ListingsSplit");
        Descendants(listings).OfType<TabControl>().Single().SelectedIndex = 1;
        await Both(form, "custom-games-file-check");

        Click("MenuAction.Catalog");
        var catalog = (CatalogWorkspace)form.DiagnosticWorkspace("Catalog")!;
        await Page(catalog, "map-catalogs");
        var series = Find<DataGridView>(catalog, "CatalogSeries");
        series.CurrentCell = series
            .Rows.Cast<DataGridViewRow>()
            .Single(r => Equals(r.Cells["Label"].Value, "Legion TD"))
            .Cells[0];
        await Both(form, "catalog-series");
        await ResizePanes(form, "CatalogSeriesSplit");
        await ResizePanes(form, "CatalogBrowserSplit");
        var personal = Find<Button>(catalog, "PersonalCatalogMenu");
        personal.PerformClick();
        var menu = personal.ContextMenuStrip!;
        try
        {
            await shot(form, "my-catalog-menu", menu);
        }
        finally
        {
            menu.Close();
        }

        Click("MenuAction.Sources");
        var sources = (CatalogWorkspace)form.DiagnosticWorkspace("Sources")!;
        await Page(sources, "catalog-updates");
        await ResizePanes(form, "CatalogSourcesSplit");
        Find<TabControl>(sources, "CatalogUpdateTabs").SelectedIndex = 1;
        await Both(form, "supported-maps");
        await ResizePanes(form, "SupportedMapsSplit");

        Click("MenuAction.Status");
        var messages = (MenuMessagesForm)form.DiagnosticWorkspace("Status")!;
        messages.RenderMessages(Enumerable.Range(1, 8).Select(FixtureMessage).ToArray());
        Click("PauseMessages");
        await Page(messages, "game-status");
        await ResizePanes(form, "MessagesSplit");
    }

    // Inspect the handles assigned to Windows without registering a notification icon on the desktop.
    static void CaptureWindowsIcons(MainForm form, string root, List<string> saved)
    {
        static Icon ExecutableIcon(int size) =>
            Icon.ExtractIcon(Application.ExecutablePath, 0, size)
            ?? throw new InvalidOperationException($"Missing executable icon at {size} px.");

        int[] sizes = [16, 24, 32, 48, 64];
        int width = Math.Max(80, form.LogicalToDeviceUnits(80));
        int heading = form.LogicalToDeviceUnits(48),
            row = width + 16;
        using var icons = new Bitmap((3 + sizes.Length) * width, heading + row * 2);
        using var g = Graphics.FromImage(icons);
        g.Clear(AppTheme.Rail);
        g.FillRectangle(Brushes.WhiteSmoke, 0, heading + row, icons.Width, row);
        void Column(int index, string name, Icon icon)
        {
            var area = new Rectangle(index * width, 0, width, heading);
            TextRenderer.DrawText(
                g,
                $"{name}\n{icon.Width} px",
                AppTheme.Small,
                area,
                AppTheme.Ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            );
            for (int top = heading; top < icons.Height; top += row)
                g.DrawIcon(
                    icon,
                    new Rectangle(
                        area.X + (width - icon.Width) / 2,
                        top + (row - icon.Height) / 2,
                        icon.Width,
                        icon.Height
                    )
                );
        }
        Column(0, "Tray", form.DiagnosticTrayIcon);
        // WM_GETICON returns borrowed handles. FromHandle leaves ownership with the form.
        using var small = Icon.FromHandle(SendWindowMessage(form.Handle, 0x007F, 0, 0));
        using var large = Icon.FromHandle(SendWindowMessage(form.Handle, 0x007F, 1, 0));
        Column(1, "Caption", small);
        Column(2, "Window", large);
        for (int i = 0; i < sizes.Length; i++)
        {
            using var icon = ExecutableIcon(sizes[i]);
            Column(i + 3, "EXE", icon);
        }
        icons.Save(Path.Combine(root, "windows-icons.png"));
        saved.Add("windows-icons.png");
        using var explorer = ExecutableIcon(256);
        using var bitmap = explorer.ToBitmap();
        bitmap.Save(Path.Combine(root, "executable-256.png"));
        saved.Add("executable-256.png");
    }

    static void CaptureWindow(Form window, string path, ToolStripDropDown? popup = null)
    {
        using var image = new Bitmap(window.Width, window.Height);
        PaintWindow(window, image);
        if (popup != null)
        {
            // The help is a separate native window. Put its capture at its actual
            // screen position relative to the parent window.
            if (!popup.Visible || !window.Bounds.Contains(popup.Bounds))
                throw new InvalidOperationException(
                    $"Popup for {Path.GetFileName(path)} must be visible within its window. Visible {popup.Visible}, bounds {popup.Bounds}, window {window.Bounds}."
                );
            using var overlay = new Bitmap(popup.Width, popup.Height);
            PaintWindow(popup, overlay);
            using var drawing = Graphics.FromImage(image);
            drawing.DrawImageUnscaled(overlay, popup.Left - window.Left, popup.Top - window.Top);
        }
        image.Save(path);
    }

    static async Task CaptureRatingHistory(
        PlayersForm page,
        string state,
        Func<string, Task> capture,
        Action<DataGridView, string, int>? dragDivider
    )
    {
        var store = new PlayerRatingHistoryStore(Path.Combine(state, "player-ratings.json"));
        var date = new DateTimeOffset(2026, 11, 12, 18, 0, 0, TimeSpan.Zero);
        var older = new LobbyWatch.Replays.ImportedRatingReplay(
            new string('3', 64),
            "sample-provider",
            "Legion TD Team OZE",
            "11.5-beta",
            new string('5', 64),
            "sample-schema",
            "unspecified",
            "unspecified",
            "replay-startup-reported",
            date,
            date,
            [new("SampleSedge#3134", 1, 1712, 70), new("SampleThyme#3135", 2, 1833, 90)],
            []
        );
        var newer = older with
        {
            ReplaySha256 = new string('4', 64),
            ReplaySavedUtc = date.AddDays(1),
            ImportedUtc = date.AddDays(1),
            Players = [new("SampleSedge#3134", 1, 1720, 71), new("SampleThyme#3135", 2, 1825, 91)],
        };
        store.Import(older);
        store.Import(newer);

        var tabs = (TabControl)page.Controls.Find("PlayerTabs", true).Single();
        var panel = page.DiagnosticRatings;
        panel.ReloadHistory();
        var previous = tabs.SelectedTab;
        var tabsTop = tabs.PointToScreen(Point.Empty).Y;
        tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "Replay archive");
        if (
            tabs.PointToScreen(Point.Empty).Y != tabsTop
            || page.ActiveSearch != page.DiagnosticRatings.Search
            || !page.ActiveSearch.Visible
        )
            throw new InvalidOperationException(
                "Replay archive must keep the tabs in place and expose the replay filter."
            );
        var reload = Descendants(panel).OfType<Button>().Single(button => button.Text == "Reload");
        Descendants(panel).OfType<Button>().Single(button => button.Text == "All players").PerformClick();
        reload.PerformClick();
        var grid = (DataGridView)panel.Controls.Find("RatingHistory", true).Single();
        var row = grid
            .Rows.Cast<DataGridViewRow>()
            .Single(r =>
                r.DataBoundItem is PlayerRatingHistoryEntry item
                && item.ReplaySha256 == older.ReplaySha256
                && item.BattleTag == older.Players[1].BattleTag
            );
        grid.CurrentCell = row.Cells[0];
        if (
            grid.Rows.Count != 4
            || row.Index == 0
            || !Descendants(panel).OfType<TextBox>().Single(box => box.Multiline).Text.Contains(older.ReplaySha256)
        )
            throw new InvalidOperationException(
                "The older replay and its selected player must be visible in the archive."
            );
        await capture("players-rating-history");
        dragDivider?.Invoke(grid, nameof(PlayerRatingHistoryEntry.MapFamily), -24);

        store.RemoveReplay(older.ReplaySha256);
        store.RemoveReplay(newer.ReplaySha256);
        reload.PerformClick();
        if (
            !tabs
                .TabPages.Cast<TabPage>()
                .Select(t => t.Text)
                .SequenceEqual(["Current lobby / match", "Saved players", "Hosts"])
            || tabs.SelectedIndex != 1
            || !page.ActiveSearch.Visible
        )
            throw new InvalidOperationException(
                "Removing the final archive entry must return to Saved players and hide the archive."
            );
        await capture("players-public-after-last-import");
        tabs.SelectedTab = previous;
    }

    static void WriteCaptureFixtures(string state, bool includeExclusions = false)
    {
        var notes = new PlayerNotesStore(Path.Combine(state, "players.json"));
        foreach (
            var (name, note, avoid, rating) in new (string, string, bool, int?)[]
            {
                ("SampleVetch#3136", "Coordinates lanes before starting.", false, 4),
                ("SampleSedge#3134", "Left two games early without a word.", true, 1),
                ("SampleThyme#3135", "Good communication.", false, 5),
                ("SampleSage#3133", "", false, null),
                ("SampleMountainHarbor#12345", "Usually plays East.", false, null),
                ("SampleAspen#3130", "Sends early; hold extra value on wave 5.", false, 3),
                ("SampleAster#3131", "", false, 2),
            }
        )
        {
            BattleTag.TryParse(name, out var tag);
            notes.SaveWithRating(tag!, note, avoid, rating, null);
        }

        var store = new MatchHistoryStore(Path.Combine(state, "match-history.json"));
        var games = new List<RecordedMatch>();
        string[] lobbies = ["Legion TD pros only", "ltd 3v3 no leavers", "LEGION beta test", "ltd fast"];
        for (int i = 0; i < lobbies.Length; i++)
        {
            string id = new((char)('a' + i), 64);
            games.Add(
                new RecordedMatch(
                    id,
                    id,
                    $"Sample match {i + 1}.w3g",
                    DateTimeOffset.UtcNow.AddDays(-i).AddHours(-2),
                    DateTimeOffset.UtcNow,
                    "Legion TD 11.5-beta2",
                    LobbyWatch.Replays.LegionReplayMaps.Supported[2].Sha1,
                    "Legion TD · 11.5-beta2",
                    LobbyWatch.Replays.LegionReplayMaps.CounterProfile,
                    1500000 + i * 240000,
                    true,
                    "Sample teams",
                    [],
                    null,
                    "Sample replay"
                )
                {
                    ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
                    LobbyName = lobbies[i],
                    Host = "SampleVetch#3136",
                    Players =
                    [
                        new("Example#1234", 1, 0, 0, 1807 + i * 9, 100, 55, 0, false),
                        new("SampleVetch#3136", 2, 0, 1, 1760, 80, 42, 0, false),
                        new("SampleSedge#3134", 3, 1, 4, 1712, 70, 40, 0, false),
                        new("SampleThyme#3135", 4, 1, 5, 1833, 90, 48, 0, false),
                    ],
                }
            );
            // Simulate a partial Worker reply without sending anything in preview.
            games[i] = games[i] with
            {
                RemoteStartupVersion = 1,
                Players = games[i].Players.Select(p => p with { RemoteStartupVerified = p.PlayerId != 4 }).ToArray(),
            };
        }
        store.Import(games);
        for (int i = 0; i < games.Count; i++)
            store.Decide(games[i].Id, MatchResultKind.TeamWin, i % 2);
        // One game on a map file nobody has recognised (listed, flagged, not
        // counted) and one on a cheat map (discarded, hidden unless asked for).
        var unrecognised = games[0] with
        {
            Id = new string('e', 64),
            ReplaySha256 = new string('e', 64),
            FileName = "Sample match 5.w3g",
            SavedUtc = DateTimeOffset.UtcNow.AddHours(-1),
            MapName = "Legion TD 11.6-beta1",
            MapSha1 = new string('8', 40),
            Pool = "Legion TD · 11.6-beta1",
            CounterProfile = LobbyWatch.Replays.LegionReplayMaps.CounterProfile,
            TeamEvidence = ReplayMatchImporter.UnpinnedEvidence,
            ExplicitWinnerTeam = 0,
            OutcomeEvidence = "Sample replay",
            LobbyName = "ltd new version test",
        };
        store.Import([
            unrecognised,
            unrecognised with
            {
                Id = new string('f', 64),
                ReplaySha256 = new string('f', 64),
                FileName = "Sample match 6.w3g",
                SavedUtc = DateTimeOffset.UtcNow.AddHours(-30),
                MapName = "Legion TD 11.4c-hf9",
                MapSha1 = new string('9', 40),
                Pool = "Legion TD · 11.4c-hf9",
                LobbyName = "ltd x3 fast",
            },
        ]);
        // What makes it a cheat map is knowledge of the file; here, a manual map review.
        store.ReviewMap(new string('9', 40), true);
        if (includeExclusions)
        {
            var named = LobbyWatch.Replays.LegionReplayMaps.Supported.First(m => m.Sha1 != games[0].MapSha1);
            store.Import([
                games[0] with
                {
                    Id = new string('7', 64),
                    ReplaySha256 = new string('7', 64),
                    SavedUtc = DateTimeOffset.UtcNow,
                    FileName = "Short mismatch.w3g",
                    MapFile = $"Legion_TD_{named.Version}_Team_OZE.w3x",
                    LobbyName = "Legion TD quick lobby",
                    DurationMilliseconds = 88000,
                },
                games[0] with
                {
                    Id = new string('6', 64),
                    ReplaySha256 = new string('6', 64),
                    SavedUtc = DateTimeOffset.UtcNow.AddMinutes(-15),
                    FileName = "Short recording.w3g",
                    LobbyName = "Legion TD restart",
                    DurationMilliseconds = 67000,
                },
            ]);
        }
        store.SavePreferences(
            new() { OwnBattleTag = "Example#1234", Folder = @"C:\Warcraft III\Replays\Autosaved\Multiplayer" }
        );

        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        string[] hosts =
        [
            "SampleVetch#3136",
            "SampleThyme#3135",
            "SampleMountainHarbor#12345",
            "SampleSedge#3134",
            "SampleAspen#3130",
            "SampleAster#3131",
        ];
        string[] stages = ["Played", "Played", "Joined", "Selected", "Played", "Joined"];
        for (int i = 0; i < hosts.Length; i++)
            catalog.SaveLobby(
                new LobbyVisit(
                    "capture-" + i,
                    i < lobbies.Length ? lobbies[i] : "ltd x" + i,
                    hosts[i],
                    // Every other row carries the name as Warcraft sends it, colour markup included.
                    i % 2
                    == 0
                        ? "Legion TD 11.5-beta2"
                        : ColouredMapName,
                    "Maps/Download/Legion_TD_11.5-beta2_Team_OZE.w3x",
                    "",
                    stages[i],
                    DateTimeOffset.UtcNow.AddHours(-i * 7 - 1)
                )
                {
                    ReplayId = i < 2 ? games[i].Id : "",
                }
            );
    }
}
