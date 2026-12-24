using LobbyWatch;

internal sealed partial class MainForm
{
    internal void DiagnosticWaitingRoster(bool running)
    {
        if (!preview || notifications)
            throw new InvalidOperationException("An isolated preview is required.");
        int previous = observedGamePid;
        try
        {
            observedGamePid = running ? Environment.ProcessId : 0;
            RefreshQuickPlayers(MenuPhase.Unknown, PlayerRosterSnapshot.Empty, null, null);
        }
        finally
        {
            observedGamePid = previous;
        }
    }

    internal void DiagnosticShortcut(Keys keys) => OnKeyDown(new(keys));
}

internal static partial class Program
{
    static MainForm EmptyMonitorFixture(string root)
    {
        string state = Path.Combine(root, "first-use");
        new SettingsStore(Path.Combine(state, "settings.json")).Save(
            new Settings { MapsFolder = @"C:\Games\Warcraft III\Maps\Download" }
        );
        var form = new MainForm(true, state, false) { ShowInTaskbar = false };
        form.DiagnosticClearRows(); // Drop the preview shell’s example file.
        form.DiagnosticIdleTick();
        return form;
    }

    static void CheckGettingStarted(string root, Action<bool, string> check)
    {
        using var host = EmptyMonitorFixture(root);
        host.Show();
        try
        {
            var guide = host.Controls.Find("GettingStarted", true).Single();
            var card = (CurrentMapCard)host.Controls.Find("CurrentMapCard", true).Single();
            var pause = Descendants(host).OfType<Button>().Single(button => button.Text == "Pause monitoring");
            var quick = (WardButton)host.Controls.Find("QuickEmptyAction", true).Single();
            host.DiagnosticWaitingRoster(false);
            check(quick.CanSelect && quick.Text == "Check downloaded maps…", "Waiting offers a folder check");
            host.DiagnosticWaitingRoster(true);
            check(!quick.Visible, "Starting Warcraft hides the folder shortcut before the menu connects");
            host.DiagnosticWaitingRoster(false);
            check(quick.CanSelect, "Exiting Warcraft restores the shortcut with an unchanged menu and roster");
            quick.PerformClick();
            check(host.DiagnosticActiveWorkspace == "FolderCheck", "The empty roster opens Check folder");
            host.DiagnosticShortcut(Keys.Alt | Keys.D1);
            check(
                card.Visible && card.Summary == "Waiting for Warcraft III",
                "An idle monitor shows a single waiting heading on startup"
            );
            var preferences = host.DiagnosticSettings;
            preferences.MonitoringEnabled = false;
            host.DiagnosticApplySettings(preferences).GetAwaiter().GetResult();
            host.DiagnosticIdleTick();
            check(
                pause.Text == "Resume monitoring" && card.Summary == "Monitoring paused",
                "Settings pauses both the card and monitor action"
            );
            check(
                quick.CanSelect && quick.Text == "Resume monitoring" && !pause.Visible,
                "A paused roster has a single Resume monitoring button"
            );
            host.DiagnosticShortcut(Keys.Alt | Keys.D2);
            check(pause.CanSelect && !quick.Visible, "History retains its header action when paused");
            host.DiagnosticShortcut(Keys.Alt | Keys.D1);
            check(!pause.Visible && quick.CanSelect, "Current restores the roster action when paused");
            quick.PerformClick();
            check(
                host.DiagnosticSettings.MonitoringEnabled && pause.CanSelect,
                "Resuming restores Pause in the header"
            );
            pause.PerformClick();
            host.DiagnosticIdleTick();
            check(card.Summary == "Monitoring paused", "The pause heading survives an idle refresh");
            quick.PerformClick();
            check(
                card.Summary == "Waiting for Warcraft III"
                    && host.Controls.Find("Game feed", true).Single().AccessibleDescription
                        != MapFileObservation.MonitoringPaused,
                "Resuming immediately restores the waiting heading and clears the paused Advanced feed"
            );
            var evidence = host.Controls.Find("CurrentMapEvidence", true).Single();
            check(!evidence.Enabled, "No stale evidence can be opened while waiting");
            var report = QuietMapReportFixture();
            host.DiagnosticMonitoringView(report);
            check(
                card.Display?.Title == "River Crossing" && evidence.Enabled,
                "The first new map report replaces the waiting state"
            );
            pause.PerformClick();
            host.DiagnosticIdleTick();
            check(
                card.Summary == "Monitoring paused" && !evidence.Enabled,
                "Pausing supersedes the last map report and its evidence"
            );
            quick.PerformClick();
            host.DiagnosticMonitoringView(report with { Connected = false, Menu = new(MenuPhase.Unknown) });
            check(card.Summary == "Waiting for Warcraft III", "A disconnected resume drops the previous map");
            ((Button)host.Controls.Find("MenuAction.Recent", true).Single()).PerformClick();
            var folder = (WardButton)guide.Controls.Find("GettingStartedFolder", true).Single();
            var scan = (WardButton)host.Controls.Find("CheckMapFolder", true).Single();
            var search = (TextBox)host.Controls.Find("MapSearch", true).Single();
            host.Size = host.MinimumSize;
            Application.DoEvents();
            var visible = guide.RectangleToScreen(guide.ClientRectangle);
            check(
                guide.Visible
                    && scan.CanSelect
                    && folder.CanSelect
                    && visible.Contains(folder.RectangleToScreen(folder.ClientRectangle))
                    && new[] { folder, scan }
                        .OfType<WardButton>()
                        .All(b => b.Parent!.ClientRectangle.Contains(b.Bounds) && b.CanShowText(b.Text, b.Width))
                    && Descendants(guide).OfType<Label>().Any(l => l.Text.Contains(scan.Text)),
                "The empty monitor offers two keyboard-accessible actions that fit the minimum window"
            );
            foreach (var label in Descendants(guide).OfType<Label>())
                check(
                    visible.Contains(label.RectangleToScreen(label.ClientRectangle))
                        && TextRenderer
                            .MeasureText(
                                label.Text,
                                label.Font,
                                new Size(label.Width, int.MaxValue),
                                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix
                            )
                            .Height <= label.Height,
                    "The first-use instructions fit: " + label.Text
                );
            folder.Focus();
            using (var probe = new UiStabilityProbe(guide))
            {
                for (int i = 0; i < 4; i++)
                    host.DiagnosticIdleTick();
                check(
                    folder.Focused && probe.ChangeCount == 0,
                    "Idle refreshes preserve focus and leave first-use controls untouched"
                );
            }
            host.DiagnosticShortcut(Keys.Alt | Keys.D3);
            var page = (FolderCheckForm)host.DiagnosticWorkspace("FolderCheck")!;
            var start = (Button)page.Controls.Find("FolderCheckStart", true).Single();
            var path = (TextBox)page.Controls.Find("FolderCheckPath", true).Single();
            check(
                scan.Selected && page.Visible && path.Text == host.DiagnosticSettings.MapsFolder && start.CanSelect,
                "Check folder opens a prefilled workspace without asking for a folder or starting a scan"
            );
            var original = path.Text;
            path.Text = root;
            var popOut = (Button)host.Controls.Find("WorkspaceWindow", true).Single();
            popOut.PerformClick();
            check(page.TopLevel && path.Text == root, "A detached folder check keeps its path");
            popOut.PerformClick();
            check(
                !page.TopLevel && page.Visible && host.DiagnosticSettings.MapsFolder == original,
                "Docking in Simple mode keeps the workspace without changing the monitored folder"
            );
            check(
                host.TryBeginLibraryAnalysis() && scan.Enabled && !start.Enabled,
                "A running scan blocks another check without blocking navigation"
            );
            host.EndLibraryAnalysis();
            check(start.Enabled, "The scan action returns when the scan finishes");
            ((Button)host.Controls.Find("MenuAction.Recent", true).Single()).PerformClick();
            search.Text = "No matching game";
            check(!guide.Visible, "Typing a history search keeps the search result in view");
            search.Clear();
            check(guide.Visible, "Clearing an empty profile’s search restores its starting instructions");
            host.DiagnosticAdvanced(true);
            check(!guide.Visible, "Advanced mode retains the original history workspace");
            host.DiagnosticAdvanced(false);
            ((Button)host.Controls.Find("MenuAction.Recent", true).Single()).PerformClick();
            check(guide.Visible, "Returning to the standard monitor restores the empty-state actions");
            host.DiagnosticReviewRows();
            check(!guide.Visible, "A recorded local map replaces the starting instructions");
            host.DiagnosticClearRows();
            host.DiagnosticLobbyArrives(
                new(
                    "first-lobby",
                    "Sample Lobby",
                    "",
                    "Sample map",
                    "Sample.w3x",
                    "",
                    LobbyVisitStage.Selected,
                    DateTimeOffset.UtcNow
                )
            );
            check(!guide.Visible, "The first observed lobby replaces the instructions with its history row");
            search.Text = "Absent";
            check(!guide.Visible, "Filtering out recorded lobbies keeps the ordinary empty-search view");
        }
        finally
        {
            host.DiagnosticExit();
        }
        CheckMapFolderPreference(root, check);
        using var choosing = EmptyMonitorFixture(Path.Combine(root, "choosing"));
        choosing.Show();
        try
        {
            var guide = choosing.Controls.Find("GettingStarted", true).Single();
            var history = (Button)choosing.Controls.Find("MenuAction.Recent", true).Single();
            var scan = (Button)choosing.Controls.Find("CheckMapFolder", true).Single();
            scan.PerformClick();
            var page = (FolderCheckForm)choosing.DiagnosticWorkspace("FolderCheck")!;
            var path = (TextBox)page.Controls.Find("FolderCheckPath", true).Single();
            path.Text = root;
            history.PerformClick();
            check(guide.Visible, "An empty profile still offers setup before a folder is chosen");
            choosing.SetMapsFolder(Directory.CreateDirectory(Path.Combine(root, "chosen-maps")).FullName);
            choosing.DiagnosticIdleTick();
            check(
                !guide.Visible && path.Text == root,
                "Saving a monitored folder dismisses setup and keeps a one-off path"
            );
            scan.PerformClick();
            ((Button)page.Controls.Find("FolderCheckReset", true).Single()).PerformClick();
            check(
                path.Text == choosing.DiagnosticSettings.MapsFolder,
                "Use download folder follows the new saved path"
            );
        }
        finally
        {
            choosing.DiagnosticExit();
        }
    }

