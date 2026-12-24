using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    static MatchHistoryStore ScoreboardHistoryFixture(string path, bool earlyDraw = false)
    {
        string[] names = ["Cedar#1234", "Alder#2345", "Birch#3456", "Aspen#4567"];
        var roster = names
            .Select(
                (name, index) =>
                {
                    BattleTag.TryParse(name, out var tag);
                    return new LobbyPlayer(index, index + 1, index / 2, name, tag, index == 0, false, "", "")
                    {
                        ColorIndex = index + 1,
                    };
                }
            )
            .ToArray();
        var end = new DateTimeOffset(2026, 11, 20, 20, 45, 0, TimeSpan.Zero);
        const string file = "Legion_TD_11.4c-hf9_Team_OZE.w3x";
        var session = new PostGameSession(
            Guid.NewGuid().ToString("N"),
            file,
            end.AddMinutes(earlyDraw ? -6 : -33),
            end,
            roster
        )
        {
            LobbyName = "Friday Legion",
            MapName = "Legion TD 11.4c-hf9",
            Host = names[0],
            MapSha1 = LobbyWatch.Replays.LegionReplayMaps.Supported[0].Sha1,
            ScoreWinner = earlyDraw ? null : 0,
        };
        var store = new MatchHistoryStore(path);
        store.SavePreferences(
            new() { OwnBattleTag = names[0], Folder = Path.Combine(Path.GetDirectoryName(path)!, "sample-replays") }
        );
        if (earlyDraw)
        {
            store.RecordScoreboard(
                session,
                end,
                [
                    new(names[0], "Draw", 1790, 0),
                    new(names[1], "Draw", 1825, -10),
                    new(names[2], "Draw", 1770, 0),
                    new(names[3], "Draw", 1840, 0),
                ]
            );
            string hash = new('b', 64);
            var players = roster
                .Select(
                    (p, i) =>
                        new MatchPlayer(p.Name, p.PlayerId, p.Team, p.ColorIndex!.Value, null, null, null, null, i == 1)
                        {
                            LeftAtMilliseconds = i == 1 ? 42000 : null,
                        }
                )
                .ToArray();
            store.Import([
                new RecordedMatch(
                    hash,
                    hash,
                    "Sample-draw.w3g",
                    end,
                    end,
                    session.MapName,
                    session.MapSha1,
                    "Legion TD · 11.4c-hf9",
                    "",
                    360000,
                    true,
                    "Teams from replay slots.",
                    players,
                    null,
                    "The replay recorded a draw."
                )
                {
                    ExplicitDraw = true,
                    MapFile = file,
                    ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
                },
            ]);
        }
        else
        {
            LegionScoreboardRow[] rows =
            [
                new(names[0], "Win", 1790, 26),
                new(names[1], "Loss", 1825, 7),
                new(names[2], "Loss", 1770, -11),
                new(names[3], "Loss", 1840, 0),
            ];
            var table = new LegionBoardTable(
                [
                    ["", .. names],
                    ["Winner/Loser", "Winner", "Loser", "Loser", "Loser"],
                    ["ELO", "1816 (+26)", "1832 (+7)", "1759 (-11)", "1840 (+0)"],
                    ["Win Streak", "2", "0", "0", "0"],
                    ["Game Length", "00:33:00 (Level 20)", "", "Most Wood", names[1]],
                ],
                "Legion TD"
            );
            store.RecordSession(LegionScoreboard.Attach(session, end, rows, table));
        }
        return store;
    }

    static DataGridViewRow SelectScoreboardParticipant(MatchHistoryForm window)
    {
        window.RefreshView();
        var roster = (DataGridView)window.Controls.Find("MatchParticipants", true).Single();
        var tab = (TabPage)roster.Parent!.Parent!;
        ((TabControl)tab.Parent!).SelectedTab = tab;
        var row = roster.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells[0].Value, "Alder#2345"));
        roster.CurrentCell = row.Cells[0];
        return row;
    }

    static void CheckHistoryMapFilters(string root, RecordedMatch sample, Action<bool, string> check)
    {
        var store = new MatchHistoryStore(Path.Combine(root, "map-filter-history.json"));
        var minute = new DateTimeOffset(2026, 11, 22, 16, 45, 0, TimeSpan.Zero);
        var first = sample with { Pool = "All maps", LobbyName = "First replay", SavedUtc = minute.AddSeconds(10) };
        var second = sample with
        {
            Id = new string('d', 64),
            ReplaySha256 = new string('d', 64),
            Pool = "Fixture · all versions",
            LobbyName = "Second replay",
            SavedUtc = minute.AddSeconds(20),
        };
        store.Import([first, second]);
        var roster = sample
            .Players.GroupBy(p => p.Team)
            .Select(team => team.First())
            .Select(
                (p, slot) =>
                {
                    BattleTag.TryParse(p.BattleTag, out var tag);
                    return new LobbyPlayer(slot, p.PlayerId, p.Team, p.BattleTag, tag, false, false, "", "");
                }
            )
            .ToArray();
        store.RecordSession(
            new(Guid.NewGuid().ToString("N"), "Fixture.w3x", minute.AddMinutes(-10), minute.AddSeconds(30), roster)
            {
                LobbyName = "Observed game",
            }
        );
        using var window = new MatchHistoryForm(store, new(store));
        PreviewHandles(window);
        window.RefreshView();
        var map = (WardComboBox)window.Controls.Find("HistoryPool", true).Single();
        var grid = (DataGridView)window.Controls.Find("RecordedMatches", true).Single();
        string[] Titles() =>
            grid
                .Rows.Cast<DataGridViewRow>()
                .Select(row =>
                    row
                        .Cells.Cast<DataGridViewCell>()
                        .Single(cell => cell.OwningColumn!.DataPropertyName == "LobbyAndMap")
                        .Value!.ToString()!
                        .Split('\n')[0]
                )
                .ToArray();
        var all = Titles();
        var choices = (ComboBox)window.Controls.Find("MatchResultChoice", true).Single();
        check(
            window.Controls.Find("SaveMatchResult", true).Single().Enabled
                && choices.Items.Cast<object>().Any(c => c.ToString() == "Team 1 won")
                && choices.Items.Cast<object>().Any(c => c.ToString() == "Draw / no contest"),
            "An observed two-team game offers result review without a scoreboard or replay"
        );
        // Observed matches now have their own pool alongside the two replay pools.
        map.SelectedIndex = map.FindStringExact("Map: All maps");
        var firstOnly = Titles();
        map.SelectedIndex = map.FindStringExact("Map: Fixture · all versions");
        var secondOnly = Titles();
        map.SelectedIndex = map.FindStringExact("Fixture.w3x");
        check(
            Titles().SequenceEqual(["Observed game"]),
            "The map filter includes the observed game independently of replays"
        );
        check(
            all.SequenceEqual(["Observed game", "Second replay", "First replay"]),
            $"Observed games and replays in the same minute sort by recorded time: {string.Join(", ", all)}"
        );
        check(
            firstOnly.SequenceEqual(["First replay"]) && secondOnly.SequenceEqual(["Second replay"]),
            $"Each saved pool selects its own game: [{string.Join(", ", firstOnly)}], [{string.Join(", ", secondOnly)}]"
        );
    }

    static void MatchHistorySmoke(string destination)
    {
        string output = Path.GetFullPath(destination),
            root = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(root);
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok)
                throw new Exception(message);
            checks++;
        }
        try
        {
            var boardStore = ScoreboardHistoryFixture(
                Path.Combine(root, "scoreboard-" + Guid.NewGuid().ToString("N") + ".json")
            );
            using (var boardWindow = new MatchHistoryForm(boardStore, new(boardStore)))
            {
                PreviewHandles(boardWindow);
                var selectedRow = SelectScoreboardParticipant(boardWindow);
                var boardSummary = (StatusFacts)boardWindow.Controls.Find("ParticipantScoreboardElo", true).Single();
                Check(
                    boardWindow.DiagnosticRows == 1
                        && Equals(
                            selectedRow
                                .Cells.Cast<DataGridViewCell>()
                                .Single(c => c.OwningColumn!.DataPropertyName == "Result")
                                .Value,
                            "Loss"
                        ),
                    "A scoreboard-only game appears once and shows a winning teammate's individual loss"
                );
                Check(
                    boardSummary.ValueAt(0) == "1825"
                        && boardSummary.ValueAt(1) == "+7"
                        && boardSummary.ValueAt(2) == "1832"
                        && boardSummary.ValueAt(3) == "Loss"
                        && boardWindow
                            .Controls.Find("ParticipantOwner", true)
                            .Single()
                            .Text.Contains(LegionScoreboard.Source),
                    "Selecting another participant shows their starting ELO, signed change, resulting ELO and direct source in normal mode"
                );
                var detail = Descendants(boardWindow).OfType<TextBox>().Single(t => t.Multiline).Text;
                Check(
                    detail.Contains("No matching saved replay") && !detail.Contains("Replay SHA-256"),
                    "Observed scoreboard evidence carries no replay identity"
                );
                Check(
                    detail.Contains("Captured Legion scoreboard")
                        && detail.Contains("Win Streak")
                        && detail.Contains("Most Wood"),
                    "Result evidence includes additional player statistics and awards"
                );
                var review = MatchReviewView.From(boardStore.Snapshot.Matches.Single(), boardStore.Snapshot);
                var member = review.Players.Single(p => p.Name == "Alder#2345");
                Check(
                    !review.ReplayAvailable
                        && member
                            is {
                                Result: "Loss",
                                GameElo: "1825 → 1832 (+7)",
                                RosterElo: "1832 (+7)",
                                HasReportedElo: true
                            },
                    "Post-game review separates a player's loss from their positive ELO change"
                );
                var observed = boardStore.ObservedGames.Single();
                var unlinked = MatchReviewView.Waiting(observed, standing: boardStore.Standing(observed));
                var discarded = MatchReviewView.Waiting(observed, standing: new(MapStanding.Cheat, "Marked by you."));
                Check(
                    !unlinked.Counted
                        && unlinked.Players.Single(p => p.Name == member.Name).Scoreboard == member.Scoreboard
                        && discarded.Players.All(p => p.Scoreboard == null && p.Result == "Ignored"),
                    "Ambiguous replay links preserve the observed rows for review and respect map exclusions"
                );
            }
            using (
                var directory = new PlayersForm(
                    () => PlayerRosterSnapshot.Empty,
                    new(Path.Combine(root, "board-notes.json")),
                    new(Path.Combine(root, "board-ratings.json")),
                    boardStore,
                    advanced: true
                )
            )
            {
                PreviewHandles(directory);
                directory.RefreshRoster();
                var grid = (DataGridView)directory.Controls.Find("SavedPlayers", true).Single();
                var row = grid
                    .Rows.Cast<DataGridViewRow>()
                    .Select(r => (PlayersForm.Row)r.DataBoundItem!)
                    .Single(p => p.BattleTag == "Alder#2345");
                Check(
                    row.Elo == "1832"
                        && row.Record == "0 / 1 / 0"
                        && row.Position == "Match History"
                        && row.EloHelp.Contains(LegionScoreboard.Source),
                    "The player directory uses the resulting scoreboard ELO and personal record without an imported replay"
                );
            }
            var store = new MatchHistoryStore(Path.Combine(root, "fixture-" + Guid.NewGuid().ToString("N") + ".json"));
            var one = new RecordedMatch(
                new string('a', 64),
                new string('a', 64),
                "Fictional match.w3g",
                DateTimeOffset.UtcNow.AddDays(-2),
                DateTimeOffset.UtcNow,
                "Legion TD · Fixture",
                new string('b', 40),
                "Legion TD · Fixture",
                "fixture",
                1800000,
                true,
                "Synthetic teams",
                [],
                null,
                "Fixture for UI validation"
            )
            {
                ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
            };
            one = one with
            {
                Players =
                [
                    new("Example#1234", 1, 0, 0, 2400, 100, 55, 0, false),
                    new("Teammate#5678", 2, 0, 1, 2200, 80, 42, 0, false),
                    new("Opponent#3456", 3, 1, 4, 2100, 70, 40, 0, false),
                    new("Rival#4567", 4, 1, 5, 2300, 90, 48, 0, false),
                ],
            };
            CheckHistoryMapFilters(root, one, Check);
            var two = one with
            {
                Id = new string('c', 64),
                ReplaySha256 = new string('c', 64),
                SavedUtc = DateTimeOffset.UtcNow.AddDays(-1),
                FileName = "Second fictional match.w3g",
            };
            store.Import([one, two]);
            store.Decide(one.Id, MatchResultKind.TeamWin, 0);
            store.Decide(two.Id, MatchResultKind.TeamWin, 1);
            store.SavePreferences(
                new() { OwnBattleTag = "Example#1234", Folder = @"C:\Warcraft III\Replays\Autosaved\Multiplayer" }
            );
            BattleTag.TryParse("Teammate#5678", out var selected);
            var service = new ReplayHistoryService(store);
            using (
                var dialog = new LegionRecoveryDialog(
                    store.Preferences,
                    "decoder.example.org",
                    one with
                    {
                        CounterProfile = LobbyWatch.Replays.LegionReplayMaps.CounterProfile,
                    }
                )
            )
            {
                PreviewHandles(dialog);
                Check(
                    dialog.Controls.Find("OnlineDecoder", true).Length == 0
                        && dialog.Controls.Find("AutoRecover", true).Length == 0
                        && dialog.Target == null
                        && new[] { "RecoverPlayer", "RecoverHistory", "RecoverSelected", "RecoverFiles" }.All(key =>
                            dialog.Controls.Find(key, true).Single().Enabled
                        ),
                    "manual recovery for individual players, games, files and history without automatic consent"
                );
                Check(
                    Descendants(dialog).OfType<Label>().Any(label => label.Text == RecoveryPreview.PrivacyNotice),
                    "the options dialog uses the same privacy explanation as the final confirmation"
                );
            }
            string badFolder = Path.Combine(root, "unavailable-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(badFolder);
            string badReplay = Path.Combine(badFolder, "Unreadable fixture.w3g");
            File.WriteAllText(badReplay, "bad");
            File.SetLastWriteTimeUtc(badReplay, DateTime.UtcNow.AddMinutes(-1));
            Task.Run(() => service.ScanAsync(new() { Folder = badFolder })).GetAwaiter().GetResult();
            // Local skill is an experimental setting, off by default.
            var columnStore = new SettingsStore(Path.Combine(root, "fixture-columns.json"));
            var prefs = new Settings();
            using (var plain = new MatchHistoryForm(store, service, selected, advanced: true, saveColumns: choices =>
                {
                    prefs.Presentation.MatchColumns = choices;
                    columnStore.Save(prefs);
                }))
            {
                PreviewHandles(plain);
                plain.RefreshView();
                bool Shown(string grid, string property) =>
                    ((DataGridView)plain.Controls.Find(grid, true).Single())
                        .Columns.Cast<DataGridViewColumn>()
                        .Single(c => c.DataPropertyName == property)
                        .Visible;
                string Summary() => plain.Controls.Find("PlayerHistorySummary", true).Single().Text;
                string Overview() => plain.Controls.Find("SelectedMatchSummary", true).Single().Text;
                Check(
                    !Shown("RecordedMatches", "LocalSkill")
                        && !Shown("MatchParticipants", "LocalSkill")
                        && !Shown("RecordedMatches", "GameElo"),
                    "Local skill columns are hidden unless the experimental setting is on"
                );
                var participants = (WardGrid)plain.Controls.Find("MatchParticipants", true).Single();
                var ownerRow = participants
                    .Rows.Cast<DataGridViewRow>()
                    .Single(r => Equals(r.Cells[0].Value, "Example#1234 (You)"));
                var opening = ownerRow
                    .Cells.Cast<DataGridViewCell>()
                    .Single(c => c.OwningColumn!.DataPropertyName == "GameElo");
                Check(
                    Equals(opening.Value, "2400")
                        && opening.ToolTipText.Contains("Games: 100")
                        && opening.ToolTipText.Contains("Wins: 55")
                        && opening.ToolTipText.Contains("Leaves: 0"),
                    "Match participants explain the starting counters separately from the local record"
                );
                long before = store.Revision;
                participants.CurrentCell = ownerRow.Cells[0];
                participants.DiagnosticClickCell(0, ownerRow.Index);
                Check(
                    participants.CurrentRow == ownerRow
                        && plain.Controls.Find("ParticipantOwner", true).Single().Text.StartsWith("This is you.")
                        && store.Revision == before
                        && participants.ReadOnly,
                    "the configured owner is marked in read-only participants"
                );
                Check(
                    !Summary().Contains("skill", StringComparison.OrdinalIgnoreCase)
                        && Summary().Contains("1W / 1L")
                        && !Overview().Contains("skill", StringComparison.OrdinalIgnoreCase)
                        && Overview().Contains("Game ELO"),
                    "Without the setting the record shows results only: " + Summary()
                );
                Check(
                    !((TextBox)Descendants(plain).OfType<TextBox>().Single(t => t.Multiline)).Text.Contains(
                        "Local skill"
                    ),
                    "Without the setting the result evidence does not describe local skill"
                );
                using (var optional = plain.ColumnChooser())
                {
                    var options = (CheckedListBox)optional.Controls.Find("ColumnChecklist", true).Single();
                    for (int i = 0; i < options.Items.Count; i++)
                        if (
                            options.Items[i].ToString()!.StartsWith("Local skill")
                            || options.Items[i].ToString() == "Game ELO"
                        )
                            options.SetItemChecked(i, true);
                    plain.SetMatchColumns(optional.Choices());
                }
                Check(
                    Shown("RecordedMatches", "GameElo") && !Shown("RecordedMatches", "LocalSkill"),
                    "optional columns follow the chooser and the local skill setting"
                );
                plain.SetLocalSkill(true);
                Check(
                    Shown("RecordedMatches", "LocalSkill")
                        && Shown("MatchParticipants", "LocalSkill")
                        && Summary().Contains("Local skill")
                        && Overview().Contains("Local skill:"),
                    "Turning the setting on shows local skill without reopening the page"
                );
                plain.SetAdvanced(false);
                Check(
                    !Shown("RecordedMatches", "LocalSkill") && Shown("MatchParticipants", "LocalSkill"),
                    "Normal mode still keeps the match list short"
                );
                plain.SetLocalSkill(false);
                plain.SetAdvanced(true);
                Check(
                    !Shown("RecordedMatches", "LocalSkill")
                        && !Shown("MatchParticipants", "LocalSkill")
                        && !Summary().Contains("skill", StringComparison.OrdinalIgnoreCase),
                    "Turning the setting off hides it again"
                );
                var table = (DataGridView)plain.Controls.Find("RecordedMatches", true).Single();
                var saved = table.Columns.Cast<DataGridViewColumn>().Single(c => c.DataPropertyName == "Saved");
                saved.Width = 211;
                using var chooser = plain.ColumnChooser();
                var checklist = (CheckedListBox)chooser.Controls.Find("ColumnChecklist", true).Single();
                int host = checklist.Items.Cast<object>().Select(x => x.ToString()).ToList().IndexOf("Host");
                checklist.SetItemChecked(host, false);
                checklist.SelectedIndex = host;
                // Exercise the same ordering action as the button, even while the fixture is hidden.
                chooser.MoveItem(-1);
                plain.SetMatchColumns(chooser.Choices());
                plain.RefreshView();
                var stored = columnStore.Load().Value.Presentation.MatchColumns;
                using var reopened = new MatchHistoryForm(
                    store,
                    service,
                    selected,
                    advanced: true,
                    savedColumns: stored
                );
                PreviewHandles(reopened);
                reopened.RefreshView();
                var again = (DataGridView)reopened.Controls.Find("RecordedMatches", true).Single();
                Check(
                    stored.SequenceEqual(chooser.Choices())
                        && stored[host - 1].Key == "Host"
                        && !again.Columns["HostColumn"]!.Visible
                        && again.Columns["HostColumn"]!.DisplayIndex == host - 1
                        && again.Columns.Cast<DataGridViewColumn>().Single(c => c.DataPropertyName == "Saved").Width
                            == 211
                        && again
                            .Columns.Cast<DataGridViewColumn>()
                            .All(c =>
                                c.Resizable == DataGridViewTriState.True
                                && c.AutoSizeMode == DataGridViewAutoSizeColumnMode.None
                            )
                        && again.ScrollBars == ScrollBars.Both,
                    "chooser order, visibility and manual widths survive saving, reopening and refreshing"
                );
                reopened.SetAdvanced(false);
                Check(again.Columns["HostColumn"]!.Visible, "Normal restores its default columns");
            }
            string? requestedMap = null;
            string? warning = null;
            using var window = new MatchHistoryForm(
                store,
                service,
                selected,
                localSkill: true,
                findLocalMap: hash => requestedMap = hash,
                mapMismatch: (hash, file) => hash == two.MapSha1 && file == "Other.w3x" ? warning : null
            );
            int activations = 0;
            window.Activated += (_, _) => activations++;
            foreach (var (name, size) in new[] { ("normal", window.Size), ("minimum", window.MinimumSize) })
            {
                window.Size = size;
                PreviewHandles(window);
                window.RefreshView();
                window.PerformLayout();
                Check(
                    ((ComboBox)window.Controls.Find("HistoryPool", true).Single()).SelectedIndex >= 0,
                    "Map scope stays selected after handle creation"
                );
                Check(
                    ((ComboBox)window.Controls.Find("MatchResultChoice", true).Single()).SelectedIndex >= 0,
                    "Result-review choice remains usable after handle creation"
                );
                Check(!window.Visible && activations == 0, "History fixture remains hidden");
                var grid = (DataGridView)window.Controls.Find("RecordedMatches", true).Single();
                Check(
                    grid.Rows.Count == 2 && grid.Height >= 95 && grid.Width > 500,
                    name + " shows both matches with usable history space"
                );
                var summary = window.Controls.Find("PlayerHistorySummary", true).Single();
                Check(
                    summary.Text.Contains("1W / 1L") && summary.Text.Contains("Together: 2"),
                    "Selected player summary shows their record and teammate relationship"
                );
                var measure = TextRenderer.MeasureText(
                    summary.Text,
                    summary.Font,
                    new Size(summary.ClientSize.Width - summary.Padding.Horizontal, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix
                );
                Check(
                    summary.Height >= 110 && summary.Width >= 900,
                    name + " record cards and comparison line have usable space"
                );
                foreach (
                    string action in new[] { "ScanRecentReplays", "SaveMatchResult", "AllPlayers", "HistoryGames" }
                )
                {
                    var button = window.Controls.Find(action, true).Single();
                    Check(button.Parent!.ClientRectangle.Contains(button.Bounds), name + " action fits: " + action);
                }
                using var picture = new Bitmap(window.Width, window.Height);
                window.DrawToBitmap(picture, new Rectangle(Point.Empty, window.Size));
                picture.Save(Path.Combine(root, "match-history-" + name + ".png"));
            }
            window.DiagnosticPlayer("Absent#1234");
            Check(window.DiagnosticRows == 0, "Unknown player clears stale history");
            Check(!window.Controls.Find("SaveMatchResult", true).Single().Enabled, "No match means no review action");
            window.DiagnosticPlayer("Example#1234");
            Check(window.DiagnosticRows == 2, "Changing player restores recorded history");
            var notes = new PlayerNotesStore(Path.Combine(root, "notes.json"));
            var ratings = new PlayerRatingHistoryStore(Path.Combine(root, "ratings.json"));
            using var players = new PlayersForm(() => PlayerRosterSnapshot.Empty, notes, ratings, store, new(store));
            bool SkillColumn() =>
                players
                    .Controls.Find("SavedPlayers", true)
                    .Cast<DataGridView>()
                    .Single()
                    .Columns.Cast<DataGridViewColumn>()
                    .Single(c => c.DataPropertyName == "Skill")
                    .Visible;
            Check(
                !SkillColumn() && players.Controls.Find("PlayerListLegend", true).Single().Text.Length == 0,
                "Players hides local skill unless the experimental setting is on"
            );
            players.SetLocalSkill(true);
            Check(
                SkillColumn() && players.Controls.Find("PlayerListLegend", true).Single().Text.Contains("Provisional"),
                "Players shows local skill once the setting is on"
            );
            players.SetLocalSkill(false);
            Check(!SkillColumn(), "Players hides local skill again when the setting is turned off");
            players.SelectIdentity(selected!);
            var note = (TextBox)players.Controls.Find("PlayerNote", true).Single();
            note.Text = "Unsaved fixture note";
            store.Decide(two.Id, MatchResultKind.Draw);
            players.RefreshRoster();
            Check(note.Text == "Unsaved fixture note", "Match-result refresh preserves unsaved player notes");
            Check(
                players.DiagnosticSnapshot.Saved == 3,
                $"Replay-only players appear in saved players, and the owner is not listed among them: {players.DiagnosticSnapshot.Saved}"
            );
            players.Size = players.MinimumSize;
            PreviewHandles(players);
            players.PerformLayout();
            var historyButton = players.Controls.Find("OpenPlayerHistory", true).Single();
            Check(
                historyButton.Parent!.ClientRectangle.Contains(historyButton.Bounds),
                "Player history action fits at minimum size: "
                    + historyButton.Bounds
                    + " within "
                    + historyButton.Parent.ClientRectangle
            );
            var tabs = (TabControl)players.Controls.Find("PlayerTabs", true).Single();
            tabs.SelectedIndex = 1;
            players.PerformLayout();
            players.ShowInTaskbar = false;
            players.Show();
            Application.DoEvents();
            Check(
                tabs.SelectedTab!.Controls.OfType<DataGridView>().Single().Visible,
                "Saved player table is visible after selecting its tab"
            );
            Check(
                Equals(
                    tabs.SelectedTab.Controls.OfType<DataGridView>().Single().CurrentRow?.Cells[0].Value,
                    selected!.Display
                ),
                "Highlighted player matches the private note editor after a history refresh"
            );
            var selectedPlayer = (PlayersForm.Row)
                tabs.SelectedTab.Controls.OfType<DataGridView>().Single().CurrentRow!.DataBoundItem!;
            Check(
                selectedPlayer.Elo == "2200"
                    && selectedPlayer.EloHelp.Contains("Games: 80")
                    && selectedPlayer.EloHelp.Contains("Wins: 42")
                    && selectedPlayer.EloHelp.Contains("Leaves: 0"),
                "Players uses the same starting report as the selected player's match history"
            );
            using (var picture = new Bitmap(players.Width, players.Height))
            {
                players.DrawToBitmap(picture, new Rectangle(Point.Empty, players.Size));
                picture.Save(Path.Combine(root, "players-with-history.png"));
            }
            players.Hide();
            // Native drop-down lists do not reliably paint their selected text
            // when their entire parent hierarchy is hidden. Check a shown fixture too.
            window.Size = new(1380, 940);
            window.DiagnosticPlayer(selected!.Display);
            window.ShowInTaskbar = false;
            window.Show();
            Application.DoEvents();
            var importIssues = window.Controls.Find("ReplayImportIssues", true).Single();
            Check(
                importIssues.Visible
                    && importIssues.Text.Contains("1 import issue")
                    && importIssues.AccessibleDescription!.Contains("Unreadable fixture.w3g")
                    && importIssues.AccessibleDescription.Contains("Unsupported replay size"),
                "Import issue link exposes the filename and reason beside the status"
            );
            Check(
                importIssues.Parent!.ClientRectangle.Contains(importIssues.Bounds),
                $"Import issue link stays within its status row: {importIssues.Bounds} in {importIssues.Parent.ClientRectangle}"
            );
            Check(
                ((ComboBox)window.Controls.Find("HistoryPool", true).Single()).Text == "Legion TD · Fixture",
                "Visible map selector displays the active scope"
            );
            Check(
                ((ComboBox)window.Controls.Find("MatchResultChoice", true).Single()).Text == "Draw / no contest",
                "Visible review selector displays the saved correction"
            );
            Check(
                window.Controls.Find("PlayerHistorySummary", true).Single().Text.Contains("Local skill 1516"),
                "Draw correction leaves the prior winning rating unchanged"
            );
            var shownGrid = (DataGridView)window.Controls.Find("RecordedMatches", true).Single();
            Check(
                shownGrid.Rows[0].Cells.Cast<DataGridViewCell>().Any(c => Equals(c.Value, "No change")),
                "Draw row explicitly shows no rating change"
            );
            using (var picture = new Bitmap(window.Width, window.Height))
            {
                window.DrawToBitmap(picture, new Rectangle(Point.Empty, window.Size));
                picture.Save(Path.Combine(root, "match-history-visible.png"));
            }
            window.Hide();
            store.Import([
                two with
                {
                    Id = new string('e', 64),
                    ReplaySha256 = new string('e', 64),
                    SavedUtc = DateTimeOffset.UtcNow,
                    DurationMilliseconds = 30000,
                    MapFile = "Other.w3x",
                },
            ]);
            window.RefreshView();
            shownGrid.CurrentCell = shownGrid.Rows[0].Cells[0];
            Check(
                Cell(shownGrid.Rows[0], "Result") == "Under 2 min"
                    && Cell(shownGrid.Rows[0], "Evidence") == "Not counted",
                "Duration alone does not establish a fake map"
            );
            warning = "The recorded file differs from the named release.";
            window.MapWarningsChanged();
            window.RefreshTick();
            Check(
                Cell(shownGrid.Rows[0], "Result") == MapFlagText.Fraudulent
                    && Cell(shownGrid.Rows[0], "Evidence") == "Under 2 min"
                    && Cell(shownGrid.Rows[1], "Result") != MapFlagText.Fraudulent,
                "New publisher evidence flags only this claim and preserves the reason for the exclusion"
            );
            Check(
                !((ComboBox)window.Controls.Find("MatchResultChoice", true).Single())
                    .Items.Cast<object>()
                    .Any(c => c.ToString()!.EndsWith(" won")),
                "Interrupted replay cannot offer a counted win review"
            );
            Check(
                window.Controls.Find("PlayerHistorySummary", true).Single().Text.Contains("2 appearances"),
                "Ignored recording does not inflate the player sample"
            );
            var leaver = one with
            {
                Id = new string('f', 64),
                ReplaySha256 = new string('f', 64),
                SavedUtc = DateTimeOffset.UtcNow.AddSeconds(1),
                Players = one
                    .Players.Select(p =>
                        p.BattleTag == selected.Display ? p with { LeftEarly = true, LeftAtMilliseconds = 900000 } : p
                    )
                    .ToArray(),
            };
            store.Import([leaver]);
            store.Decide(leaver.Id, MatchResultKind.TeamWin, 0);
            window.RefreshView();
            shownGrid.CurrentCell = shownGrid.Rows[0].Cells[0];
            Check(
                ((ComboBox)window.Controls.Find("MatchResultChoice", true).Single())
                    .Items.Cast<object>()
                    .Any(c => c.ToString() == "Team 1 won"),
                "Another player's early exit keeps team-result review available"
            );
            Check(
                shownGrid.Rows[0].Cells.Cast<DataGridViewCell>().Any(c => Equals(c.Value, "Loss (early exit)")),
                "Winning-team leaver displays a personal loss"
            );
            Check(
                window.Controls.Find("PlayerHistorySummary", true).Single().Text.Contains("Games left 1"),
                "Player summary shows the early-exit count for review"
            );
            players.RefreshRoster();
            Check(
                players.Controls.Find("Games left", true).OfType<StatusFact>().Any(f => f.Text == "Games left: 1"),
                "The selected player's games-left total updates after the departure is imported"
            );
            var ledgerWithLeave = store.Snapshot;
            var leaveGame = ledgerWithLeave.Matches.Single(g => g.Match.Id == leaver.Id);
            var leaveView = MatchReviewView.From(leaveGame, ledgerWithLeave);
            leaveView = leaveView with
            {
                Players = leaveView
                    .Players.Select(p => p with { Record = ledgerWithLeave.PlayerRecord(p.Identity!, null) })
                    .ToArray(),
            };
            using (var leaveReview = new PostGameReviewForm(notes, () => leaveView, _ => { }))
            {
                leaveReview.DiagnosticSelectPlayer(leaveView.Players.Single(p => p.Identity == selected));
                Check(
                    leaveReview
                        .Controls.Find("Games left", true)
                        .OfType<StatusFact>()
                        .Any(f => f.Text == "Games left: 1"),
                    "The post-game detail includes this game's departure in the player's total"
                );
                leaveReview.DiagnosticSelectPlayer(leaveView.Players.First(p => p.Identity != selected));
                Check(
                    leaveReview
                        .Controls.Find("Games left", true)
                        .OfType<StatusFact>()
                        .Any(f => f.Text == "Games left: 0"),
                    "The post-game games-left total follows the selected player"
                );
            }
            Check(
                !((CheckBox)players.Controls.Find("PlayerAvoid", true).Single()).Checked
                    && notes.Find(selected)?.Avoid != true,
                "Recording an early exit does not create an Avoid flag"
            );
            window.Show();
            Application.DoEvents();
            using (var picture = new Bitmap(window.Width, window.Height))
            {
                window.DrawToBitmap(picture, new Rectangle(Point.Empty, window.Size));
                picture.Save(Path.Combine(root, "leaver-player-result.png"));
            }
            window.Hide();
            var inferred = one with
            {
                Id = new string('1', 64),
                ReplaySha256 = new string('1', 64),
                SavedUtc = DateTimeOffset.UtcNow.AddSeconds(10),
                Players = one.Players.Select(p => p with { ReportedGames = p.ReportedGames + 100 }).ToArray(),
            };
            var followup = inferred with
            {
                Id = new string('2', 64),
                ReplaySha256 = new string('2', 64),
                SavedUtc = DateTimeOffset.UtcNow.AddSeconds(20),
                Players = inferred
                    .Players.Select(p =>
                        p.PlayerId == 1
                            ? p with
                            {
                                ReportedGames = p.ReportedGames + 1,
                                ReportedWins = p.ReportedWins + 1,
                            }
                            : p
                    )
                    .ToArray(),
            };
            store.Import([inferred, followup]);
            window.RefreshView();
            Check(
                shownGrid
                    .Rows.Cast<DataGridViewRow>()
                    .Any(r => r.Cells.Cast<DataGridViewCell>().Any(c => Equals(c.Value, "Inferred counters"))),
                "Two-team match resolved by one eligible counter displays its inference source"
            );
            Check(
                store.Snapshot.Ratings.Any(p =>
                    p.MatchId == inferred.Id && p.BattleTag == selected.Display && p.After > p.Before
                ),
                "Counter evidence gives the selected teammate a real local rating update"
            );
            // Map standing: a cheat-map game is discarded and hidden by default; a
            // game on an unrecognised file is listed, flagged and not counted.
            var mapFilter = (WardComboBox)window.Controls.Find("HistoryPool", true).Single();
            mapFilter.SelectedIndex = mapFilter.FindStringExact("All maps");
            int rowsBefore = shownGrid.Rows.Count,
                ratedBefore = store.Snapshot.Ratings.Count;
            string cheatFile = new string('9', 40),
                unknownFile = new string('8', 40);
            var cheatGame = one with
            {
                Id = new string('3', 64),
                ReplaySha256 = new string('3', 64),
                SavedUtc = DateTimeOffset.UtcNow.AddSeconds(30),
                MapSha1 = cheatFile,
                CounterProfile = LobbyWatch.Replays.LegionReplayMaps.CounterProfile,
                Pool = "Legion TD · 11.4c-hf9",
                MapName = "Legion TD 11.4c-hf9",
                ExplicitWinnerTeam = 0,
            };
            var unknownGame = cheatGame with
            {
                Id = new string('4', 64),
                ReplaySha256 = new string('4', 64),
                SavedUtc = DateTimeOffset.UtcNow.AddSeconds(40),
                MapSha1 = unknownFile,
                Pool = "Legion TD · 11.5-beta",
                MapName = "Legion TD 11.5-beta",
            };
            store.Import([cheatGame, unknownGame]);
            window.RefreshView();
            Check(
                store.Snapshot.Matches.Count(m => m.HeldForMapReview) == 2
                    && store.Snapshot.Matches.All(m => m.Map.Standing != MapStanding.Cheat),
                "Nothing in a game makes its map a cheat map: both unrecognised files wait for review"
            );
            // What makes it a cheat map is knowledge of the file. Here the catalog knows it.
            store.SetMapFacts(
                new Dictionary<string, MapFacts> { [cheatFile] = new(MapKnowledge.Cheat, "Known cheatpack content") }
            );
            window.RefreshView();
            var gamesFilter = (WardComboBox)window.Controls.Find("HistoryGames", true).Single();
            string Cell(DataGridViewRow r, string property) =>
                Convert.ToString(
                    r.Cells.Cast<DataGridViewCell>().Single(c => c.OwningColumn!.DataPropertyName == property).Value
                ) ?? "";
            Check(
                gamesFilter.Items.Count == 4
                    && gamesFilter.GetItemText(gamesFilter.ChosenItem) == "Hide cheat-map games",
                "The games filter starts without cheat-map games"
            );
            Check(
                shownGrid.Rows.Count == rowsBefore + 1
                    && !shownGrid.Rows.Cast<DataGridViewRow>().Any(r => Cell(r, "Result") == "Cheat map"),
                "A cheat-map game is not listed by default"
            );
            Check(
                shownGrid
                    .Rows.Cast<DataGridViewRow>()
                    .Any(r =>
                        Cell(r, "MapReview") == "Needs review" && Cell(r, "LobbyAndMap").Contains(unknownGame.MapName)
                    ),
                "A game on an unrecognised map file is listed and flagged"
            );
            var excluded = window.Controls.Find("Not counted", true).Single();
            string breakdown = ControlHelp.DetailFor(excluded);
            Check(
                breakdown.Contains("Discarded: 1") && breakdown.Contains("Held: 1"),
                "The total outside player records explains discarded and held games separately"
            );
            var countFacts = window
                .Controls.Find("Shown", true)
                .Single()
                .Parent!.Controls.OfType<StatusFact>()
                .Where(f => f.Text.Length > 0)
                .ToArray();
            Check(
                countFacts.Length == 3
                    && countFacts.All(f => f.NaturalWidth <= f.Width && f.Parent!.ClientRectangle.Contains(f.Bounds))
                    && countFacts.All(f => countFacts.All(g => f == g || !f.Bounds.IntersectsWith(g.Bounds))),
                "the three totals fit their allocated space"
            );
            Check(store.Snapshot.Ratings.Count == ratedBefore, "Neither game moved a rating");
            Check(
                mapFilter.FindStringExact("Legion TD · all versions") >= 0,
                "A map with several versions can be viewed across all of them"
            );
            gamesFilter.SelectedIndex = gamesFilter.FindStringExact("Cheat-map games only");
            Check(
                shownGrid.Rows.Count == 1
                    && Cell(shownGrid.Rows[0], "Evidence") == "Discarded"
                    && Cell(shownGrid.Rows[0], "Result") == "Cheat map",
                "Cheat-map games can be listed on their own"
            );
            shownGrid.CurrentCell = shownGrid.Rows[0].Cells[0];
            var mapChoices = ((ComboBox)window.Controls.Find("MatchResultChoice", true).Single())
                .Items.Cast<object>()
                .Select(c => c.ToString()!)
                .ToArray();
            Check(
                mapChoices.Contains("Map file: accept, count its games")
                    && mapChoices.Contains("Map file: cheat map, discard its games"),
                "A map file can be reviewed from its game"
            );
            Check(
                ((TextBox)Descendants(window).OfType<TextBox>().Single(t => t.Multiline)).Text.Contains(
                    "Map file: cheat map. Known cheatpack content."
                ),
                "The evidence says why the file is a cheat map"
            );
            gamesFilter.SelectedIndex = gamesFilter.FindStringExact("All games");
            var mapColumn = shownGrid.Columns.Cast<DataGridViewColumn>().Single(c => c.DataPropertyName == "MapReview");
            var chipArea = Rectangle.Inflate(new Rectangle(0, 0, mapColumn.Width, shownGrid.RowTemplate.Height), -6, 0);
            Check(
                mapColumn.HeaderText == "Map file"
                    && mapColumn.Visible
                    && shownGrid
                        .Rows.Cast<DataGridViewRow>()
                        .All(r =>
                            Cell(r, "MapReview")
                                is "Accepted"
                                    or "Official"
                                    or "Needs review"
                                    or "Cheat map"
                                    or "Not tracked"
                                    or "No hash"
                            && WardChip.Width(Cell(r, "MapReview"), null, shownGrid.DeviceDpi) <= chipArea.Width
                        )
                    && shownGrid.Rows.Cast<DataGridViewRow>().Any(r => Cell(r, "MapReview") == "Cheat map"),
                "every row has a map file standing"
            );
            Check(shownGrid.Rows.Count == rowsBefore + 2, "All games includes cheat-map games");
            gamesFilter.SelectedIndex = gamesFilter.FindStringExact("Map needs review");
            Check(
                shownGrid.Rows.Count == 1 && Cell(shownGrid.Rows[0], "MapReview") == "Needs review",
                "Games awaiting a map review can be listed on their own"
            );
            Check(
                Cell(shownGrid.Rows[0], "Result").Contains("held", StringComparison.OrdinalIgnoreCase),
                "A result awaiting map review is visibly held even before opening the match"
            );
            var mapLink = (LinkLabel)window.Controls.Find("MatchMapHash", true).Single();
            ((IButtonControl)mapLink).PerformClick();
            Check(
                requestedMap == unknownFile
                    && mapLink.Text.Contains(unknownFile[..12])
                    && Descendants(window).OfType<TextBox>().Single(t => t.Multiline).Text.Contains(unknownFile),
                "the match link uses its full map hash and Result evidence shows the same hash"
            );
            store.ReviewMap(unknownFile, false);
            window.RefreshView();
            Check(
                shownGrid.Rows.Count == 0 && store.Snapshot.Ratings.Count == ratedBefore + 4,
                "Accepting the map file rates its game and clears it from the review list"
            );
            gamesFilter.SelectedIndex = gamesFilter.FindStringExact("Hide cheat-map games");
            window.Show();
            Application.DoEvents();
            using (var picture = new Bitmap(window.Width, window.Height))
            {
                window.DrawToBitmap(picture, new Rectangle(Point.Empty, window.Size));
                picture.Save(Path.Combine(root, "map-standing.png"));
            }
            window.Hide();
            File.WriteAllText(
                output,
                Json.Write(
                    new
                    {
                        passed = true,
                        checks,
                        game_access = false,
                        window_shown = true,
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
    }
}
