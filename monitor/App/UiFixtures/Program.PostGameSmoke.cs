using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    static void CheckRosterStars(Action<bool, string> check)
    {
        foreach (int width in new[] { 290, 418, 580 })
        {
            var columns = MainForm.QuickColumns(new(0, 0, width, 24), 96);
            foreach (string value in new[] { "1812", "1829 (+17)", "1807 → 1824 (+17)", "10010 → 9985 (-25)" })
            {
                var score = MainForm.RosterElo(value, columns.Elo.Width);
                check(
                    string.Join(" ", score.Lines) == value
                        && columns.Rating.Right < columns.Elo.Left
                        && columns.Player.Width >= 90
                        && score.Lines.All(line =>
                            TextRenderer
                                .MeasureText(
                                    line,
                                    score.Font,
                                    Size.Empty,
                                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix
                                )
                                .Width <= columns.Elo.Width
                        ),
                    $"the full Game ELO {value} fits a {width}px roster beside the player and personal rating"
                );
            }
        }
        foreach (int width in new[] { 488, 506, 576, 950 })
        {
            var columns = MainForm.QuickColumns(new(0, 0, width, 24), 96, compact: true);
            const string value = "10010 → 9985 (-25)";
            var score = MainForm.RosterElo(value, columns.Elo.Width, compact: true);
            var edit = MainForm.QuickEditBounds(new(0, 0, width, 53), true, 96);
            check(
                columns.Player.Width >= 175
                    && columns.Player.Right < columns.Rating.Left
                    && columns.Notes.Width >= 85
                    && columns.Notes.Right < edit.Left
                    && edit.Width >= 24
                    && edit.Height >= 24
                    && !edit.Contains(width - 10, 10)
                    && columns.Elo.Right < columns.Notes.Left
                    && columns.Rating.Width >= 65
                    && columns.Rating.Right < columns.Elo.Left
                    && score.Lines.Single() == value
                    && TextRenderer
                        .MeasureText(
                            value,
                            score.Font,
                            Size.Empty,
                            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix
                        )
                        .Width <= columns.Elo.Width,
                $"Simple keeps the notes between one-line Game ELO and the pencil at {width}px"
            );
        }
        // Sample the actual narrow paint path. The score is above the five stars here.
        var bounds = new Rectangle(0, 0, 71, 40);
        using var bitmap = new Bitmap(bounds.Width, bounds.Height);
        using var graphics = Graphics.FromImage(bitmap);
        var background = AppTheme.Selection;
        graphics.Clear(background);
        var occupied = WardRosterPaint.DrawPlayerColor(graphics, bounds, 0);
        var red = bitmap.GetPixel(5, 20);
        graphics.Clear(background);
        var vacant = WardRosterPaint.DrawPlayerColor(graphics, bounds, 0, faded: true);
        var faded = bitmap.GetPixel(5, 20);
        check(
            occupied == vacant && red.R == 255 && faded.R > background.R && faded.R < red.R,
            "an empty swatch keeps its slot color and alignment at lower opacity"
        );
        bool HasInk(Rectangle area, Color ink) =>
            Enumerable
                .Range(area.Left, area.Width)
                .Any(x =>
                    Enumerable.Range(area.Top, area.Height).Any(y => bitmap.GetPixel(x, y).ToArgb() == ink.ToArgb())
                );
        for (int rating = 1; rating <= 5; rating++)
        {
            graphics.Clear(background);
            MainForm.DrawRosterRating(graphics, bounds, rating, false, true, 96);
            Color ink = AppTheme.PersonalRatingInk(rating);
            check(
                HasInk(new(0, 0, bounds.Width, 20), ink)
                    && Enumerable
                        .Range(0, 5)
                        .All(i =>
                        {
                            int x = bounds.Width / 2 + (i - 2) * 13;
                            bool filled = bitmap.GetPixel(x, 30).ToArgb() == ink.ToArgb();
                            bool visible = Enumerable
                                .Range(x - 5, 11)
                                .Any(dx => bitmap.GetPixel(dx, 30).ToArgb() != background.ToArgb());
                            return visible && filled == (i < rating);
                        }),
                $"personal rating {rating} colors the number and fills exactly {rating} of five visible stars"
            );
        }
        graphics.Clear(background);
        MainForm.DrawRosterRating(graphics, bounds, null, true, true, 96);
        check(
            Enumerable
                .Range(0, bounds.Width)
                .All(x =>
                    Enumerable.Range(0, bounds.Height).All(y => bitmap.GetPixel(x, y).ToArgb() == background.ToArgb())
                ),
            "the owner's rating column stays empty"
        );
    }

    static void PostGameSmoke(string destination)
    {
        string output = Path.GetFullPath(destination),
            root = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(root);
        List<string> checks = [];
        nint foreground = GetForegroundWindow();
        void Check(bool ok, string label)
        {
            if (!ok)
                throw new Exception(label);
            checks.Add(label);
        }
        try
        {
            BattleTag.TryParse("Fixture#1234", out var tag);
            string dashboardState = Path.Combine(root, "dashboard-" + Guid.NewGuid().ToString("N"));
            var dashboardNotes = new PlayerNotesStore(Path.Combine(dashboardState, "players.json"));
            dashboardNotes.SaveWithRating(tag!, "Calls waves", true, 4, null);
            BattleTag.TryParse("Other#5678", out var other);
            dashboardNotes.SaveWithRating(other!, "Hidden owner note", true, 5, null);
            using (var dashboard = new MainForm(true, dashboardState, false))
            {
                LobbyPlayer[] people =
                [
                    new(0, 1, 0, tag!.Display, tag, false, false, "", ""),
                    new(4, 2, 1, other!.Display, other, true, false, "", ""),
                ];
                var session = new PostGameSession(
                    "fixture",
                    "Legion",
                    DateTimeOffset.UtcNow.AddMinutes(-30),
                    DateTimeOffset.UtcNow,
                    people
                );
                var observed = MatchReviewView.Waiting(session);
                var savedDate = DateTimeOffset.UtcNow.AddDays(-7);
                var past = session with { Id = Guid.NewGuid().ToString("N"), ScoreWinner = 1 };
                var history = new MatchHistoryStore(Path.Combine(dashboardState, "match-history.json"));
                history.RecordSession(past);
                string replayId = new('c', 64);
                history.Import([
                    new RecordedMatch(
                        replayId,
                        replayId,
                        "Fixture.w3g",
                        savedDate,
                        savedDate,
                        "Legion TD",
                        LobbyWatch.Replays.LegionReplayMaps.Supported[0].Sha1,
                        "Fixture",
                        LobbyWatch.Replays.LegionReplayMaps.CounterProfile,
                        1800000,
                        true,
                        "Fixture teams",
                        [
                            new MatchPlayer(tag.Display, 1, 0, 0, 1850, 12, 7, 1, false)
                            {
                                RemoteStartupVerified = true,
                            },
                            new(other.Display, 2, 1, 4, null, null, null, null, false),
                        ],
                        null,
                        "Fixture replay"
                    )
                    {
                        ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
                        RemoteStartupVersion = 1,
                    },
                ]);
                var joined = new LobbyVisit(
                    "fixture-session-only",
                    "Fixture session",
                    "",
                    "",
                    "Fixture.w3x",
                    "",
                    "Joined",
                    past.EndedUtc
                )
                {
                    SessionId = past.Id,
                };
                dashboard.RefreshQuickPlayers(MenuPhase.Menus, PlayerRosterSnapshot.Empty, null, null, joined);
                var imported = new PlayerRatingHistoryStore(Path.Combine(dashboardState, "player-ratings.json"));
                imported.Import(
                    new(
                        new string('a', 64),
                        "fixture-provider",
                        "Fixture",
                        "1",
                        new string('b', 64),
                        "fixture-schema",
                        "fixture-mode",
                        "fixture-season",
                        "replay-startup-reported",
                        savedDate.AddDays(1),
                        savedDate.AddDays(1),
                        [new(tag.Display, 1, 9999, 12), new(other.Display, 2, 9999, 12)],
                        []
                    )
                );
                var fallback = dashboard.ReviewRatings(observed);
                Check(
                    dashboard.DiagnosticWorkspace("Players") == null
                        && fallback.Players[0] is { GameElo: "1850", LastEloDate: var date }
                        && date == savedDate
                        && fallback.Players[1] is { GameElo: "Not reported", LastEloDate: null },
                    "review uses the recorded match before opening Players and ignores unmatched legacy imports"
                );
                using var fallbackForm = new PostGameReviewForm(dashboardNotes, () => fallback, _ => { });
                fallbackForm.DiagnosticSelectPlayer(fallback.Players[0]);
                var fallbackFact = (StatusFact)fallbackForm.Controls.Find("Game ELO", true).Single();
                Check(
                    fallbackFact.Text == "Last known ELO: 1850"
                        && ((StatusFacts)fallbackFact.Parent!)
                            .DetailAt(2)
                            .Contains(savedDate.ToLocalTime().ToString("g")),
                    "fallback ELO has its own label and the saved replay date in its help"
                );
                var reported = observed with
                {
                    Players = [observed.Players[0] with { GameElo = "1925", HasReportedElo = true }],
                };
                Check(
                    dashboard.ReviewRatings(reported).Players.Single() is { GameElo: "1925", LastEloDate: null },
                    "the game's ELO takes precedence over history"
                );
                var grid = (DataGridView)dashboard.Controls.Find("QuickPlayers", true).Single();
                PreviewHandles(dashboard);
                var sparse = new PlayerRoster();
                sparse.Apply(
                    """{"messageType":"GameLobbySetup","payload":{"players":[{"slot":0,"slotStatus":0,"slotType":0,"team":0},{"slot":1,"slotStatus":2,"slotType":0,"id":2,"team":0,"name":"FixtureOak#1234","gatewayId":20},{"slot":2,"slotStatus":2,"slotType":1,"team":0},{"slot":3,"slotStatus":1,"slotType":0,"team":1},{"slot":4,"slotStatus":0,"slotType":0,"team":1}]}}""",
                    new(MenuPhase.Lobby),
                    1,
                    DateTimeOffset.UtcNow
                );
                dashboard.RefreshQuickPlayers(MenuPhase.Lobby, sparse.Snapshot, null, null);
                Check(
                    grid.RowCount == 3
                        && grid.Rows[0].Cells[0].ToolTipText.Contains("Empty")
                        && grid.Rows[1].Cells[0].ToolTipText.Contains("FixtureOak")
                        && grid.Rows[2].Cells[0].ToolTipText.Contains("Team 2"),
                    "Open seats stay in slot order even on an empty team, excluding computers and closed seats"
                );
                Check(
                    grid.ColumnHeadersVisible
                        && grid.Columns[0].HeaderText == "Players (1/3), My rating, Game ELO, Notes",
                    "Simple counts people and playable seats, excluding closed and computer slots, and puts Notes last"
                );
                var observer = new LobbyPlayer(5, 3, 24, "Observer", null, false, true, "", "");
                dashboard.RefreshQuickPlayers(
                    MenuPhase.Lobby,
                    sparse.Snapshot with
                    {
                        Revision = sparse.Snapshot.Revision + 1,
                        Players = [.. sparse.Snapshot.Players, observer],
                    },
                    null,
                    null
                );
                Check(
                    grid.RowCount == 4 && grid.Columns[0].HeaderText.StartsWith("Players (1/3)"),
                    "An observer is visible without taking a playable seat"
                );
                dashboard.RefreshQuickPlayers(MenuPhase.Playing, sparse.Snapshot with { Frozen = true }, null, null);
                Check(
                    grid.RowCount == 3 && grid.Rows[2].Cells[0].ToolTipText.Contains("Empty"),
                    "A one-sided game without a review session retains its open seats"
                );
                CheckRosterStars(Check);
                var live = new PlayerRosterSnapshot(
                    1,
                    1,
                    1,
                    "Fixture.w3x",
                    DateTimeOffset.UtcNow,
                    false,
                    session.Players
                );
                var lookup = (TextBox)dashboard.Controls.Find("QuickPlayerSearch", true).Single();
                lookup.Text = "absent";
                dashboard.RefreshQuickPlayers(MenuPhase.Lobby, live, null, session, joined);
                Check(
                    grid.RowCount == 2 && !lookup.Visible && grid.Columns[0].HeaderText.StartsWith("Players (2/2)"),
                    "Current shows a full roster and ignores the Advanced BattleTag filter"
                );
                lookup.Clear();
                dashboard.RefreshQuickPlayers(MenuPhase.Lobby, live, null, session, joined);
                Check(
                    grid.RowCount == 2
                        && grid.Rows[0].Cells[0].ToolTipText.Contains("Calls waves")
                        && grid.Rows[0].Cells[0].ToolTipText.Contains("Avoid\n4/5")
                        && !grid.Rows[0].Cells[0].ToolTipText.Contains("Team 1 · Loss"),
                    "Current shows live notes and ratings without the selected historical result"
                );
                dashboard.RefreshQuickPlayers(
                    MenuPhase.Playing,
                    PlayerRosterSnapshot.Empty,
                    session with
                    {
                        OpenSlots = [new(1, 0), new(5, 1)],
                    },
                    null
                );
                Check(
                    grid.RowCount == 4
                        && grid.Rows[1].Cells[0].ToolTipText.Contains("Empty")
                        && grid.Rows[3].Cells[0].ToolTipText.Contains("Empty")
                        && grid.Columns[0].HeaderText.StartsWith("Players (2/4)"),
                    "The active match carries its own seats when the lobby snapshot has gone"
                );
                dashboard.RefreshQuickPlayers(MenuPhase.Results, PlayerRosterSnapshot.Empty, null, session, joined);
                Check(
                    grid.RowCount == 0,
                    "Current clears the roster when play ends even with a saved session selected"
                );
                dashboard.DiagnosticAdvanced(true);
                Check(
                    grid.Columns[0].HeaderText == "Player, My rating, Game ELO",
                    "Advanced keeps the three-column roster"
                );
                var shortcut = (WardButton)dashboard.Controls.Find("CurrentLobbyPlayers", true).Single();
                var details = (WardButton)dashboard.Controls.Find("CurrentMapEvidence", true).Single();
                var bounds = shortcut.Bounds;
                dashboard.RefreshQuickPlayers(MenuPhase.Lobby, live, null, session);
                Check(
                    shortcut.Text == "Lobby players (2)"
                        && shortcut.Bounds == bounds
                        && shortcut.CanShowText(shortcut.Text, shortcut.Width)
                        && details.Text == "Inspect current map",
                    "The full roster count fits without moving the map actions"
                );
                foreach (var phase in new[] { MenuPhase.Playing, MenuPhase.Results, MenuPhase.Unknown })
                {
                    dashboard.RefreshQuickPlayers(
                        phase,
                        PlayerRosterSnapshot.Empty,
                        phase == MenuPhase.Playing ? session : null,
                        phase == MenuPhase.Playing ? null : session
                    );
                    ((WardGrid)grid).DiagnosticClickCell(0, 1, twice: true);
                    string ownTip = grid.Rows[1].Cells[0].ToolTipText;
                    Check(
                        grid.Rows[0].Cells[0].ToolTipText.Contains("Last ELO 1850")
                            && grid.Rows[0].Cells[0].ToolTipText.Contains(savedDate.ToLocalTime().ToString("g"))
                            && grid.Rows[0].Cells[0].ToolTipText.Contains("Wins: 7")
                            && grid.Rows[0].Cells[0].ToolTipText.Contains("Leaves: 1"),
                        "the monitor roster includes the dated ELO and counters from a single previous game"
                    );
                    Check(
                        ownTip.Contains("(You)")
                            && !ownTip.Contains("5/5")
                            && !ownTip.Contains("Avoid")
                            && !ownTip.Contains("Hidden owner note")
                            && dashboard.Controls.Find("PlayerNote", true).Length == 0,
                        "monitor owner row has no saved record or edit action"
                    );
                    Check(
                        dashboard.Controls.Find("PlayersTab", true).Single().AccessibleDescription
                            == (phase == MenuPhase.Playing ? "In game" : "Last match")
                            && grid.Rows.Count == 2
                            && grid.Rows[0].Cells[0].ToolTipText.Contains("Avoid\n4/5")
                            && grid.Rows[0].Cells[0].ToolTipText.Contains("Calls waves"),
                        "dashboard retains both teams and saved rating and note during " + phase
                    );
                }
                dashboard.RefreshQuickPlayers(MenuPhase.Menus, PlayerRosterSnapshot.Empty, null, null, joined);
                Check(
                    shortcut.Text == "Lobby players" && shortcut.Bounds == bounds,
                    "History does not supply the current roster count"
                );
                Check(
                    grid.RowCount == 2
                        && grid.Rows[0].Cells[0].ToolTipText.Contains("Team 1 · Loss")
                        && grid.Rows[1].Cells[0].ToolTipText.Contains("Team 2 · Win"),
                    "joined card resolves its stored session without a replay"
                );
                dashboard.RefreshQuickPlayers(
                    MenuPhase.Playing,
                    live with
                    {
                        Frozen = true,
                        Players = [session.Players[0]],
                    },
                    session,
                    null,
                    joined
                );
                Check(
                    shortcut.Text == "Lobby players (1)",
                    "The shortcut follows the frozen roster while inspecting a different history row"
                );
            }
            var row = new MatchReviewPlayer(
                tag!.Display,
                tag,
                0,
                "Win",
                "No early departure recorded",
                "2500",
                "1500 → 1516"
            );
            var second = new MatchReviewPlayer("Other#5678", null, 1, "Loss", "Suspected leaver at 0:07:30", "—", "—");
            BattleTag.TryParse("FixtureOwner#8317", out var owner);
            var ownRow = new MatchReviewPlayer(
                owner!.Display,
                owner,
                1,
                "Loss",
                "No early departure recorded",
                "—",
                "—",
                true
            );
            var view = new MatchReviewView(
                new('a', 64),
                "Legion fixture",
                "Team 1 won",
                "Fixture evidence",
                [row, second, ownRow],
                true
            );
            var notes = new PlayerNotesStore(Path.Combine(root, "notes-" + Guid.NewGuid().ToString("N") + ".json"));
            notes.SaveWithRating(owner, "Hidden fixture note", true, 4, null);
            using var review = new PostGameReviewForm(notes, () => view, _ => { });
            PreviewHandles(review);
            MatchReviewView? latest = view;
            string? evidenceId = null;
            using (
                var evidenceReview = new PostGameReviewForm(
                    notes,
                    () => latest,
                    id => evidenceId = id,
                    hasEvidence: id => id == view.Id
                )
            )
            {
                var action = (Button)evidenceReview.Controls.Find("OpenMatchEvidence", true).Single();
                latest = view with { Id = "fixture-unsaved" };
                evidenceReview.RefreshReview();
                Check(!action.Enabled, "An observed game without a saved destination cannot open match evidence");
                latest = view;
                evidenceReview.RefreshReview();
                Check(action.Enabled, "Saving a match enables its evidence action");
                latest = null;
                evidenceReview.RefreshReview();
                Check(!action.Enabled && evidenceId == null, "An unavailable review cannot open stale match evidence");
            }
            var team = (WardGrid)review.Controls.Find("ReviewTeam1", true).Single();
            var ownerRow = team.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells[0].Value, owner.Display));
            int ratingColumn = team
                .Columns.Cast<DataGridViewColumn>()
                .Single(c => c.DataPropertyName == "Rating")
                .Index;
            long before = notes.Revision;
            team.DiagnosticClickCell(ratingColumn, ownerRow.Index);
            Check(
                team.CurrentRow == ownerRow
                    && ownerRow.Selected
                    && Descendants(review).OfType<Label>().Any(l => l.Text == "This is you.")
                    && Equals(ownerRow.Cells[ratingColumn].Value, "(You)")
                    && !review.Controls.Find("ReviewPlayerNote", true).Single().Enabled
                    && review.DiagnosticSavePlayer()
                    && notes.Revision == before,
                "match review suppresses the owner's saved rating and editor"
            );
            review.DiagnosticSelectPlayer(row);
            // Local skill is an experimental setting, off by default.
            bool SkillLine() => Descendants(review).OfType<Label>().Any(l => l.Text.Contains("Local skill"));
            Check(
                !SkillLine() && Descendants(review).OfType<Label>().Any(l => l.Text.Contains("Game ELO: 2500")),
                "the review shows game ELO but no local skill by default"
            );
            review.PerformLayout();
            var facts = Descendants(review)
                .OfType<StatusFact>()
                .Where(f => f.Parent == review.Controls.Find("Departure", true).Single().Parent && f.Text.Length > 0)
                .OrderBy(f => f.Top)
                .ToArray();
            Check(
                facts.Length == 3
                    && facts.All(f =>
                        f.Width >= f.NaturalWidth
                        && f.Height >= f.Font.Height
                        && f.Parent!.ClientRectangle.Contains(f.Bounds)
                    )
                    && facts.Zip(facts.Skip(1)).All(pair => pair.First.Bottom <= pair.Second.Top),
                "three complete facts on separate lines at the default review size"
            );
            review.SetLocalSkill(true);
            Check(
                Descendants(review).OfType<Label>().Any(l => l.Text.Contains("Local skill: 1500 → 1516")),
                "the experimental setting adds local skill to the review"
            );
            review.SetLocalSkill(false);
            Check(!SkillLine(), "turning the setting off removes it again");
            var note = (TextBox)review.Controls.Find("ReviewPlayerNote", true).Single();
            var originalSize = review.Size;
            review.Size = review.MinimumSize;
            review.PerformLayout();
            Check(
                note.Enabled
                    && note.ClientSize.Height >= 2 * note.Font.Height
                    && note.Parent!.ClientRectangle.Contains(note.Bounds),
                "An editable match review has room for at least two lines of notes at minimum size"
            );
            review.Size = originalSize;
            var rating = (ComboBox)review.Controls.Find("ReviewPersonalRating", true).Single();
            var avoid = (CheckBox)review.Controls.Find("ReviewAvoid", true).Single();
            note.Text = "Useful teammate";
            rating.SelectedIndex = 5;
            avoid.Checked = true;
            Check(
                review.DiagnosticSavePlayer()
                    && notes.Find(tag)?.PersonalRating == 5
                    && notes.Find(tag)?.Avoid == true
                    && notes.Find(tag)?.Note == "Useful teammate",
                "one save persists rating, note and avoid flag"
            );
            note.Text = "Unsaved draft";
            note.SelectionStart = 4;
            var reviewSplit = (WardSplit)review.Controls.Find("MatchReviewSplit", true).Single();
            reviewSplit.Share = 0.55;
            int chosenWidth = reviewSplit.BarBounds.Left;
            view = view with { Evidence = "Additional result evidence" };
            review.RefreshReview();
            Check(
                reviewSplit.BarBounds.Left == chosenWidth && reviewSplit.HasChosenShare,
                "Refreshing review evidence keeps the user's roster width"
            );
            reviewSplit.Share = double.NaN;
            Check(
                note.Text == "Unsaved draft" && note.SelectionStart == 4 && review.HasUnsavedEdits,
                "new match evidence does not erase the note draft or caret"
            );
            Check(review.DiagnosticSavePlayer(), "updated draft remains saveable after evidence refresh");
            review.DiagnosticSelectPlayer(second);
            Check(
                !note.Enabled && !rating.Enabled && !avoid.Enabled,
                "unbound identities cannot acquire persistent notes or flags"
            );
            review.DiagnosticSelectPlayer(row);
            Check(
                note.Enabled && rating.Enabled && avoid.Enabled,
                "Choosing a player with a BattleTag reopens the review editor"
            );
            foreach (var size in new[] { new Size(1180, 720), new Size(980, 600) })
            {
                review.Size = size;
                review.PerformLayout();
                foreach (
                    string control in new[]
                    {
                        "ReviewPlayerNote",
                        "ReviewPersonalRating",
                        "ReviewAvoid",
                        "SaveReviewPlayer",
                    }
                )
                {
                    var field = review.Controls.Find(control, true).Single();
                    Check(
                        field.Parent!.ClientRectangle.Contains(field.Bounds),
                        $"{control} fits at {size} ({field.Bounds} inside {field.Parent.ClientRectangle})"
                    );
                }
                Check(
                    avoid.Width >= avoid.GetPreferredSize(Size.Empty).Width && rating.Right <= avoid.Left,
                    "Rating and the full avoid switch fit side by side at " + size
                );
                using var picture = new Bitmap(review.Width, review.Height);
                review.DrawToBitmap(picture, new Rectangle(Point.Empty, review.Size));
                picture.Save(Path.Combine(root, $"postgame-{size.Width}.png"));
            }
            Check(!review.Visible && GetForegroundWindow() == foreground, "fixture never appears or takes game focus");
            File.WriteAllText(
                output,
                Json.Write(
                    new
                    {
                        passed = true,
                        checks,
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
                Json.Write(
                    new
                    {
                        passed = false,
                        checks,
                        error = error.ToString(),
                        game_access = false,
                    }
                )
            );
        }
    }
}
