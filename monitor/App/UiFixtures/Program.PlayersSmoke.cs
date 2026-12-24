using LobbyWatch;
using LobbyWatch.Replays;
using Wc3.SimpleApi;

internal static partial class Program
{
    static void PlayersSmoke(string destination)
    {
        string output = Path.GetFullPath(destination),
            root = Path.Combine(Path.GetDirectoryName(output)!, "players-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        int checks = 0;
        nint foreground = GetForegroundWindow();
        void Check(bool ok, string why)
        {
            if (!ok)
                throw new Exception(why);
            checks++;
        }
        try
        {
            var store = new PlayerNotesStore(Path.Combine(root, "players.json"));
            BattleTag.TryParse("Fixture#1234", out var tag);
            store.Save(tag!, "Avoid fixture", true, null);
            BattleTag.TryParse("FixtureOwner#8102", out var owner);
            store.SaveWithRating(owner!, "Private owner fixture", true, 5, null);
            var roster = new PlayerRosterSnapshot(
                1,
                1,
                1,
                "Maps/Fixture.w3x",
                DateTimeOffset.UtcNow,
                false,
                Array.AsReadOnly(
                    new[]
                    {
                        new LobbyPlayer(0, 1, 0, tag!.Display, tag, false, false, "EU", "20"),
                        new LobbyPlayer(1, 2, 0, owner!.Display, owner, true, false, "", ""),
                    }
                )
            );
            var ratings = new PlayerRatingHistoryStore(Path.Combine(root, "player-ratings.json"));
            using var form = new PlayersForm(() => roster, store, ratings, advanced: true);
            PreviewHandles(form);
            var playerTabs = (TabControl)form.Controls.Find("PlayerTabs", true).Single();
            Check(playerTabs.TabCount == 2, "An empty replay archive stays hidden");
            var ratingPanel = form.DiagnosticRatings;
            ratingPanel.ShowPlayer(null);
            var ratingDetail = Descendants(ratingPanel).OfType<TextBox>().Single(box => box.Multiline);
            var removeImport = Descendants(ratingPanel).OfType<Button>().Single(b => b.Text == "Remove from archive");
            Check(
                !removeImport.Enabled && ratingDetail.Text.Contains("Matches"),
                "Empty replay archive points to Matches and has no removal target"
            );
            var current = (WardGrid)form.Controls.Find("CurrentPlayers", true).Single();
            var ownRow = current
                .Rows.Cast<DataGridViewRow>()
                .Single(r => r.DataBoundItem is PlayersForm.Row { IsOwner: true });
            long before = store.Revision;
            foreach (
                var cell in ownRow
                    .Cells.Cast<DataGridViewCell>()
                    .Where(c => c.OwningColumn!.DataPropertyName is "PersonalRating" or "Note" or "Flag")
            )
                current.DiagnosticClickCell(cell.ColumnIndex, ownRow.Index);
            form.SelectIdentity(owner);
            form.Save();
            Check(
                ownRow.DataBoundItem is PlayersForm.Row { PersonalRating: "(You)", Note: "", Flag: "", SavedNote: null }
                    && !form.Controls.Find("PlayerNote", true).Single().Enabled
                    && store.Revision == before,
                "the owner's current row cannot open or save a record"
            );
            form.SelectIdentity(tag);
            var note = form.Controls.Find("PlayerNote", true).OfType<TextBox>().Single();
            var flag = form.Controls.Find("PlayerAvoid", true).OfType<CheckBox>().Single();
            Check(note.Text == "Avoid fixture" && flag.Checked, "saved note and flag loaded by identity");
            note.Text = "Unsaved edit";
            flag.Checked = false;
            var imported = new ImportedRatingReplay(
                new string('a', 64),
                "fixture-provider",
                "Legion TD Team OZE",
                "11.5-beta",
                LegionReplayMaps.Supported[1].Sha256,
                "team-oze-save-29-v1",
                "unspecified",
                "unspecified",
                "replay-startup-reported",
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                [new(tag.Display, 1, 2647, 626), new("Fixture#12345", 2, 1500, 12)],
                []
            );
            ratings.Import(imported);
            form.RefreshRoster();
            Check(note.Text == "Unsaved edit" && !flag.Checked, "rating import preserves dirty note and flag");
            Check(
                form.DiagnosticSnapshot.Saved == 1
                    && form.DiagnosticRatings.DiagnosticRows == 1
                    && current
                        .Rows.Cast<DataGridViewRow>()
                        .Any(r => r.DataBoundItem is PlayersForm.Row { Elo: "—", Games: "—", IsOwner: false }),
                "Unlinked archive rows stay out of the roster and saved player list, and the archive filters by full tag"
            );
            form.DiagnosticRatings.ShowPlayer(null);
            Check(form.DiagnosticRatings.DiagnosticRows == 2, "all players history view");
            BattleTag.TryParse("NoRating#1999", out var missingRating);
            ratingPanel.ShowPlayer(missingRating);
            Check(
                ratingDetail.Text.Contains("match this BattleTag") && !removeImport.Enabled,
                "An empty rating filter explains how to retrieve the other players"
            );
            ratingPanel.ShowPlayer(null);
            CheckRatingHistorySelection(form, ratings, imported, Check);
            form.DiagnosticRatings.ShowPlayer(tag);
            var search = (TextBox)form.Controls.Find("PlayerSearch", true).Single();
            var add = (Button)form.Controls.Find("OpenBattleTag", true).Single();
            Check(
                add.Text == "Add player" && !add.Enabled && form.Controls.Find("AddBattleTag", true).Length == 0,
                "A single search field also accepts BattleTags and starts with Add player disabled"
            );
            int buttonWidth = add.Width;
            search.Text = "  fixture#1234 ";
            Check(
                add.Text == "Edit player" && add.Enabled && add.Width == buttonWidth && note.Text == "Unsaved edit",
                "A complete saved tag changes Add to Edit without moving the toolbar or editor"
            );
            search.Text = "Fixture#12345";
            Check(add.Text == "Add player" && add.Enabled, "A replay-only namesake has no saved private entry to edit");
            foreach (
                string query in new[]
                {
                    "Fixture",
                    "Fixture#",
                    "Fixture#1",
                    "Fixture#123x",
                    "Fixture##1234",
                    owner.Display,
                }
            )
            {
                search.Text = query;
                Check(
                    !add.Enabled && note.Text == "Unsaved edit",
                    "Only complete non-owner BattleTags can enable Add player: " + query
                );
            }
            search.Text = "  新人#1234  ";
            Check(
                add.Enabled && note.Text == "Unsaved edit",
                "Pasting a complete Unicode BattleTag enables Add without opening or saving"
            );
            search.Text = "NoSuchFixture";
            Check(
                form.Controls.Find("SavedPlayersEmpty", true).Single().Text.Contains("No saved players match")
                    && form.Controls.Find("CurrentPlayersEmpty", true).Single().Text.Contains("in this roster match"),
                "Empty searches identify the correct player list"
            );
            Check(
                form.DiagnosticSnapshot.Saved == 0 && note.Text == "Unsaved edit",
                "Player search filters rows without changing an unsaved note"
            );
            var reveal = form.Controls.Find("RevealEditedPlayer", true).OfType<Button>().SingleOrDefault();
            Check(
                reveal?.AccessibleName?.Contains(tag.Display) == true
                    && reveal.Enabled
                    && reveal.Text.Contains("Clear search")
                    && form.Controls.Find("SavePlayer", true).Single() is Button save
                    && save.Text.Contains(tag.Display)
                    && save.AccessibleName!.Contains(tag.Display),
                "A filtered draft shows its destination and a clear-search action"
            );
            search.Clear();
            Check(!reveal!.Enabled, "The edited player is back in view after clearing the filter");
            Check(
                form.DiagnosticSnapshot.Saved == 1 && note.Text == "Unsaved edit",
                "Clearing player search restores records without changing the editor"
            );
            roster = roster with { Revision = 2, Players = Array.Empty<LobbyPlayer>() };
            form.RefreshRoster();
            Check(note.Text == "Unsaved edit" && !flag.Checked, "lobby refresh cannot destroy dirty editor");
            Check(
                reveal.Enabled && reveal.AccessibleName!.Contains(tag.Display),
                "A departed player can be found in Saved players"
            );
            var personal = (ComboBox)form.Controls.Find("PersonalRating", true).Single();
            personal.SelectedIndex = 3;
            form.Save();
            Check(
                store.Find(tag) is { Note: "Unsaved edit", Avoid: false, PersonalRating: 3 },
                "editor saves to full account key"
            );
            roster = roster with { Revision = 3, Frozen = true };
            form.RefreshRoster();
            Check(form.DiagnosticSnapshot.Status.StartsWith("Match roster"), "in-game view labels frozen roster");
            roster = PlayerRosterSnapshot.Empty with { Revision = 4 };
            form.RefreshRoster();
            Check(
                form.DiagnosticSnapshot.Current == 0 && form.DiagnosticSnapshot.Saved == 2,
                "leaving clears roster but retains saved notes without adding archive-only players"
            );
            var grid = ((TabControl)form.Controls.Find("PlayerTabs", true).Single())
                .TabPages[1]
                .Controls.OfType<DataGridView>()
                .Single();
            (Color Normal, Color Selected) ReadInk(DataGridViewRow row, string property, bool formatted = true)
            {
                var cell = row.Cells.Cast<DataGridViewCell>().Single(c => c.OwningColumn!.DataPropertyName == property);
                // FormattedValue skips inherited colors. Read those directly for the uncolored note.
                if (!formatted)
                {
                    var inherited = cell.InheritedStyle;
                    return (inherited.ForeColor, inherited.SelectionForeColor);
                }
                (Color Normal, Color Selected) ink = default;
                void ReadCellStyle(object? sender, DataGridViewCellFormattingEventArgs e)
                {
                    if (e.RowIndex == row.Index && e.ColumnIndex == cell.ColumnIndex)
                        ink = (e.CellStyle.ForeColor, e.CellStyle.SelectionForeColor);
                }
                grid.CellFormatting += ReadCellStyle;
                _ = cell.FormattedValue;
                grid.CellFormatting -= ReadCellStyle;
                return ink;
            }
            static bool ShowsInk((Color Normal, Color Selected) ink, Color expected) =>
                ink.Normal.ToArgb() == expected.ToArgb() && ink.Selected.ToArgb() == expected.ToArgb();
            Color[] expectedRatings =
            [
                AppTheme.Muted,
                Color.FromArgb(255, 140, 148),
                Color.FromArgb(255, 170, 112),
                Color.FromArgb(255, 210, 113),
                Color.FromArgb(186, 230, 133),
                Color.FromArgb(93, 221, 151),
            ];
            for (int score = 0; score < expectedRatings.Length; score++)
            {
                personal.SelectedItem = score == 0 ? "Unrated" : $"{score}/5";
                Color noteInk = score == 0 ? AppTheme.Ink : expectedRatings[score];
                Check(
                    personal.SelectedIndex == score && note.ForeColor == noteInk,
                    $"the existing rating choices color the editor's note for score {score}"
                );
                flag.Checked = true;
                form.Save();
                var row = grid
                    .Rows.Cast<DataGridViewRow>()
                    .Single(r => r.DataBoundItem is PlayersForm.Row entry && entry.Identity == tag);
                Check(
                    ShowsInk(ReadInk(row, "PersonalRating"), expectedRatings[score]),
                    $"score {score} keeps its grid color on selection"
                );
                Check(
                    ShowsInk(ReadInk(row, "Note", formatted: score != 0), noteInk) && note.ForeColor == noteInk,
                    $"the note keeps its color for score {score}, on selection and after saving"
                );
                Check(
                    row.DataBoundItem is PlayersForm.Row { Flag: "AVOID", Note: "Unsaved edit" } && flag.Checked,
                    $"score {score} retains the note and independent Avoid flag"
                );
            }
            object? source = grid.DataSource;
            for (int i = 0; i < 1000; i++)
                form.RefreshRoster();
            Check(ReferenceEquals(source, grid.DataSource), "unchanged timer ticks do not rebind saved players");
            foreach (var (name, size) in new[] { ("normal", form.Size), ("minimum", form.MinimumSize) })
            {
                form.Size = size;
                PreviewHandles(form);
                form.PerformLayout();
                Check(!form.Visible && GetForegroundWindow() == foreground, "preview cannot steal game focus");
                // The editor sits inside a rounded frame; both must fit their parents.
                var noteFrame = note.Parent!;
                Check(
                    noteFrame.Width > 260
                        && note.Height > 100
                        && noteFrame.ClientRectangle.Contains(note.Bounds)
                        && noteFrame.Parent!.ClientRectangle.Contains(noteFrame.Bounds),
                    $"note editor fits: frame {noteFrame.Bounds}, editor {note.Bounds}"
                );
                Check(flag.Parent!.ClientRectangle.Contains(flag.Bounds), "avoid control visible");
                using var picture = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size));
                picture.Save(Path.Combine(Path.GetDirectoryName(output)!, "players-" + name + ".png"));
                var tabs = (TabControl)form.Controls.Find("PlayerTabs", true).Single();
                tabs.SelectedIndex = 2;
                PreviewHandles(form);
                form.PerformLayout();
                var importButton = form.Controls.Find("ImportCompletedReplay", true).SingleOrDefault();
                Check(
                    importButton == null && removeImport.Parent!.ClientRectangle.Contains(removeImport.Bounds),
                    "The archive has no new import workflow and the removal button fits"
                );
                Check(!form.Visible && GetForegroundWindow() == foreground, "history preview remains hidden");
                using var historyPicture = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(historyPicture, new Rectangle(Point.Empty, form.Size));
                historyPicture.Save(Path.Combine(Path.GetDirectoryName(output)!, "players-history-" + name + ".png"));
                tabs.SelectedIndex = 0;
            }
            using var host = new MainForm(true, Path.Combine(root, "preview-state"), false);
            host.DiagnosticAdvanced(true);
            string playersHelp = host.Controls.Find("MenuAction.Players", true).Single().AccessibleDescription ?? "";
            Check(
                playersHelp.Contains("Replay archive") && playersHelp.Contains("Matches"),
                "Sidebar help directs imports to Matches and distinguishes the replay archive"
            );
            var nav = (TableLayoutPanel)host.Controls.Find("MenuActionBar", true).Single();
            foreach (bool advanced in new[] { true, false })
            {
                host.DiagnosticAdvanced(advanced);
                foreach (Size size in new[] { host.Size, host.MinimumSize })
                {
                    host.Size = size;
                    PreviewHandles(host);
                    host.PerformLayout();
                    // This form stays hidden, so Visible is false for every button.
                    // Collapsed rows retain their inactive controls' previous bounds.
                    var items = nav
                        .Controls.Cast<Control>()
                        .Where(c => nav.RowStyles[nav.GetRow(c)].Height > 0)
                        .ToArray();
                    string[] expected = advanced
                        ?
                        [
                            "MAIN",
                            "MenuAction.Monitor",
                            "MenuAction.Players",
                            "MenuAction.History",
                            "MAPS",
                            "MenuAction.LocalMaps",
                            "CheckMapFolder",
                            "DEFINITIONS",
                            "MenuAction.Catalog",
                            "MenuAction.Sources",
                            "DEBUG",
                            "MenuAction.Listings",
                            "MenuAction.Status",
                        ]
                        : ["MAIN", "MenuAction.Monitor", "MenuAction.Recent", "MAPS", "CheckMapFolder"];
                    Check(
                        items
                            .OrderBy(c => nav.GetRow(c))
                            .Select(c => c is Label ? c.Text : c.Name)
                            .SequenceEqual(expected),
                        "The sidebar groups map actions and diagnostics in the expected order"
                    );
                    var monitor = (WardButton)items.Single(c => c.Name == "MenuAction.Monitor");
                    var checkFolder = (WardButton)items.Single(c => c.Name == "CheckMapFolder");
                    Check(
                        checkFolder.Navigation
                            && checkFolder.Symbol != null
                            && checkFolder.Right == monitor.Right
                            && checkFolder.Left == monitor.Left
                            && checkFolder.Top
                                > items
                                    .Single(c => advanced ? c.Name == "MenuAction.LocalMaps" : c.Text == "MAPS")
                                    .Bottom
                            && (!advanced || items.Single(c => c.Text == "DEFINITIONS").Top >= checkFolder.Bottom + 8),
                        "Check folder is a workspace with space above it and before Definitions"
                    );
                    foreach (var heading in items.OfType<Label>())
                        Check(
                            nav.ClientRectangle.Contains(heading.Bounds)
                                && heading.Height >= heading.Font.Height
                                && heading.Width >= TextRenderer.MeasureText(heading.Text, heading.Font).Width,
                            "Sidebar heading fits: " + heading.Text
                        );
                    foreach (var button in items.OfType<WardButton>())
                    {
                        if (
                            button.Name
                            is "MenuAction.Catalog"
                                or "MenuAction.Sources"
                                or "MenuAction.Listings"
                                or "MenuAction.Status"
                        )
                            Check(
                                button.Navigation
                                    && button.Symbol != null
                                    && button.Left == monitor.Left
                                    && button.Size == monitor.Size
                                    && button.Font.Size < monitor.Font.Size
                                    && button.ForeColor != monitor.ForeColor,
                                "Secondary pages keep full-size click targets with lighter typography: " + button.Name
                            );
                        Check(
                            nav.ClientRectangle.Contains(button.Bounds)
                                && button.CanShowText(button.Text, button.Width),
                            $"main menu action fits: {button.Name} at {size}, bounds {button.Bounds}, needs {button.PreferredSize}"
                        );
                        Check(
                            !items.Any(c => c != button && c.Bounds.IntersectsWith(button.Bounds)),
                            "menu action does not overlap: " + button.Name
                        );
                    }
                    Check(!host.Visible && GetForegroundWindow() == foreground, "main preview remains hidden");
                }
            }
            File.WriteAllText(
                output,
                Json.Write(
                    new
                    {
                        passed = true,
                        checks,
                        game_access = false,
                        window_shown = false,
                    }
                )
            );
        }
        catch (Exception error)
        {
            Environment.ExitCode = 1;
            File.WriteAllText(
                output,
                Json.Write(
                    new
                    {
                        passed = false,
                        checks,
                        error = error.ToString(),
                    }
                )
            );
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static void CheckRatingHistorySelection(
        PlayersForm form,
        PlayerRatingHistoryStore ratings,
        ImportedRatingReplay older,
        Action<bool, string> check
    )
    {
        var tabs = (TabControl)form.Controls.Find("PlayerTabs", true).Single();
        int previousTab = tabs.SelectedIndex;
        tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "Replay archive");
        check(
            form.ActiveSearch == form.DiagnosticRatings.Search,
            "Replay archive uses its own BattleTag filter for Ctrl+F"
        );
        PreviewHandles(form);
        var history = form.DiagnosticRatings;
        var grid = (DataGridView)history.Controls.Find("RatingHistory", true).Single();
        var details = Descendants(history).OfType<TextBox>().Single(box => box.Multiline);
        string player = older.Players[1].BattleTag;
        var selected = grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Cells[0].Value, player));
        grid.CurrentCell = selected.Cells[0];
        check(
            Descendants(history).OfType<Button>().Single(button => button.Text == "Remove from archive").Enabled,
            "Saved rating observations can be selected and managed in either build"
        );
        var newer = older with { ReplaySha256 = new string('b', 64), ReplaySavedUtc = older.ReplaySavedUtc.AddDays(1) };
        ratings.Import(newer);
        form.RefreshRoster();
        check(
            grid.Rows.Count == 4
                && Equals(grid.CurrentRow?.Cells[0].Value, player)
                && details.Text.Contains(older.ReplaySha256),
            "a newer import keeps the selected player's original replay and details"
        );
        grid.CurrentCell = grid.Rows[0].Cells[0];
        check(
            details.Text.Contains(newer.ReplaySha256),
            "choosing the newest observation immediately shows its replay details"
        );
        check(
            history.Controls.Find("ImportCompletedReplay", true).Length == 0,
            "New replay imports are handled in Matches only"
        );
        ratings.RemoveReplay(newer.ReplaySha256);
        form.RefreshRoster();
        tabs.SelectedIndex = previousTab;
    }
}
