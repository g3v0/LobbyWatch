using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    static void ClickControl(Control owner, string name) => ((Button)owner.Controls.Find(name, true).Single()).PerformClick();

    static WardButton ReviewFilter(MapReviewForm view, string name) =>
        (WardButton)view.Controls.Find("Review" + name, true).Single();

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
            var preceding = page
                .Controls.Find(name == "FolderCheckCancel" ? "FolderCheckProgress" : "FolderCheckStatus", true)
                .Single();
            var bounds = action.RectangleToScreen(action.ClientRectangle);
            int gap = bounds.Top - preceding.RectangleToScreen(preceding.ClientRectangle).Bottom;
            if (
                !preceding.Visible
                || !action.CanSelect
                || !action.CanShowText(action.Text, action.Width)
                || !page.RectangleToScreen(page.ClientRectangle).Contains(bounds)
                || gap < 0
                || gap > action.Height
            )
                throw new InvalidOperationException($"{name} is clipped or detached from the form (gap {gap}).");
        }

        static WardGrid CheckResults(Control page)
        {
            CheckFooter(page, "FolderCheckStart", "FolderResultsOpen", "FolderResultsAttention");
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
            foreach (string name in new[] { "FolderCheckStart", "FolderResultsOpen", "FolderResultsAttention" })
            {
                var button = (WardButton)page.Controls.Find(name, true).Single();
                if (!button.CanSelect || !button.CanShowText(button.Text, button.Width))
                    throw new InvalidOperationException($"{name} is clipped or unselectable at {button.Bounds}.");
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
            CheckFooter(review, "ReviewRecheck", "ReviewSkip", "ReviewGuide");
            var evidence = review.Controls.Find("ReviewDetails", true).Single();
            var commandBounds = commands.RectangleToScreen(commands.ClientRectangle);
            int space = commandBounds.Top - evidence.RectangleToScreen(evidence.ClientRectangle).Bottom;
            if (!review.RectangleToScreen(review.ClientRectangle).Contains(commandBounds) || space < 0)
                throw new InvalidOperationException(
                    $"Cleanup commands clipped or overlapping the file details, gap {space}."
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
        await shot(form, "advanced-cancelled-recheck");
        CheckResults(page);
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
        var recorded = (DataGridView)matches.Controls.Find("RecordedMatches", true).Single();
        var host = recorded.Columns["HostColumn"]!;
        var hostBounds = recorded.GetColumnDisplayRectangle(host.Index, true);
        if (hostBounds.Width != host.Width)
            throw new InvalidOperationException($"Host is clipped at minimum width ({hostBounds.Width}/{host.Width}).");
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


    static async Task CancelReview(
        MapReviewForm review,
        Func<Form, string, Task> shot,
        string button,
        string screen,
        params string[] required
    )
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
                ClickControl(confirm, "ArchiveClear");
                if (move.Enabled || choices.CheckedItems.Count != 0 || counter.Text != "0 of 2 selected")
                    throw new InvalidOperationException("No move without selected files.");
                ClickControl(confirm, "ArchiveAll");
                if (choices.CheckedItems.Count != 2 || !move.Enabled)
                    throw new InvalidOperationException("Restore both choices.");
                choices.SetItemChecked(0, false);
                if (!move.Enabled || !move.Text.Contains("(1)") || counter.Text != "1 of 2 selected")
                    throw new InvalidOperationException("The move and count must agree.");
                confirm.Controls.Find("ReviewCancel", true).Single().Focus();
            }
            await shot(confirm, screen);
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

    static async Task CaptureCleanup(MainForm form, string state, Func<Form, string, Task> shot)
    {
        using var missing = await ReviewFixture(
            Path.Combine(state, "missing-copy"),
            simple: true,
            missingOfficial: true
        );
        missing.Show(form);
        ClickControl(missing, "ReviewFlagged");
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
        await shot(missing, "folder-conflicting-versions");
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
        await shot(missing, "folder-official-missing");
        await CancelReview(
            missing,
            shot,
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
            shot,
            "ReviewPublisher",
            "folder-official-link",
            "Legion_TD_11.5_Team_OZE.w3x",
            "/download/11.5/"
        );
        await CancelReview(
            missing,
            shot,
            "ReviewAction",
            "folder-recycle-only",
            "No replacement",
            "Legion_TD_11.5_Team_OZE.w3x"
        );
        // ReviewFixture substitutes a move within this disposable sample directory.
        missing.BeginInvoke(() => ClickControl(missing, "ReviewAction"));
        await Task.Delay(200);
        Form? Prompt() =>
            Application
                .OpenForms.Cast<Form>()
                .SingleOrDefault(w => w.Owner == missing && w.Name == "ReviewConfirmation");
        var prompt = Prompt() ?? throw new InvalidOperationException("Recycle requires confirmation.");
        ClickControl(prompt, "ReviewConfirm");
        for (int i = 0; i < 120 && (Prompt() == null || Prompt() == prompt); i++)
            await Task.Delay(40);
        var follow = Prompt() ?? throw new InvalidOperationException("Offer the missing release after recycling.");
        await shot(follow, "folder-after-recycle");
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
        ClickControl(follow, "ReviewCancel");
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
        await shot(missing, "folder-refreshed");
        missing.Size = missing.MinimumSize;
        void CheckStep(string name, int count)
        {
            if (
                missing.Controls.Find("Step" + name, true).Single()
                    is not WardButton { Visible: true, Selected: true }
                || !ReviewFilter(missing, "Skip").Enabled
                || files.RowCount != count
                || ReviewFilter(missing, "All").Visible
            )
                throw new InvalidOperationException("Unexpected cleanup step " + name);
        }
        ClickControl(missing, "ReviewGuide");
        CheckStep("Flagged", 2);
        await shot(missing, "cleanup-flagged");
        ClickControl(missing, "ReviewSkip");
        ClickControl(missing, "ReviewSkip");
        CheckStep("Names", 1);
        await shot(missing, "cleanup-rename");
        ClickControl(missing, "ReviewSkip");
        CheckStep("Missing", 1);
        if (
            files.CurrentRow?.Cells[2].Value?.ToString() != "Legion_TD_11.5_Team_OZE.w3x"
            || !ReviewFilter(missing, "Download").Visible
            || ReviewFilter(missing, "Quarantine").Visible
        )
            throw new InvalidOperationException("Keep the exact missing download after the fake has moved.");
        await shot(missing, "cleanup-missing");
        var info = (WardEvidence)missing.Controls.Find("ReviewDetails", true).Single();
        if (info.PlainText().Contains("Publisher SHA-256"))
            throw new InvalidOperationException(
                "The compact view should keep download hashes under Details and paths."
            );
        ClickControl(missing, "ReviewTechnical");
        if (!info.PlainText().Contains("Publisher SHA-256"))
            throw new InvalidOperationException("Download details must retain the publisher hash.");
        await shot(missing, "cleanup-missing-details");
        ClickControl(missing, "ReviewTechnical");
        await CancelReview(missing, shot, "ReviewAction", "cleanup-download-confirm", "/download/11.5/", "SHA-256");
        ClickControl(missing, "ReviewSkip");
        string skipped = ((WardEvidence)missing.Controls.Find("ReviewDetails", true).Single()).PlainText();
        if (
            ReviewFilter(missing, "Guide").Text != "Review again"
            || !ReviewFilter(missing, "All").Visible
            || !skipped.Contains("1 recycled")
            || !skipped.Contains("1 official copy")
        )
            throw new InvalidOperationException("The summary must keep completed changes separate from skips.");
        await shot(missing, "cleanup-summary");
        ClickControl(missing, "ReviewAll");
        string scratch = Path.Combine(state, "missing-copy", "review-example");
        string newer = "Legion_TD_11.5_Team_OZE.w3x";
        File.Copy(Path.Combine(scratch, newer), Path.Combine(scratch, "Download", newer));
        var previous = files.CurrentRow!.Cells[2].Value;
        ClickControl(missing, "ReviewRecheck");
        for (int i = 0; i < 120 && !files.Enabled; i++)
            await Task.Delay(40);
        if (
            !files.Enabled
            || !Equals(files.CurrentRow?.Cells[2].Value, previous)
            || !ReviewFilter(missing, "All").Selected
        )
            throw new InvalidOperationException("Re-check must keep the current file and category.");
        files.CurrentCell = files
            .Rows.Cast<DataGridViewRow>()
            .Single(r => r.Cells[2].Value?.ToString() == newer)
            .Cells[0];
        if (files.CurrentRow!.Cells[0].Value?.ToString() != "Official release")
            throw new InvalidOperationException("A new publisher file must be verified on re-check.");
        await shot(missing, "folder-rechecked");
    }

    static async Task ApplyCleanup(MainForm form, string state, Func<Form, string, Task> shot)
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
            await shot(prompt, screen);
            apply.PerformClick();
            for (int i = 0; i < 200 && (Prompt() != null || !grid.Enabled); i++)
                await Task.Delay(40);
            if (Prompt() != null || !grid.Enabled || view.IsDisposed)
                throw new InvalidOperationException("Did not finish " + verb);
        }
        ClickControl(view, "ReviewGuide");
        for (int i = 0; i < 2 && grid.CurrentRow?.Cells[2].Value?.ToString() != missing; i++)
            ClickControl(view, "ReviewSkip");
        if (grid.CurrentRow?.Cells[2].Value?.ToString() != missing || ReviewFilter(view, "Publisher").Visible)
            throw new InvalidOperationException("The guide should defer the exact download until step 3.");
        await shot(view, "cleanup-selected-fake");
        await ConfirmSample(() => ClickControl(view, "ReviewQuarantine"), "Move to Quarantine", "cleanup-quarantine");
        if (
            File.Exists(target)
            || !File.ReadAllBytes(Path.Combine(folder, "Quarantine", missing + ".disabled")).SequenceEqual(fake)
            || grid.CurrentRow?.Cells[2].Value?.ToString() != Path.GetFileName(numbered)
        )
            throw new InvalidOperationException(
                "Quarantine must preserve the sample and advance to its next suggestion."
            );
        await ConfirmSample(() => ClickControl(view, "ReviewAction"), "Rename", "cleanup-rename-confirm");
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
        await shot(view, "cleanup-applied");
    }
}
