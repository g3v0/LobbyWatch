using System.Runtime.InteropServices;
using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    [DllImport("user32.dll")]
    static extern bool PrintWindow(nint window, nint deviceContext, uint flags);

    // A map name exactly as Warcraft sends it. The captures must show the words only.
    const string ColouredMapName = "Legion TD |cffFFcc0011.4c-hf9 Team OZE|r";

    // The other fixtures draw hidden forms into a bitmap, which does not show
    // what Windows really paints for native-themed grids, combos and frames.
    // This mode shows the actual windows for a few seconds and saves what the
    // compositor rendered, so a person (or a reviewer model) can look at the
    // same pixels a user sees. It runs the isolated preview shell: no game
    // connection, no tray icon, and no access to the real state folder unless
    // a source folder is passed, in which case its files are copied first.
    enum CapturePages
    {
        All,
        LobbyOverlays,
        HistoryCards,
        Workspaces,
        MapDetails,
        PaneDrags,
        Branding,
        FolderAndMatches,
        FolderCleanup,
    }

    static void UiCapture(
        string destination,
        string? stateSource,
        CapturePages pages = CapturePages.All,
        bool gridDrags = false
    )
    {
        string root = Path.GetFullPath(destination);
        Directory.CreateDirectory(root);
        string state = Path.Combine(Path.GetTempPath(), "LobbyWatch-ui-capture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(state);
        var saved = new List<string>();
        var dragged = new List<string>();
        void DragDivider(DataGridView grid, string property, int delta)
        {
            CheckPlayerDivider(grid, property, delta);
            dragged.Add($"{grid.Name}.{property}");
        }
        string? failure = null;
        IdentityFixture? identity = null;
        try
        {
            bool samplePages =
                pages
                is CapturePages.All
                    or CapturePages.HistoryCards
                    or CapturePages.Workspaces
                    or CapturePages.PaneDrags;
            if (stateSource != null)
            {
                foreach (string name in new[] { "players.json", "match-history.json", "catalog.sqlite" })
                {
                    string source = Path.Combine(Path.GetFullPath(stateSource), name);
                    if (File.Exists(source))
                        File.Copy(source, Path.Combine(state, name));
                }
            }
            else if (samplePages)
            {
                WriteCaptureFixtures(state);
                identity = WriteIdentityFixture(state);
            }

            if (samplePages)
                WriteLibraryCaptureFixtures(state);
            if (pages is CapturePages.Branding or CapturePages.FolderCleanup)
                new SettingsStore(Path.Combine(state, "settings.json")).Save(new() { MapsFolder = @"C:\Fixture\Maps" });
            if (pages == CapturePages.FolderAndMatches)
            {
                WriteCaptureFixtures(state, includeExclusions: true);
                WriteLibraryCaptureFixtures(state);
                new SettingsStore(Path.Combine(state, "settings.json")).Save(
                    new() { MapsFolder = Path.Combine(state, "Sample maps", "Download") }
                );
            }
            if (pages == CapturePages.MapDetails)
            {
                WriteLibraryCaptureFixtures(state);
                var folder = Path.Combine(state, "Sample maps", "Download");
                WriteLocalMap(Path.Combine(folder, "Battle_Tanks_9.22_Protected.w3x"), "Battle Tanks 9.22");
                new SettingsStore(Path.Combine(state, "settings.json")).Save(new() { MapsFolder = folder });
            }
            using var form = new MainForm(true, state, false);
            form.Text = "LobbyWatch";
            if (samplePages)
            {
                form.DiagnosticClearRows();
                form.DiagnosticReviewRows();
                form.RenderHighlightedStatus(
                    new("Sample Lobby", "Official release (Verified)", "", "#237A48", true)
                    {
                        Category = MapDisplayCategory.Trusted,
                        Strong = true,
                        MapName = ColouredMapName,
                        HostName = "SampleVetch#3136",
                    }
                );
            }
            form.Shown += async (_, _) =>
            {
                try
                {
                    if (pages == CapturePages.LobbyOverlays)
                        await CaptureLobbyOverlays(root, state, saved);
                    else
                        await CaptureWalkthrough(
                            form,
                            root,
                            state,
                            saved,
                            identity,
                            pages,
                            gridDrags ? DragDivider : null
                        );
                    if (gridDrags && dragged.Count != 4)
                        throw new InvalidOperationException(
                            $"Expected four player grid divider checks, completed {dragged.Count}."
                        );
                }
                catch (Exception error)
                {
                    failure = error.ToString();
                    Environment.ExitCode = 1;
                }
                finally
                {
                    form.DiagnosticExit();
                }
            };
            Application.Run(form);
        }
        catch (Exception error)
        {
            // Report startup failures even when capture stops before producing its first image.
            failure = error.ToString();
            Environment.ExitCode = 1;
        }
        finally
        {
            try
            {
                Directory.Delete(state, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            File.WriteAllText(
                Path.Combine(root, "result.json"),
                Json.Write(
                    new
                    {
                        passed = failure == null,
                        images = saved,
                        grid_drags = dragged,
                        error = failure,
                        game_access = false,
                    }
                )
            );
        }
    }

    static void CheckPlayerDivider(DataGridView grid, string property, int delta)
    {
        var column = grid.Columns[property]!;
        var others = grid.Columns.Cast<DataGridViewColumn>().Where(c => c != column && c.Visible).ToArray();
        int[] widths = others.Select(c => c.Width).ToArray();
        int original = column.Width;
        void Drag(int distance)
        {
            var header = grid.GetCellDisplayRectangle(column.Index, -1, false);
            int x = header.Right - 1,
                y = header.Top + header.Height / 2;
            int PointAt(int offset) => (y << 16) | (x + offset);
            SendWindowMessage(grid.Handle, 0x0200, 0, PointAt(0)); // WM_MOUSEMOVE
            SendWindowMessage(grid.Handle, 0x0201, 1, PointAt(0)); // WM_LBUTTONDOWN
            SendWindowMessage(grid.Handle, 0x0200, 1, PointAt(distance));
            SendWindowMessage(grid.Handle, 0x0202, 0, PointAt(distance)); // WM_LBUTTONUP
        }
        Drag(delta);
        if (column.Width != original + delta || !others.Select(c => c.Width).SequenceEqual(widths))
            throw new InvalidOperationException(
                $"Dragging the {property} divider should change only {property} from {original} to {original + delta}. Actual width {column.Width}."
            );
        Drag(-delta);
        if (column.Width != original)
            throw new InvalidOperationException(
                $"Dragging the {property} divider back must restore its original width."
            );
    }

    static async Task CheckSidebarFolderAction(MainForm form, string folder)
    {
        var check = (Button)form.Controls.Find("CheckMapFolder", true).Single();
        var popOut = (WardButton)form.Controls.Find("WorkspaceWindow", true).Single();
        var lastPage = form.Controls.Find("MenuAction.Status", true).Single();
        var cancel = (Button)form.Controls.Find("CancelScan", true).Single();
        var progress = form.Controls.Find("ScanProgressText", true).Single();
        if (
            form.DiagnosticActiveWorkspace != "Status"
            || !MenuActionUnobscured(form, check)
            || !MenuActionUnobscured(form, popOut)
        )
            throw new InvalidOperationException(
                "Game status needs both Check folder and Open in window. " + hitTestFailure
            );
        int gap = popOut.PointToScreen(Point.Empty).Y - lastPage.RectangleToScreen(lastPage.ClientRectangle).Bottom;
        if (
            gap < 12
            || popOut.Navigation
            || popOut.FlatAppearance.BorderSize == 0
            || popOut.BackColor == lastPage.BackColor
        )
            throw new InvalidOperationException("Open in window needs a separate, bordered footer button.");

        // Cancel before the worker starts, even when the sample folder is empty.
        bool canCancel = false;
        void CancelAtStart(object? sender, EventArgs args)
        {
            if (progress.Text != "Checking map folder")
                return;
            canCancel =
                progress.Visible
                && check.Visible
                && check.Enabled
                && cancel.CanSelect
                && MenuActionUnobscured(form, cancel);
            if (!canCancel)
                throw new InvalidOperationException(
                    "The folder check needs visible progress and Cancel. " + hitTestFailure
                );
            cancel.PerformClick();
        }
        progress.TextChanged += CancelAtStart;
        try
        {
            await form.CheckMapFolder(folder);
        }
        finally
        {
            progress.TextChanged -= CancelAtStart;
        }
        if (!canCancel || progress.Visible || !check.Enabled || form.DiagnosticActiveWorkspace != "Status")
            throw new InvalidOperationException(
                "Cancelling a check should restore Check folder and keep Game status open."
            );
    }

    static async Task CaptureFolderAndMatches(MainForm form, Func<Form, string, Task> shot)
    {
        static void Click(Control parent, string name) =>
            ((Button)parent.Controls.Find(name, true).Single()).PerformClick();

        static void CheckFooter(Control page, params string[] names)
        {
            Rectangle client = page.RectangleToScreen(page.ClientRectangle);
            var occupied = new List<Rectangle>();
            foreach (string name in names)
            {
                var button = (Button)page.Controls.Find(name, true).Single();
                var bounds = button.Parent!.RectangleToScreen(button.Bounds);
                if (
                    !button.Visible
                    || !client.Contains(bounds)
                    || bounds.Bottom < client.Bottom - button.Height
                    || bounds.Width < TextRenderer.MeasureText(button.Text, button.Font).Width
                    || occupied.Any(r => r.IntersectsWith(bounds))
                )
                    throw new InvalidOperationException(
                        $"{name} is missing, clipped or outside the footer at {bounds} in {client}."
                    );
                occupied.Add(bounds);
            }
        }

        static void CheckFolderAction(Control page, string name)
        {
            var action = (WardButton)page.Controls.Find(name, true).Single();
            var before = page
                .Controls.Find(name == "FolderCheckCancel" ? "FolderCheckProgress" : "FolderCheckStatus", true)
                .Single();
            if (!before.Visible && name == "FolderCheckStart" && action.Text == "Re-check")
                before = page.Controls.Find("FolderCheckBrowse", true).Single().Parent!;
            var button = action.RectangleToScreen(action.ClientRectangle);
            int gap = button.Top - before.RectangleToScreen(before.ClientRectangle).Bottom;
            if (
                !before.Visible
                || !action.Visible
                || !page.RectangleToScreen(page.ClientRectangle).Contains(button)
                || !action.CanShowText(action.Text, action.Width)
                || gap < 0
                || gap > action.Height
            )
                throw new InvalidOperationException(
                    $"{name} is clipped or detached from the form at {button}, gap {gap}."
                );
        }

        static WardGrid CheckResults(Control page)
        {
            CheckFolderAction(page, "FolderCheckStart");
            var grid = (WardGrid)page.Controls.Find("FolderResultsGrid", true).Single();
            if (
                grid.RowCount != 5
                || grid.Rows[0].Cells[0].Value?.ToString() != "Fake map"
                || grid.DisplayedRowCount(false) < 2
                || grid.Controls.OfType<HScrollBar>().Any(b => b.Visible)
            )
                throw new InvalidOperationException(
                    $"Inline results missing, out of order or clipped at {grid.Bounds}."
                );
            foreach (string name in new[] { "FolderResultsOpen", "FolderResultsAttention" })
            {
                var button = (WardButton)page.Controls.Find(name, true).Single();
                var bounds = button.RectangleToScreen(button.ClientRectangle);
                int gap = bounds.Top - grid.RectangleToScreen(grid.ClientRectangle).Bottom;
                if (
                    !button.CanSelect
                    || !button.CanShowText(button.Text, button.Width)
                    || !page.RectangleToScreen(page.ClientRectangle).Contains(bounds)
                    || gap < 0
                    || gap > button.Height
                )
                    throw new InvalidOperationException($"{name} is clipped or detached from its results at {bounds}.");
            }
            return grid;
        }

        static void CheckProgress(Control container, string stop)
        {
            if (container is FolderCheckForm)
            {
                CheckFolderAction(container, stop);
                var path = (TextBox)container.Controls.Find("FolderCheckPath", true).Single();
                int lines = path.GetLineFromCharIndex(path.TextLength) + 1;
                if (
                    lines * path.Font.Height > path.ClientSize.Height
                    || !path.Parent!.Parent!.ClientRectangle.Contains(path.Parent.Bounds)
                )
                    throw new InvalidOperationException($"Folder path needs {lines} lines at {path.Bounds}.");
            }
            var cancel = container.Controls.Find(stop, true).Single();
            var bar = Descendants(container).OfType<ProgressBar>().Single(b => b.Visible);
            if (
                !cancel.CanSelect
                || bar.Width < bar.Parent!.ClientSize.Width * 0.8
                || !bar.Parent.ClientRectangle.Contains(bar.Bounds)
                || bar.Maximum != 228
                || bar.Value != 103
            )
                throw new InvalidOperationException($"Folder progress clipped at {bar.Bounds} or missing {stop}.");
        }

        string folder = form.DiagnosticSettings.MapsFolder;
        using (var empty = EmptyMonitorFixture(Path.GetDirectoryName(folder)!))
        {
            empty.Show(form);
            Click(empty, "MenuAction.Recent");
            empty.SetMapsFolder(folder);
            await shot(empty, "simple-configured");
            if (empty.Controls.Find("GettingStarted", true).Single().Visible)
                throw new InvalidOperationException("Setup is still visible after saving a folder.");
            empty.DiagnosticExit();
        }
        form.DiagnosticWatchFolder(folder);
        Click(form, "CheckMapFolder");
        var page = (FolderCheckForm)form.DiagnosticWorkspace("FolderCheck")!;
        var normal = form.Size;
        await shot(form, "simple-folder");
        CheckFolderAction(page, "FolderCheckStart");
        var original = form.Bounds;
        var area = Screen.FromControl(form).WorkingArea;
        if (area.Width >= 1260 && area.Height >= 800)
        {
            form.Bounds = new(area.Left + (area.Width - 1260) / 2, area.Top + (area.Height - 800) / 2, 1260, 800);
            var resized = form.Bounds;
            await shot(form, "simple-resized");
            form.DiagnosticAdvanced(true);
            await shot(form, "advanced-after-resize");
            CheckFolderAction(page, "FolderCheckStart");
            if (form.Bounds != resized)
                throw new InvalidOperationException(
                    $"Advanced changed resized bounds from {resized} to {form.Bounds}."
                );
            form.DiagnosticAdvanced(false);
            if (form.Bounds != resized)
                throw new InvalidOperationException("Switching back to Simple moved the resized window.");
            form.Bounds = original;
        }
        await form.CaptureFolderProgress(async () =>
        {
            await shot(form, "simple-progress");
            CheckProgress(page, "FolderCheckCancel");
            form.Size = form.MinimumSize;
            await shot(form, "simple-folder-progress-minimum");
            CheckProgress(page, "FolderCheckCancel");
            Click(form, "MenuAction.Recent");
            await shot(form, "simple-progress-minimum");
            CheckProgress(form, "CancelScan");
            Click(form, "CheckMapFolder");
            Click(form, "WorkspaceWindow");
            page.Size = page.MinimumSize;
            await shot(page, "detached-progress-minimum");
            CheckProgress(page, "FolderCheckCancel");
            Click(form, "WorkspaceWindow");
        });
        await form.CheckMapFolder(folder);
        await shot(form, "simple-results-minimum");
        var inline = CheckResults(page);
        form.Size = normal;
        await shot(form, "simple-results");
        var views = (WardComboBox)page.Controls.Find("FolderResultsView", true).Single();
        views.SelectedIndex = views.FindString("Flagged");
        if (inline.RowCount != 1 || inline.Rows[0].Cells[0].Value?.ToString() != "Fake map")
            throw new InvalidOperationException("The flagged view must show only flagged files.");
        views.SelectedIndex = views.FindString("Updates");
        if (inline.RowCount != 1 || inline.Rows[0].Cells[2].Value?.ToString() != "Legion_TD_11.5_Team_OZE.w3x")
            throw new InvalidOperationException("The updates view must show the installed map upgrade.");
        await shot(form, "simple-results-updates");
        views.SelectedIndex = 0;
        var filter = (TextBox)page.Controls.Find("FolderResultsSearch", true).Single();
        filter.Text = "no such file";
        if (inline.RowCount != 0 || page.Controls.Find("FolderResultsOpen", true).Single().Enabled)
            throw new InvalidOperationException("An empty search must disable opening the previous map.");
        filter.Text = "Forest";
        await shot(form, "simple-results-filter");
        if (inline.RowCount != 1 || inline.CurrentRow?.Cells[2].Value?.ToString() != "Forest.w3m")
            throw new InvalidOperationException("Filtering should show the single matching map.");
        Exception? openError = null;
        form.BeginInvoke(() =>
        {
            try
            {
                Click(page, "FolderResultsOpen");
            }
            catch (Exception error)
            {
                openError = error;
            }
        });
        for (int i = 0; i < 120 && !Application.OpenForms.OfType<MapReviewForm>().Any(); i++)
        {
            if (openError != null)
                throw new InvalidOperationException("Opening a folder result failed.", openError);
            await Task.Delay(40);
        }
        using (var review = Application.OpenForms.OfType<MapReviewForm>().Single())
        {
            var grid = (WardGrid)review.Controls.Find("ReviewGrid", true).Single();
            await shot(review, "folder-review");
            if (grid.CurrentRow?.Cells[2].Value?.ToString() != "Forest.w3m")
                throw new InvalidOperationException("Review must open on the selected file.");
            review.Size = review.MinimumSize;
            grid.CurrentCell = grid
                .Rows.Cast<DataGridViewRow>()
                .First(r => r.Cells[0].Value?.ToString() == "Fake map")
                .Cells[0];
            await shot(review, "folder-fake-minimum");
            Click(review, "ReviewTechnical");
            await shot(review, "folder-detail-minimum");
            Click(review, "ReviewGuide");
            await shot(review, "folder-cleanup-minimum");
            var commands = review.Controls.Find("ReviewGuide", true).Single().Parent!;
            CheckFooter(commands, "ReviewRecheck", "ReviewSkip", "ReviewGuide");
            var evidence = review.Controls.Find("ReviewDetails", true).Single();
            var commandBounds = commands.RectangleToScreen(commands.ClientRectangle);
            int space = commandBounds.Top - evidence.RectangleToScreen(evidence.ClientRectangle).Bottom;
            if (
                !review.RectangleToScreen(review.ClientRectangle).Contains(commandBounds)
                || space < 0
                || space > commands.Height * 3
            )
                throw new InvalidOperationException(
                    $"Cleanup commands clipped or detached from the file, gap {space}."
                );
            review.Close();
        }
        await Task.Delay(100);
        if (filter.Text != "Forest" || inline.RowCount != 1)
            throw new InvalidOperationException("Closing review lost the active search.");
        filter.Clear();
        form.DiagnosticAdvanced(true);
        Click(form, "CheckMapFolder");
        var large = form.Size;
        await form.CaptureFolderProgress(async () =>
        {
            await shot(form, "advanced-progress");
            form.Size = form.MinimumSize;
            await shot(form, "advanced-progress-minimum");
            CheckProgress(page, "FolderCheckCancel");
        });
        await form.CheckMapFolder(folder);
        await shot(form, "advanced-results-minimum");
        CheckResults(page);
        form.Size = large;
        await shot(form, "advanced-results");
        form.Size = form.MinimumSize;
        Click(form, "MenuAction.LocalMaps");
        await shot(form, "advanced-local-minimum");
        CheckFooter(form.DiagnosticWorkspace("LocalMaps")!, "ReviewFolder");
        Click(form, "MenuAction.History");
        var matches = (MatchHistoryForm)form.DiagnosticWorkspace("History")!;
        form.DiagnosticIdleTick();
        await Task.Delay(400);
        matches.SelectMatch(new string('f', 64));
        await shot(form, "matches-cheat-minimum");
        matches.SelectMatch(new string('7', 64));
        await shot(form, "matches-fake-minimum");
        matches.SelectMatch(new string('a', 64));
        await shot(form, "matches-win-minimum");
        matches.SelectMatch(new string('7', 64));
        form.Size = large;
        await shot(form, "matches-fake");
        matches.SelectMatch(new string('6', 64));
        await shot(form, "matches-short");
        using var recovery = matches.RecoveryDialog();
        recovery.Show(form);
        await shot(recovery, "matches-recovery");
    }

    static async Task CaptureWalkthrough(
        MainForm form,
        string root,
        string state,
        List<string> saved,
        IdentityFixture? flagged,
        CapturePages pages,
        Action<DataGridView, string, int>? dragDivider
    )
    {
        async Task Shot(Form window, string name, ToolStripDropDown? popup = null)
        {
            // Let queued layout and paint messages finish before reading pixels.
            await Task.Delay(350);
            window.Update();
            Application.DoEvents();
            string path = Path.Combine(root, name + ".png");
            CaptureWindow(window, path, popup);
            saved.Add(Path.GetFileName(path));
            if (pages == CapturePages.FolderCleanup && window is MapReviewForm review)
            {
                var split = review.Controls.Find("ReviewSplit", true).Single();
                var strip = new[] { "ReviewAll", "StepFlagged" }
                    .Select(id => review.Controls.Find(id, true).Single())
                    .Single(button => button.Visible)
                    .Parent!;
                int bottom = strip
                    .Controls.Cast<Control>()
                    .Where(c => c.Visible)
                    .Max(c => c.RectangleToScreen(c.ClientRectangle).Bottom);
                int gap = split.RectangleToScreen(split.ClientRectangle).Top - bottom;
                if (gap < 0 || gap > review.Font.Height)
                    throw new InvalidOperationException(
                        $"Unexpected gap of {gap}px between the steps and results in {name}."
                    );
                var clear = review.Controls.Find("ReviewClear", true).Single();
                foreach (
                    var button in new[]
                    {
                        clear,
                        review.Controls.Find("ReviewSelectAll", true).Single(),
                    }.Cast<WardButton>()
                )
                    if (button.Visible && !button.CanShowText(button.Text, button.Width))
                        throw new InvalidOperationException($"Clipped {button.Name} in {name}.");
                var previous = review.Controls.Find("ReviewPrevious", true).Single();
                if (
                    clear.Visible
                    && previous.Visible
                    && clear.RectangleToScreen(clear.ClientRectangle).Right
                        >= previous.RectangleToScreen(previous.ClientRectangle).Left
                )
                    throw new InvalidOperationException(
                        "The selection controls cover the navigation buttons in " + name
                    );
            }
        }
        static void CheckPublicControls(Control page, params string[] names)
        {
            foreach (string name in names)
                if (page.Controls.Find(name, true).Any(c => c.Visible))
                    throw new InvalidOperationException("Unexpected control in verification view: " + name);
        }
        void Click(Control owner, string name) => ((Button)owner.Controls.Find(name, true).Single()).PerformClick();
        if (pages == CapturePages.FolderAndMatches)
        {
            await CaptureFolderAndMatches(form, (window, name) => Shot(window, name));
            return;
        }
        if (pages == CapturePages.FolderCleanup)
        {
            await CaptureCleanup();
            await ApplyCleanup();
            // Exercise both actions with the same newest-only offers in independent folders.
            await CaptureCleanupBatch(form, state, (window, name) => Shot(window, name), copy: false);
            await CaptureCleanupBatch(
                form,
                state,
                (window, name) => name == "batch-copy" ? Shot(window, name) : Task.CompletedTask,
                copy: true
            );
            return;
        }
        if (pages == CapturePages.Branding)
        {
            await Shot(form, "simple");
            CaptureWindowsIcons(form, root, saved);
            var defaultSimpleSize = form.Size;
            form.Size = form.MinimumSize;
            await Shot(form, "simple-minimum");
            form.Size = defaultSimpleSize;
            ((CheckBox)form.Controls.Find("AdvancedMode", true).Single()).Checked = true;
            await Shot(form, "advanced");
            async Task SidebarShot(string workspace, string image)
            {
                var action = (WardButton)form.Controls.Find("MenuAction." + workspace, true).Single();
                if (!MenuActionUnobscured(form, action))
                    throw new InvalidOperationException($"Sidebar action {workspace} is obscured. " + hitTestFailure);
                action.PerformClick();
                await Shot(form, image);
                if (!action.Selected || form.DiagnosticActiveWorkspace != workspace)
                    throw new InvalidOperationException($"Sidebar action {workspace} did not select its page.");
            }
            await SidebarShot("Listings", "custom-games-default");
            form.Size = form.MinimumSize;
            await SidebarShot("Listings", "custom-games-minimum");
            await SidebarShot("Status", "debug-minimum");
            var sampleFolder = Directory.CreateDirectory(Path.Combine(state, "Sample maps", "Download"));
            await CheckSidebarFolderAction(form, sampleFolder.FullName);
            await SidebarShot("Sources", "catalog-updates-minimum");
            await SidebarShot("LocalMaps", "maps-minimum");
            using (var welcome = new SetupWizard(form.DiagnosticSettings, firstRun: true))
            {
                welcome.Show(form);
                await Shot(welcome, "setup");
            }
            return;
        }
        if (pages == CapturePages.MapDetails)
        {
            await CaptureMapDetails(form, name => Shot(form, name));
            var sample = new Settings { AppCheckMinutes = 720, IncludeReleaseCandidates = true };
            sample.Observation.HighlightPollMilliseconds = 1000;
            sample.Presentation.AdvancedMode = true;
            sample.Presentation.BadgeMode = BadgeMode.Brief;
            sample.Presentation.LocalSkill = true;
            sample.Presentation.ShowMapLocationCount = true;
            using var preferences = new SettingsForm(sample);
            preferences.ConnectUpdates(
                null,
                () =>
                    new CatalogSource(
                        MapCatalogs.Signed,
                        "LobbyWatch",
                        "Signed",
                        true,
                        177,
                        "https://fixture.invalid/catalog",
                        DateTime.UtcNow,
                        14
                    )
                    {
                        Schedule = CheckSchedule.Signed,
                        NextCheck = DateTime.UtcNow.AddMinutes(30),
                    },
                () => Task.CompletedTask,
                () => false,
                true
            );
            preferences.Show(form);
            await Shot(preferences, "settings-updates");
            using var comparison = preferences.CompareDefaults();
            comparison.Show(preferences);
            await Shot(comparison, "settings-defaults");
            return;
        }
        void CheckPlayerStatsFit()
        {
            var page = (PlayersForm)form.DiagnosticWorkspace("Players")!;
            var left = (StatusFact)page.Controls.Find("Games left", true).Single();
            var noteFrame = page.Controls.Find("PlayerNote", true).Single().Parent!;
            if (
                !left.Visible
                || left.Text.Length == 0
                || left.Height < left.Font.Height
                || left.Width < left.NaturalWidth
                || !left.Parent!.ClientRectangle.Contains(left.Bounds)
                || left.RectangleToScreen(left.ClientRectangle).Bottom
                    > noteFrame.RectangleToScreen(noteFrame.ClientRectangle).Top
            )
                throw new InvalidOperationException(
                    "The full Games left line must fit above the player note after resizing."
                );
        }
        var advanced = (CheckBox)form.Controls.Find("AdvancedMode", true).Single();
        var scene = HudScene(state);
        var rosterSnapshot = new PlayerRosterSnapshot(
            1,
            1,
            1,
            "Sample.w3x",
            DateTimeOffset.UtcNow,
            false,
            scene.Players
        );
        if (flagged != null)
            form.DiagnosticMonitoringView(flagged.Joined(IdentityFixture.OfficialSha1));
        form.RefreshQuickPlayers(MenuPhase.Lobby, rosterSnapshot, null, null);
        if (pages == CapturePages.PaneDrags)
        {
            await RecordPaneDrags(form, root, saved);
            return;
        }
        if (pages == CapturePages.Workspaces)
        {
            await CaptureWorkspaceSizes(form, state, Shot);
            var workspaceSample = form.DiagnosticSettings;
            workspaceSample.Presentation.AdvancedMode = true;
            using var workspaceSettings = new SettingsForm(workspaceSample, [Screen.AllScreens[0]]);
            workspaceSettings.Show(form);
            var workspaceTabs = workspaceSettings.Controls.Find("SettingsTabs", true).OfType<TabControl>().Single();
            foreach (var pageName in new[] { "Displays", "Monitoring" })
            {
                var workspaceTab = workspaceTabs.TabPages.Cast<TabPage>().Single(p => p.Text == pageName);
                workspaceTabs.SelectedTab = workspaceTab;
                if (pageName == "Monitoring")
                {
                    var workspaceScroll = workspaceTab.Controls.OfType<ScrollableControl>().Single();
                    workspaceScroll.AutoScrollPosition = new(0, workspaceScroll.VerticalScroll.Maximum);
                }
                await Shot(workspaceSettings, "settings-" + pageName.ToLowerInvariant());
            }
            return;
        }
        if (pages == CapturePages.HistoryCards)
            form.DiagnosticSimpleRoster();
        var simpleSize = form.Size;
        await Shot(form, "simple-current");
        form.Size = form.MinimumSize;
        await Shot(form, "simple-current-minimum");
        if (pages == CapturePages.HistoryCards)
        {
            var updates = form.Controls.Find("MapUpdates", true).Single();
            updates.Text = "Map updates (12)";
            updates.SetVisible(true);
            await Shot(form, "simple-updates-minimum");
            var heading = updates.Parent!.Controls.OfType<Label>().Single();
            if (
                heading.Width < TextRenderer.MeasureText("In Lobby", heading.Font).Width
                || heading.Height < heading.Font.Height + AppTheme.Strong.Height
                || heading.Text != "In Lobby — " + IdentityFixture.Lobby
                || ControlHelp.DetailFor(heading) != heading.Text
            )
                throw new InvalidOperationException(
                    "The phase and game must fit on two lines beside the header actions."
                );
            updates.SetVisible(false);
            form.Size = new Size(1170, 640);
            await Shot(form, "simple-current-wide");
            form.Size = simpleSize;
            var partial = rosterSnapshot with
            {
                Revision = 2,
                Players = scene.Players.Where(p => p.Slot is not (0 or 5 or 7)).ToArray(),
                OpenSlots = [new(0, 0) { ColorIndex = 0 }, new(5, 1) { ColorIndex = 5 }, new(7, 1) { ColorIndex = 7 }],
            };
            form.RefreshQuickPlayers(MenuPhase.Lobby, partial, null, null);
            form.DiagnosticSimpleRoster();
            await Shot(form, "simple-open-slots");
            form.RefreshQuickPlayers(MenuPhase.Lobby, rosterSnapshot, null, null);
            form.Size = form.MinimumSize;
        }
        var livePlayers = (WardGrid)form.Controls.Find("QuickPlayers", true).Single();
        livePlayers.DiagnosticClickCell(0, 0, .98);
        var editRating = (WardComboBox)form.Controls.Find("QuickRating", true).Single();
        if (
            !editRating.Visible
            || editRating.Width - editRating.LogicalToDeviceUnits(42)
                < TextRenderer.MeasureText(editRating.Text, editRating.Font).Width
        )
            throw new InvalidOperationException("The live player editor must display the complete rating.");
        var quickNote = (TextBox)form.Controls.Find("QuickNote", true).Single();
        if (
            SystemInformation.HighContrast
            && (quickNote.BackColor != SystemColors.Window || quickNote.ForeColor != SystemColors.WindowText)
        )
            throw new InvalidOperationException(
                "The note editor must use the Windows contrast theme's text and background together."
            );
        await Shot(form, "simple-player-note");
        Descendants(form.Controls.Find("SimpleRoster", true).Single())
            .OfType<Button>()
            .Single(b => b.Text == "Cancel")
            .PerformClick();
        Click(form, "MenuAction.Recent");
        await Shot(form, "simple-history-minimum");
        form.Size = simpleSize;
        await Shot(form, "simple-history");
        var recentRows = (WardGrid)form.Controls.Find("RecentLobbies", true).Single();
        var layoutProblems = new List<string>();
        var menu = (TableLayoutPanel)form.Controls.Find("MenuActionBar", true).Single();
        var brand = ((TableLayoutPanel)menu.Parent!).GetControlFromPosition(0, 0)!;
        int mainTop = menu.Top + menu.GetControlFromPosition(0, 0)!.Top;
        if (mainTop - brand.Bottom < menu.LogicalToDeviceUnits(10))
            layoutProblems.Add("Navigation needs space below the brand.");
        var recordedGame = recentRows
            .Rows.Cast<DataGridViewRow>()
            .FirstOrDefault(row => row.DataBoundItem is LobbyVisit { ReplayId.Length: > 0 });
        if (recordedGame != null)
        {
            recentRows.CurrentCell = recordedGame.Cells[0];
            form.BeginInvoke(() => Click(form, "InspectFile"));
            await Task.Delay(400);
            using (var dialog = Application.OpenForms.Cast<Form>().Single(w => w.Modal && w.Owner == form))
            {
                var text = WardEvidence.PlainText(
                    Descendants(dialog)
                        .OfType<WardEvidence>()
                        .Single()
                        .Document.SkipWhile(block => block is not EvidenceHeading { Text: "Players (4)" })
                        .Take(3)
                );
                if (
                    !text.Contains("Players (4)")
                    || !text.Contains("West")
                    || !text.Contains("East")
                    || !text.Contains("Example#1234")
                    || !text.Contains("SampleThyme#3135")
                    || text.Contains("Coordinates lanes")
                    || text.Contains("Left two games")
                )
                    layoutProblems.Add("Simple Details needs the selected game's teams without private notes.");
                await Shot(dialog, "simple-history-details");
                dialog.Close();
            }
            Click(form, "ViewVisitPlayers");
            if (form.Size != simpleSize || !livePlayers.Visible || livePlayers.RowCount == 0)
                throw new InvalidOperationException("History must open the recorded roster in the same window.");
            await Shot(form, "simple-history-players");
            Click(form, "BackToHistory");
            if (!recentRows.Visible || recentRows.CurrentRow != recordedGame)
                throw new InvalidOperationException("Back must return to the selected game.");
        }
        else
            throw new InvalidOperationException("No recorded game for the history roster check.");
        Click(form, "MenuAction.Monitor");
        static WardButton Filter(MapReviewForm view, string name) =>
            (WardButton)view.Controls.Find("Review" + name, true).Single();
        static void OtherView(MapReviewForm view, string name)
        {
            var more = Filter(view, "More");
            var menu = more.ContextMenuStrip!;
            more.PerformClick();
            try
            {
                menu.Items["Review" + name]!.PerformClick();
            }
            finally
            {
                menu.Close();
            }
            if (!more.Selected || Filter(view, "All").Selected)
                throw new InvalidOperationException("Mark the active secondary view.");
        }
        async Task CancelReview(MapReviewForm review, string button, string screen, params string[] required)
        {
            var trigger = (Button)review.Controls.Find(button, true).Single();
            if (!trigger.Visible || !trigger.Enabled)
                throw new InvalidOperationException("Unavailable review action " + button);
            review.BeginInvoke(() => trigger.PerformClick());
            await Task.Delay(220);
            var confirm = Application
                .OpenForms.Cast<Form>()
                .Single(w => w.Owner == review && w.Modal && w.Name == "ReviewConfirmation");
            try
            {
                if (button == "MoveAllOlder")
                {
                    var choices = (CheckedListBox)confirm.Controls.Find("ArchiveFiles", true).Single();
                    var move = (Button)confirm.Controls.Find("ReviewConfirm", true).Single();
                    var counter = confirm.Controls.Find("ArchiveCount", true).Single();
                    if (
                        choices.CheckedItems.Count != 2
                        || counter.Text != "2 of 2 selected"
                        || !choices
                            .Items.Cast<string>()
                            .SequenceEqual([
                                "Legion TD 10.7   ·   Legion_TD_10.7_Team_OZE.w3x",
                                "Legion TD 10.9   ·   Legion_TD_10.9_Team_OZE.w3x",
                            ])
                    )
                        throw new InvalidOperationException(
                            "Show each series, version and filename before moving a batch."
                        );
                    Click(confirm, "ArchiveClear");
                    if (move.Enabled || choices.CheckedItems.Count != 0 || counter.Text != "0 of 2 selected")
                        throw new InvalidOperationException("No move without selected files.");
                    Click(confirm, "ArchiveAll");
                    if (choices.CheckedItems.Count != 2 || !move.Enabled)
                        throw new InvalidOperationException("Restore both choices.");
                    choices.SetItemChecked(0, false);
                    if (!move.Enabled || !move.Text.Contains("(1)") || counter.Text != "1 of 2 selected")
                        throw new InvalidOperationException("The move and count must agree.");
                    confirm.Controls.Find("ReviewCancel", true).Single().Focus();
                }
                await Shot(confirm, screen);
                var cancel = (Button)confirm.Controls.Find("ReviewCancel", true).Single();
                var body = (WardEvidence)confirm.Controls.Find("ReviewFacts", true).Single();
                if (screen is "folder-fake-confirm" or "folder-duplicate-confirm")
                {
                    var pair = body
                        .Document.OfType<EvidenceField>()
                        .Where(f => f.Label is "Keep" or "Recycle")
                        .ToArray();
                    if (
                        pair.Length != 2
                        || body.Document.OfType<EvidenceField>().Count(f => f.Label == "Folder") != 1
                        || pair.Any(f => Path.IsPathRooted(f.Value))
                        || !pair[1]
                            .Runs!.Any(run =>
                                run.Role == TextRole.Alarm && run.Text == (screen == "folder-fake-confirm" ? "~1" : "_")
                            )
                    )
                        throw new InvalidOperationException(
                            "Keep and Recycle need distinct filenames and a shared folder."
                        );
                }
                if (
                    confirm.AcceptButton != cancel
                    || confirm.CancelButton != cancel
                    || !cancel.ContainsFocus && confirm.ActiveControl != cancel
                    || required.Any(word => !body.PlainText().Contains(word))
                    || body.Height > body.Parent!.ClientSize.Height
                )
                    throw new InvalidOperationException(
                        "Confirmation needs Cancel by default and visible file details on "
                            + screen
                            + ". "
                            + body.PlainText()
                    );
                cancel.PerformClick();
            }
            finally
            {
                if (confirm.Visible)
                    confirm.Close();
            }
            await Task.Delay(80);
        }
        var checkFolder = Path.Combine(state, "Sample maps", "Download");
        Click(form, "CheckMapFolder");
        var checkPage = (FolderCheckForm)form.DiagnosticWorkspace("FolderCheck")!;
        checkPage.Controls.Find("FolderCheckPath", true).Single().Text = checkFolder;
        await Shot(form, "simple-folder-path");
        var cancelled = form.CheckMapFolder(checkFolder);
        if (checkPage.Controls.Find("FolderCheckStart", true).Single().Enabled)
            throw new InvalidOperationException("A second folder check cannot start while checking.");
        Click(checkPage, "FolderCheckCancel");
        await cancelled;
        if (
            Application.OpenForms.OfType<MapReviewForm>().Any()
            || !form.Controls.Find("CheckMapFolder", true).Single().Enabled
        )
            throw new InvalidOperationException(
                "Cancelling a folder check must return to the same page without opening results."
            );
        await form.CheckMapFolder(checkFolder);
        await Shot(form, "simple-folder-results");
        var categories = (WardComboBox)checkPage.Controls.Find("FolderResultsView", true).Single();
        if (!categories.Visible || categories.FindString("Flagged") < 0)
            throw new InvalidOperationException("Flagged files must be reachable from the folder results.");
        form.BeginInvoke(() => Click(checkPage, "FolderResultsOpen"));
        for (int i = 0; i < 120 && !Application.OpenForms.OfType<MapReviewForm>().Any(); i++)
            await Task.Delay(40);
        using (var results = Application.OpenForms.OfType<MapReviewForm>().Single())
        {
            var files = (WardGrid)results.Controls.Find("ReviewGrid", true).Single();
            if (files.RowCount != 5 || !Filter(results, "All").Selected)
                layoutProblems.Add("Folder check must start on All files with the review categories available.");
            var firstResult = files.Rows[0].Cells[0].Value?.ToString();
            if (firstResult is not ("Fake map" or "Known cheat"))
                layoutProblems.Add("Flagged files must come first.");
            await Shot(results, "simple-folder-check");
            var flagFilter = (WardButton)results.Controls.Find("ReviewFlagged", true).Single();
            if (
                flagFilter.Symbol != WardIcon.Warning
                || flagFilter.FlatAppearance.BorderColor == AppTheme.Border
                || flagFilter.Parent == results.Controls.Find("ReviewRecheck", true).Single().Parent
                || results.Controls.Find("ReviewNames", true).Single().Visible
                || results.Controls.Find("ReviewOlder", true).Single().Visible
                || !results.Controls.Find("ReviewDownloads", true).Single().Visible
            )
                throw new InvalidOperationException(
                    "Show flagged warnings and available updates. Hide empty views and keep Re-check outside the filters."
                );
            {
                if (results.Controls.Find("ReviewReveal", true).Single().Visible || files.DisplayedRowCount(false) < 5)
                    throw new InvalidOperationException(
                        "Folder check must fit the five sample rows and group file actions under Details and paths."
                    );
                var fake = files.Rows.Cast<DataGridViewRow>().Single(r => r.Cells[0].Value?.ToString() == "Fake map");
                files.CurrentCell = fake.Cells[0];
                Click(results, "ReviewTechnical");
                var official = results.Controls.Find("ReviewPublisher", true).Single();
                var path = Path.Combine(checkFolder, "River_Crossing_2.0~1.w3x");
                var before = File.ReadAllBytes(path);
                if (
                    !official.Visible
                    || official.Text != "Show official copy"
                    || results.Controls.Find("ReviewReveal", true).Single().Text != "Show selected file"
                    || results.Controls.Find("RevealOfficialCopy", true).Any(c => c.Visible)
                    || !results.Controls.Find("ReviewAction", true).Single().Text.Contains("fake")
                )
                    throw new InvalidOperationException(
                        "A local official copy needs a named action instead of a redundant download or bare folder icons."
                    );
                results.Size = results.MinimumSize;
                await Shot(results, "folder-fake-minimum");
                if (
                    flagFilter
                        .Parent!.Controls.OfType<WardButton>()
                        .Any(b =>
                            !b.CanShowText(b.Text, b.Width)
                            || !b.Parent!.ClientRectangle.Contains(b.Bounds)
                            || b.Top != flagFilter.Top
                        )
                )
                    throw new InvalidOperationException("All sample filters need to fit in one row at minimum width.");
                await CancelReview(
                    results,
                    "ReviewAction",
                    "folder-fake-confirm",
                    checkFolder,
                    "Keep",
                    "River_Crossing_2.0.w3x",
                    "Recycle",
                    Path.GetFileName(path)
                );
                if (files.CurrentRow != fake || !before.SequenceEqual(File.ReadAllBytes(path)))
                    throw new InvalidOperationException("Cancelling must preserve both selection and file contents.");
                var evidence = (WardEvidence)results.Controls.Find("ReviewDetails", true).Single();
                if (!evidence.PlainText().Contains(path) || !evidence.PlainText().Contains("SHA-256"))
                    throw new InvalidOperationException(
                        "Expanded details must preserve the full selected path and hash."
                    );
                await Shot(results, "folder-file-details");
                var copyHash = evidence
                    .Controls.Cast<Control>()
                    .Single(c => c.AccessibleName == "Copy SHA-1" && c.Visible);
                if (!copyHash.CanSelect || !copyHash.TabStop)
                    throw new InvalidOperationException("The SHA-1 action needs keyboard access.");
                copyHash.Focus();
                await Task.Delay(100);
                if (
                    !evidence
                        .Parent!.RectangleToScreen(evidence.Parent.ClientRectangle)
                        .Contains(copyHash.RectangleToScreen(copyHash.ClientRectangle))
                )
                    throw new InvalidOperationException("Focused hashes must scroll into view.");
                await Shot(results, "folder-hashes");
                files.CurrentCell = files.Rows[0].Cells[0];
                Click(results, "ReviewNext");
                if (files.CurrentRow?.Index != 1)
                    throw new InvalidOperationException("Next must select the next file.");
                Click(results, "ReviewPrevious");
                if (files.CurrentRow?.Index != 0)
                    throw new InvalidOperationException("Previous must select the previous file.");
                foreach (DataGridViewRow row in files.Rows)
                {
                    files.CurrentCell = row.Cells[0];
                    if (
                        results.Controls.Find("ReviewAction", true).Single().Visible
                            != (row.Cells[0].Value?.ToString() is "Known cheat" or "Fake map")
                        || official.Visible != (row.Cells[0].Value?.ToString() == "Fake map")
                        || results.Controls.Find("MoveAllOlder", true).Single().Visible
                    )
                        throw new InvalidOperationException("Only eligible files may offer a change.");
                }
                var selectedPath = files.CurrentRow!.Cells[2].Value;
                foreach (int column in new[] { 1, 2 })
                    for (int direction = 0; direction < 2; direction++)
                    {
                        files.DiagnosticClickHeader(column);
                        var names = files
                            .Rows.Cast<DataGridViewRow>()
                            .Select(r => (string)r.Cells[column].Value!)
                            .ToArray();
                        var ascending = names.Order(StringComparer.OrdinalIgnoreCase);
                        if (
                            !names.SequenceEqual(direction == 0 ? ascending : ascending.Reverse())
                            || !Equals(selectedPath, files.CurrentRow!.Cells[2].Value)
                        )
                            throw new InvalidOperationException(
                                "Review sorting must retain the selected file and order all rows."
                            );
                    }
                Click(results, "ReviewFlagged");
                if (
                    files.RowCount == 0
                    || files
                        .Rows.Cast<DataGridViewRow>()
                        .Any(r => r.Cells[0].Value?.ToString() is not ("Known cheat" or "Fake map"))
                )
                    throw new InvalidOperationException("Flagged files must exclude unrecognized and verified maps.");
                Click(results, "ReviewDownloads");
                // The sample River Crossing file also has a verified Legion TD 2.0 hash.
                if (
                    files.RowCount != 1
                    || files.CurrentRow?.Cells[2].Value?.ToString() != "Legion_TD_11.5_Team_OZE.w3x"
                )
                    throw new InvalidOperationException("Only the stable Legion TD upgrade belongs in Updates.");
                await Shot(results, "simple-folder-updates");
                OtherView(results, "Catalog");
                if (files.RowCount == 0 || !results.Controls.Find("ReviewAction", true).Single().Visible)
                    layoutProblems.Add("Folder check should include publisher links.");
            }
            results.Close();
        }
        await Task.Delay(80);
        // The folder workspace stays selected after closing its results.
        Click(form, "MenuAction.Monitor");
        if (layoutProblems.Count > 0)
            throw new InvalidOperationException(string.Join(" ", layoutProblems));
        using (var actions = await ReviewFixture(Path.Combine(state, "simple"), simple: true))
        {
            actions.Show(form);
            var files = (WardGrid)actions.Controls.Find("ReviewGrid", true).Single();
            var button = (Button)actions.Controls.Find("ReviewAction", true).Single();
            Click(actions, "ReviewCopies");
            if (
                files.RowCount != 1
                || !button.Visible
                || !button.Text.Contains("Recycle Bin")
                || files.CurrentRow!.Cells[2].Value?.ToString() != "River_Crossing_2_1.w3x"
            )
                throw new InvalidOperationException("Simple mode must identify the duplicate to recycle.");
            await Shot(actions, "simple-folder-duplicate");
            await CancelReview(
                actions,
                "ReviewAction",
                "folder-duplicate-confirm",
                "Keep",
                "Recycle",
                "River_Crossing_2.1.w3x",
                "River_Crossing_2_1.w3x"
            );
            var detail = (WardEvidence)actions.Controls.Find("ReviewDetails", true).Single();
            if (
                detail.Height > detail.Parent!.ClientSize.Height
                || detail.Document[0] is not EvidenceTitle { Text: "River_Crossing_2_1.w3x" }
            )
                throw new InvalidOperationException(
                    "A single duplicate needs room for both paths and hashes under the selected filename."
                );
            Click(actions, "ReviewNames");
            if (!button.Visible || !button.Text.Contains("Rename") || files.RowCount != 1)
                throw new InvalidOperationException("Simple mode must offer a confirmed rename for a verified copy.");
            Click(actions, "ReviewOlder");
            if (files.RowCount != 2 || !button.Visible || actions.Controls.Find("MoveAllOlder", true).Single().Visible)
                throw new InvalidOperationException(
                    "Simple mode moves one older release at a time. Batch selection belongs in Advanced."
                );
            OtherView(actions, "Errors");
            if (files.RowCount != 0 || button.Visible || actions.Controls.Find("ReviewReveal", true).Single().Visible)
                throw new InvalidOperationException("Empty review categories must clear all selected actions.");
            await Shot(actions, "folder-no-errors");
            if (
                actions.Controls.Find("ReviewReturn", true).Single()
                    is not WardButton { Text: "View 1 flagged file" } recover
                || recover.BackColor != AppTheme.Accent
                || actions.Controls.Find("ReviewStatus", true).Single().ForeColor == AppTheme.Muted
            )
                throw new InvalidOperationException("An empty category must point to remaining flags.");
            Click(actions, "ReviewReturn");
            if (
                !Filter(actions, "Flagged").Selected
                || files.RowCount != 1
                || actions.Controls.Find("ReviewNext", true).Single().Visible
            )
                throw new InvalidOperationException("Go directly to the flagged file without redundant navigation.");
            Click(actions, "ReviewAll");
            Click(actions, "ReviewFlagged");
            if (!Filter(actions, "Flagged").Selected)
                throw new InvalidOperationException("The flagged count must be a working filter.");
        }
        await CaptureCleanup();
        async Task CaptureCleanup()
        {
            using var missing = await ReviewFixture(
                Path.Combine(state, "missing-copy"),
                simple: true,
                missingOfficial: true
            );
            missing.Show(form);
            Click(missing, "ReviewFlagged");
            var files = (WardGrid)missing.Controls.Find("ReviewGrid", true).Single();
            files.CurrentCell = files
                .Rows.Cast<DataGridViewRow>()
                .Single(r => r.Cells[2].Value?.ToString() == "Legion_TD_10.9_Team_OZE~2.w3x")
                .Cells[0];
            if (
                missing.Controls.Find("ReviewPublisher", true).Single()
                    is not { Visible: true, Text: "Publisher releases…" }
                || !((WardEvidence)missing.Controls.Find("ReviewDetails", true).Single())
                    .PlainText()
                    .Contains("filename says 10.9. The in-game name says 11.5")
            )
                throw new InvalidOperationException(
                    "Conflicting titles need a version explanation and only the publisher index."
                );
            await Shot(missing, "folder-conflicting-versions");
            files.CurrentCell = files
                .Rows.Cast<DataGridViewRow>()
                .Single(r => r.Cells[2].Value?.ToString() == "Legion_TD_11.5_Team_OZE.w3x")
                .Cells[0];
            if (
                !((WardEvidence)missing.Controls.Find("ReviewDetails", true).Single())
                    .PlainText()
                    .Contains("another folder")
            )
                throw new InvalidOperationException("Warn before downloading to an occupied name.");
            await Shot(missing, "folder-official-missing");
            await CancelReview(
                missing,
                "ReviewQuarantine",
                "folder-quarantine-confirm",
                "From",
                "Move to",
                Path.Combine("Quarantine", "Legion_TD_11.5_Team_OZE.w3x.disabled")
            );
            if (Directory.Exists(Path.Combine(state, "missing-copy", "review-example", "Download", "Quarantine")))
                throw new InvalidOperationException("Cancelling quarantine must not create a destination.");
            await CancelReview(
                missing,
                "ReviewPublisher",
                "folder-official-link",
                "Legion_TD_11.5_Team_OZE.w3x",
                "/download/11.5/"
            );
            await CancelReview(
                missing,
                "ReviewAction",
                "folder-recycle-only",
                "No replacement",
                "Legion_TD_11.5_Team_OZE.w3x"
            );
            // ReviewFixture substitutes a move within this disposable sample directory.
            missing.BeginInvoke(() => Click(missing, "ReviewAction"));
            await Task.Delay(200);
            Form? Prompt() =>
                Application
                    .OpenForms.Cast<Form>()
                    .SingleOrDefault(w => w.Owner == missing && w.Name == "ReviewConfirmation");
            var prompt = Prompt() ?? throw new InvalidOperationException("Recycle requires confirmation.");
            Click(prompt, "ReviewConfirm");
            for (int i = 0; i < 120 && (Prompt() == null || Prompt() == prompt); i++)
                await Task.Delay(40);
            var follow = Prompt() ?? throw new InvalidOperationException("Offer the missing release after recycling.");
            await Shot(follow, "folder-after-recycle");
            if (
                follow == prompt
                || follow.AcceptButton != follow.CancelButton
                || follow.Controls.Find("ReviewCancel", true).Single().Text != "Skip download"
                || !follow.Text.Contains("Download the official copy?")
                || !((WardEvidence)follow.Controls.Find("ReviewFacts", true).Single())
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "Download" && f.Value == "Legion_TD_11.5_Team_OZE.w3x")
                || !((WardEvidence)follow.Controls.Find("ReviewFacts", true).Single())
                    .PlainText()
                    .Contains("/download/11.5/")
            )
                throw new InvalidOperationException(
                    "The follow-up must offer the same release and default to Skip download."
                );
            Click(follow, "ReviewCancel");
            await Task.Delay(100);
            if (
                files.RowCount != 2
                || !files.Enabled
                || !File.Exists(Path.Combine(state, "missing-copy", "review-example", "recycled-example.w3x"))
                || missing.Controls.Find("ReviewPublisher", true).Single()
                    is { Visible: true, Text: "Official download…" }
            )
                throw new InvalidOperationException(
                    "After recycling, refresh the files and clear the previous download."
                );
            await Shot(missing, "folder-refreshed");
            missing.Size = missing.MinimumSize;
            void CheckStep(string name, int count)
            {
                if (
                    missing.Controls.Find("Step" + name, true).Single()
                        is not WardButton { Visible: true, Selected: true }
                    || !Filter(missing, "Skip").Enabled
                    || files.RowCount != count
                    || Filter(missing, "All").Visible
                )
                    throw new InvalidOperationException("Unexpected cleanup step " + name);
            }
            Click(missing, "ReviewGuide");
            CheckStep("Flagged", 2);
            await Shot(missing, "cleanup-flagged");
            Click(missing, "ReviewSkip");
            Click(missing, "ReviewSkip");
            CheckStep("Names", 1);
            await Shot(missing, "cleanup-rename");
            Click(missing, "ReviewSkip");
            CheckStep("Missing", 1);
            if (
                files.CurrentRow?.Cells[2].Value?.ToString() != "Legion_TD_11.5_Team_OZE.w3x"
                || !Filter(missing, "Download").Visible
                || Filter(missing, "Quarantine").Visible
            )
                throw new InvalidOperationException("Keep the exact missing download after the fake has moved.");
            await Shot(missing, "cleanup-missing");
            var info = (WardEvidence)missing.Controls.Find("ReviewDetails", true).Single();
            if (info.PlainText().Contains("Publisher SHA-256"))
                throw new InvalidOperationException(
                    "The compact view should keep download hashes under Details and paths."
                );
            Click(missing, "ReviewTechnical");
            if (!info.PlainText().Contains("Publisher SHA-256"))
                throw new InvalidOperationException("Download details must retain the publisher hash.");
            await Shot(missing, "cleanup-missing-details");
            Click(missing, "ReviewTechnical");
            await CancelReview(missing, "ReviewAction", "cleanup-download-confirm", "/download/11.5/", "SHA-256");
            Click(missing, "ReviewSkip");
            string skipped = ((WardEvidence)missing.Controls.Find("ReviewDetails", true).Single()).PlainText();
            if (
                Filter(missing, "Guide").Text != "Review again"
                || !Filter(missing, "All").Visible
                || !skipped.Contains("1 recycled")
                || !skipped.Contains("1 official copy")
            )
                throw new InvalidOperationException("The summary must keep completed changes separate from skips.");
            await Shot(missing, "cleanup-summary");
            Click(missing, "ReviewAll");
            string scratch = Path.Combine(state, "missing-copy", "review-example");
            string newer = "Legion_TD_11.5_Team_OZE.w3x";
            File.Copy(Path.Combine(scratch, newer), Path.Combine(scratch, "Download", newer));
            var previous = files.CurrentRow!.Cells[2].Value;
            Click(missing, "ReviewRecheck");
            for (int i = 0; i < 120 && !files.Enabled; i++)
                await Task.Delay(40);
            if (
                !files.Enabled
                || !Equals(files.CurrentRow?.Cells[2].Value, previous)
                || !Filter(missing, "All").Selected
            )
                throw new InvalidOperationException("Re-check must keep the current file and category.");
            files.CurrentCell = files
                .Rows.Cast<DataGridViewRow>()
                .Single(r => r.Cells[2].Value?.ToString() == newer)
                .Cells[0];
            if (files.CurrentRow!.Cells[0].Value?.ToString() != "Official release")
                throw new InvalidOperationException("A new publisher file must be verified on re-check.");
            await Shot(missing, "folder-rechecked");
        }
        async Task ApplyCleanup()
        {
            string sample = Path.Combine(state, "apply-cleanup");
            using var view = await ReviewFixture(sample, missingOfficial: true);
            string scratch = Path.Combine(sample, "review-example");
            string folder = Path.Combine(scratch, "Download");
            const string original = "Legion_TD_11.4_Team_OZE.w3x",
                missing = "Legion_TD_11.5_Team_OZE.w3x";
            string numbered = Path.Combine(folder, "Legion_TD_11.4_Team_OZE~1.w3x");
            string target = Path.Combine(folder, missing);
            string source = Path.Combine(scratch, missing);
            byte[] fake = File.ReadAllBytes(target),
                official = File.ReadAllBytes(numbered);
            view.Show(form);
            var grid = (WardGrid)view.Controls.Find("ReviewGrid", true).Single();
            async Task ConfirmSample(Action trigger, string verb, string screen)
            {
                Form? Prompt() =>
                    Application
                        .OpenForms.Cast<Form>()
                        .SingleOrDefault(w => w.Owner == view && w.Name == "ReviewConfirmation");
                view.BeginInvoke(trigger);
                for (int i = 0; i < 150 && Prompt() == null; i++)
                    await Task.Delay(40);
                var prompt = Prompt() ?? throw new InvalidOperationException("No confirmation for " + verb);
                var apply = (Button)prompt.Controls.Find("ReviewConfirm", true).Single();
                if (apply.Text != verb || prompt.AcceptButton != prompt.CancelButton)
                    throw new InvalidOperationException("Unexpected confirmation for " + verb);
                await Shot(prompt, screen);
                apply.PerformClick();
                for (int i = 0; i < 200 && (Prompt() != null || !grid.Enabled); i++)
                    await Task.Delay(40);
                if (Prompt() != null || !grid.Enabled || view.IsDisposed)
                    throw new InvalidOperationException("Did not finish " + verb);
            }
            Click(view, "ReviewGuide");
            for (int i = 0; i < 2 && grid.CurrentRow?.Cells[2].Value?.ToString() != missing; i++)
                Click(view, "ReviewSkip");
            if (grid.CurrentRow?.Cells[2].Value?.ToString() != missing || Filter(view, "Publisher").Visible)
                throw new InvalidOperationException("The guide should defer the exact download until step 3.");
            await Shot(view, "cleanup-selected-fake");
            await ConfirmSample(() => Click(view, "ReviewQuarantine"), "Move to Quarantine", "cleanup-quarantine");
            if (
                File.Exists(target)
                || !File.ReadAllBytes(Path.Combine(folder, "Quarantine", missing + ".disabled")).SequenceEqual(fake)
                || grid.CurrentRow?.Cells[2].Value?.ToString() != Path.GetFileName(numbered)
            )
                throw new InvalidOperationException(
                    "Quarantine must preserve the sample and advance to its next suggestion."
                );
            await ConfirmSample(() => Click(view, "ReviewAction"), "Rename", "cleanup-rename-confirm");
            if (
                File.Exists(numbered)
                || !File.ReadAllBytes(Path.Combine(folder, original)).SequenceEqual(official)
                || grid.CurrentRow?.Cells[2].Value?.ToString() != missing
            )
                throw new InvalidOperationException(
                    "Rename must preserve the verified bytes and advance to the missing release."
                );
            await ConfirmSample(() => _ = view.CheckSampleDownload(source), "Copy to folder", "cleanup-add-confirm");
            var summary = ((WardEvidence)view.Controls.Find("ReviewDetails", true).Single()).PlainText();
            if (
                !File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(target))
                || !new[] { "1 quarantined", "1 renamed", "1 added", "0 official copies" }.All(summary.Contains)
            )
                throw new InvalidOperationException("Cleanup summary or installed file differs. " + summary);
            await Shot(view, "cleanup-applied");
        }
        var defaultSize = new Size(1320, 880);
        CheckPublicControls(form, "ScanFile", "AnalyzeSelected", "AnalyzeCurrentLobby", "AnalysisOffer");

        string artState = Path.Combine(state, "history-engravings");
        WriteHistoryArtFixture(artState);
        using (var art = new MainForm(true, artState, false))
        {
            art.DiagnosticAdvanced(true);
            art.Size = defaultSize;
            art.Show();
            CheckHistoryArtFixture(art, (ok, message) =>
            {
                if (!ok)
                    throw new InvalidOperationException(message);
            });
            await Shot(art, "history-engravings");
            var detailsPane = art.Controls.Find("EvidencePane", true).Single();
            var scroll = (WardScrollPanel)art.Controls.Find("DetailsScroll", true).Single();
            var split = (WardSplit)art.Controls.Find("MonitorSplit", true).Single();
            var originalShare = split.Share;
            art.Size = new(1350, 800);
            split.Share = 0.635;
            await Shot(art, "advanced-history-1350");
            if (detailsPane.ClientSize.Width - scroll.Width > detailsPane.LogicalToDeviceUnits(24))
                throw new InvalidOperationException("Stacked padding narrows the Details viewport.");
            split.Share = originalShare;
            art.Size = art.MinimumSize;
            await Shot(art, "history-engravings-minimum");
            var rows = (WardGrid)art.Controls.Find("RecentLobbies", true).Single();
            rows.FirstDisplayedScrollingRowIndex = rows.RowCount - 1;
            scroll.AutoScrollPosition = new(0, 215);
            await Shot(art, "history-scrolled");
            if (
                rows.Track is not { Visible: true, Above: true, Below: false }
                || art.Controls.Find("DetailsScrollTrack", true).Single()
                    is not WardScrollTrack { Visible: true, Above: true }
            )
                throw new InvalidOperationException("History and Details scroll cues must follow their own viewports.");
        }
        advanced.Checked = true;
        if (!recentRows.Visible)
            throw new InvalidOperationException("Map monitor history must be visible after leaving Check folder.");
        await Shot(form, "advanced-history");
        if (pages == CapturePages.HistoryCards)
        {
            var side = (TabControl)form.Controls.Find("MonitorSideTabs", true).Single();
            side.SelectedIndex = 1;
            form.RefreshQuickPlayers(MenuPhase.Lobby, rosterSnapshot, null, null);
            await Shot(form, "advanced-roster");
            side.SelectedIndex = 0;
        }
        advanced.Checked = false;
        if (pages == CapturePages.HistoryCards)
        {
            if (flagged != null)
            {
                var selected = flagged.Highlighted(
                    IdentityFixture.OfficialSha1,
                    "|cff88ccffNorthern Crossing|r • Friends & Guests"
                );
                var list = selected with { Highlight = new(null, null, "", false) };
                form.DiagnosticMonitoringView(list with { Menu = new(MenuPhase.Menus) });
                await Shot(form, "simple-menus");
                form.DiagnosticMonitoringView(list);
                await Shot(form, "simple-list");
                form.DiagnosticMonitoringView(selected);
                await Shot(form, "simple-selection");
                form.DiagnosticMonitoringView(flagged.Joined(IdentityFixture.OfficialSha1, MenuPhase.Playing));
                form.RefreshQuickPlayers(MenuPhase.Playing, rosterSnapshot, null, null);
                form.DiagnosticSimpleRoster();
                await Shot(form, "simple-playing");
                form.BeginInvoke(() => Click(form, "CurrentMapEvidence"));
                await Task.Delay(500);
                using var details = Application.OpenForms.Cast<Form>().Single(w => w.Modal && w.Owner == form);
                await Shot(details, "simple-playing-details");
                details.Close();
            }
            return;
        }

        using (
            var wizard = new SetupWizard(
                new Settings { MapsFolder = @"C:\Games\Warcraft III\Maps\Download" },
                firstRun: true
            )
        )
        {
            wizard.Show(form);
            await Shot(wizard, "setup-welcome");
            Click(wizard, "SetupNext");
            await Shot(wizard, "setup-maps");
            Click(wizard, "SetupNext");
            await Shot(wizard, "setup-displays");
        }

        using (var fresh = EmptyMonitorFixture(state))
        {
            fresh.Show(form);
            await Shot(fresh, "simple-waiting");
            Click(fresh, "MenuAction.Recent");
            await Shot(fresh, "monitor-get-started");
            fresh.Size = fresh.MinimumSize;
            await Shot(fresh, "monitor-get-started-minimum");
            Click(fresh, "MenuAction.Monitor");
            var pause = Descendants(fresh).OfType<Button>().Single(button => button.Text == "Pause monitoring");
            pause.PerformClick();
            await Shot(fresh, "monitor-paused");
            pause.PerformClick();
            await Shot(fresh, "monitor-resumed");
            fresh.DiagnosticAdvanced(true);
            Click(fresh, "MenuAction.Players");
            await Shot(fresh, "players-empty");
            ((PlayersForm)fresh.DiagnosticWorkspace("Players")!).ShowCurrentRoster();
            await Shot(fresh, "players-no-lobby");
            fresh.DiagnosticExit();
        }
        advanced.Checked = true;
        form.RefreshQuickPlayers(MenuPhase.Lobby, rosterSnapshot, null, null);
        await Shot(form, "monitor");
        var historyCards = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
        var originalCard = historyCards.CurrentCell;
        if (
            historyCards
                .Rows.Cast<DataGridViewRow>()
                .FirstOrDefault(row => row.DataBoundItem is LobbyVisit { Id: "capture-0" }) is
            { } ratedHost
        )
        {
            historyCards.CurrentCell = ratedHost.Cells[0];
            await Shot(form, "monitor-host-rating");
            historyCards.CurrentCell = originalCard;
        }
        var scope = (ComboBox)form.Controls.Find("LobbyHistoryScope", true).Single();
        int lobbyScope = scope.SelectedIndex;
        scope.SelectedIndex = scope.Items.Count - 1;
        await Shot(form, "monitor-local-files");
        scope.SelectedIndex = lobbyScope;

        Click(form, "MenuAction.LocalMaps");
        var library = (LocalMapsForm)form.DiagnosticWorkspace("LocalMaps")!;
        for (int i = 0; i < 120 && library.IsProcessing; i++)
            await Task.Delay(40);
        CheckPublicControls(library, "LocalMapsAnalyze", "LocalMapsShowScan", "ScanUnknownMaps");
        var localGrid = (WardGrid)library.Controls.Find("LocalMapsGrid", true).Single();
        localGrid.CurrentCell = localGrid
            .Rows.Cast<DataGridViewRow>()
            .Single(r => (string?)r.Cells[1].Value == "River_Crossing_2.0.w3x")
            .Cells[0];
        var minimap = (PictureBox)library.Controls.Find("LocalMapPreview", true).Single();
        for (int i = 0; i < 100 && minimap.Image == null; i++)
            await Task.Delay(20);
        if (minimap.Image == null)
            throw new IOException("The selected fixture map's thumbnail did not appear.");
        await Shot(form, "local-maps");
        localGrid.DiagnosticClickHeader(0);
        await Shot(form, "local-maps-by-title");
        localGrid.DiagnosticClickHeader(1);
        var localEvidence = (WardEvidence)library.Controls.Find("LocalMapsSelection", true).Single();
        advanced.Checked = false;
        if (localEvidence.Controls.Find("OpenCatalogRelease", false).Length != 0)
            throw new InvalidOperationException("Catalog actions require Advanced mode.");
        advanced.Checked = true;
        Click(form, "MenuAction.LocalMaps");
        await Shot(form, "local-maps-advanced");
        string verifiedHash = localEvidence.Document.OfType<EvidenceField>().Single(f => f.Label == "SHA-256").Value;
        Click(localEvidence, "OpenPublisherCatalog");
        if (
            form.DiagnosticActiveWorkspace != "Catalog"
            || !((WardComboBox)form.Controls.Find("CatalogFilter", true).Single()).Text.Contains("Team OZE")
        )
            throw new InvalidOperationException("Publisher action did not select the official catalog.");
        ((TextBox)form.Controls.Find("CatalogSearch", true).Single()).Text = "hide the verified release";
        Click(form, "MenuAction.LocalMaps");
        Click(localEvidence, "OpenCatalogRelease");
        await Shot(form, "local-maps-catalog-release");
        var linkedEntry = (WardEvidence)form.Controls.Find("CatalogDetails", true).Single();
        if (
            form.DiagnosticActiveWorkspace != "Catalog"
            || !linkedEntry.PlainText().Contains(verifiedHash)
            || !linkedEntry.Document.OfType<EvidenceFile>().Any(f => f.Sha256 == verifiedHash)
        )
            throw new InvalidOperationException(
                "Release action must clear old filters and select the verified SHA-256."
            );
        // Restore the combined catalog for the later series and subscription walkthrough.
        ((CatalogWorkspace)form.DiagnosticWorkspace("Catalog")!).Reload("");
        Click(form, "MenuAction.LocalMaps");
        advanced.Checked = false;
        if (localEvidence.Controls.Find("OpenPublisherCatalog", false).Length != 0)
            throw new InvalidOperationException("Returning to basic mode must remove both catalog actions.");
        advanced.Checked = true;
        Click(form, "MenuAction.LocalMaps");
        var libraryHelp = ControlHelp.Enable(library);
        localGrid.CurrentCell = localGrid.CurrentRow!.Cells[2];
        var contextKey = Message.Create(localGrid.Handle, 0x0100, (nint)Keys.Apps, 0);
        if (!Application.FilterMessage(ref contextKey) || libraryHelp.DiagnosticPopup is not { Visible: true } mapHelp)
            throw new InvalidOperationException("The local file's hash details did not open.");
        try
        {
            await Shot(form, "local-maps-copy-details", mapHelp);
        }
        finally
        {
            mapHelp.Close();
        }
        form.Size = form.MinimumSize;
        await Shot(form, "local-maps-minimum");
        if (
            localGrid.DisplayedRowCount(false) < 4
            || localGrid.GetCellDisplayRectangle(0, 3, true).Height != localGrid.Rows[3].Height
        )
            throw new InvalidOperationException(
                $"Minimum Local maps shows only {localGrid.DisplayedRowCount(false)} complete rows."
            );
        foreach (string link in new[] { "OpenPublisherCatalog", "OpenCatalogRelease" })
        {
            var action = localEvidence.Controls.Find(link, false).Single();
            if (!action.Visible || !localEvidence.ClientRectangle.Contains(action.Bounds))
                throw new InvalidOperationException($"Minimum Local maps clips {link}.");
        }
        var folderLine = (StatusFact)library.Controls.Find("LocalMapsFolder", true).Single();
        if (
            folderLine.TextInset + WardText.Measure(folderLine.VisibleRuns()) > folderLine.Width
            || !ControlHelp.DetailFor(folderLine).EndsWith("Download")
            || localEvidence.Height > localEvidence.Parent!.ClientSize.Height
        )
            throw new InvalidOperationException(
                $"Minimum Local maps must fit the folder, header and hashes. Detail needs {localEvidence.Height} of {localEvidence.Parent!.ClientSize.Height}."
            );
        var libraryFilter = (TextBox)library.Controls.Find("LocalMapFilter", true).Single();
        var sizeCheck = library.ConfirmFixtureSize(12_600_000_000);
        await Shot(form, "local-maps-confirm-folder");
        Click(library, "LocalMapsCancel");
        await sizeCheck;
        await library.ReadFolder(Path.Combine(state, "Sample maps", "Download"));
        libraryFilter.Text = MapFlagText.Fraudulent;
        await Shot(form, "local-maps-filtered");
        advanced.Checked = true;
        if (
            localEvidence.Controls.Find("OpenPublisherCatalog", false).Length != 0
            || localEvidence.Controls.Find("OpenCatalogRelease", false).Length != 0
            || !localEvidence.PlainText().Contains("Official source")
        )
            throw new InvalidOperationException("A fake map must not link its bytes to a verified publisher release.");
        Click(form, "WorkspaceWindow");
        library.Size = library.MinimumSize;
        await Shot(library, "local-maps-detached-minimum");
        Click(form, "WorkspaceWindow");
        libraryFilter.Clear();
        form.Size = defaultSize;

        static void CheckReviewRows(WardGrid grid)
        {
            int capacity = (grid.ClientSize.Height - grid.ColumnHeadersHeight) / grid.RowTemplate.Height;
            int expected = Math.Min(grid.RowCount, capacity);
            if (expected < 4 || grid.DisplayedRowCount(false) != expected)
                throw new InvalidOperationException(
                    $"Changing review category must show all {expected} whole rows that fit. Got {grid.DisplayedRowCount(false)}."
                );
        }

        Click(library, "ReviewFolder");
        for (int i = 0; i < 120 && !Application.OpenForms.OfType<MapReviewForm>().Any(); i++)
            await Task.Delay(40);
        using (var opened = Application.OpenForms.OfType<MapReviewForm>().Single())
        {
            Click(opened, "ReviewAll");
            if (!opened.Modal || ((WardGrid)opened.Controls.Find("ReviewGrid", true).Single()).Rows.Count != 5)
                throw new InvalidOperationException("Review folder must open with all five library maps available.");
            await Shot(opened, "folder-review-all");
            CheckReviewRows((WardGrid)opened.Controls.Find("ReviewGrid", true).Single());
            opened.Close();
        }
        for (int i = 0; i < 120 && library.IsProcessing; i++)
            await Task.Delay(40);
        using (var review = await ReviewFixture(state, form))
        {
            review.Show(form);
            await Shot(review, "folder-review");
            var suggestions = (WardGrid)review.Controls.Find("ReviewGrid", true).Single();
            var reviewAction = (Button)review.Controls.Find("ReviewAction", true).Single();
            if (
                !Filter(review, "More").Selected
                || !Filter(review, "More").Text.Contains("Needs attention")
                || !reviewAction.Visible
                || !reviewAction.Text.Contains("Move cheat to Recycle Bin")
            )
                throw new InvalidOperationException("Known cheats must offer a confirmed recycle action.");
            suggestions.CurrentCell = suggestions.Rows[1].Cells[0];
            review.Size = review.MinimumSize;
            await Shot(review, "folder-review-duplicate");
            var reviewEvidence = (WardEvidence)review.Controls.Find("ReviewDetails", true).Single();
            var pair = reviewEvidence
                .Document.OfType<EvidenceField>()
                .Where(f => f.Label is "Keep" or "Recycle")
                .ToArray();
            string shared = reviewEvidence.Document.OfType<EvidenceField>().Single(f => f.Label == "Folder").Value;
            if (
                pair.Length != 2
                || pair[0].Value != "River_Crossing_2.1.w3x"
                || pair[1].Value != "River_Crossing_2_1.w3x"
                || !Path.IsPathFullyQualified(shared)
                || !pair.All(p => File.Exists(Path.Combine(shared, p.Value)))
                || !reviewEvidence.PlainText().Contains("River Crossing 1.0")
                || !reviewEvidence.PlainText().Contains("underscore")
                || review.Controls.Find("ReviewPublisher", true).Single().Text != "Show kept copy"
                || review.Controls.Find("ReviewReveal", true).Single().Text != "Show selected file"
            )
                throw new InvalidOperationException(
                    "Review must identify both files and explain the differing punctuation."
                );
            suggestions.CurrentCell = suggestions.Rows[2].Cells[0];
            if (!reviewAction.Visible || !reviewAction.Text.Contains("Rename"))
                throw new InvalidOperationException("Verified numbered copies should offer Rename.");
            await Shot(review, "folder-review-rename");
            await CancelReview(
                review,
                "ReviewAction",
                "folder-rename-confirm",
                "New name",
                "Legion_TD_11.4_Team_OZE.w3x",
                "Only the filename",
                "won’t be replaced"
            );
            Click(review, "ReviewDownloads");
            if (
                suggestions.RowCount != 1
                || review.Controls.Find("ReviewNext", true).Single().Visible
                || suggestions.CurrentRow!.Cells[0].Value?.ToString() != "Update available"
            )
                throw new InvalidOperationException("Show installed updates separately from catalog downloads.");
            await Shot(review, "folder-review-updates");
            OtherView(review, "Catalog");
            await Shot(review, "folder-review-downloads");
            CheckReviewRows(suggestions);
            var searchReleases = (TextBox)review.Controls.Find("ReviewCatalogFilter", true).Single();
            int available = suggestions.RowCount;
            searchReleases.Focus();
            searchReleases.Text = "team oze";
            if (
                suggestions.RowCount == 0
                || suggestions.RowCount >= available
                || !searchReleases.ContainsFocus
                || searchReleases.ClientSize.Width
                    < TextRenderer.MeasureText(searchReleases.Text, searchReleases.Font).Width
                || suggestions
                    .Rows.Cast<DataGridViewRow>()
                    .Any(r => !r.Cells[1].Value!.ToString()!.Contains("Legion TD"))
            )
                throw new InvalidOperationException("Filter the catalog by publisher without losing focus.");
            await Shot(review, "folder-catalog-filter");
            searchReleases.Text = "no such release";
            if (
                suggestions.RowCount != 0
                || reviewAction.Visible
                || !reviewEvidence.PlainText().Contains("Clear the filter")
            )
                throw new InvalidOperationException(
                    "A catalog search with no matches must clear the old download action."
                );
            Click(review, "ReviewClearCatalog");
            if (suggestions.RowCount != available)
                throw new InvalidOperationException("Clearing search must restore the catalog.");
            searchReleases.Text = "practice";
            Click(review, "ReviewOlder");
            if (searchReleases.Visible || searchReleases.TextLength != 0)
                throw new InvalidOperationException("Catalog queries must stay in the catalog.");
            await Shot(review, "folder-review-older");
            await CancelReview(review, "MoveAllOlder", "folder-older-confirm", "Move to", "older");
            if (
                suggestions.Rows.Count != 2
                || !review.Controls.Find("MoveAllOlder", true).Single().Visible
                || !reviewEvidence
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "Move to" && f.Value.Contains(@"\older\"))
            )
                throw new InvalidOperationException(
                    "The older releases view must show the move destination and both eligible files."
                );
            // Exercise a long checklist without creating or moving any of these illustrative files.
            var batch = new List<MapReviewItem>();
            foreach (string family in new[] { "River Crossing", "Legion TD", "Forest Defense" })
                for (int version = 1; version <= 10; version++)
                {
                    string name = Path.Combine(
                        state,
                        "review-example",
                        "Download",
                        "Custom",
                        $"{family}_{version}.w3x"
                    );
                    batch.Add(
                        new(new ReviewedFile(name, null, null), MapReviewFinding.Official, null)
                        {
                            Older = new(family, version.ToString(), "13, 12, 11", ""),
                        }
                    );
                }
            bool? accepted = null;
            review.BeginInvoke(() => accepted = review.ConfirmArchive(batch));
            await Task.Delay(220);
            var batchPrompt = Application
                .OpenForms.Cast<Form>()
                .Single(w => w.Owner == review && w.Name == "ReviewConfirmation");
            var list = (CheckedListBox)batchPrompt.Controls.Find("ArchiveFiles", true).Single();
            var series = (WardComboBox)batchPrompt.Controls.Find("ArchiveSeries", true).Single();
            var count = batchPrompt.Controls.Find("ArchiveCount", true).Single();
            series.SelectedIndex = series.Items.IndexOf("Legion TD");
            if (
                list.CheckedItems.Count != 10
                || count.Text != "10 of 30 selected"
                || list.CheckedItems.Cast<string>().Any(x => !x.StartsWith("Legion TD "))
            )
                throw new InvalidOperationException(
                    "Selecting a series must clear all other checks, including rows outside the viewport."
                );
            list.SetItemChecked(13, false);
            if (count.Text != "9 of 30 selected" || !list.TabStop)
                throw new InvalidOperationException("Count all checked rows across the list.");
            await Shot(batchPrompt, "folder-archive-series");
            Click(batchPrompt, "ReviewConfirm");
            for (int i = 0; i < 120 && accepted == null; i++)
                await Task.Delay(40);
            if (
                accepted != true
                || batch.Count != 9
                || batch.Any(f => f.Older!.Family != "Legion TD" || f.Older.Version == "4")
            )
                throw new InvalidOperationException(
                    "Archive must return precisely the checked files even when the input was unsorted."
                );
            // Confirm a subset only in this test's disposable sample folder.
            review.BeginInvoke(() => Click(review, "MoveAllOlder"));
            await Task.Delay(220);
            var choose = Application
                .OpenForms.Cast<Form>()
                .Single(w => w.Owner == review && w.Name == "ReviewConfirmation");
            var checklist = (CheckedListBox)choose.Controls.Find("ArchiveFiles", true).Single();
            string rootFolder = Path.Combine(state, "review-example", "Download");
            string stay = "Legion_TD_10.7_Team_OZE.w3x",
                move = "Legion_TD_10.9_Team_OZE.w3x";
            checklist.SetItemChecked(0, false);
            Click(choose, "ReviewConfirm");
            // The nested modal loop returns to Act only after this continuation yields.
            for (int i = 0; i < 120 && (!choose.IsDisposed || !suggestions.Enabled); i++)
                await Task.Delay(40);
            if (
                !suggestions.Enabled
                || suggestions.Rows.Count != 1
                || !File.Exists(Path.Combine(rootFolder, stay))
                || File.Exists(Path.Combine(rootFolder, move))
                || !File.Exists(Path.Combine(rootFolder, "older", move))
            )
                throw new InvalidOperationException(
                    $"Move only the checked release, then refresh the archive list. "
                        + $"Dialog closed: {choose.IsDisposed}, enabled: {suggestions.Enabled}, rows: {suggestions.Rows.Count}, "
                        + $"kept: {File.Exists(Path.Combine(rootFolder, stay))}, archived: {File.Exists(Path.Combine(rootFolder, "older", move))}."
                );
        }
        Click(form, "MenuAction.Monitor");
        form.Size = form.MinimumSize;
        await Shot(form, "monitor-map-updates");
        form.BeginInvoke(() => Click(form, "MapUpdates"));
        await Task.Delay(500);
        using (var updates = Application.OpenForms.OfType<MapReviewForm>().Single())
        {
            if (
                ((WardGrid)updates.Controls.Find("ReviewGrid", true).Single()).Rows.Count != 1
                || updates.Controls.Find("ReviewPrevious", true).Single().Visible
                || updates.Controls.Find("ReviewNext", true).Single().Visible
            )
                throw new InvalidOperationException("Startup offers must exclude maps that were never installed.");
            var detail = (WardEvidence)updates.Controls.Find("ReviewDetails", true).Single();
            if (
                !detail
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "Source" && f.Value.Contains("Team OZE") && f.Value.Contains("github.com"))
                || !updates.Controls.Find("ReviewStatus", true).Single().Text.Contains("won’t install")
                || Filter(updates, "All").Visible
            )
                throw new InvalidOperationException(
                    "Startup needs a publisher, an installation reminder and a focused list."
                );
            await Shot(updates, "map-updates");
            var grid = (WardGrid)updates.Controls.Find("ReviewGrid", true).Single();
            Click(updates, "ReviewRecheck");
            for (int i = 0; i < 120 && !grid.Enabled; i++)
                await Task.Delay(40);
            if (
                !grid.Enabled
                || !Filter(updates, "All").Selected
                || !Filter(updates, "All").Visible
                || grid.RowCount != 6
            )
                throw new InvalidOperationException(
                    "Startup re-check must verify the same folder including the archived sample in its subfolder."
                );
            updates.Close();
        }
        form.Size = defaultSize;
        Click(form, "MenuAction.Players");
        await Shot(form, "players");
        if (form.DiagnosticWorkspace("Players") is PlayersForm players)
        {
            var grid = (DataGridView)players.Controls.Find("SavedPlayers", true).Single();
            var records = grid.Rows.Cast<DataGridViewRow>().Select(row => row.DataBoundItem).OfType<PlayersForm.Row>();
            var example = records.FirstOrDefault(row =>
                row.Avoid && row.Note.Length > 0 && row.SavedNote?.PersonalRating != null
            ) ?? records.FirstOrDefault();
            if (example?.Identity is { } identity)
            {
                players.SelectIdentity(identity);
                await Shot(form, "players-selected");
                CheckPlayerStatsFit();
                var search = (TextBox)players.Controls.Find("PlayerSearch", true).Single();
                search.Text = identity.Display;
                await Shot(form, "players-edit");
                search.Text = "NoMatchingPlayer";
                await Shot(form, "players-no-results");
                form.Size = form.MinimumSize;
                await Shot(form, "players-filtered-minimum");
                const string longTag = "SampleMountainHarbor#12345";
                search.Text = longTag;
                players.SelectIdentity(records.Single(row => row.Identity?.Display == longTag).Identity!);
                search.Text = "NoMatchingPlayer";
                var draft = (TextBox)players.Controls.Find("PlayerNote", true).Single();
                draft.Text = "Usually plays East. Ask about lanes.";
                draft.Select(8, 5);
                var savePlayer = (WardButton)players.Controls.Find("SavePlayer", true).Single();
                await Shot(form, "players-long-draft");
                if (
                    !savePlayer.CanShowText(savePlayer.Text, savePlayer.Width)
                    || !savePlayer.Text.EndsWith("#12345")
                    || !ControlHelp.DetailFor(savePlayer).Contains(longTag)
                    || !savePlayer.AccessibleName!.Contains(longTag)
                )
                    throw new InvalidOperationException(
                        "The full save target must remain available for a long BattleTag."
                    );
                Click(players, "RevealEditedPlayer");
                if (search.Text != "" || draft.SelectedText != "plays" || !draft.Text.EndsWith("Ask about lanes."))
                    throw new InvalidOperationException("Clearing search must retain the draft and selection.");
                players.Save();
                form.Size = defaultSize;
                search.Text = "SampleHarbor#4821";
                await Shot(form, "players-add");
                Click(players, "OpenBattleTag");
                await Shot(form, "players-new-note");
                players.SelectIdentity(identity);
                dragDivider?.Invoke(grid, "Flag", 32);
                dragDivider?.Invoke(grid, "WinRate", -16);
            }
        }

        Click(form, "MenuAction.History");
        await Shot(form, "matches");
        if (form.DiagnosticWorkspace("History") is MatchHistoryForm matches)
        {
            Click(matches, "ReplayOptions");
            await Shot(form, "matches-replay-options");
            Click(matches, "ReplayOptions");
            using (var online = matches.RecoveryDialog())
            {
                online.Show(form);
                await Shot(online, "matches-legion-manual");
                online.Close();
            }
            if (
                matches.Controls.Find("ReviewMatchPlayers", true).FirstOrDefault() is Button review
                && matches.DiagnosticRows > 0
            )
            {
                review.PerformClick();
                await Task.Delay(300);
                if (Application.OpenForms.OfType<PostGameReviewForm>().FirstOrDefault() is { } dialog)
                {
                    await Shot(dialog, "match-review");
                    dialog.Close();
                }
            }
        }

        form.Size = form.MinimumSize;
        await Shot(form, "matches-minimum");
        var matchGrid = (WardGrid)form.Controls.Find("RecordedMatches", true).Single();
        var resultColumn = matchGrid.Columns.Cast<DataGridViewColumn>().Single(c => c.DataPropertyName == "Result");
        var lastSeen = (StatusFact)
            form.Controls.Find("PlayerHistorySummary", true).Single().Controls.Find("Last seen", true).Single();
        Click(form, "ReplayOptions");
        await Shot(form, "matches-options-minimum");
        var saveOptions = Descendants(form).OfType<Button>().Single(c => c.Text == "Save options");
        var legionStats = (WardButton)form.Controls.Find("LegionRecoveryOptions", true).Single();
        var columnsAction = (WardButton)form.Controls.Find("MatchColumns", true).Single();
        if (
            !MenuActionUnobscured(form, columnsAction)
            || !columnsAction.CanShowText(columnsAction.Text, columnsAction.Width)
            || !MenuActionUnobscured(form, legionStats)
            || !legionStats.CanShowText(legionStats.Text, legionStats.Width)
            || !MenuActionUnobscured(form, saveOptions)
            || lastSeen.Width < lastSeen.NaturalWidth
            || matchGrid.GetColumnDisplayRectangle(resultColumn.Index, true).Width < resultColumn.Width
        )
            throw new InvalidOperationException(
                $"Matches must fit Columns, the result, Last seen ({lastSeen.Width}/{lastSeen.NaturalWidth}), Legion stats and Save options. {hitTestFailure}"
            );
        Click(form, "ReplayOptions");
        Click(form, "MenuAction.Players");
        await Shot(form, "players-minimum");
        CheckPlayerStatsFit();
        Click(form, "MenuAction.Monitor");
        await Shot(form, "monitor-minimum");
        form.Size = defaultSize;

        // The experimental local skill figure, switched on the way Settings does it.
        var withSkill = form.DiagnosticSettings;
        withSkill.Presentation.LocalSkill = true;
        await form.DiagnosticApplySettings(withSkill);
        Click(form, "MenuAction.Players");
        await Shot(form, "players-local-skill");
        Click(form, "MenuAction.History");
        await Shot(form, "matches-local-skill");
        advanced.Checked = true;

        if (flagged != null)
        {
            Click(form, "MenuAction.Players");
            var page = (PlayersForm)form.DiagnosticWorkspace("Players")!;
            var savedGrid = (DataGridView)page.Controls.Find("SavedPlayers", true).Single();
            savedGrid.HorizontalScrollingOffset = savedGrid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible);
            await Shot(form, "players-advanced-scrolled");
            savedGrid.HorizontalScrollingOffset = 0;
            await CaptureRatingHistory(page, state, name => Shot(form, name), dragDivider);
            Click(form, "MenuAction.History");
        }
        if (form.DiagnosticWorkspace("History") is MatchHistoryForm advancedMatches)
        {
            using var chooser = advancedMatches.ColumnChooser();
            var checklist = (CheckedListBox)chooser.Controls.Find("ColumnChecklist", true).Single();
            for (int i = 0; i < checklist.Items.Count; i++)
                checklist.SetItemChecked(i, true);
            advancedMatches.SetMatchColumns(chooser.Choices());
            await Shot(form, "matches-local-skill-advanced");
            chooser.Show(form);
            await Shot(chooser, "matches-column-chooser");
            chooser.Close();
            var participants = (DataGridView)advancedMatches.Controls.Find("MatchParticipants", true).Single();
            var participantTab = (TabPage)participants.Parent!.Parent!;
            var tabs = (TabControl)participantTab.Parent!;
            tabs.SelectedTab = participantTab;
            var self = participants
                .Rows.Cast<DataGridViewRow>()
                .FirstOrDefault(r => r.Cells[0].Value is string tag && tag.EndsWith(" (You)"));
            if (self != null)
            {
                participants.CurrentCell = self.Cells[0];
                await Shot(form, "matches-owner-participant");
            }
            tabs.SelectedIndex = 2;
            var evidence = Descendants(tabs.TabPages[2]).OfType<TextBox>().Single(box => box.Multiline);
            int start = evidence.Text.IndexOf("Reported at replay start", StringComparison.Ordinal);
            if (start < 0 || !evidence.Text.Contains("Early departures") || !evidence.Text.Contains("(online)"))
                throw new InvalidOperationException(
                    "Result evidence must identify starting counters and their source."
                );
            // Bring the rows into view as well as the section title.
            int end = evidence.Text.IndexOf("\r\n\r\n", start, StringComparison.Ordinal);
            evidence.Select(end < 0 ? evidence.TextLength : end, 0);
            evidence.ScrollToCaret();
            evidence.Select(start, 0);
            evidence.ScrollToCaret();
            await Shot(form, "matches-starting-stats");
            tabs.SelectedIndex = 0;
        }
        advanced.Checked = false;
        withSkill = form.DiagnosticSettings;
        withSkill.Presentation.LocalSkill = false;
        await form.DiagnosticApplySettings(withSkill);
        Click(form, "MenuAction.Monitor");

        advanced.Checked = true;
        await Shot(form, "monitor-advanced");
        var advancedSize = form.Size;
        var footerFeed = (StatusFact)form.Controls.Find("Game feed", true).Single();
        var footerFolder = (StatusFact)form.Controls.Find("Maps folder", true).Single();
        string savedFeed = footerFeed.AccessibleDescription ?? "",
            savedFolder = footerFolder.AccessibleDescription ?? "";
        form.Size = form.MinimumSize;
        footerFeed.ShowValue(LongFooterFeed);
        footerFolder.ShowValue(
            Path.Combine(
                @"C:\Games\Warcraft III",
                "Community tournament maps",
                "Regional practice game versions",
                "Custom map archive and local backups",
                "Organized and verified map files",
                "Long collection of sample maps",
                "Download"
            ),
            TextRole.Mono
        );
        await Shot(form, "monitor-advanced-long-footer");
        footerFeed.ShowValue(savedFeed);
        footerFolder.ShowValue(savedFolder, TextRole.Mono);
        form.Size = advancedSize;
        foreach (string page in new[] { "Listings", "Catalog", "Sources", "Status" })
        {
            Click(form, "MenuAction." + page);
            if (form.DiagnosticWorkspace(page) is ListingsForm listings)
            {
                var rows = FixtureListings(1, 20);
                string[] games = ["Sample Lobby", "Legion 4v4", "West only", "All welcome", "Fast build", "Practice"];
                for (int i = 0; i < games.Length; i++)
                    rows[i] = rows[i] with { Listing = rows[i].Listing with { Name = games[i] } };
                if (flagged != null)
                    rows[6] = flagged.Highlighted(IdentityFixture.OfficialSha1).Highlight.Association!;
                listings.RefreshRows(rows, null);
                var grid = Descendants(listings).OfType<WardGrid>().Single();
                grid.CurrentCell = grid.Rows[3].Cells[0];
                grid.DiagnosticClickCell(0, 3);
                Click(listings, "PauseListings");
            }
            if (form.DiagnosticWorkspace(page) is MenuMessagesForm messages)
            {
                var rows = Enumerable.Range(1, 6).Select(FixtureMessage).ToArray();
                messages.RenderMessages(rows);
                var grid = Descendants(messages).OfType<WardGrid>().Single();
                grid.CurrentCell = grid.Rows[2].Cells[0];
                messages.RenderMessages(rows.TakeLast(2).ToArray());
                Click(messages, "PauseMessages");
            }
            await Shot(form, "advanced-" + page.ToLowerInvariant());
            if (form.DiagnosticWorkspace(page) is ListingsForm customGames)
            {
                var tabs = Descendants(customGames).OfType<TabControl>().Single();
                tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "File check");
                await Shot(form, "advanced-file-check");
                tabs.SelectedIndex = 0;
            }
            if (page is "Catalog" or "Sources")
            {
                if (page == "Catalog")
                {
                    var series = (DataGridView)form.Controls.Find("CatalogSeries", true).Single();
                    foreach (
                        var (name, shot) in new[]
                        {
                            ("Legion TD", "legion"),
                            ("Tower Survivors: Endless Ascension", "variants"),
                            ("Direct Strike", "direct-strike"),
                        }
                    )
                    {
                        series.CurrentCell = series
                            .Rows.Cast<DataGridViewRow>()
                            .Single(r => Equals(r.Cells["Label"].Value, name))
                            .Cells[0];
                        await Shot(form, "advanced-catalog-" + shot);
                    }
                    series.CurrentCell = series.Rows[0].Cells[0];
                    form.Controls.Find("CatalogSearch", true).Single().Text = "Battle Tanks";
                }
                else
                {
                    var feeds = (DataGridView)form.Controls.Find("CatalogSources", true).Single();
                    var updateTabs = (TabControl)form.Controls.Find("CatalogUpdateTabs", true).Single();
                    var coverage = (DataGridView)form.Controls.Find("SupportedMaps", true).Single();
                    updateTabs.SelectedIndex = 1;
                    foreach (
                        var (name, shot) in new[]
                        {
                            ("DBZ Tribute Reforged", "reforged"),
                            ("Tower Survivors", "tower"),
                            ("Direct Strike", "patch"),
                        }
                    )
                    {
                        coverage.CurrentCell = coverage
                            .Rows.Cast<DataGridViewRow>()
                            .Single(r => Equals(r.Cells["Series"].Value, name))
                            .Cells[0];
                        await Shot(form, "advanced-coverage-" + shot);
                        form.Size = form.MinimumSize;
                    }
                    coverage.CurrentCell = coverage
                        .Rows.Cast<DataGridViewRow>()
                        .Single(r => Equals(r.Cells["Series"].Value, "Legion TD"))
                        .Cells[0];
                    await Shot(form, "advanced-sources-legion");
                    updateTabs.SelectedIndex = 0;
                    feeds.CurrentCell = feeds
                        .Rows.Cast<DataGridViewRow>()
                        .Single(r => Equals(r.Cells["Label"].Value, "LobbyWatch"))
                        .Cells[0];
                    if (
                        !((WardEvidence)form.Controls.Find("SubscriptionDetails", true).Single())
                            .PlainText()
                            .Contains("signed list")
                    )
                        throw new InvalidOperationException(
                            "Selecting the signed list must immediately show its feed information."
                        );
                }
                form.Size = form.MinimumSize;
                await Shot(form, "advanced-" + page.ToLowerInvariant() + "-minimum");
                foreach (
                    string action in page == "Catalog"
                        ? new[] { "AddCatalogEntry" }
                        : new[] { "SubscribeCatalog", "SignedFeed" }
                )
                {
                    form.BeginInvoke(() => Click(form, action));
                    await Task.Delay(350);
                    using var editor = Application.OpenForms.OfType<CatalogEditor>().Single();
                    await Shot(editor, "catalog-" + action.ToLowerInvariant());
                    editor.Close();
                }
                form.Size = advancedSize;
            }
        }
        Click(form, "MenuAction.Monitor");

        var savedDisplay = form.DiagnosticSettings;
        savedDisplay.Presentation.MonitorIndex = 2;
        using (var settings = new SettingsForm(savedDisplay, [Screen.AllScreens[0]]))
        {
            settings.StartPosition = FormStartPosition.Manual;
            settings.Location = new(form.Left + 40, form.Top + 40);
            settings.Show(form);
            CheckPublicControls(settings, "AutoAnalyzeSuspiciousSetting");
            var tabs = settings.Controls.Find("SettingsTabs", true).OfType<TabControl>().Single();
            for (int i = 0; i < tabs.TabCount; i++)
            {
                tabs.SelectedIndex = i;
                await Shot(settings, "settings-" + tabs.TabPages[i].Text.ToLowerInvariant().Replace(' ', '-'));
                if (tabs.TabPages[i].Text is "General" or "Displays" or "Maps")
                {
                    var scroll = tabs.TabPages[i].Controls.OfType<ScrollableControl>().Single();
                    scroll.AutoScrollPosition = new(0, scroll.VerticalScroll.Maximum);
                    if (scroll.AutoScrollPosition.Y < 0)
                        await Shot(
                            settings,
                            tabs.TabPages[i].Text switch
                            {
                                "General" => "settings-review-window",
                                "Maps" => "settings-map-updates",
                                _ => "settings-display-previews",
                            }
                        );
                }
                if (tabs.TabPages[i].Text == "Monitoring")
                {
                    var scroll = tabs.TabPages[i].Controls.OfType<ScrollableControl>().Single();
                    scroll.AutoScrollPosition = new(0, scroll.VerticalScroll.Maximum);
                    var last = scroll.Controls[^1];
                    if (!scroll.ClientRectangle.Contains(last.Bounds))
                        throw new InvalidOperationException(
                            $"Monitoring help is clipped at the end of the page. View {scroll.ClientRectangle}, help {last.Bounds}, scroll {scroll.AutoScrollPosition}."
                        );
                    await Shot(settings, "settings-monitoring-intervals");
                }
            }
            tabs.SelectedIndex = 0;
            var general = tabs.SelectedTab!.Controls.OfType<ScrollableControl>().Single();
            general.AutoScrollPosition = Point.Empty;
            var close = (WardComboBox)settings.Controls.Find("CloseBehaviorSetting", true).Single();
            close.SelectedIndex = 1 - close.ChosenIndex;
            var counts = (WardToggle)settings.Controls.Find("MapLocationCountSetting", true).Single();
            counts.Checked = !counts.Checked;
            await Shot(settings, "settings-general-pending");
            tabs.SelectedIndex = 4;
            var label = (TextBox)settings.Controls.Find("CategoryLabel.Unknown", true).Single();
            label.Text = "Unverified map";
            await Shot(settings, "settings-labels-pending");
            using (var prompt = settings.ResetPrompt(tabs.SelectedTab!))
            {
                prompt.Show(settings);
                await Shot(prompt, "settings-reset");
            }
            settings.Controls.Find("FindSetting", true).Single().Text = "HUD";
            Click(settings, "NextSetting");
            await Shot(settings, "settings-search");
            settings.Close();
        }
        advanced.Checked = false;

        var scenes = BadgeScenes();
        await CaptureLobbyOverlays(root, state, saved);
        using (var badge = PreviewBadge())
        {
            badge.SetDisplayVisible(true);
            await Shot(badge, "desktop-badge");
            foreach (var (name, display) in scenes)
            {
                badge.Render(display);
                await Shot(badge, "desktop-badge-" + name);
            }
            badge.SetDisplayVisible(false);
        }
        using (
            var currentPlayers = new PlayersForm(
                () => rosterSnapshot,
                scene.Notes,
                new PlayerRatingHistoryStore(Path.Combine(state, "player-ratings.json")),
                scene.History
            )
        )
        {
            currentPlayers.Show(form);
            await Shot(currentPlayers, "players-current-roster");
            dragDivider?.Invoke(
                (DataGridView)currentPlayers.Controls.Find("CurrentPlayers", true).Single(),
                "PersonalRating",
                24
            );
        }
        using (var hud = new GameHudForm(scene.Notes, Screen.FromControl(form).WorkingArea, scene.History))
        {
            hud.Render(
                scene.Card,
                scene.Players,
                MenuPhase.Lobby,
                legion: true,
                lastRoster: scene.Players,
                winner: 0,
                namedLast: true
            );
            hud.Show();
            if (hud.Controls.Find("CurrentMapCard", true).Single().Visible)
                throw new InvalidOperationException("The default Players HUD contains the inline card");
            await Shot(hud, "game-hud");
            var guide = hud.Controls.Find("HudGuide", true).SingleOrDefault();
            var toggle = hud.Controls.Find("HudGuideToggle", true).OfType<Button>().SingleOrDefault();
            if (
                guide?.Visible != true
                || toggle == null
                || !hud.ClientRectangle.Contains(hud.RectangleToClient(guide.RectangleToScreen(guide.ClientRectangle)))
            )
                throw new InvalidOperationException("The HUD opens with a readable guide to player controls");
            toggle.PerformClick();
            if (guide.Visible)
                throw new InvalidOperationException("HUD guide was not dismissed");
            toggle.PerformClick();
            if (!guide.Visible)
                throw new InvalidOperationException("HUD guide cannot be reopened");
            toggle.PerformClick();
            var tabs = (TabControl)hud.Controls.Find("HudTabs", true).Single();
            await Shot(hud, "game-hud-this-game");
            var roster = (DataGridView)hud.Controls.Find("HudPlayers", true).Single();
            int self = roster
                .Rows.Cast<DataGridViewRow>()
                .Single(r => r.DataBoundItem is PlayersForm.Row { IsOwner: true })
                .Index;
            hud.DiagnosticClickCell("Rating", self);
            await Shot(hud, "game-hud-owner");
            tabs.SelectedIndex = 1;
            await Shot(hud, "game-hud-last-game");
            tabs.SelectedIndex = 2;
            var query = (TextBox)hud.Controls.Find("HudSearch", true).Single();
            query.Text = scene.Players.Single(p => p.IsSelf).Identity!.Display;
            await Task.Delay(350);
            await Shot(hud, "game-hud-all-players");
            hud.Render(
                new("Create Game", "No active selection", "Select a map", "#5D6675", false),
                [],
                MenuPhase.Browser
            );
            ((TextBox)hud.Controls.Find("HudSearch", true).Single()).Text = "Sample";
            await Task.Delay(300);
            var results = (DataGridView)hud.Controls.Find("HudSearchResults", true).Single();
            if (
                !results.Visible
                || results.Rows.Count != scene.Players.Length - 1
                || hud.Controls.Find("HudPlayers", true).Single().Visible
            )
                throw new InvalidOperationException(
                    "Create Game HUD did not show the searchable history without a roster"
                );
            await Shot(hud, "game-hud-player-search");
        }
        using (
            var hud = new GameHudForm(scene.Notes, Screen.FromControl(form).WorkingArea, scene.History, showsCard: true)
        )
        {
            hud.Render(scene.Card, scene.Players, MenuPhase.Lobby, legion: true);
            hud.Show();
            if (!hud.Controls.Find("CurrentMapCard", true).Single().Visible)
                throw new InvalidOperationException("The inline HUD card is missing");
            await Shot(hud, "game-hud-with-card");
        }

        var ended = new PostGameSession(
            "fixture-review",
            "Sample.w3x",
            DateTimeOffset.Now.AddMinutes(-30),
            DateTimeOffset.Now,
            scene.Players
        )
        {
            LobbyName = "Sample Lobby",
            MapName = "Sample Crossing",
            Host = "SampleBirch#3100",
        };
        var unresolved = MatchReviewView.Waiting(ended);
        var replay = new RecordedMatch(
            ended.Id,
            new string('a', 64),
            "Sample.w3g",
            ended.EndedUtc,
            ended.EndedUtc,
            ended.MapName,
            LobbyWatch.Replays.LegionReplayMaps.Supported[0].Sha1,
            "Sample Crossing",
            "",
            1800000,
            true,
            "Sample teams",
            scene
                .Players.Select(p => new MatchPlayer(
                    p.Name,
                    p.Slot + 1,
                    p.Team,
                    p.Slot,
                    1810 + p.Slot * 13,
                    null,
                    null,
                    null,
                    false
                ))
                .ToArray(),
            0,
            "Sample scoreboard"
        )
        {
            LobbyName = ended.LobbyName,
            Host = ended.Host,
            ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
        };
        var counted = new ResolvedMatch(replay, MatchResultKind.TeamWin, 0, "Replay", replay.OutcomeEvidence)
        {
            Map = new(MapStanding.Official, "Sample release"),
        };
        var held = counted with
        {
            Match = replay with { MapSha1 = new string('b', 40) },
            Map = new(MapStanding.Unreviewed, "Sample file awaiting review"),
        };
        var ledger = new MatchLedger([replay], [], []);
        foreach (
            var (name, reviewView) in new[]
            {
                ("counted", MatchReviewView.From(counted, ledger, ended)),
                ("held", MatchReviewView.From(held, ledger, ended)),
                ("unresolved", unresolved),
            }
        )
        {
            var owner = scene.Players.Single(p => p.IsSelf).Identity;
            var view = reviewView with
            {
                Players = reviewView
                    .Players.Select(p => p with { Record = ledger.PlayerRecord(p.Identity!, owner) })
                    .ToArray(),
            };
            using var review = new PostGameReviewForm(scene.Notes, () => view, _ => { });
            review.Show();
            var header = Descendants(review).OfType<MatchReviewHeader>().Single();
            var lines = Descendants(header).OfType<Label>().Where(l => l.Visible).ToArray();
            if (
                !lines.Any(l => l.Text == view.Result)
                || !lines.OfType<WardPill>().Any(p => p.Text == view.Source)
                || !lines
                    .OfType<WardPill>()
                    .Any(p =>
                        p.Text
                        == (
                            view.Counted ? "Counted"
                            : view.NeedsMapReview ? "Held for map review"
                            : "Not counted"
                        )
                    )
                || lines.OfType<WardPill>().Any(p => p.Text is "Held for map review" or "Map needs review")
                    != view.NeedsMapReview
                || view.NeedsMapReview && lines.Any(p => p.Text == "Not counted")
                || lines.Any(l => l.Text.Contains(" · ") || l.Text == view.Evidence)
            )
                throw new InvalidOperationException("Unexpected match header for " + name);
            CheckChipPaint(header);
            review.DiagnosticSelectPlayer(view.Players.First(p => !p.IsOwner));
            await Shot(review, "match-review-" + name);
            if (name == "counted")
            {
                review.DiagnosticSelectPlayer(view.Players.Single(p => p.IsOwner));
                if (
                    !Descendants(review).OfType<Label>().Any(l => l.Visible && l.Text == "This is you.")
                    || review.Controls.Find("SaveReviewPlayer", true).Single().Visible
                )
                    throw new InvalidOperationException(
                        "The selected owner must see their facts and the owner message."
                    );
                await Shot(review, "match-review-owner");
                review.SetAdvanced(true);
                await Shot(review, "match-review-advanced");
                review.Size = review.MinimumSize;
                await Shot(review, "match-review-advanced-minimum");
                foreach (var table in Descendants(review).OfType<WardGrid>())
                    if (
                        table
                            .Columns.Cast<DataGridViewColumn>()
                            .Where(c => c.Visible)
                            .Any(c => table.GetColumnDisplayRectangle(c.Index, cutOverflow: true).Width < c.Width)
                    )
                        throw new InvalidOperationException(
                            "The advanced review fixture must show all record columns at minimum width."
                        );
            }
        }

        // One lobby the way the game sends it: first without its players, then
        // settled under the name the map was saved as. Last, because it
        // replaces the card the earlier images show.
        MenuActivityView Arriving(bool pending) =>
            new(
                new(
                    MenuPhase.Lobby,
                    MapName: ColouredMapName,
                    MapFile: pending
                        ? "Maps/Download/Legion_TD_11.5-beta2_Team_OZE.w3x"
                        : "Maps/Download/Legion_TD_11.5-beta2_Team_OZE~1.w3x"
                )
                {
                    LobbyName = "A lobby that just opened",
                    Host = pending ? "" : "SampleBirch#3100",
                    LobbyStay = 7,
                    LobbyPending = pending,
                    LobbySha1 = !pending && flagged != null ? IdentityFixture.OtherSha1 : "",
                },
                new(null, null, "capture", false),
                true,
                1,
                1
            );
        form.DiagnosticMonitoringView(QuietMapReportFixture());
        await Shot(form, "monitor-last-reported-map");
        form.DiagnosticMonitoringView(Arriving(false) with { Menu = new(MenuPhase.Playing, MapName: ColouredMapName) });
        await Shot(form, "monitor-playing-status");
        var recovered = Arriving(false);
        string setupKey = new('c', 64);
        var recording = recovered with
        {
            Menu = recovered.Menu with
            {
                Phase = MenuPhase.Playing,
                LobbyStay = 8,
                LobbyName = "River Crossing · evening game",
                LobbySha1 = "",
                AttachedDuringPlay = true,
                RecordingKey = setupKey,
                RecordingSha1 = IdentityFixture.OtherSha1,
            },
            Recovery = new(42, 1, "", setupKey, IdentityFixture.OtherSha1, "") { MissedStart = true },
        };
        form.DiagnosticMonitoringView(recording);
        if (!form.DiagnosticCurrentEvidence.Contains("replay", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The recovered game must identify the recording as its hash source.");
        await Shot(form, "monitor-started-mid-game");
        form.DiagnosticMonitoringView(Arriving(true));
        await Shot(form, "monitor-lobby-settling");
        form.DiagnosticMonitoringView(Arriving(false));
        if (
            flagged != null
            && form.Controls.Find("Saved as", true).OfType<StatusFact>().Single().AccessibleDescription
                != Path.GetFileName(flagged.SavedPath)
        )
            throw new InvalidOperationException("Settled capture is missing the saved filename");
        await Shot(form, "monitor-lobby-settled");

        // A listing with the file name of the publisher's release and another
        // hash: highlighted, joined, and at minimum size.
        if (flagged is { } fixture)
        {
            form.DiagnosticUseFixturePublisher();
            form.DiagnosticMonitoringView(fixture.Highlighted(IdentityFixture.OtherSha1));
            await Shot(form, "monitor-official-name");
            form.DiagnosticSaveScan(
                new string('7', 64),
                new string('7', 40),
                "known_pack_match",
                "all_enumerated_live_members",
                "Sample finding"
            );
            form.DiagnosticSaveScan(
                new string('8', 64),
                new string('8', 40),
                "review_markers",
                "all_enumerated_live_members",
                "Sample review"
            );
            advanced.Checked = true;
            var now = DateTimeOffset.UtcNow;
            foreach (
                var (name, file, hash, visitState) in new[]
                {
                    ("Official release", IdentityFixture.File, IdentityFixture.OfficialSha1, "Played"),
                    ("Modified release", IdentityFixture.File, IdentityFixture.OtherSha1, "Joined"),
                    ("Catalog warning", "Sample Tower.w3x", new string('7', 40), "Joined"),
                    ("Review required", "Sample Harbor.w3x", new string('8', 40), "Joined"),
                    ("Unverified map", "Sample Grove.w3x", "", "Selected"),
                }
            )
                form.DiagnosticLobbyArrives(
                    new LobbyVisit(
                        "icon-" + name,
                        "Sample Lobby · " + name,
                        "SampleHost#3142",
                        name,
                        file,
                        hash,
                        visitState,
                        now
                    )
                );
            var historyGrid = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
            var icons = historyGrid
                .Rows.Cast<DataGridViewRow>()
                .Select(r => (LobbyVisit)r.DataBoundItem!)
                .Where(v => v.Id.StartsWith("icon-"))
                .Select(form.StateFor)
                .Select(s => (s.Icon, s.Ink))
                .ToHashSet();
            var expectedIcons = new HashSet<(WardIcon, Color)>
            {
                (WardIcon.Shield, AppTheme.Good),
                (WardIcon.Question, AppTheme.Muted),
                (WardIcon.Warning, AppTheme.FakeMap),
            };
            if (!icons.SetEquals(expectedIcons))
                throw new InvalidOperationException("History capture is missing a map state");
            historyGrid.FirstDisplayedScrollingRowIndex = 0;
            await Shot(form, "history-map-states");
            form.DiagnosticMonitoringView(fixture.Joined(IdentityFixture.OtherSha1));
            await Shot(form, "monitor-official-name-joined");
            form.Size = form.MinimumSize;
            await Shot(form, "monitor-official-name-minimum");
            form.Size = defaultSize;
            // The side panel's other faces: the player lookup, what Advanced mode adds, and the details window.
            var side = (TabControl)form.Controls.Find("MonitorSideTabs", true).Single();
            side.SelectedIndex = 1;
            await Shot(form, "monitor-side-players");
            side.SelectedIndex = 0;
            advanced.Checked = true;
            await Shot(form, "monitor-official-name-advanced");
            CheckPublicControls(form, "CompareOriginal", "CompareMap", "ExportEvidence");
            side.SelectedIndex = 2;
            await Shot(form, "monitor-side-raw-text");
            side.SelectedIndex = 0;
            // A game that was played, whose map file is not on this computer.
            var lobbies = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
            if (
                lobbies
                    .Rows.Cast<DataGridViewRow>()
                    .FirstOrDefault(r => r.DataBoundItem is LobbyVisit { Stage: "Played" }) is
                { } playedRow
            )
            {
                lobbies.CurrentCell = playedRow.Cells[0];
                await Shot(form, "monitor-details-played");
                side.SelectedIndex = 1;
                var recorded = lobbies
                    .Rows.Cast<DataGridViewRow>()
                    .FirstOrDefault(r => r.DataBoundItem is LobbyVisit { ReplayId.Length: > 0 });
                if (recorded != null)
                {
                    lobbies.CurrentCell = recorded.Cells[0];
                    var quick = (WardGrid)form.Controls.Find("QuickPlayers", true).Single();
                    if (quick.RowCount > 1)
                        quick.CurrentCell = quick.Rows[1].Cells[0];
                    form.DiagnosticRosterScores();
                    await Shot(form, "monitor-players-recorded-game");
                    advanced.Checked = true;
                    form.Size = form.MinimumSize;
                    await Shot(form, "monitor-players-recorded-minimum");
                    if (!side.ClientRectangle.Contains(side.GetTabRect(2)))
                        throw new InvalidOperationException("The Raw text tab must fit at minimum size.");
                    if (
                        quick
                            .Rows.Cast<DataGridViewRow>()
                            .Any(row => row.Height + quick.ColumnHeadersHeight > quick.ClientSize.Height)
                    )
                        throw new InvalidOperationException(
                            "The minimum-size roster must have room to read each player row."
                        );
                    form.Size = defaultSize;
                    if (quick.RowCount > 1)
                    {
                        quick.DiagnosticClickCell(0, 1, twice: true);
                        await Shot(form, "monitor-recorded-player-edit");
                    }
                }
                form.DiagnosticLobbyArrives(
                    new LobbyVisit(
                        "fixture-no-roster",
                        "Selected lobby",
                        "",
                        ColouredMapName,
                        "",
                        "",
                        "Selected",
                        DateTimeOffset.UtcNow
                    )
                );
                var empty = lobbies
                    .Rows.Cast<DataGridViewRow>()
                    .FirstOrDefault(r => r.DataBoundItem is LobbyVisit { Id: "fixture-no-roster" });
                if (empty != null)
                {
                    lobbies.CurrentCell = empty.Cells[0];
                    await Shot(form, "monitor-players-highlight-only");
                }
                side.SelectedIndex = 0;
                lobbies.CurrentCell = lobbies.Rows[0].Cells[0];
            }
            // The same badge three ways: verified (the file is here), advertised (only the hash is known), and the red mismatch.
            form.DiagnosticMonitoringView(fixture.Highlighted(IdentityFixture.OfficialSha1));
            await Shot(form, "monitor-official-verified");
            form.DiagnosticMonitoringView(
                fixture.Highlighted(
                    LobbyWatch.Replays.LegionReplayMaps.Supported.Single(p => p.Version == "11.5-beta2").Sha1
                )
            );
            await Shot(form, "monitor-official-advertised");
            form.RenderHighlightedStatus(
                new(
                    IdentityFixture.Lobby,
                    "Official release (Advertised)",
                    "Lobby",
                    CompactMapStatus.Faded("#237A48"),
                    true
                )
                {
                    Category = MapDisplayCategory.Trusted,
                    Flags = MapFlags.NotTheAdvertisedFile,
                    MapName = IdentityFixture.MapName,
                    HostName = IdentityFixture.Host,
                }
            );
            await Shot(form, "monitor-wrong-file-in-use");
            form.DiagnosticMonitoringView(fixture.Joined(IdentityFixture.OtherSha1));
            // The details window is modal: open it from a posted message and capture it while it is up.
            form.BeginInvoke(() => Click(form, "InspectFile"));
            await Task.Delay(500);
            if (
                Application
                    .OpenForms.Cast<Form>()
                    .FirstOrDefault(window =>
                        window != form
                        && window.Text.StartsWith("LobbyWatch · ", StringComparison.Ordinal)
                        && window.Modal
                    ) is
                { } detail
            )
            {
                await Shot(detail, "details-window");
                // The page is longer than the window: also show the file cards and the publisher section.
                if (detail.Controls.OfType<WardScrollPanel>().FirstOrDefault() is { } scroll)
                {
                    detail.Size = new(760, 900);
                    foreach (
                        var (name, share) in new[] { ("details-window-files", 0.45), ("details-window-publisher", 1.0) }
                    )
                    {
                        int room = Math.Max(0, scroll.DisplayRectangle.Height - scroll.ClientSize.Height);
                        scroll.AutoScrollPosition = new(0, (int)(room * share));
                        await Task.Delay(150);
                        await Shot(detail, name);
                    }
                }
                detail.Close();
            }
            // The card's Evidence window for the lobby the owner is in.
            form.BeginInvoke(() => Click(form, "CurrentMapEvidence"));
            await Task.Delay(500);
            if (
                Application
                    .OpenForms.Cast<Form>()
                    .FirstOrDefault(window =>
                        window != form
                        && window.Text.StartsWith("LobbyWatch · ", StringComparison.Ordinal)
                        && window.Modal
                    ) is
                { } evidence
            )
            {
                evidence.Size = new(760, 900);
                await Shot(evidence, "evidence-window");
                evidence.Close();
            }
        }
        string createState = Path.Combine(state, "sample-create-game");
        var selection = WriteCreateGameFixture(createState);
        using var create = new MainForm(true, createState, false);
        create.DiagnosticAdvanced(true);
        create.Size = defaultSize;
        create.Show();
        SettleCreateGameFixture(create, selection);
        await Shot(create, "create-game-selected");

        string suspiciousState = Path.Combine(state, "sample-suspicious-file");
        var suspicious = WriteCreateGameFixture(suspiciousState, suspicious: true);
        using var fileCard = new MainForm(true, suspiciousState, false);
        fileCard.DiagnosticAdvanced(true);
        fileCard.Size = defaultSize;
        fileCard.Show();
        SettleCreateGameFixture(fileCard, suspicious, suspicious: true);
        await Shot(fileCard, "create-game-unknown-suspicious");
        await CaptureVerdictDetails(Path.Combine(state, "verdict-scenes"), defaultSize, (window, name) =>
            Shot(window, name)
        );
        string titleState = Path.Combine(state, "title-matches");
        WriteTitleMatchFixture(titleState);
        using (var titles = new MainForm(true, titleState, false))
        {
            titles.DiagnosticAdvanced(true);
            titles.Size = defaultSize;
            titles.Show();
            var grid = (DataGridView)titles.Controls.Find("RecentLobbies", true).Single();
            grid.CurrentCell = grid.Rows[0].Cells[0];
            titles.BeginInvoke(() => Click(titles, "InspectFile"));
            await Task.Delay(500);
            using var detail = Application.OpenForms.Cast<Form>().Single(w => w.Modal && w.Owner == titles);
            detail.Size = new(760, 900);
            ScrollToNamesakeHeading(detail);
            await Shot(detail, "details-title-and-filename");
            detail.Close();
        }
        await CaptureLobbyMapFile(Path.Combine(state, "observed-map-file"), defaultSize, (window, name) =>
            Shot(window, name)
        );
        await CaptureDownloadedOfficialGame(Path.Combine(state, "downloaded-official"), defaultSize, (window, name) =>
            Shot(window, name)
        );
        await CaptureMergedReplay(Path.Combine(state, "merged-replay"), defaultSize, (window, name) =>
            Shot(window, name)
        );
        var boardStore = ScoreboardHistoryFixture(Path.Combine(state, "scoreboard-match.json"));
        using (var boardHistory = new MatchHistoryForm(boardStore, new(boardStore)))
        {
            boardHistory.Show(form);
            SelectScoreboardParticipant(boardHistory);
            await Shot(boardHistory, "matches-scoreboard-participant");
            var detail = Descendants(boardHistory).OfType<TextBox>().Single(t => t.Multiline);
            var page = (TabPage)detail.Parent!;
            ((TabControl)page.Parent!).SelectedTab = page;
            detail.Select(detail.Text.IndexOf("Captured Legion scoreboard", StringComparison.Ordinal), 0);
            detail.ScrollToCaret();
            await Shot(boardHistory, "matches-scoreboard-evidence");
        }
        var drawStore = ScoreboardHistoryFixture(Path.Combine(state, "drawn-scoreboard-match.json"), earlyDraw: true);
        foreach (
            var (store, shot) in new[]
            {
                (boardStore, "match-review-scoreboard"),
                (drawStore, "match-review-draw-departure"),
            }
        )
        {
            var boardLedger = store.Snapshot;
            var boardReview = MatchReviewView.From(
                boardLedger.Matches.Single(),
                boardLedger,
                store.ObservedGames.Single(),
                store.Preferences.OwnBattleTag
            );
            var boardOwner = boardReview.Players.Single(p => p.IsOwner).Identity;
            boardReview = boardReview with
            {
                Players = boardReview
                    .Players.Select(p => p with { Record = boardLedger.PlayerRecord(p.Identity!, boardOwner) })
                    .ToArray(),
            };
            using var review = new PostGameReviewForm(
                new PlayerNotesStore(Path.Combine(state, "scoreboard-notes.json")),
                () => boardReview,
                _ => { },
                advanced: true
            );
            review.Show(form);
            review.DiagnosticSelectPlayer(boardReview.Players.Single(p => p.Name == "Alder#2345"));
            if (store == drawStore)
            {
                var facts = Descendants(review).OfType<StatusFact>().Where(f => f.Visible).ToArray();
                if (
                    !facts.Any(f => f.Text == "Games left: 1")
                    || !facts.Any(f => f.Text == "Personal result: Loss")
                    || !Descendants(review)
                        .OfType<WardPill>()
                        .Any(p => p.Visible && p.Text == "Personal results counted")
                )
                    throw new InvalidOperationException(
                        "The drawn match must show its recorded leaver's loss and games-left total."
                    );
            }
            await Shot(review, shot);
        }

        string leaveState = Path.Combine(state, "quick-leave");
        var leaveFixture = WriteIdentityFixture(leaveState);
        using (var returned = new MainForm(true, leaveState, false))
        {
            returned.DiagnosticAdvanced(true);
            returned.Size = defaultSize;
            returned.Show();
            returned.DiagnosticMonitoringView(HighlightAfterQuickLeave(returned, leaveFixture));
            await Shot(returned, "monitor-selection-after-quick-leave");
        }

        string playedState = Path.Combine(state, "played-official");
        string aliasesState = Path.Combine(state, "official-aliases");
        var aliases = WriteOfficialAliasesFixture(aliasesState);
        using (var game = new MainForm(true, aliasesState, false))
        {
            game.DiagnosticAdvanced(true);
            game.Size = defaultSize;
            game.Show();
            var grid = (DataGridView)game.Controls.Find("RecentLobbies", true).Single();
            grid.CurrentCell = grid.Rows[0].Cells[0];
            game.BeginInvoke(() => Click(game, "InspectFile"));
            await Task.Delay(500);
            using var detail = Application.OpenForms.Cast<Form>().Single(w => w.Modal && w.Owner == game);
            detail.Size = new(760, 900);
            var scroll = detail.Controls.OfType<WardScrollPanel>().Single();
            var reveal = scroll
                .Controls.Find("RevealEvidenceFile", true)
                .Single(b => Equals(b.Tag, aliases.OfficialPath));
            scroll.AutoScrollPosition = new(
                0,
                Math.Max(
                    0,
                    scroll.PointToClient(reveal.PointToScreen(Point.Empty)).Y - WardChip.Px(320, scroll.DeviceDpi)
                )
            );
            await Shot(detail, "details-verified-game-aliases");
            detail.Close();
        }
        var playedFixture = WritePlayedOfficialFixture(playedState);
        using (var played = new MainForm(true, playedState, false))
        {
            played.DiagnosticAdvanced(true);
            played.Size = defaultSize;
            played.Show();
            var grid = (DataGridView)played.Controls.Find("RecentLobbies", true).Single();
            grid.CurrentCell = grid
                .Rows.Cast<DataGridViewRow>()
                .Single(r => r.DataBoundItem is LobbyVisit { Id: "fixture-played-official" })
                .Cells[0];
            await Shot(played, "details-official-game-numbered-copies");
            played.BeginInvoke(() => Click(played, "InspectFile"));
            await Task.Delay(500);
            var playedDetails = Application.OpenForms.Cast<Form>().Single(w => w.Modal && w.Owner == played);
            try
            {
                playedDetails.Size = new(760, 900);
                var evidence = playedDetails
                    .Controls.OfType<WardScrollPanel>()
                    .Single()
                    .Controls.OfType<WardEvidence>()
                    .Single();
                if (
                    evidence
                        .Document.OfType<EvidenceFile>()
                        .Count(f =>
                            f.StandingArgb == AppTheme.Danger.ToArgb()
                            && f.Relation == "Doesn’t match this game’s map (different SHA-1)"
                            && f.Standing.StartsWith("Known cheat", StringComparison.Ordinal)
                        ) != 2
                )
                    throw new InvalidOperationException("Played map capture needs two red known-cheat alternatives");
                ScrollToNamesakeHeading(playedDetails);
                await Shot(playedDetails, "details-played-known-cheat-alternatives");
            }
            finally
            {
                playedDetails.Close();
            }
            // The numbered copy is the lobby map. The publisher file and known cheats are separate local files.
            var officialPage = (WardEvidence)played.Controls.Find("SelectionEvidence", true).Single();
            var variant = officialPage
                .Document.OfType<EvidenceFile>()
                .Single(f => f.Path.EndsWith("~4.w3x", StringComparison.Ordinal));
            played.DiagnosticMonitoringView(playedFixture.Highlighted(variant.Sha1));
            grid.CurrentCell = grid
                .Rows.Cast<DataGridViewRow>()
                .Single(r => r.DataBoundItem is LobbyVisit v && v.Sha1 == variant.Sha1)
                .Cells[0];
            played.BeginInvoke(() => Click(played, "InspectFile"));
            await Task.Delay(500);
            var selectedDetails = Application.OpenForms.Cast<Form>().Single(w => w.Modal && w.Owner == played);
            try
            {
                var scroll = selectedDetails.Controls.OfType<WardScrollPanel>().Single();
                selectedDetails.Size = new(644, 806);
                if (scroll.AutoScrollPosition.Y != 0)
                    throw new InvalidOperationException(
                        "Opening Details must show the selected map verdict before any file paths."
                    );
                await Shot(selectedDetails, "details-suspicious-copy-verdict");
                var fileButton = scroll
                    .Controls.Find("RevealEvidenceFile", true)
                    .Last(c => Equals(c.Tag, variant.Path));
                int pathTop =
                    scroll.PointToClient(fileButton.PointToScreen(Point.Empty)).Y - scroll.AutoScrollPosition.Y;
                scroll.AutoScrollPosition = new(0, Math.Max(0, pathTop - WardChip.Px(165, scroll.DeviceDpi)));
                await Shot(selectedDetails, "details-suspicious-copy-files");
            }
            finally
            {
                selectedDetails.Close();
            }
            var arriving = playedFixture.Joined("");
            played.DiagnosticMonitoringView(arriving with { Menu = arriving.Menu with { JoinedListing = null } });
            await Shot(played, "monitor-join-hash-unavailable");
        }

        string groupsState = Path.Combine(state, "file-groups");
        var groups = WriteFileGroupsFixture(groupsState);
        using var grouped = new MainForm(true, groupsState, false);
        grouped.DiagnosticAdvanced(true);
        grouped.Size = defaultSize;
        grouped.Show();
        grouped.DiagnosticMonitoringView(groups.Joined(IdentityFixture.OtherSha1));
        await Shot(grouped, "history-known-cheat");
        var namesakePage = (WardEvidence)grouped.Controls.Find("SelectionEvidence", true).Single();
        var section = (WardButton)namesakePage.Controls.Find("ToggleSameNameFiles", false).Single();
        var pane = (ScrollableControl)namesakePage.Parent!;
        section.PerformClick();
        pane.AutoScrollPosition = new Point(0, Math.Max(0, section.Top - 4));
        await Shot(grouped, "monitor-same-name-table");
        grouped.Size = grouped.MinimumSize;
        pane.AutoScrollPosition = new Point(0, Math.Max(0, section.Top - 4));
        await Shot(grouped, "monitor-same-name-minimum");
        grouped.Size = defaultSize;
        section.PerformClick();
        pane.AutoScrollPosition = Point.Empty;
        var history = (DataGridView)grouped.Controls.Find("RecentLobbies", true).Single();
        if (
            history.CurrentRow?.DataBoundItem is not LobbyVisit visit
            || grouped.StateFor(visit).Category != MapDisplayCategory.KnownCheat
        )
            throw new InvalidOperationException("History capture did not select the known-cheat lobby");
        var cell = history.GetCellDisplayRectangle(0, history.CurrentRow.Index, false);
        var chip = grouped.DiagnosticLobbyCard(visit).Measure(cell, history.DeviceDpi).Warning;
        if (chip.Width <= 0 || !history.ClientRectangle.Contains(chip))
            throw new InvalidOperationException("Known-cheat history badge is outside its visible cell");
        Point hit = new(chip.Left + chip.Width / 2, chip.Top + chip.Height / 2);
        nint position = (nint)((hit.X & 0xffff) | ((hit.Y & 0xffff) << 16));
        var down = Message.Create(history.Handle, 0x0204, (nint)2, position);
        var up = Message.Create(history.Handle, 0x0205, 0, position);
        var help = ControlHelp.Enable(grouped);
        if (
            !Application.FilterMessage(ref down)
            || !Application.FilterMessage(ref up)
            || help.DiagnosticPopup is not { Visible: true } historyHelp
            || historyHelp.AccessibleDescription?.Contains("Known cheat (Verified)", StringComparison.Ordinal) != true
        )
            throw new InvalidOperationException("History badge help did not show the verified verdict");
        try
        {
            await Shot(grouped, "history-known-cheat-help", historyHelp);
        }
        finally
        {
            historyHelp.Close();
        }
        grouped.BeginInvoke(() => Click(grouped, "InspectFile"));
        await Task.Delay(500);
        var detailWindow = Application.OpenForms.Cast<Form>().Single(w => w.Modal && w.Owner == grouped);
        try
        {
            detailWindow.Size = new(760, 900);
            var scroll = detailWindow.Controls.OfType<WardScrollPanel>().Single();
            foreach (
                var (name, share) in new[]
                {
                    ("details-cheat-lobby-files", 0.24),
                    ("details-cheat-lobby-alternatives", 0.61),
                }
            )
            {
                scroll.AutoScrollPosition = new(
                    0,
                    (int)((scroll.DisplayRectangle.Height - scroll.ClientSize.Height) * share)
                );
                await Shot(detailWindow, name);
            }
            var toggle = ScrollToNamesakeHeading(detailWindow);
            await Shot(detailWindow, "details-same-name-expanded");
            var firstFile = detailWindow
                .Controls.Find("ToggleNamesakeDetails", true)
                .OfType<WardButton>()
                .OrderBy(b => b.TabIndex)
                .First();
            firstFile.PerformClick();
            ScrollToNamesakeHeading(detailWindow);
            await Shot(detailWindow, "details-same-name-file");
            toggle.PerformClick();
            ScrollToNamesakeHeading(detailWindow);
            await Shot(detailWindow, "details-same-name-collapsed");
        }
        finally
        {
            detailWindow.Close();
        }
    }

    static Button ScrollToNamesakeHeading(Form details)
    {
        details.PerformLayout();
        var scroll = details.Controls.OfType<WardScrollPanel>().Single();
        var toggle = details.Controls.Find("ToggleSameNameFiles", true).OfType<Button>().Single();
        int y = scroll.PointToClient(toggle.PointToScreen(Point.Empty)).Y - scroll.AutoScrollPosition.Y;
        scroll.AutoScrollPosition = new(0, Math.Max(0, y - 16));
        return toggle;
    }

    static async Task CaptureLobbyMapFile(string state, Size size, Func<Form, string, Task> shot)
    {
        var (fixture, observed, _) = WriteObservedLobbyFileFixture(state);
        using var form = new MainForm(true, state, false);
        form.DiagnosticAdvanced(true);
        form.Size = size;
        form.Show();
        void ScrollToFile(WardScrollPanel scroll, string path, int contextHeight)
        {
            var reveal = scroll.Controls.Find("RevealEvidenceFile", true).First(c => Equals(c.Tag, path));
            int pathTop = scroll.PointToClient(reveal.PointToScreen(Point.Empty)).Y - scroll.AutoScrollPosition.Y;
            scroll.AutoScrollPosition = new(0, Math.Max(0, pathTop - WardChip.Px(contextHeight, scroll.DeviceDpi)));
        }
        async Task CaptureModal(string name, string relation, string? expectedPath = null, bool playing = false)
        {
            var open = form.Controls.Find("CurrentMapEvidence", true).OfType<Button>().Single();
            form.BeginInvoke(open.PerformClick);
            await Task.Delay(500);
            var dialog = Application.OpenForms.Cast<Form>().Single(w => w.Modal && w.Owner == form);
            try
            {
                dialog.Size = new(740, 790);
                var scroll = dialog.Controls.OfType<WardScrollPanel>().Single();
                var evidence = scroll.Controls.OfType<WardEvidence>().Single();
                string title = playing ? "This game's map file" : "This lobby's map file";
                var first = evidence.Document.OfType<EvidenceFile>().FirstOrDefault();
                if (
                    !evidence.Document.OfType<EvidenceHeading>().Any(h => h.Text == title)
                    || first == null
                    || first.Relation != relation
                    || first.Sha256 != observed.Sha256
                    || expectedPath != null && first.Path != expectedPath
                    || relation == "Matches the advertised hash"
                        && !evidence
                            .Document.OfType<EvidenceField>()
                            .Any(f => f is { Label: "Local match", Value: "2 copies of the same file", Note: "" })
                    || playing && dialog.Text != "LobbyWatch · Current game evidence"
                )
                    throw new InvalidOperationException(
                        $"Capture {name} did not show {title} with {relation}; first file: {first?.Relation ?? "none"}."
                    );
                ScrollToFile(scroll, first.Path, relation == "Matches the advertised hash" ? 230 : 176);
                await shot(dialog, name);
            }
            finally
            {
                dialog.Close();
            }
        }
        form.DiagnosticMonitoringView(fixture.Highlighted(observed.Sha1));
        await CaptureModal("details-lobby-map-match-only", "Matches the advertised hash");
        var joined = fixture.Joined(observed.Sha1);
        SettleObservedLobbyFileFixture(form, joined, observed);
        await CaptureModal("details-lobby-map-observed", "Observed in use by Warcraft III", observed.Path);

        form.Size = form.MinimumSize;
        ((WardSplit)form.Controls.Find("MonitorSplit", true).Single()).Share = 0.75;
        form.DiagnosticMonitoringView(joined);
        form.PerformLayout();
        var narrow = (WardScrollPanel)form.Controls.Find("DetailsScroll", true).Single();
        ScrollToFile(narrow, observed.Path, 82);
        await shot(form, "details-lobby-map-observed-narrow");
        var fileToggle = narrow
            .Controls.Find("ToggleFileEvidence", true)
            .OfType<Button>()
            .First(b => Equals(b.Tag, observed.Path));
        fileToggle.PerformClick();
        ScrollToFile(narrow, observed.Path, 12);
        await shot(form, "details-lobby-map-hashes-narrow");
        form.DiagnosticMonitoringView(fixture.Joined(observed.Sha1, MenuPhase.Playing));
        await CaptureModal(
            "details-game-map-observed",
            "Observed in use by Warcraft III",
            observed.Path,
            playing: true
        );
    }

    static async Task CaptureDownloadedOfficialGame(string state, Size size, Func<Form, string, Task> shot)
    {
        const string verdict = "Official release (Verified)";
        var (fixture, file) = WriteDownloadedOfficialFixture(state);
        using var form = new MainForm(true, state, false);
        form.DiagnosticAdvanced(true);
        form.Size = size;
        form.Show();
        var highlighted = fixture.Highlighted(file.Sha1);
        if (form.DiagnosticMonitoringView(highlighted).Badge != verdict)
            throw new InvalidOperationException(
                "The downloaded-file capture needs a verified listing before the join."
            );
        var joined = fixture.Joined("");
        joined = joined with
        {
            Menu = joined.Menu with
            {
                Host = "",
                JoinedListing = null,
                BeforeJoin = new(
                    IdentityFixture.Lobby,
                    IdentityFixture.Listed,
                    file.Sha1,
                    highlighted.Highlight.Selection!.ObservedUtc
                ),
            },
        };
        if (form.DiagnosticMonitoringView(joined).Badge != "Lobby map unconfirmed")
            throw new InvalidOperationException("The unbound join must wait until the settled local file is checked.");
        SettleObservedLobbyFileFixture(form, joined, file);
        form.DiagnosticMonitoringView(joined with { Menu = joined.Menu with { Phase = MenuPhase.Playing } });

        var grid = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
        var played = grid.Rows.Cast<DataGridViewRow>().Single(r => r.DataBoundItem is LobbyVisit { Stage: "Played" });
        grid.CurrentCell = played.Cells[0];
        var card = form.Controls.Find("CurrentMapCard", true).OfType<CurrentMapCard>().Single();
        if (
            played.DataBoundItem is not LobbyVisit visit
            || visit.Sha1.Length != 0
            || visit.CheckedFileInUse != file
            || form.StateFor(visit).Verdict != verdict
            || card.Display is not { Body: verdict, Activity: "Checks paused", Flags: MapFlags.None } display
            || display.SavedAs != Path.GetFileName(file.Path)
        )
            throw new InvalidOperationException(
                "The capture needs the green in-game verdict and the numbered file without a recorded game hash."
            );
        await shot(form, "monitor-played-downloaded-official");

        var open = form.Controls.Find("InspectFile", true).OfType<Button>().Single();
        form.BeginInvoke(open.PerformClick);
        await Task.Delay(500);
        var dialog = Application.OpenForms.Cast<Form>().Single(w => w.Modal && w.Owner == form);
        try
        {
            dialog.Size = new(780, 880);
            var scroll = dialog.Controls.OfType<WardScrollPanel>().Single();
            var evidence = scroll.Controls.OfType<WardEvidence>().Single();
            if (
                scroll.AutoScrollPosition.Y != 0
                || evidence.Document.OfType<EvidenceBadge>().FirstOrDefault()?.Text != verdict
                || !evidence
                    .Document.OfType<EvidenceCheck>()
                    .Any(c => c.Label == "Catalog" && c.Value.Contains("Team OZE") && c.State == WardIcon.Check)
                || !evidence
                    .Document.OfType<EvidenceCheck>()
                    .Any(c => c.Label == "File used by Warcraft" && c.State == WardIcon.Check)
                || !evidence
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "Lobby SHA-1" && f.Value == "Unconfirmed")
                || !evidence
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "Selected listing SHA-1" && f.Value == file.Sha1)
                || !evidence
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "File comparison" && f.Value == "Matches the selected listing’s SHA-1")
                || evidence.Document.OfType<EvidenceFile>().FirstOrDefault()
                    is not { Relation: "Observed in use by Warcraft III" } observed
                || observed.Path != file.Path
                || observed.Sha1 != file.Sha1
                || observed.Sha256 != file.Sha256
            )
                throw new InvalidOperationException(
                    "Played Details must show the checked publisher file separately from the missing game hash."
                );
            await shot(dialog, "details-played-downloaded-official");
        }
        finally
        {
            dialog.Close();
        }
    }

    static async Task CaptureVerdictDetails(string state, Size size, Func<Form, string, Task> shot)
    {
        // A separate catalog keeps the scans and personal trust choices out of the other capture scenes.
        var fixture = WriteIdentityFixture(state);
        var scenes = new (string Name, string? Scan, string? Catalog, string Expected)[]
        {
            ("catalog-cheat", null, "known_cheat", "Known cheat (Verified)"),
            ("trusted-release", null, "trusted_release", "Trusted release (Verified)"),
            ("personal-trust", null, "personal_trust", "Personally trusted (Verified)"),
            ("unknown", null, null, "Unknown map"),
        };
        var files = new Dictionary<string, FileFingerprint>();
        using (var catalog = new Catalog(Path.Combine(state, "catalog.sqlite")))
        {
            foreach (var scene in scenes)
            {
                string path = Path.Combine(fixture.Maps, "Sample-" + scene.Name + ".w3x");
                File.WriteAllText(path, "Synthetic capture file " + scene.Name);
                var file = await Fingerprints.Hash(path, requiredRoot: fixture.Maps);
                files.Add(scene.Name, file);
                catalog.RecordFingerprint(file);
                if (scene.Catalog != null)
                    catalog.Import(
                        new(1, [new(file.Sha256, "Sample release", "1", "https://example.test/sample", scene.Catalog)])
                    );
            }
        }
        using var form = new MainForm(true, state, false);
        form.DiagnosticAdvanced(true);
        form.Size = size;
        form.Show();
        var grid = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
        var page = (WardEvidence)form.Controls.Find("SelectionEvidence", true).Single();
        var divider = (WardSplit)form.Controls.Find("MonitorSplit", true).Single();
        divider.Share = 0.35;
        async Task Scene(
            string name,
            string path,
            string sha1,
            string caption,
            MapFlags warning = MapFlags.None,
            FileFingerprint? inUse = null,
            string stage = "Joined"
        )
        {
            var visit = new LobbyVisit(
                "fixture-" + name,
                "Sample Lobby",
                "SampleAlder#4127",
                Path.GetFileNameWithoutExtension(path),
                path,
                sha1,
                stage,
                DateTimeOffset.UtcNow
            );
            if (inUse != null)
                visit = visit with { WrongFileInUse = inUse };
            form.DiagnosticLobbyArrives(visit);
            grid.CurrentCell = grid
                .Rows.Cast<DataGridViewRow>()
                .Single(r => r.DataBoundItem is LobbyVisit row && row.Id == visit.Id)
                .Cells[0];
            if (
                inUse != null
                && (
                    form.DiagnosticLobbyCard(visit).Warning != MapFlags.NotTheAdvertisedFile
                    || !page
                        .Document.OfType<EvidenceCheck>()
                        .Any(c => c.Label == "File used by Warcraft" && c.State == WardIcon.Cross)
                    || form.DiagnosticLobbyCard(visit).VerdictBar != AppTheme.Danger
                    || page.Document.OfType<EvidenceBadge>().Count() != 1
                    || !page
                        .Document.OfType<EvidenceField>()
                        .Any(f => f.Label == "Lobby hash" && f.Value == "Matches an official release")
                )
            )
                throw new InvalidOperationException("Wrong-file evidence missing from history card");
            if (
                name == "official-release"
                && !page
                    .Document.OfType<EvidenceCheck>()
                    .Any(c =>
                        c.Label == "File used by Warcraft" && c.State == WardIcon.Dash && c.Value == "Unconfirmed"
                    )
            )
                throw new InvalidOperationException(
                    "A verified local copy does not confirm the file used by Warcraft."
                );
            if (name == "ascension-variant" && form.StateFor(visit).Icon != WardIcon.Source)
                throw new InvalidOperationException(
                    "The reviewed unofficial variant needs its source icon in lobby history"
                );
            var badges = page.Document.OfType<EvidenceBadge>().ToArray();
            if (
                badges.FirstOrDefault()?.Text != caption
                || !page.Document.OfType<EvidenceCheck>().Any()
                || badges.Any(b => b.Note.Length > 240)
                || !badges
                    .Select(b => b.Flag | b.Reason)
                    .Where(f => f != MapFlags.None)
                    .SequenceEqual(MapFlagText.Each(warning))
            )
                throw new InvalidOperationException("Unexpected Details page for " + name);
            if (page.Parent is ScrollableControl scroll)
                scroll.AutoScrollPosition = Point.Empty;
            await shot(form, "details-" + name);
            if (inUse != null)
            {
                var card = form.DiagnosticLobbyCard(visit);
                // Exercise the minimum pane at both sizes without moving the pointer.
                divider.Share = 0.1;
                foreach (var window in new[] { size, form.MinimumSize })
                {
                    form.Size = window;
                    if (window == form.MinimumSize)
                        await shot(form, "history-minimum-split");
                    foreach (var sample in new[] { card, card with { When = "Highlighted @ 21:27" } })
                    {
                        var layout = sample.Measure(
                            new(0, 0, grid.Columns[0].Width, grid.CurrentRow!.Height),
                            grid.DeviceDpi
                        );
                        if (
                            layout.Map.Width < grid.LogicalToDeviceUnits(135)
                            || layout.Stage.Bottom > layout.Warning.Top
                            || layout.Stage.Width
                                < TextRenderer
                                    .MeasureText(sample.When, AppTheme.Small, Size.Empty, TextFormatFlags.NoPadding)
                                    .Width
                        )
                            throw new InvalidOperationException(
                                $"Narrow History lost the map name or time. {sample.When} {layout}"
                            );
                    }
                }
                form.Size = size;
                divider.Share = 0.35;
            }
        }
        foreach (var scene in scenes)
        {
            var file = files[scene.Name];
            if (scene.Scan != null)
            {
                string coverage = scene.Scan switch
                {
                    "scan_error" => "incomplete",
                    "partial_no_known_signature_match" => "partial_unreadable_members",
                    _ => "all_enumerated_live_members",
                };
                form.DiagnosticSaveScan(file.Sha256, file.Sha1, scene.Scan, coverage, "Synthetic scan report.");
            }
            await Scene(scene.Name, file.Path, file.Sha1, scene.Expected);
        }
        await Scene(
            "official-release",
            fixture.OfficialPath,
            IdentityFixture.OfficialSha1,
            "Official release (Verified)"
        );
        await Scene("missing-hash", "Sample Ridge.w3x", "", "Map hash unavailable");
        await Scene(
            "advertised",
            "Sample Summit.w3x",
            LobbyWatch.Replays.LegionReplayMaps.Supported[0].Sha1,
            "Official release (Advertised)"
        );
        await Scene(
            "ascension-gold",
            "TowerSurvivors-EndlessAscension-v3.2.w3x",
            "b8e8b1973b4f97474d06522ac926ea96c55f814d",
            "Known cheat (Advertised)",
            stage: "Selected"
        );
        await Scene(
            "ascension-variant",
            "TowerSurvivors-EndlessAscension-v3.4.w3x",
            "97c1ae9e90c0c0ca82e8eba8e8e708876d1d10ac",
            "Unofficial variant (Advertised)",
            stage: "Selected"
        );
        await Scene(
            "wrong-file",
            fixture.OfficialPath,
            IdentityFixture.OfficialSha1,
            "Wrong file in use",
            MapFlags.NotTheAdvertisedFile,
            fixture.Saved
        );
        await Scene(
            "hash-failure",
            IdentityFixture.File,
            IdentityFixture.OtherSha1,
            CompactMapStatus.SuspiciousCaption,
            MapFlags.OfficialNameDifferentHash
        );
        await Scene(
            "unlisted-series",
            "Legion_TD_11_2c-hf1_TeamOZE.w3x",
            files["unknown"].Sha1,
            "Fake map",
            MapFlags.OfficialNameDifferentHash
        );
        var releaseToggle = (WardButton)page.Controls.Find("TogglePublisher", false).Single();
        if (
            releaseToggle.Symbol != WardIcon.ChevronRight
            || !page.PlainText().Contains("No matching release")
            || page.Document.OfType<EvidenceField>().Any(f => f.Label == "Lists")
            || !page
                .Document.OfType<EvidenceField>()
                .Any(f => f.Label == "Source" && f.Value == OfficialSources.LegionPage)
        )
            throw new InvalidOperationException(
                "A missing series hash must explain the mismatch without inventing an official version."
            );
        int shortHeight = page.Height;
        releaseToggle.PerformClick();
        if (releaseToggle.Symbol != WardIcon.ChevronDown || page.Height <= shortHeight)
            throw new InvalidOperationException("The publisher evidence did not expand.");
        if (page.Parent is ScrollableControl expandedScroll)
            expandedScroll.AutoScrollPosition = new(0, page.Height);
        await shot(form, "details-unlisted-series-source");
        releaseToggle.PerformClick();
        await Scene(
            "same-name",
            files["unknown"].Path,
            new string('f', 40),
            "Unknown map",
            MapFlags.SameNameDifferentFile
        );
    }

    static SelectedLocalMap WriteCreateGameFixture(string state, bool suspicious = false)
    {
        const string name = "Sample Crossing.w3x";
        string maps = Path.Combine(state, "Maps");
        Directory.CreateDirectory(maps);
        List<OfficialRelease> releases = [];
        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        string folder = "";
        for (int i = 0; i < 5; i++)
        {
            folder = Directory.CreateDirectory(Path.Combine(maps, $"Copy {i + 1}")).FullName;
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, $"Synthetic map contents {i + 1}");
            var fp = Task.Run(() => Fingerprints.Hash(path, requiredRoot: maps)).GetAwaiter().GetResult();
            catalog.RecordFingerprint(fp);
            if (i < 2)
                releases.Add(
                    new(
                        name,
                        $"sample-{i}",
                        fp.Sha256,
                        OfficialSources.LegionPage + "/tag/sample-" + i,
                        OfficialSources.LegionPage + "/download/sample-" + i + "/" + name,
                        i + 1,
                        DateTime.UtcNow,
                        false
                    )
                );
            else if (!suspicious || i < 4)
                catalog.Import(new(1, [new(fp.Sha256, "Sample cheat", "1", "sample", "known_cheat")]));
        }
        File.WriteAllText(
            Path.Combine(state, "official-sources.json"),
            Json.Write(new OfficialSnapshot(DateTime.UtcNow, releases))
        );
        new SettingsStore(Path.Combine(state, "settings.json")).Save(new Settings { MapsFolder = maps });
        // Only the fifth copy is in this displayed folder.
        return new(folder, name, 0, 1);
    }

    static void SettleCreateGameFixture(MainForm form, SelectedLocalMap selection, bool suspicious = false)
    {
        var view = new MenuActivityView(
            new(MenuPhase.Browser),
            new(null, null, "fixture", false)
            {
                CreateGameOpen = true,
                LocalMap = selection,
                LocalMapRevision = 1,
            },
            true,
            1,
            1
        );
        var pending = form.DiagnosticMonitoringView(view, localChecks: false);
        var analyze = form.Controls.Find("AnalyzeCurrentLobby", true).OfType<Button>().SingleOrDefault();
        if (analyze?.Enabled == true)
            throw new InvalidOperationException("Create Game offered to scan a file before its selection was verified");
        if (!pending.Card.Contains("Hashing…") || pending.Card.Contains("(Verified)"))
            throw new InvalidOperationException("The selection inherited a verdict before hashing");
        form.DiagnosticDiscoveryTick();
        var limit = Environment.TickCount64 + 6000;
        while (form.DiagnosticWork.Hashing && Environment.TickCount64 < limit)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        var shown = form.DiagnosticMonitoringView(view, localChecks: false);
        if (analyze?.Enabled == true || form.Controls.Find("AnalysisOffer", true).Length != 0)
            throw new InvalidOperationException("Create Game displayed an unexpected action");
        var copies = form.CurrentEvidencePage()
            .OfType<EvidenceFile>()
            .Where(copy => copy.Relation == "Doesn’t match the selected file (different SHA-256)")
            .ToArray();
        if (
            !form.Controls.Find("CurrentMapCard", true).OfType<CurrentMapCard>().Single().Display!.CreateGameFile
            || !shown.Card.Contains(
                suspicious ? CompactMapStatus.SuspiciousCaption : "Known cheat (Verified)",
                StringComparison.OrdinalIgnoreCase
            )
            || !shown.Color.Equals(
                suspicious ? CompactMapStatus.FakeMapRgb : form.DiagnosticSettings.Presentation.KnownCheat.ColorRgb,
                StringComparison.OrdinalIgnoreCase
            )
            || form.DiagnosticWork.HashStarts != 1
            || copies.Length != 4
            || copies.Count(copy => copy.StandingArgb == AppTheme.Good.ToArgb()) != 2
            || copies.Count(copy => copy.StandingArgb == AppTheme.Danger.ToArgb()) != 2
        )
            throw new InvalidOperationException(
                "Create Game did not show the selected verdict and four separately classified namesakes"
            );
    }

    static StatusDisplayForm PreviewBadge()
    {
        var badge = new StatusDisplayForm();
        badge.Configure(new());
        badge.Render(BadgeScenes()["official-verified"]);
        return badge;
    }

    static (
        SelectedLobbyDisplay Card,
        LobbyPlayer[] Players,
        PlayerNotesStore Notes,
        MatchHistoryStore History
    ) HudScene(string scratch)
    {
        var notes = new PlayerNotesStore(Path.Combine(scratch, "hud-" + Guid.NewGuid().ToString("N"), "players.json"));
        string[] names =
        [
            "SampleBirch",
            "SampleWren",
            "SampleAsh",
            "SampleFern",
            "SampleElm",
            "SamplePine",
            "SampleIris",
            "SampleReed",
        ];
        var roster = names
            .Select(
                (name, i) =>
                {
                    BattleTag.TryParse(name + "#" + (3100 + i), out var tag);
                    return new LobbyPlayer(i, i + 1, i / 4, tag!.Display, tag, i == 1, false, "", "")
                    {
                        ColorIndex = i,
                    };
                }
            )
            .ToArray();
        notes.SaveWithRating(roster[0].Identity!, "", true, 1, null);
        notes.SaveWithRating(roster[1].Identity!, "Calls waves early.", false, 4, null);
        for (int rating = 2; rating <= 5; rating++)
            notes.SaveWithRating(roster[rating].Identity!, "", false, rating, null);
        var history = new MatchHistoryStore(
            Path.Combine(scratch, "hud-history-" + Guid.NewGuid().ToString("N") + ".json")
        );
        history.SavePreferences(new() { OwnBattleTag = roster[1].Identity!.Display });
        AddHudFixtureMatch(history, roster.Take(6));
        history.Observe(new(1, 1, 1, "Sample.w3x", DateTimeOffset.UtcNow.AddDays(-1), false, roster));
        history.Observe(new(2, 1, 2, "Sample.w3x", DateTimeOffset.UtcNow, false, [roster[^1]]));
        return (
            new("Sample Lobby", "Official release (Verified)", "", "#237A48", true)
            {
                Category = MapDisplayCategory.Trusted,
                Strong = true,
                Flags = MapFlags.SameNameDifferentFile,
                MapName = ColouredMapName,
                HostName = roster[0].Name,
            },
            roster,
            notes,
            history
        );
    }

    static void PaintWindow(Control control, Bitmap image)
    {
        using var graphics = Graphics.FromImage(image);
        nint context = graphics.GetHdc();
        try
        {
            // 2 = PW_RENDERFULLCONTENT: ask the compositor for the window as shown.
            if (!PrintWindow(control.Handle, context, 2))
                throw new IOException("Windows could not capture " + control.Name);
        }
        finally
        {
            graphics.ReleaseHdc(context);
        }
    }

    static async Task CaptureWorkspaceSizes(
        MainForm form,
        string state,
        Func<Form, string, ToolStripDropDown?, Task> shot
    )
    {
        static T Find<T>(Control owner, string name)
            where T : Control => (T)owner.Controls.Find(name, true).Single();
        void Click(string name) => Find<Button>(form, name).PerformClick();
        async Task Both(Form window, string name)
        {
            var size = window.Size;
            await shot(window, name, null);
            window.Size = window.MinimumSize;
            await shot(window, name + "-minimum", null);
            window.Size = size;
        }
        async Task Page(WorkspaceForm page, string name)
        {
            await Both(form, name);
            Click("WorkspaceWindow");
            page.Size = page.MinimumSize;
            await shot(page, name + "-detached-minimum", null);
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
