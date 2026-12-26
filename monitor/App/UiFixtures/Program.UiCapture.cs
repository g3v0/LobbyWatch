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
        UpdateBanner,
        Workspaces,
        MapDetails,
        PaneDrags,
        Branding,
        GuideOptions,
        FolderAndMatches,
        FolderCleanup,
    }

    static void UiCapture(
        string destination,
        string? stateSource,
        CapturePages pages = CapturePages.All,
        string? updateFeed = null,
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
                    or CapturePages.UpdateBanner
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
            using var updates = updateFeed == null ? null : PreviewAppUpdate(form, state, updateFeed);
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

    // Simulate the installed version using a real signed cache. No network checks or installable package.
    static AppUpdateSession PreviewAppUpdate(MainForm form, string state, string feed)
    {
        const string installed = "1.13.13";
        File.Copy(feed, Path.Combine(state, "app-releases.json"));
        var offline = new Settings { CheckAppUpdates = false };
        var installation = new PortableUpdates(state);
        var updates = new AppUpdateSession(state, installation, installed, () => offline);
        if (!updates.Notify || updates.NextCheck != null)
            throw new InvalidDataException($"Expected a signed stable release newer than {installed}. {updates.Error}");
        Find<LinkLabel>(form, "OpenHelp").Text = "Help (F1) · v" + installed;
        return form.ConnectUpdates(installation, updates);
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
        const string exampleFolder = @"C:\Games\Warcraft III\Maps\Download";
        if (pages == CapturePages.GuideOptions)
        {
            await CaptureSetup();
            Click(form, "CheckMapFolder");
            var page = (FolderCheckForm)form.DiagnosticWorkspace("FolderCheck")!;
            page.Controls.Find("FolderCheckPath", true).Single().Text = exampleFolder;
            await Shot(form, "simple-folder-path");
            await CaptureSettings();
            return;
        }
        if (pages == CapturePages.FolderAndMatches)
        {
            await CaptureFolderAndMatches(form, (window, name) => Shot(window, name));
            return;
        }
        if (pages == CapturePages.FolderCleanup)
        {
            await CaptureCleanup(form, state, (window, name) => Shot(window, name));
            await ApplyCleanup(form, state, (window, name) => Shot(window, name));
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
        if (pages == CapturePages.UpdateBanner)
        {
            var banner = Find<WardCard>(form, "AppUpdateBanner");
            var host = Find<Panel>(form, "WorkspaceHost");
            var title = Descendants(banner).OfType<Label>().Single();
            var settingsButton = Find<WardButton>(form, "MenuAction.Settings");
            var view = Find<WardButton>(form, "ViewAppUpdate");
            var later = Find<WardButton>(form, "RemindAppLater");
            void CheckBanner(bool visible)
            {
                if (banner.Visible != visible || (visible ? banner.Bottom != host.Top : host.Top != 0))
                    throw new InvalidOperationException("The update banner must give back all its space when hidden.");
                if (!settingsButton.CanShowText(settingsButton.Text, settingsButton.Width))
                    throw new InvalidOperationException("Clipped Settings caption.");
                if (!visible)
                    return;
                if (
                    title.Width < TextRenderer.MeasureText(title.Text, title.Font).Width
                    || new[] { view, later }.Any(b =>
                        !b.CanSelect || !b.CanShowText(b.Text, b.Width) || !b.Parent!.ClientRectangle.Contains(b.Bounds)
                    )
                )
                    throw new InvalidOperationException("The update title and both actions must fit.");
            }
            foreach (bool full in new[] { false, true })
            {
                advanced.Checked = full;
                string mode = full ? "advanced" : "simple";
                var normal = form.Size;
                if (!full)
                    form.DiagnosticSimpleRoster();
                await Shot(form, mode + "-update");
                CheckBanner(true);
                form.Size = form.MinimumSize;
                await Shot(form, mode + "-update-minimum");
                CheckBanner(true);
                form.Size = normal;
                foreach (var phase in new[] { MenuPhase.Loading, MenuPhase.Playing, MenuPhase.Lobby })
                {
                    form.DiagnosticMonitoringView(flagged!.Joined(IdentityFixture.OfficialSha1, phase));
                    form.RefreshQuickPlayers(phase, rosterSnapshot, null, null);
                    CheckBanner(phase == MenuPhase.Lobby);
                    if (phase == MenuPhase.Playing)
                        await Shot(form, mode + "-playing");
                }
            }
            form.BeginInvoke(view.PerformClick);
            await Task.Delay(450);
            using (var dialog = Application.OpenForms.OfType<SettingsForm>().Single(w => w.Modal && w.Owner == form))
            {
                var notes = Find<RichTextBox>(dialog, "AppReleaseNotes");
                if (!notes.Visible || notes.Text.Length == 0)
                    throw new InvalidOperationException("View update must open the release notes.");
                dialog.Close();
            }
            later.PerformClick();
            CheckBanner(false);
            advanced.Checked = false;
            CheckBanner(false);
            var reminder = System.Text.Json.JsonSerializer.Deserialize<UpdateNotice>(
                File.ReadAllBytes(Path.Combine(state, "app-reminder.json"))
            );
            if (
                reminder?.RemindUtc is not { } until
                || Math.Abs((until - DateTime.UtcNow).TotalHours - 24) > .01
                || !title.Text.Contains(reminder.Version)
            )
                throw new InvalidOperationException("Later must save a one-day reminder for this version.");
            return;
        }
        if (pages == CapturePages.PaneDrags)
        {
            await RecordPaneDrags(form, root, saved);
            return;
        }
        if (pages == CapturePages.Workspaces)
        {
            using (var current = EmptyMonitorFixture(state))
            {
                current.Show(form);
                current.Size = current.MinimumSize;
                await Shot(current, "simple-waiting-minimum");
                Descendants(current).OfType<Button>().Single(b => b.Text == "Pause monitoring").PerformClick();
                await Shot(current, "simple-paused-minimum");
                Click(current, "QuickEmptyAction");
                current.DiagnosticExit();
            }
            await CaptureWorkspaceSizes(form, state, Shot);
            var workspaceSample = form.DiagnosticSettings;
            workspaceSample.Presentation.AdvancedMode = true;
            using var workspaceSettings = new SettingsForm(workspaceSample, [Screen.AllScreens[0]]);
            workspaceSettings.Show(form);
            var workspaceTabs = workspaceSettings.Controls.Find("SettingsTabs", true).OfType<TabControl>().Single();
            foreach (var pageName in new[] { "Displays", "Monitoring", "In game", "Labels and alerts" })
            {
                var workspaceTab = workspaceTabs.TabPages.Cast<TabPage>().Single(p => p.Text == pageName);
                workspaceTabs.SelectedTab = workspaceTab;
                if (pageName is "Monitoring" or "In game" or "Labels and alerts")
                {
                    var workspaceScroll = workspaceTab.Controls.OfType<ScrollableControl>().Single();
                    workspaceScroll.AutoScrollPosition = new(0, workspaceScroll.VerticalScroll.Maximum);
                }
                await Shot(workspaceSettings, "settings-" + pageName.ToLowerInvariant().Replace(' ', '-'));
                if (pageName == "Labels and alerts")
                {
                    var label = Find<TextBox>(workspaceSettings, "CategoryLabel.Unknown");
                    label.Text = "Waiting for publisher verification";
                    await Shot(workspaceSettings, "settings-badge-edit");
                }
            }
            workspaceSettings.Close();
            await CaptureHud();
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
        static void OtherView(MapReviewForm view, string name)
        {
            var more = ReviewFilter(view, "More");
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
            if (!more.Selected || ReviewFilter(view, "All").Selected)
                throw new InvalidOperationException("Mark the active secondary view.");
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
            if (files.RowCount != 5 || !ReviewFilter(results, "All").Selected)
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
                    (window, name) => Shot(window, name),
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
                if (
                    files.RowCount != 1
                    || files.CurrentRow?.Cells[2].Value?.ToString() != form.DiagnosticLibraryUpgrade()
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
                (window, name) => Shot(window, name),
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
                !ReviewFilter(actions, "Flagged").Selected
                || files.RowCount != 1
                || actions.Controls.Find("ReviewNext", true).Single().Visible
            )
                throw new InvalidOperationException("Go directly to the flagged file without redundant navigation.");
            Click(actions, "ReviewAll");
            Click(actions, "ReviewFlagged");
            if (!ReviewFilter(actions, "Flagged").Selected)
                throw new InvalidOperationException("The flagged count must be a working filter.");
        }
        await CaptureCleanup(form, state, (window, name) => Shot(window, name));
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

        await CaptureSetup();

        async Task CaptureSetup()
        {
            using var wizard = new SetupWizard(new Settings { MapsFolder = exampleFolder }, firstRun: true);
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
            Click(fresh, "QuickEmptyAction");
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
            || Find<WardComboBox>(form, "CatalogFilter").ChosenItem?.ToString() != "LobbyWatch"
            || Find<WardComboBox>(form, "CatalogVerdict").ChosenItem?.ToString() != "Releases"
            || !Equals(Find<DataGridView>(form, "CatalogSeries").CurrentRow?.Cells["Label"].Value, "Legion TD")
        )
            throw new InvalidOperationException("Publisher action did not select Legion TD releases in LobbyWatch.");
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
            || !localEvidence.Document.OfType<EvidenceField>().Any(f => f.Label == "Map header")
        )
            throw new InvalidOperationException("Minimum Local maps must show the folder and map header.");
        await CheckMapDetailScroll(localEvidence, () => Shot(form, "local-maps-details-scrolled"));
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
                !ReviewFilter(review, "More").Selected
                || !ReviewFilter(review, "More").Text.Contains("Needs attention")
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
                (window, name) => Shot(window, name),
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
            await CancelReview(
                review,
                (window, name) => Shot(window, name),
                "MoveAllOlder",
                "folder-older-confirm",
                "Move to",
                "older"
            );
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
                || ReviewFilter(updates, "All").Visible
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
                || !ReviewFilter(updates, "All").Selected
                || !ReviewFilter(updates, "All").Visible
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

        await CaptureSettings();

        async Task CaptureSettings()
        {
            var savedDisplay = form.DiagnosticSettings;
            // Keep the disposable profile path and the Windows user name out of shared screenshots.
            savedDisplay.MapsFolder = exampleFolder;
            savedDisplay.Presentation.AdvancedMode = true;
            savedDisplay.Presentation.MonitorIndex = pages == CapturePages.GuideOptions ? 0 : 2;
            using var settings = new SettingsForm(savedDisplay, [Screen.AllScreens[0]]);
            settings.StartPosition = FormStartPosition.Manual;
            settings.Location = new(form.Left + 40, form.Top + 40);
            settings.Show(form);
            CheckPublicControls(settings, "AutoAnalyzeSuspiciousSetting");
            var tabs = settings.Controls.Find("SettingsTabs", true).OfType<TabControl>().Single();
            for (int i = 0; i < tabs.TabCount; i++)
            {
                tabs.SelectedIndex = i;
                await Shot(settings, "settings-" + tabs.TabPages[i].Text.ToLowerInvariant().Replace(' ', '-'));
                if (tabs.TabPages[i].Text is "General" or "Displays" or "Maps" or "In game")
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
                                "In game" => "settings-host-warnings",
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
        await CaptureHud();

        async Task CaptureHud()
        {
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
                    || !hud.ClientRectangle.Contains(
                        hud.RectangleToClient(guide.RectangleToScreen(guide.ClientRectangle))
                    )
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
                var clear = Find<Button>(hud, "ClearHudSearch");
                clear.PerformClick();
                if (query.TextLength != 0 || clear.Visible)
                    throw new InvalidOperationException("The HUD search did not clear.");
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
                var hud = new GameHudForm(
                    scene.Notes,
                    Screen.FromControl(form).WorkingArea,
                    scene.History,
                    showsCard: true
                )
            )
            {
                hud.Render(scene.Card, scene.Players, MenuPhase.Lobby, legion: true);
                hud.Show();
                if (!hud.Controls.Find("CurrentMapCard", true).Single().Visible)
                    throw new InvalidOperationException("The inline HUD card is missing");
                await Shot(hud, "game-hud-with-card");
            }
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

    static T Find<T>(Control owner, string name)
        where T : Control => (T)owner.Controls.Find(name, true).Single();
}
