using LobbyWatch;

internal static partial class Program
{
    // Every other fixture builds a screen once and inspects it. None of them let
    // time pass, so nothing checked what the one-second refresh does to a screen
    // that is just sitting there. This suite runs the real application loop
    // (real timers, real tick) against isolated state with no game present, and
    // fails if an idle screen changes at all: text rewritten, a control moved,
    // a list rebound, a repaint requested, an open drop-down closed.
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct ComboParts
    {
        public int Size;
        public int ItemLeft,
            ItemTop,
            ItemRight,
            ItemBottom,
            ButtonLeft,
            ButtonTop,
            ButtonRight,
            ButtonBottom,
            ButtonState;
        public IntPtr Combo,
            Edit,
            List;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetComboBoxInfo(IntPtr combo, ref ComboParts parts);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern IntPtr SendWindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    // The row an open list is highlighting, which is what the combo box reports
    // as its selection while the list is open.
    static int HighlightedListItem(ComboBox combo) =>
        (int)SendWindowMessage(
            combo.Handle,
            0x0147 /* CB_GETCURSEL */
            ,
            0,
            0
        );

    // Moves the pointer over one row of an open list, the way a person does on
    // the way to choosing it. Nothing is clicked.
    static bool PointAtListItem(ComboBox combo, int index)
    {
        var parts = new ComboParts { Size = System.Runtime.InteropServices.Marshal.SizeOf<ComboParts>() };
        if (!GetComboBoxInfo(combo.Handle, ref parts) || parts.List == 0)
            return false;
        int y = combo.ItemHeight * index + combo.ItemHeight / 2;
        SendWindowMessage(
            parts.List,
            0x0200 /* WM_MOUSEMOVE */
            ,
            0,
            (y << 16) | 14
        );
        if (HighlightedListItem(combo) != index)
            SendWindowMessage(
                parts.List,
                0x0186 /* LB_SETCURSEL */
                ,
                index,
                0
            );
        return HighlightedListItem(combo) == index;
    }

    delegate void StabilityExpectation(string name, string? problem, UiStabilityProbe? measurement = null);

    sealed record StabilityCheck(
        string Scenario,
        string? Broken,
        int ChangeCount,
        string[] Changes,
        UiStabilityProbe.DrawingEvent? FirstInvalidation,
        UiStabilityProbe.DrawingEvent? FirstPaint
    )
    {
        public bool Stable => Broken == null && ChangeCount == 0;

        public static StabilityCheck From(string name, string? problem, UiStabilityProbe? measurement)
        {
            var changes = measurement?.Changes.Take(40).ToArray() ?? [];
            return new(
                name,
                problem ?? changes.FirstOrDefault(),
                measurement?.ChangeCount ?? 0,
                changes,
                measurement?.FirstInvalidation,
                measurement?.FirstPaint
            );
        }
    }

    // Raise WinForms events synchronously on a separate fixture control. This
    // exercises a paint with and without a managed request for one.
    sealed class FixturePaintControl : Control
    {
        public void RequestRepaint(Rectangle region) => OnInvalidated(new InvalidateEventArgs(region));

        public void PaintRegion(PaintEventArgs args) => OnPaint(args);
    }

    static string? CheckHudRepaintReceipt()
    {
        using var surface = new FixturePaintControl { Name = "FixtureSurface" };
        using var bitmap = new Bitmap(4, 4);
        using var graphics = Graphics.FromImage(bitmap);
        var region = new Rectangle(1, 1, 2, 2);
        using var paint = new PaintEventArgs(graphics, region);
        string context = "before tick";
        using var probe = new UiStabilityProbe(surface, () => context);
        surface.PaintRegion(paint);
        var paintOnly = StabilityCheck.From("synthetic paint", null, probe);
        context = "during tick";
        surface.RequestRepaint(region);
        context = "after tick";
        surface.RequestRepaint(Rectangle.Empty);
        var both = StabilityCheck.From("synthetic repaint", null, probe);
        if (
            paintOnly.Stable
            || paintOnly.ChangeCount != 1
            || paintOnly.Changes.Length != 1
            || paintOnly.FirstInvalidation != null
        )
            return "a paint alone must fail the idle check and count as one change";
        if (
            paintOnly.FirstPaint is not { Control: "FixtureSurface", RefreshContext: "before tick" }
            || both.FirstPaint != paintOnly.FirstPaint
        )
            return "the receipt lost the first painted control or its refresh context";
        if (
            both.ChangeCount != 3
            || both.FirstInvalidation is not { RefreshContext: "during tick", Frames.Length: > 0 } first
            || first.Region != region.ToString()
        )
            return "the receipt lost a repaint request or the first invalidated region";
        using var json = System.Text.Json.JsonDocument.Parse(Json.Write(both));
        var scenario = json.RootElement;
        if (
            scenario.GetProperty("stable").GetBoolean()
            || scenario.GetProperty("change_count").GetInt32() != 3
            || scenario.GetProperty("first_invalidation").GetProperty("frames").GetArrayLength() == 0
            || scenario.GetProperty("first_paint").GetProperty("control").GetString() != surface.Name
        )
            return "the serialized failure receipt lost its drawing evidence";
        return null;
    }

    static void StabilitySmoke(string destination)
    {
        string output = Path.GetFullPath(destination),
            root = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(root);
        string state = Path.Combine(root, "stability-state-" + Guid.NewGuid().ToString("N"));
        string maps = Path.Combine(state, "empty-maps-folder");
        Directory.CreateDirectory(maps);
        WriteCaptureFixtures(state);
        // A process name that cannot exist: the tick runs its normal
        // "Warcraft is not running" path and never looks at a real game.
        new SettingsStore(Path.Combine(state, "settings.json")).Save(
            new Settings
            {
                MapsFolder = maps,
                GameExecutable = @"C:\LobbyWatch-stability-" + Guid.NewGuid().ToString("N") + ".exe",
            }
        );
        // A fresh source cache, so the tick has no reason to use the network.
        File.WriteAllText(
            Path.Combine(state, "official-sources.json"),
            Json.Write(new OfficialSnapshot(DateTime.UtcNow, []))
        );

        var scenarios = new List<object>();
        int failures = 0,
            checks = 0;
        string? error = null;
        // The real timers keep running. Advance the display date only in the rollover scenario.
        var displayDay = DateTime.Today;
        DateTime LocalToday() => displayDay;
        using var form = new MainForm(false, state, false, LocalToday);
        form.Shown += async (_, _) =>
        {
            try
            {
                // Watches one window while nothing is supposed to happen. The
                // window is on a real desktop, so a person may move it or pass
                // the mouse over it; that is not the refresh's doing, and the
                // watch is repeated rather than reported.
                async Task Watch(string name, Control window, int settle, int watch, Func<string?>? verify)
                {
                    using var probe = new UiStabilityProbe(window);
                    string[] changes = [];
                    string? broken = null;
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        await Task.Delay(attempt == 0 ? settle : 1200);
                        var bounds = window.Bounds;
                        bool disturbed = false;
                        probe.Clear();
                        for (int elapsed = 0; elapsed < watch; elapsed += 100)
                        {
                            await Task.Delay(100);
                            disturbed |=
                                window.Bounds != bounds
                                || window.RectangleToScreen(window.ClientRectangle).Contains(Cursor.Position)
                                || Control.MouseButtons != MouseButtons.None;
                        }
                        changes = probe.Changes.ToArray();
                        broken = verify?.Invoke();
                        if (!disturbed || changes.Length == 0 && broken == null)
                            break;
                    }
                    checks++;
                    if (changes.Length > 0 || broken != null)
                        failures++;
                    scenarios.Add(
                        new
                        {
                            scenario = name,
                            stable = changes.Length == 0 && broken == null,
                            broken,
                            change_count = changes.Length,
                            changes = changes.Take(40).ToArray(),
                        }
                    );
                }
                // Let a few ticks pass first: the first ones legitimately fill the screen.
                Task Idle(string name, int settle = 2600, int watch = 3400, Func<string?>? verify = null) =>
                    Watch(name, form, settle, watch, verify);
                void Click(Control owner, string name) =>
                    ((Button)owner.Controls.Find(name, true).Single()).PerformClick();
                var scope = (ComboBox)form.Controls.Find("LobbyHistoryScope", true).Single();

                var history = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
                var simpleRoster = form.Controls.Find("SimpleRoster", true).Single();
                await Idle("Simple current map and roster", verify: () =>
                    simpleRoster.Visible && !history.Visible ? null : "current and history are mixed"
                );
                Click(form, "CheckMapFolder");
                var draftPath = (TextBox)form.Controls.Find("FolderCheckPath", true).Single();
                draftPath.Text = Path.Combine(state, "One-off");
                await Idle("Simple folder check preserves the draft", verify: () =>
                    draftPath.Visible && draftPath.Text == Path.Combine(state, "One-off")
                        ? null
                        : "the check path changed while idle"
                );
                Click(form, "MenuAction.Recent");
                await Idle("Simple history with map icons", verify: () =>
                    history.Visible
                    && !simpleRoster.Visible
                    && history
                        .Rows.Cast<DataGridViewRow>()
                        .All(row =>
                            row.DataBoundItem is LobbyVisit visit
                            && ControlHelp.GridDetailFor(history, row.Index, 0).Contains(form.StateFor(visit).Verdict)
                        )
                    && history.Rows.Count > 0
                        ? null
                        : "map cells lost their verdict help"
                );

                int styleInvalidations = 0;
                void CountStyle(object? sender, InvalidateEventArgs e) => styleInvalidations++;
                form.Invalidated += CountStyle;
                var changedStyle = form.DiagnosticSettings;
                changedStyle.Presentation.BattleTagStyle = BattleTagStyle.NameItalic;
                await form.DiagnosticApplySettings(changedStyle);
                int afterSave = styleInvalidations;
                form.Invalidated -= CountStyle;
                await Idle("BattleTag style repaints once and settles", verify: () =>
                    afterSave == 1 && AppTheme.RunStyle(TextRole.Name).Font.Italic
                        ? null
                        : $"Style save invalidated the form {afterSave} times"
                );

                // The reported bug: the history filter closed itself every second.
                scope.Focus();
                scope.DroppedDown = true;
                var fastReads = form.DiagnosticSettings;
                fastReads.Observation.ListIconPollMilliseconds = 80;
                fastReads.Observation.ListingHashPollMilliseconds = 150;
                fastReads.Observation.HighlightPollMilliseconds = fastReads.Observation.ScoreboardPollMilliseconds =
                    250;
                await form.DiagnosticApplySettings(fastReads);
                await Idle("Map monitor, history filter open", settle: 300, verify: () =>
                {
                    if (!scope.DroppedDown)
                        return "the open history filter was closed by the refresh";
                    if (form.DiagnosticPollIntervals != (150, 250, 250, false))
                        return "intervals did not apply or the scoreboard timer ran without a game";
                    return null;
                });
                scope.DroppedDown = false;
                await Task.Delay(200);

                // The second report: with the list open, merely pointing at an
                // option was treated as choosing it. The table must still show
                // what it showed before the list was opened.
                var lobbies = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
                int lobbyRows = lobbies.Rows.Count;
                object? lobbySource = lobbies.DataSource;
                scope.Focus();
                scope.DroppedDown = true;
                bool pointing = PointAtListItem(scope, 2);
                await Idle("Map monitor, pointer over a filter option", settle: 50, verify: () =>
                {
                    if (!pointing)
                        return "the fixture could not point at an option in the open list";
                    if (!scope.DroppedDown)
                        return "the open history filter was closed while the pointer was over an option";
                    if (HighlightedListItem(scope) != 2)
                        return "the option under the pointer lost its highlight";
                    if (lobbies.Rows.Count != lobbyRows || !ReferenceEquals(lobbies.DataSource, lobbySource))
                        return $"the lobby table was re-filtered for an option that was only pointed at ({lobbyRows} rows before, {lobbies.Rows.Count} after)";
                    return null;
                });
                scope.DroppedDown = false;
                await Task.Delay(200);

                // The checks below are about what happens when something does
                // change, so they state an expected outcome instead of "nothing".
                void Expect(string name, string? problem, UiStabilityProbe? measurement = null)
                {
                    var check = StabilityCheck.From(name, problem, measurement);
                    checks++;
                    if (!check.Stable)
                        failures++;
                    scenarios.Add(check);
                }
                Expect("HUD fixture records a synthetic repaint", CheckHudRepaintReceipt());
                void Press(Control target, Keys key) =>
                    SendWindowMessage(
                        target.Handle,
                        0x0100 /* WM_KEYDOWN */
                        ,
                        (IntPtr)(int)key,
                        0
                    );
                var filter = (WardComboBox)scope;
                // Windows closes a drop-down if its box is resized. Relayout each ancestor
                // while the list is open and check that it stays open.
                static IEnumerable<Control> Everything(Control parent) =>
                    parent.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(Everything(child)));
                async Task LayoutKeepsListsOpen(string page)
                {
                    var closed = new List<string>();
                    foreach (
                        var combo in Everything(form)
                            .OfType<ComboBox>()
                            .Where(c =>
                                c.Visible
                                && c.Enabled
                                && c.Items.Count > 0
                                && c.DropDownStyle == ComboBoxStyle.DropDownList
                            )
                            .ToArray()
                    )
                    {
                        string name = combo.AccessibleName ?? combo.Name;
                        combo.Focus();
                        combo.DroppedDown = true;
                        await Task.Delay(120);
                        if (!combo.DroppedDown)
                        {
                            closed.Add(name + " (would not open)");
                            continue;
                        }
                        for (Control? parent = combo.Parent; parent != null; parent = parent.Parent)
                            parent.PerformLayout();
                        await Task.Delay(60);
                        if (!combo.DroppedDown)
                            closed.Add(name);
                        combo.DroppedDown = false;
                        await Task.Delay(150);
                    }
                    Expect(
                        page + ", layout pass with a list open",
                        closed.Count == 0 ? null : "a layout pass closed an open list: " + string.Join(", ", closed)
                    );
                }
                await LayoutKeepsListsOpen("Map monitor");

                // Arrow keys move through an open list without applying anything.
                // Enter applies the highlighted option; Escape applies nothing.
                scope.Focus();
                scope.DroppedDown = true;
                Press(scope, Keys.Down);
                await Task.Delay(1400);
                string? keyboardProblem = null;
                if (!scope.DroppedDown)
                    keyboardProblem = "the open list closed while the arrow keys were moving through it";
                else if (lobbies.Rows.Count != lobbyRows)
                    keyboardProblem = "the table was re-filtered before an option was chosen with the keyboard";
                Press(scope, Keys.Enter);
                await Task.Delay(400);
                int joinedOrPlayed = lobbies.Rows.Count;
                if (keyboardProblem == null)
                {
                    if (scope.DroppedDown)
                        keyboardProblem = "Enter did not close the list";
                    else if (filter.ChosenIndex != 1)
                        keyboardProblem = $"Enter did not apply the highlighted option (filter {filter.ChosenIndex})";
                    else if (joinedOrPlayed >= lobbyRows)
                        keyboardProblem = $"the table was not filtered after the choice ({joinedOrPlayed} rows)";
                }
                Expect("Map monitor, filter chosen with the keyboard", keyboardProblem);
                scope.DroppedDown = true;
                Press(scope, Keys.Down);
                await Task.Delay(1400);
                Press(scope, Keys.Escape);
                await Task.Delay(400);
                string? escapeProblem = null;
                if (scope.DroppedDown)
                    escapeProblem = "Escape did not close the list";
                else if (filter.ChosenIndex != 1 || scope.SelectedIndex != 1)
                    escapeProblem =
                        $"Escape changed the filter (chosen {filter.ChosenIndex}, shown {scope.SelectedIndex})";
                else if (lobbies.Rows.Count != joinedOrPlayed)
                    escapeProblem = "Escape re-filtered the table";
                Expect("Map monitor, filter list cancelled with Escape", escapeProblem);
                scope.SelectedIndex = 0;
                await Task.Delay(300);

                // New data while the list is open: the row appears, the list stays.
                var arrived = DateTimeOffset.UtcNow;
                LobbyVisit Lobby(string id, string name, string stage, DateTimeOffset seen) =>
                    new(
                        id,
                        name,
                        "Host#1234",
                        "Legion TD 11.5-beta2",
                        "Maps/Download/Legion_TD_11.5-beta2_Team_OZE.w3x",
                        "",
                        stage,
                        seen
                    );
                scope.Focus();
                scope.DroppedDown = true;
                pointing = PointAtListItem(scope, 2);
                form.DiagnosticLobbyArrives(Lobby("stability-first", "A lobby that just appeared", "Joined", arrived));
                await Task.Delay(1500);
                string? arrivalProblem = null;
                if (!pointing)
                    arrivalProblem = "the fixture could not point at an option in the open list";
                else if (lobbies.Rows.Count != lobbyRows + 1)
                    arrivalProblem =
                        $"the new lobby did not appear ({lobbies.Rows.Count} rows, expected {lobbyRows + 1})";
                else if (!scope.DroppedDown)
                    arrivalProblem = "the open history filter was closed when a new lobby arrived";
                else if (HighlightedListItem(scope) != 2)
                    arrivalProblem = "the option under the pointer lost its highlight when a new lobby arrived";
                else if (!ReferenceEquals(lobbies.DataSource, lobbySource))
                    arrivalProblem = "the whole table was replaced to add one lobby";
                Expect("Map monitor, a lobby arrives while the filter list is open", arrivalProblem);
                scope.DroppedDown = false;
                await Task.Delay(300);

                // New and changed data while reading further down the table:
                // the row at the top of the view and the selected row stay put.
                for (int i = 0; i < 40; i++)
                    form.DiagnosticLobbyArrives(
                        Lobby("stability-older-" + i, "Older lobby " + i, "Joined", arrived.AddDays(-3).AddMinutes(-i))
                    );
                await Task.Delay(300);
                LobbyVisit At(int row) => (LobbyVisit)lobbies.Rows[row].DataBoundItem!;
                lobbies.CurrentCell = lobbies.Rows[14].Cells[0];
                lobbies.FirstDisplayedScrollingRowIndex = 11;
                await Task.Delay(300);
                string topBefore = At(lobbies.FirstDisplayedScrollingRowIndex).Id,
                    selectedBefore = At(lobbies.CurrentCellAddress.Y).Id;
                var changing = At(20);
                int rowsBefore = lobbies.Rows.Count;
                using (var updates = new UiStabilityProbe(lobbies))
                {
                    form.DiagnosticLobbyArrives(
                        Lobby("stability-newest", "The newest lobby", "Joined", arrived.AddMinutes(1))
                    );
                    form.DiagnosticLobbyArrives(changing with { Stage = "Played" });
                    await Task.Delay(1500);
                    var now = Enumerable.Range(0, lobbies.Rows.Count).Select(At).ToArray();
                    string? changeProblem = null;
                    if (now.Length != rowsBefore + 1)
                        changeProblem = $"expected {rowsBefore + 1} rows, found {now.Length}";
                    else if (now[0].Id != "stability-newest")
                        changeProblem = "the newest lobby is not at the top of the table";
                    else if (now.FirstOrDefault(v => v.Id == changing.Id)?.Stage != "Played")
                        changeProblem = "a lobby that changed was not updated";
                    else if (
                        lobbies.FirstDisplayedScrollingRowIndex <= 0
                        || At(lobbies.FirstDisplayedScrollingRowIndex).Id != topBefore
                    )
                        changeProblem = "the table scrolled away from the row being read";
                    else if (lobbies.CurrentCellAddress.Y < 0 || At(lobbies.CurrentCellAddress.Y).Id != selectedBefore)
                        changeProblem = "the selection moved to a different lobby";
                    else if (
                        !ReferenceEquals(lobbies.DataSource, lobbySource)
                        || updates.Changes.Any(change => change.Contains("replaced") || change.Contains("(Reset)"))
                    )
                        changeProblem = "the whole table was rebuilt for two changed rows";
                    Expect("Map monitor, lobbies change while reading further down", changeProblem);
                }
                lobbies.FirstDisplayedScrollingRowIndex = 0;
                lobbies.CurrentCell = lobbies.Rows[0].Cells[0];
                await Task.Delay(300);

                var newest = At(0);
                var seen = newest.SeenUtc.ToLocalTime();
                displayDay = seen.Date;
                form.DiagnosticIdleTick();
                var sameDay = form.DiagnosticLobbyCard(newest).When;
                displayDay = displayDay.AddDays(1);
                form.DiagnosticIdleTick();
                var nextDay = form.DiagnosticLobbyCard(newest).When;
                Expect(
                    "Map monitor, recent lobby crosses midnight",
                    sameDay == $"{newest.Stage} @ {seen:HH:mm}" && nextDay == $"{newest.Stage} @ {seen:MMM d · HH:mm}"
                        ? null
                        : $"unexpected lobby times before and after midnight: {sameDay} / {nextDay}"
                );

                var search = (TextBox)form.Controls.Find("MapSearch", true).Single();
                search.Focus();
                search.Text = "legion";
                search.SelectionStart = 3;
                await Idle("Map monitor, typing in search", settle: 600, verify: () =>
                    search.Text == "legion" && search.SelectionStart == 3
                        ? null
                        : $"the search box changed while typing: text '{search.Text}', caret {search.SelectionStart}"
                );
                search.Clear();

                scope.SelectedIndex = scope.Items.Count - 1;
                await Idle("Map monitor, local map files");
                scope.SelectedIndex = 0;

                var advanced = (CheckBox)form.Controls.Find("AdvancedMode", true).Single();
                var simpleBounds = form.Bounds;
                Click(form, "ViewVisitPlayers");
                await Idle("Simple history, selected players", verify: () =>
                    simpleRoster.Visible && !history.Visible && form.Bounds == simpleBounds
                        ? null
                        : "roster or window changed"
                );
                Click(form, "BackToHistory");
                await Idle("Simple history after viewing players", verify: () =>
                    history.Visible && !simpleRoster.Visible && form.Bounds == simpleBounds
                        ? null
                        : "history did not return"
                );
                Click(form, "MenuAction.Monitor");
                await Idle("Simple rail, back to Map monitor");
                using (var setup = new SetupWizard(form.DiagnosticSettings, firstRun: false))
                {
                    setup.Show(form);
                    foreach (string step in new[] { "Monitoring", "Maps", "While you play" })
                    {
                        if (step != "Monitoring")
                            Click(setup, "SetupNext");
                        await Watch("Setup, " + step, setup, 600, 1400, null);
                    }
                    setup.Close();
                }
                using (var preferences = new SettingsForm(form.DiagnosticSettings))
                {
                    preferences.Show(form);
                    var pages = (TabControl)preferences.Controls.Find("SettingsTabs", true).Single();
                    pages.SelectedTab = pages.TabPages.Cast<TabPage>().Single(t => t.Text == "In game");
                    await Watch("Settings, In game", preferences, 600, 1400, null);
                    preferences.Close();
                }
                advanced.Checked = true;
                await Idle("Map monitor, Advanced mode");

                Click(form, "MenuAction.Players");
                await Idle("Players");
                if (form.DiagnosticWorkspace("Players") is PlayersForm players)
                {
                    var note = (TextBox)players.Controls.Find("PlayerNote", true).Single();
                    var saved = (DataGridView)players.Controls.Find("SavedPlayers", true).Single();
                    if (
                        saved.Rows.Count > 0
                        && saved.Rows[0].Cells[0].Value is string tag
                        && Wc3.SimpleApi.BattleTag.TryParse(tag, out var identity)
                    )
                    {
                        players.SelectIdentity(identity!);
                        string before = note.Text;
                        note.Focus();
                        note.Text = "unsaved draft";
                        await Idle("Players, unsaved note", settle: 600, verify: () =>
                            note.Text == "unsaved draft"
                                ? null
                                : "an unsaved player note was overwritten by the refresh"
                        );
                        note.Text = before;
                        players.Save();
                    }
                    await LayoutKeepsListsOpen("Players");
                    var playerTabs = (TabControl)players.Controls.Find("PlayerTabs", true).Single();
                    playerTabs.SelectedTab = playerTabs.TabPages["Hosts"];
                    var hostFilter = (WardComboBox)players.Controls.Find("HostFilter", true).Single();
                    await Idle("Players, host directory");
                    hostFilter.Focus();
                    hostFilter.DroppedDown = true;
                    bool overAll = PointAtListItem(hostFilter, 2);
                    await Idle("Players, uncommitted host filter", settle: 100, verify: () =>
                        overAll
                        && hostFilter.DroppedDown
                        && hostFilter.ChosenIndex == 0
                        && HighlightedListItem(hostFilter) == 2
                            ? null
                            : "the open host filter moved or applied a highlighted choice"
                    );
                    hostFilter.DroppedDown = false;
                    await Task.Delay(180);
                    await LayoutKeepsListsOpen("Hosts");
                }

                Click(form, "MenuAction.History");
                await Idle("Matches");
                if (form.DiagnosticWorkspace("History") is { } matches)
                {
                    var decision = (ComboBox)matches.Controls.Find("MatchResultChoice", true).Single();
                    if (decision.Items.Count > 1)
                    {
                        // A result picked but not yet saved must survive the refresh.
                        int pick = decision.SelectedIndex == decision.Items.Count - 1 ? 0 : decision.Items.Count - 1;
                        decision.SelectedIndex = pick;
                        await Idle("Matches, result chosen but not saved", settle: 300, verify: () =>
                            decision.SelectedIndex == pick ? null : "an unsaved result choice was reset by the refresh"
                        );
                        // Checked separately: while a list is open, the mouse
                        // passing over it changes the highlighted item.
                        decision.Focus();
                        decision.DroppedDown = true;
                        await Idle("Matches, result list open", settle: 300, verify: () =>
                            decision.DroppedDown ? null : "the open result list was closed by the refresh"
                        );
                        decision.DroppedDown = false;
                        await Task.Delay(200);
                    }
                    await LayoutKeepsListsOpen("Matches");
                    if (matches.Controls.Find("ReviewMatchPlayers", true).FirstOrDefault() is Button review)
                    {
                        review.PerformClick();
                        await Task.Delay(400);
                        if (Application.OpenForms.OfType<PostGameReviewForm>().FirstOrDefault() is { } dialog)
                        {
                            await Watch("Match review", dialog, 2200, 3000, null);
                            dialog.Close();
                        }
                    }
                }

                foreach (
                    var (page, title) in new[]
                    {
                        ("LocalMaps", "Local maps"),
                        ("Listings", "Custom games"),
                        ("Catalog", "Map catalogs"),
                        ("Sources", "Catalog updates"),
                        ("Status", "Game status"),
                    }
                )
                {
                    Click(form, "MenuAction." + page);
                    await Idle(title, settle: 2000, watch: 2600);
                    if (page == "Sources")
                    {
                        var tabs = (TabControl)form.Controls.Find("CatalogUpdateTabs", true).Single();
                        tabs.SelectedIndex = 1;
                        await Idle("Supported maps", settle: 800, watch: 2600);
                        tabs.SelectedIndex = 0;
                    }
                }
                using (var review = await ReviewFixture(state))
                {
                    review.Show(form);
                    await Watch("Folder review", review, 700, 2200, null);
                    review.Close();
                }
                await WatchGameHud(form, state, Expect);
                await ExerciseLobbyViewport(state);
                Expect("Warcraft row marks follow listing identity, scrolling, focus and placement", null);
                using var badge = PreviewBadge();
                badge.SetBadgeTarget(BadgeTarget.Shown);
                var busy = BadgeScenes()["unknown-suspicious"] with { Activity = "Waiting for hash" };
                badge.Render(busy);
                using (var idleBadge = new UiStabilityProbe(badge))
                {
                    for (int tick = 0; tick < 60; tick++)
                        badge.Render(busy with { });
                    Expect("Desktop badge, sixty idle updates with two warnings", null, idleBadge);
                    var stable = badge
                        .Controls.OfType<Panel>()
                        .SelectMany(p => p.Controls.Cast<Control>())
                        .Where(c => c.Name != "BadgeActivity")
                        .ToDictionary(c => c, c => (c.Bounds, c.Text, c.ForeColor, c.Visible));
                    var bounds = badge.Bounds;
                    long writes = badge.DiagnosticTextChanges;
                    badge.Render(busy with { Activity = "" });
                    Expect(
                        "Desktop badge, activity finishes",
                        badge.Bounds == bounds
                        && badge.DiagnosticTextChanges == writes + 1
                        && stable.All(p => p.Value == (p.Key.Bounds, p.Key.Text, p.Key.ForeColor, p.Key.Visible))
                        && !badge.Controls.Find("BadgeActivity", true).Single().Visible
                            ? null
                            : "another line changed"
                    );
                }
                double full = badge.Opacity;
                bool animations = StatusDisplayForm.ClientAreaAnimationsEnabled;
                badge.SetBadgeTarget(BadgeTarget.FadeOut);
                Expect(
                    "Desktop badge, animation preference",
                    badge.Visible == animations ? null : "expiry ignored the Windows animation setting"
                );
                await Task.Delay(150);
                if (animations)
                    Expect(
                        "Desktop badge, fading opacity",
                        badge.Opacity < full ? null : "expiry left the badge at full opacity"
                    );
                badge.SetBadgeTarget(BadgeTarget.Shown);
                Expect(
                    "Desktop badge, new warning during fade",
                    badge.Visible && badge.Opacity == full
                        ? null
                        : "the new warning did not restore the configured opacity immediately"
                );
                badge.SetBadgeTarget(BadgeTarget.FadeOut);
                for (int tick = 0; tick < 10; tick++)
                {
                    await Task.Delay(60);
                    badge.SetBadgeTarget(BadgeTarget.FadeOut);
                }
                Expect(
                    "Desktop badge, repeated expiry",
                    badge.Visible ? "repeated refreshes restarted the fade" : null
                );
            }
            catch (Exception failure)
            {
                error = failure.ToString();
            }
            finally
            {
                form.DiagnosticExit();
            }
        };
        Application.Run(form);