    static void CheckMapFolderPreference(string root, Action<bool, string> check)
    {
        string state = Directory.CreateDirectory(Path.Combine(root, "folder-choice")).FullName;
        string original = Directory.CreateDirectory(Path.Combine(state, "original")).FullName;
        string selected = Directory.CreateDirectory(Path.Combine(state, "selected")).FullName;
        string path = Path.Combine(state, "settings.json");
        var store = new SettingsStore(path);
        store.Save(
            new Settings
            {
                MapsFolder = original,
                Presentation = new() { MinimizeToTray = true },
            }
        );
        using (var form = new MainForm(true, state, false))
        {
            form.DiagnosticWatchFolder(original);
            byte[] previous = File.ReadAllBytes(path);
            bool rejected = false;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try
                {
                    form.SetMapsFolder(selected);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    rejected = true;
                }
            }
            check(
                rejected
                    && File.ReadAllBytes(path).SequenceEqual(previous)
                    && form.DiagnosticSettings.MapsFolder == original
                    && form.DiagnosticWatchedFolder == original,
                "A failed folder save keeps the saved path, live preference and active watcher together"
            );
            bool unavailable = false;
            try
            {
                form.SetMapsFolder(Path.Combine(state, "missing"));
            }
            catch (Exception error) when (error is ArgumentException or IOException)
            {
                unavailable = true;
            }
            check(
                unavailable
                    && File.ReadAllBytes(path).SequenceEqual(previous)
                    && form.DiagnosticWatchedFolder == original,
                "A folder that disappears after selection leaves the previous watcher and settings in place"
            );
            form.SetMapsFolder(selected);
            check(
                store.Load() is { Error: null } saved
                    && saved.Value.MapsFolder == selected
                    && saved.Value.Presentation.MinimizeToTray
                    && form.DiagnosticWatchedFolder == selected,
                "Retrying saves the new folder and switches its watcher without changing other preferences"
            );
        }
        using var reopened = new MainForm(true, state, false);
        check(
            reopened.DiagnosticSettings.MapsFolder == selected
                && reopened.DiagnosticSettings.Presentation.MinimizeToTray,
            "Reopening the monitor restores the chosen folder and unrelated preference"
        );
    }
}