        // The live run above can only show "Warcraft is not running". The game's
        // own states are replayed here through the same drawing code, with
        // fictional menu views, on a hidden preview shell.
        if (error == null)
        {
            try
            {
                string previewState = Path.Combine(root, "stability-preview-" + Guid.NewGuid().ToString("N"));
                WriteCaptureFixtures(previewState);
                using var preview = new MainForm(true, previewState, false, LocalToday);
                PreviewHandles(preview);
                using var probe = new UiStabilityProbe(preview);
                foreach (
                    var phase in new[]
                    {
                        MenuPhase.Menus,
                        MenuPhase.Browser,
                        MenuPhase.Lobby,
                        MenuPhase.Loading,
                        MenuPhase.Playing,
                        MenuPhase.Results,
                    }
                )
                {
                    var view = new MenuActivityView(
                        new(
                            phase,
                            MapName: "Legion TD 11.5-beta2",
                            MapFile: "Maps/Download/Legion_TD_11.5-beta2_Team_OZE.w3x"
                        )
                        {
                            LobbyName = "Legion TD pros only",
                            Host = "SampleVetch#3136",
                        },
                        new(null, null, "fictional preview", false),
                        true,
                        1,
                        1
                    );
                    preview.DiagnosticMonitoringView(view);
                    for (int i = 0; i < 3; i++)
                        preview.DiagnosticIdleTick();
                    probe.Clear();
                    for (int i = 0; i < 20; i++)
                        preview.DiagnosticIdleTick();
                    var changes = probe.Changes.ToArray();
                    checks++;
                    if (changes.Length > 0)
                        failures++;
                    scenarios.Add(
                        new
                        {
                            scenario = "Game state: " + phase,
                            stable = changes.Length == 0,
                            broken = (string?)null,
                            change_count = changes.Length,
                            changes = changes.Take(40).ToArray(),
                        }
                    );
                }
                // The lobby screen, host filename and final saved path belong to one visit.
                // Each state must survive an idle refresh. Together they must add exactly one row.
                {
                    var lobbies = (DataGridView)preview.Controls.Find("RecentLobbies", true).Single();
                    int before = lobbies.Rows.Count;
                    MenuActivityView Arriving(string name, string file, bool pending) =>
                        new(
                            new(MenuPhase.Lobby, MapName: name.Length > 0 ? "Legion TD 11.5-beta2" : "", MapFile: file)
                            {
                                LobbyName = name,
                                LobbyStay = 41,
                                LobbyPending = pending,
                            },
                            new(null, null, "fictional preview", false),
                            true,
                            1,
                            1
                        );
                    List<string> problems = [];
                    int changed = 0;
                    foreach (
                        var (step, view) in new[]
                        {
                            ("lobby screen", Arriving("", "", true)),
                            (
                                "first message",
                                Arriving(
                                    "A lobby settling",
                                    "C:/Fixture/Maps/Download/Legion_TD_11.5-beta2_Team_OZE.w3x",
                                    true
                                )
                            ),
                            (
                                "settled",
                                Arriving(
                                    "A lobby settling",
                                    "C:/Fixture/Maps/Download/Legion_TD_11.5-beta2_Team_OZE~1.w3x",
                                    false
                                )
                            ),
                            (
                                "player joins",
                                Arriving(
                                    "A lobby settling",
                                    "C:/Fixture/Maps/Download/Legion_TD_11.5-beta2_Team_OZE~1.w3x",
                                    false
                                )
                            ),
                        }
                    )
                    {
                        var card = preview.DiagnosticMonitoringView(view);
                        for (int i = 0; i < 3; i++)
                            preview.DiagnosticIdleTick();
                        probe.Clear();
                        for (int i = 0; i < 20; i++)
                            preview.DiagnosticIdleTick();
                        changed += probe.Changes.Count();
                        if (probe.Changes.Any())
                            problems.Add(
                                step + ": an idle refresh changed " + string.Join(" | ", probe.Changes.Take(4))
                            );
                        int added = lobbies.Rows.Count - before;
                        if (view.Menu.LobbyPending && (added != 0 || !card.Card.Contains("Waiting for lobby details")))
                            problems.Add(
                                $"{step}: {added} row(s) added and the card reads \"{card.Card.Replace("\n", " / ")}\" before the lobby settled"
                            );
                        if (!view.Menu.LobbyPending && added != 1)
                            problems.Add($"{step}: {added} rows for one lobby");
                    }
                    checks++;
                    if (problems.Count > 0)
                        failures++;
                    scenarios.Add(
                        new
                        {
                            scenario = "One lobby arriving in several messages",
                            stable = problems.Count == 0,
                            broken = problems.Count > 0 ? string.Join("; ", problems) : null,
                            change_count = changed,
                            changes = Array.Empty<string>(),
                        }
                    );
                }
                // A map name as Warcraft sends it, colour markup included. Nothing
                // on the page, the badge or its help may show the codes.
                // With no lobby name the map name is also the card's title.
                foreach (string lobbyName in new[] { "Legion TD pros only", "" })
                foreach (var phase in new[] { MenuPhase.Lobby, MenuPhase.Playing })
                {
                    var view = new MenuActivityView(
                        new(
                            phase,
                            MapName: "Legion TD |cffFFcc0011.4c-hf9 Team OZE|r",
                            MapFile: "Maps/Download/Legion_TD_11.4c-hf9_Team_OZE.w3x"
                        )
                        {
                            LobbyName = lobbyName,
                            Host = "SampleVetch#3136",
                        },
                        new(null, null, "fictional preview", false),
                        true,
                        1,
                        1
                    );
                    var card = preview.DiagnosticMonitoringView(view);
                    preview.DiagnosticIdleTick();
                    List<string> shown = [card.Card, card.Footer, card.Badge];
                    void Collect(Control control)
                    {
                        shown.Add(control.Name + ": " + control.Text);
                        foreach (Control child in control.Controls)
                            Collect(child);
                    }
                    Collect(preview);
                    if (preview.DiagnosticBadgeDisplay is { } floating)
                    {
                        Collect(floating);
                        shown.Add("Badge title: " + floating.DiagnosticSnapshot.Title);
                        shown.Add("Badge cue: " + floating.DiagnosticSnapshot.Cue);
                    }
                    var marked = shown
                        .Where(text =>
                            System.Text.RegularExpressions.Regex.IsMatch(text, @"\|[cC][0-9a-fA-F]{8}|\|[rR]\b")
                        )
                        .Distinct()
                        .ToArray();
                    bool named = shown.Any(text =>
                        text.Contains("Legion TD 11.4c-hf9 Team OZE", StringComparison.Ordinal)
                    );
                    string? problem = null;
                    if (marked.Length > 0)
                        problem = "colour codes shown: " + string.Join(" | ", marked.Take(6));
                    else if (!named)
                        problem = "the map name is not shown at all";
                    checks++;
                    if (problem != null)
                        failures++;
                    scenarios.Add(
                        new
                        {
                            scenario = $"Map name with colour codes, {phase}, {(lobbyName.Length > 0 ? "named lobby" : "no lobby name")}",
                            stable = problem == null,
                            broken = problem,
                            change_count = 0,
                            changes = Array.Empty<string>(),
                        }
                    );
                }
                // Identity warnings: a listing with an official file name and another
                // hash, highlighted, joined and played. Each state must survive idle
                // refreshes untouched, and the downloaded copy being indexed during
                // the lobby must change the card once and then leave it alone.
                {
                    string flaggedState = Path.Combine(root, "stability-flags-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(flaggedState);
                    var fixture = WriteIdentityFixture(flaggedState, downloaded: false);
                    using var flagged = new MainForm(true, flaggedState, false, LocalToday);
                    PreviewHandles(flagged);
                    using var watch = new UiStabilityProbe(flagged);
                    List<string> problems = [];
                    int changed = 0;
                    void Settle(string step, MenuActivityView view, Func<string, bool> expected)
                    {
                        var card = flagged.DiagnosticMonitoringView(view);
                        for (int i = 0; i < 3; i++)
                            flagged.DiagnosticIdleTick();
                        watch.Clear();
                        for (int i = 0; i < 20; i++)
                            flagged.DiagnosticIdleTick();
                        changed += watch.Changes.Count();
                        if (watch.Changes.Any())
                            problems.Add(
                                step + ": an idle refresh changed " + string.Join(" | ", watch.Changes.Take(4))
                            );
                        var flags = MapFlagText.Each(
                            MapFlags.NotTheAdvertisedFile
                                | MapFlags.OfficialNameDifferentHash
                                | MapFlags.SameNameDifferentFile
                        );
                        if (
                            card.Footer.Contains(card.Badge)
                            || flags.Any(f =>
                                card.Footer.Contains(MapFlagText.Headline(f))
                                || card.Footer.Contains(MapFlagText.Label(f))
                            )
                        )
                            problems.Add(step + ": footer repeated the map card: " + card.Footer);
                        string shown = flagged.DiagnosticMonitoringView(view).Card;
                        if (!expected(shown))
                            problems.Add(step + ": the card reads \"" + shown.Replace("\n", " / ") + "\"");
                    }
                    bool Warned(string card) =>
                        card.Contains(MapFlagText.OfficialName) && !card.Contains(MapFlagText.SameName);
                    Settle("highlighted", fixture.Highlighted(IdentityFixture.OtherSha1), Warned);
                    Settle("joined, not yet downloaded", fixture.Joined(IdentityFixture.OtherSha1), card =>
                        Warned(card) && !card.Contains("Saved as")
                    );
                    flagged.DiagnosticIndexFile(fixture.Saved);
                    Settle("download indexed", fixture.Joined(IdentityFixture.OtherSha1), card =>
                        Warned(card) && card.Contains("Saved as")
                    );
                    var details = flagged.Controls.Find("SelectionEvidence", true).OfType<WardEvidence>().Single();
                    var settledChecks = details.Document;
                    Settle("Details with checks", fixture.Joined(IdentityFixture.OtherSha1), Warned);
                    if (
                        !ReferenceEquals(settledChecks, details.Document)
                        || !details
                            .Document.OfType<EvidenceCheck>()
                            .Select(c => c.Label)
                            .SequenceEqual(["Catalog", "File on this PC", "File used by Warcraft"])
                    )
                        problems.Add("Details changed its check rows during an idle refresh");
                    if (flagged.Controls.Find("AnalysisOffer", true).Length != 0)
                        problems.Add("Unexpected file prompt after indexing a download");
                    Settle("playing", fixture.Joined(IdentityFixture.OtherSha1, MenuPhase.Playing), Warned);
                    Settle("the publisher's file", fixture.Highlighted(IdentityFixture.OfficialSha1), card =>
                        !card.Contains(MapFlagText.OfficialName) && !card.Contains(MapFlagText.SameName)
                    );
                    checks++;
                    if (problems.Count > 0)
                        failures++;
                    scenarios.Add(
                        new
                        {
                            scenario = "Identity warnings beside the verdict",
                            stable = problems.Count == 0,
                            broken = problems.Count > 0 ? string.Join("; ", problems) : null,
                            change_count = changed,
                            changes = Array.Empty<string>(),
                        }
                    );
                }
                {
                    string createState = Path.Combine(previewState, "create-game-fixture");
                    var selection = WriteCreateGameFixture(createState);
                    using var create = new MainForm(true, createState, false, LocalToday);
                    PreviewHandles(create);
                    SettleCreateGameFixture(create, selection);
                    create.DiagnosticIdleTick();
                    using var watch = new UiStabilityProbe(create);
                    watch.Clear();
                    for (int i = 0; i < 20; i++)
                        create.DiagnosticIdleTick();
                    var changes = watch.Changes.ToArray();
                    checks++;
                    if (changes.Length != 0)
                        failures++;
                    scenarios.Add(
                        new
                        {
                            scenario = "create-game-selected",
                            stable = changes.Length == 0,
                            change_count = changes.Length,
                            changes = changes.Take(40).ToArray(),
                        }
                    );
                }
                try
                {
                    Directory.Delete(previewState, true);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            catch (Exception failure)
            {
                error = failure.ToString();
            }
        }
        bool passed = error == null && failures == 0;
        if (!passed)
            Environment.ExitCode = 1;
        File.WriteAllText(
            output,
            Json.Write(
                new
                {
                    passed,
                    checks,
                    unstable = failures,
                    error = error
                        ?? (
                            failures > 0 ? failures + " idle screen(s) changed during the refresh; see scenarios" : null
                        ),
                    game_access = false,
                    method = "Real application loop and timers, including sixty idle HUD ticks, isolated state, no game process",
                    scenarios,
                }
            )
        );
        try
        {
            Directory.Delete(state, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static async Task WatchGameHud(MainForm owner, string state, StabilityExpectation expect)
    {
        var scene = HudScene(state);
        var area = Screen.FromControl(owner).WorkingArea;
        using var hud = owner.CreateGameHud(scene.Notes, area, scene.History);
        var roster = scene.Players;
        hud.Render(scene.Card, roster, lastRoster: scene.Players, winner: 0);
        Rectangle? firstVisible = null;
        int visibleResizes = 0;
        hud.VisibleChanged += (_, _) =>
        {
            if (hud.Visible)
                firstVisible ??= hud.Bounds;
        };
        hud.SizeChanged += (_, _) =>
        {
            if (firstVisible.HasValue)
                visibleResizes++;
        };
        hud.Show();
        await Task.Delay(100);
        Point Center(Rectangle work) =>
            new(work.Left + (work.Width - hud.Width) / 2, work.Top + (work.Height - hud.Height) / 2);
        expect(
            "Game HUD, first visible bounds",
            visibleResizes == 0 && firstVisible == hud.Bounds && hud.Location == Center(area)
                ? null
                : "the centered HUD changed bounds after becoming visible"
        );
        var query = (TextBox)hud.Controls.Find("HudSearch", true).Single();
        var results = (DataGridView)hud.Controls.Find("HudSearchResults", true).Single();
        var tabs = (LobbyWatchTabs)hud.Controls.Find("HudTabs", true).Single();
        var lastGrid = (WardGrid)hud.Controls.Find("HudLastPlayers", true).Single();
        expect("HUD opens to the current lobby", tabs.SelectedIndex == 0 ? null : "wrong opening tab");
        tabs.SelectedIndex = 1;
        var lastPlayers = lastGrid
            .Rows.Cast<DataGridViewRow>()
            .Select(r => (PlayersForm.Row)r.DataBoundItem!)
            .ToArray();
        bool sidesMatch =
            lastPlayers.Length == scene.Players.Length
            && scene.Players.All(p =>
                lastPlayers.Any(r => r.Identity == p.Identity && r.SideResult == (p.Team == 0 ? "Win" : "Loss"))
            );
        expect("Last game shows each side's result", sidesMatch ? null : "missing side result");
        var currentGrid = (WardGrid)hud.Controls.Find("HudPlayers", true).Single();
        var changedColors = roster.Select(p => p with { ColorIndex = 23 - p.ColorIndex }).ToArray();
        hud.Render(scene.Card, changedColors, lastRoster: roster, winner: 0);
        expect(
            "A rematch updates only its own HUD colors",
            ControlHelp.GridDetailFor(currentGrid, 0, currentGrid.Columns["Name"]!.Index).EndsWith("Peanut")
            && ControlHelp.GridDetailFor(lastGrid, 0, lastGrid.Columns["Name"]!.Index).EndsWith("Red")
            && results.Rows.Cast<DataGridViewRow>().All(r => r.DataBoundItem is PlayersForm.Row { ColorIndex: null })
                ? null
                : "current, last or all-player rows used the wrong game's color"
        );
        hud.Render(scene.Card, roster, lastRoster: roster, winner: 0);
        tabs.SelectedIndex = 2;
        expect(
            "Empty HUD search lists recent sightings",
            results.Rows.Count == scene.Players.Length - 1
            && results.Rows[0].DataBoundItem is PlayersForm.Row recent
            && recent.Identity == scene.Players[^1].Identity
            && results.Rows.Cast<DataGridViewRow>().All(r => r.DataBoundItem is PlayersForm.Row { SeenUtc: not null })
                ? null
                : "recent players missing"
        );
        var self = scene.Players.Single(p => p.IsSelf);
        query.Text = self.Identity!.Display.ToLowerInvariant();
        await Task.Delay(400);
        long beforeClicks = scene.Notes.Revision;
        var editor = (TextBox)hud.Controls.Find("HudNoteEditor", true).Single();
        var grid = (WardGrid)hud.Controls.Find("HudPlayers", true).Single();
        foreach (var (table, tab) in new[] { ((DataGridView)grid, 0), (lastGrid, 1), (results, 2) })
        {
            tabs.SelectedIndex = tab;
            var row = table
                .Rows.Cast<DataGridViewRow>()
                .SingleOrDefault(r => r.DataBoundItem is PlayersForm.Row { IsOwner: true });
            if (row != null)
                foreach (string column in new[] { "Rating", "Avoid", "Note" })
                    hud.DiagnosticClickCell(column, row.Index, searching: tab == 2, last: tab == 1);
            expect(
                "Owner row on " + tabs.TabPages[tab].Text,
                row?.DataBoundItem
                    is PlayersForm.Row { PersonalRating: "(You)", Note: "", SavedNote: null, Avoid: false }
                && table.CurrentRow == row
                && Descendants(hud).OfType<WardText>().Any(t => t.Text.StartsWith("This is you."))
                && scene.Notes.Revision == beforeClicks
                && !editor.Visible
                    ? null
                    : "owner record shown or editable"
            );
        }
        const string playerSearch = "Sample";
        query.Text = playerSearch[..^1];
        await Task.Delay(600);
        var close = hud.Controls.Find("HudClose", true).Single();
        var title = hud.Controls.Find("HudTitle", true).Single();
        var grip = title.Parent!.Controls.OfType<Label>().Single(label => label.Text.StartsWith("⠿"));
        expect(
            "HUD title sits beside the grip",
            title.Left - grip.Left <= WardChip.Px(32, hud.DeviceDpi)
            && title.Left >= grip.Right
            && title.Right <= close.Left
                ? null
                : "the grip column left a gap before the title or overlapped the header"
        );
        static nint AtCenter(Control control)
        {
            var point = control.PointToScreen(new(control.ClientSize.Width / 2, control.ClientSize.Height / 2));
            return (point.Y << 16) | (point.X & 0xffff);
        }
        var captionPoint = AtCenter(title);
        const int hitTest = 0x0084;
        bool caption = SendWindowMessage(hud.Handle, hitTest, 0, captionPoint) == 2;
        for (Control? surface = title; surface != hud && surface != null; surface = surface.Parent)
            caption &= SendWindowMessage(surface.Handle, hitTest, 0, captionPoint) == -1;
        var priorBounds = hud.Bounds;
        SendWindowMessage(
            hud.Handle,
            0x00A3 /* WM_NCLBUTTONDBLCLK */
            ,
            2,
            captionPoint
        );
        expect(
            "Players HUD, header and interactive hit tests",
            caption
            && hud.Bounds == priorBounds
            && new[] { close, grid, results, query }.All(c => SendWindowMessage(c.Handle, hitTest, 0, AtCenter(c)) == 1)
                ? null
                : "the header could not start a move, a double-click changed bounds, or an input lost its client hit"
        );
        object? resultSource = results.DataSource;
        int ticks = 0;
        bool rendering = false;
        using var clock = new System.Windows.Forms.Timer { Interval = 1000 };
        clock.Tick += (_, _) =>
        {
            rendering = true;
            hud.Render(
                scene.Card with
                { },
                ticks % 2 == 0 ? roster : roster.ToArray(),
                lastRoster: scene.Players,
                winner: 0
            );
            rendering = false;
            ticks++;
        };
        clock.Start();
        var sources = new[] { grid.DataSource, lastGrid.DataSource, results.DataSource };
        for (int tab = 0; tab < 3; tab++)
        {
            tabs.SelectedIndex = tab;
            await Task.Delay(400);
            int startTick = ticks;
            using var probe = new UiStabilityProbe(hud, () =>
                rendering
                    ? $"during HUD render {ticks - startTick + 1}"
                    : $"between HUD renders ({ticks - startTick} completed)"
            );
            var deadline = DateTime.UtcNow.AddSeconds(35);
            while (ticks - startTick < 20 && DateTime.UtcNow < deadline)
                await Task.Delay(100);
            string? problem = null;
            if (ticks - startTick < 20)
                problem = "HUD fixture refresh timer stopped";
            else if (tabs.SelectedIndex != tab)
                problem = "the selected tab changed";
            else if (priorBounds != hud.Bounds)
                problem = "HUD bounds changed";
            else if (!hud.DiagnosticTopMost)
                problem = "HUD lost its topmost style";
            else if (!sources.SequenceEqual(new[] { grid.DataSource, lastGrid.DataSource, results.DataSource }))
                problem = "a grid data source changed";
            expect("HUD idle on " + tabs.TabPages[tab].Text, problem, probe);
            if (ticks - startTick < 20)
                throw new TimeoutException(problem);
        }

        query.Focus();
        query.AppendText(playerSearch[^1..]);
        int at = ticks;
        await Task.Delay(1500);
        expect(
            "Game HUD, typed character across a tick",
            ticks > at
            && query.Text == playerSearch
            && query.SelectionStart == playerSearch.Length
            && results.Rows.Count == scene.Players.Length - 1
            && results.Rows.Cast<DataGridViewRow>().All(r => r.DataBoundItem is PlayersForm.Row { LastSeen: not "—" })
                ? null
                : "typing lost the query, caret or results"
        );

        void ClickCell(string column, int row, double fraction = 0.5) => hud.DiagnosticClickCell(column, row, fraction);
        tabs.SelectedIndex = 0;
        ClickCell("Rating", 2, .9);
        ClickCell("Avoid", 2);
        var tag = scene.Players[2].Identity!;
        expect(
            "Game HUD, single-click rating and Avoid",
            scene.Notes.Find(tag) is { Avoid: true, PersonalRating: 5 }
                ? null
                : "one click on each control did not persist the record"
        );
        ClickCell("Note", 2);
        editor.Text = "Unfinished fixture note";
        editor.Select(4, 3);
        var source = grid.DataSource;
        // Data actually arrives during the edit. An idle-only test would also pass
        // with a revision guard that overwrites drafts as soon as a player leaves.
        roster = roster.Skip(1).ToArray();
        int before = ticks;
        await Task.Delay(1600);
        expect(
            "Game HUD, note being edited during a roster change",
            ticks > before
            && editor.Visible
            && editor.Focused
            && editor.Text == "Unfinished fixture note"
            && editor.SelectionStart == 4
            && editor.SelectionLength == 3
            && grid.Rows.Count == 8
            && ReferenceEquals(source, grid.DataSource)
                ? null
                : "the edit, caret, selection or bound rows changed during the tick"
        );
        void EditorKey(Keys key)
        {
            var message = Message.Create(editor.Handle, 0x0100, (nint)key, 0);
            editor.PreProcessMessage(ref message);
        }
        EditorKey(Keys.Escape);
        expect(
            "Game HUD, cancel and apply deferred roster",
            !editor.Visible
            && grid.Rows.Count == 7
            && scene.Notes.Find(tag)?.Note == ""
            && ReferenceEquals(source, grid.DataSource)
                ? null
                : "Esc saved the draft or lost the deferred roster"
        );
        ClickCell("Note", 1);
        editor.Text = "Saved fixture note";
        EditorKey(Keys.Enter);
        expect(
            "Game HUD, Enter saves the correct player after rows move",
            !editor.Visible && scene.Notes.Find(tag) is { Note: "Saved fixture note", Avoid: true, PersonalRating: 5 }
                ? null
                : "Enter did not save the note with the player's existing rating and Avoid flag"
        );
        tabs.SelectedIndex = 2;
        int searchRow = results
            .Rows.Cast<DataGridViewRow>()
            .Single(r => r.DataBoundItem is PlayersForm.Row found && found.Identity == tag)
            .Index;
        hud.DiagnosticClickCell("Note", searchRow, searching: true);
        editor.Text = "Search draft";
        editor.Select(2, 3);
        roster = scene.Players;
        at = ticks;
        await Task.Delay(1500);
        expect(
            "Game HUD, editing a search result across a roster change",
            ticks > at
            && grid.Rows.Count == scene.Players.Length
            && editor.Focused
            && editor.Text == "Search draft"
            && editor.SelectionStart == 2
            && editor.SelectionLength == 3
            && ReferenceEquals(resultSource, results.DataSource)
                ? null
                : "the search edit moved or was lost"
        );
        EditorKey(Keys.Enter);
        expect(
            "Game HUD, search edit saved",
            scene.Notes.Find(tag)?.Note == "Search draft" ? null : "saved to the wrong player"
        );
        hud.Escape();
        expect(
            "Game HUD, Esc clears search",
            !hud.IsDisposed && query.TextLength == 0 && results.Rows.Count == scene.Players.Length - 1
                ? null
                : "did not clear results"
        );
        clock.Stop();
        hud.Render(scene.Card, roster);

        string settingsPath = Path.Combine(state, "settings.json");
        var store = new SettingsStore(settingsPath);
        var tips = (Button)hud.Controls.Find("HudGuideToggle", true).Single();
        tips.PerformClick();
        using (var hiddenTips = owner.CreateGameHud(scene.Notes, area, scene.History))
        {
            hiddenTips.Render(scene.Card, roster);
            hiddenTips.Show();
            expect(
                "HUD remembers Hide tips",
                store.Load().Value.Presentation.HudGuideDismissed
                && !hiddenTips.Controls.Find("HudGuide", true).Single().Visible
                    ? null
                    : "the guide reopened after dismissal"
            );
        }
        tips.PerformClick();
        byte[] beforeDrag = File.ReadAllBytes(settingsPath);
        int saves = 0,
            layouts = 0,
            rebinds = 0;
        hud.OffsetChanged += _ => saves++;
        hud.Layout += (_, _) => layouts++;
        grid.DataBindingComplete += (_, _) => rebinds++;
        results.DataBindingComplete += (_, _) => rebinds++;
        SendWindowMessage(hud.Handle, 0x0231, 0, 0); // WM_ENTERSIZEMOVE
        var desired = new Point(
            Math.Min(hud.Left + 45, area.Right - hud.Width),
            Math.Min(hud.Top + 23, area.Bottom - hud.Height)
        );
        var start = hud.Location;
        hud.Location = desired;
        hud.SetWorkArea(area);
        hud.Render(scene.Card, roster);
        expect(
            "Players HUD, drag without layout or save",
            desired != start && hud.Location == desired && layouts == 0 && rebinds == 0 && saves == 0
                ? null
                : "moving or the idle tick changed layout, binding, position or settings"
        );
        // This tick really needs to fit a different number of rows during the native move.
        roster = roster.Take(2).ToArray();
        hud.Render(scene.Card, roster);
        expect(
            "Players HUD, roster arrives during a drag",
            hud.Location == desired && saves == 0 ? null : "fitting the new roster moved the window or saved mid-drag"
        );
        SendWindowMessage(hud.Handle, 0x0232, 0, 0); // WM_EXITSIZEMOVE
        var center = Center(area);
        var expectedOffset = new Point(desired.X - center.X, desired.Y - center.Y);
        hud.SetWorkArea(area);
        hud.Render(scene.Card, roster);
        var saved = store.Load().Value.Presentation.HudOffset;
        // The real settings writer backs up the preceding bytes on every save.
        // A second write of the new position would replace this pre-drag backup.
        bool savedOnce =
            File.Exists(settingsPath + ".bak") && File.ReadAllBytes(settingsPath + ".bak").SequenceEqual(beforeDrag);
        expect(
            "Players HUD, one save at drag end",
            saves == 1 && savedOnce && saved == expectedOffset && hud.Location == desired
                ? null
                : "the completed drag was lost or saved an incorrect offset or number of times"
        );
        var other = new Rectangle(area.Left + 100, area.Top + 60, area.Width + 80, area.Height + 40);
        hud.SetWorkArea(other);
        center = Center(other);
        expect(
            "Players HUD follows the game monitor",
            hud.Location == new Point(center.X + saved.X, center.Y + saved.Y) && saves == 1
                ? null
                : "the monitor change lost or rewrote the offset"
        );
        hud.Close();
        using var reopened = owner.CreateGameHud(scene.Notes, area, scene.History);
        reopened.Render(scene.Card, roster);
        reopened.Show();
        expect(
            "Players HUD restores the drag",
            reopened.Location == desired ? null : "the reopened window lost the saved offset"
        );
        reopened.Close();
        foreach (bool hasFinished in new[] { true, false })
        {
            using var idle = owner.CreateGameHud(scene.Notes, area, scene.History);
            idle.Render(scene.Card, [], MenuPhase.Menus, lastRoster: hasFinished ? scene.Players : null);
            var choices = (LobbyWatchTabs)idle.Controls.Find("HudTabs", true).Single();
            int expectedTab = hasFinished ? 1 : 2;
            expect(
                "HUD opening outside a game, last roster " + hasFinished,
                choices.SelectedIndex == expectedTab ? null : "wrong tab"
            );
            choices.SelectedIndex = 0;
            idle.Render(scene.Card, scene.Players, MenuPhase.Playing);
            idle.Render(scene.Card, [], MenuPhase.Results, lastRoster: scene.Players, winner: 1);
            expect(
                "HUD keeps owner's tab at score screen, last roster " + hasFinished,
                choices.SelectedIndex == 0 ? null : "tab switched on refresh"
            );
        }
        using var clamped = new GameHudForm(scene.Notes, area, scene.History, offset: new(int.MaxValue, int.MinValue));
        clamped.Render(scene.Card, roster);
        clamped.Show();
        expect(
            "Players HUD clamps an off-screen offset",
            area.Contains(clamped.Bounds) && clamped.Right == area.Right && clamped.Top == area.Top
                ? null
                : "the initial bounds did not clamp to the top-right of the game working area"
        );
    }
}
