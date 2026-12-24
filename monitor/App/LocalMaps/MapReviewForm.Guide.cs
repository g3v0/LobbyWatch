using LobbyWatch;

internal sealed partial class MapReviewForm
{
    readonly MapReviewProgress progress;

    internal void OpenCategory(Category category, bool cleanup, Entry? selected = null)
    {
        if (!cleanup)
        {
            Choose(category);
            // Before the dialog loads the bound list can exist without native grid rows.
            if (selected != null)
            {
                Load += (_, _) =>
                {
                    int index = rows.ToList().FindIndex(row => EntryKey(row) == EntryKey(selected));
                    if (index >= 0 && index < grid.RowCount)
                        grid.CurrentCell = grid.Rows[index].Cells[0];
                };
            }
            return;
        }
        if (Cleanup.All(c => Pending(c) == 0))
            progress.ReviewAgain();
        StartStep(Category.Flagged);
    }

    readonly TableLayoutPanel guideBar = new()
    {
        AutoSize = true,
        Dock = DockStyle.Fill,
        Margin = new(0, 1, 0, 3),
    };
    readonly Label totals = AppTheme.Label("", AppTheme.Body, AppTheme.Muted);
    readonly WardButton guide = new() { Name = "ReviewGuide", AutoSize = true };
    readonly WardButton skip = new()
    {
        Name = "ReviewSkip",
        Text = "Skip",
        AutoSize = true,
    };
    readonly WardButton errors = new() { Name = "ReviewUnreadable", AutoSize = true };
    readonly WardButton download = new()
    {
        Name = "ReviewDownload",
        Text = "Check download…",
        AutoSize = true,
    };
    readonly FlowLayoutPanel steps = new()
    {
        AutoSize = true,
        Dock = DockStyle.Fill,
        Margin = new(0, 2, 0, 6),
    };
    readonly Dictionary<Category, WardButton> stepButtons = [];
    static readonly Category[] Cleanup = [Category.Flagged, Category.Names, Category.Missing];
    int unreadable,
        unknown,
        pendingHashes,
        verified,
        nameCount;
    bool guiding,
        finished;

    Control CleanupSteps()
    {
        foreach (var category in Cleanup)
        {
            var button = new WardButton { Name = "Step" + category, AutoSize = true };
            button.Click += (_, _) => StartStep(category);
            steps.Controls.Add(button);
            stepButtons.Add(category, button);
        }
        var browse = new WardButton
        {
            Name = "ReviewBrowse",
            Text = "All files",
            AutoSize = true,
        };
        browse.Click += (_, _) => Choose(Category.All);
        steps.Controls.Add(browse);
        ControlHelp.Set(
            browse,
            "All files",
            "Return to the full folder results. You can resume cleanup in this window."
        );
        var catalog = new WardButton
        {
            Name = "ReviewBrowseCatalog",
            Text = "Browse catalog",
            AutoSize = true,
        };
        catalog.Click += (_, _) => Choose(Category.Catalog);
        steps.Controls.Add(catalog);
        ControlHelp.Set(
            catalog,
            "Browse catalog",
            "Look for other missing releases, including maps without a matching warning."
        );
        return steps;
    }

    int Pending(Category category) =>
        category switch
        {
            Category.Flagged => flaggedCount - progress.Skipped,
            Category.Names => nameCount - progress.SkippedNames,
            Category.Missing => progress.Missing.Count - progress.SkippedDownloads,
            _ => 0,
        };

    void StartStep(Category category)
    {
        if (busy)
            return;
        if (!guiding && simple)
            expanded = false;
        finished = false;
        guiding = true;
        View = category;
        catalogFilter.Clear();
        sortColumn = 0;
        descending = false;
        Bind(advance: true);
        grid.Focus();
    }

    // A move can free a publisher name. A newly checked copy can satisfy a
    // download under any filename. Always use the counts from the latest check.
    void AdvanceStep()
    {
        if (Pending(View) > 0)
            return;
        foreach (var category in Cleanup)
        {
            if (Pending(category) == 0)
                continue;
            View = category;
            sortColumn = 0;
            descending = false;
            return;
        }
        EndGuide();
    }

    bool Skipped(Entry entry) =>
        entry.Item is { } item ? progress.WasSkipped(item) : entry.Offer is { } offer && progress.WasSkipped(offer);

    // File actions grow to the left. Finish review and Close stay in place.
    Control ReviewFooter()
    {
        var row = new TableLayoutPanel
        {
            ColumnCount = 7,
            RowCount = 1,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new(0, 5, 0, 0),
        };
        row.ColumnStyles.Add(new(SizeType.Percent, 100));
        recheck.Anchor = AnchorStyles.Left;
        row.Controls.Add(recheck, 0, 0);
        foreach (var button in new[] { quarantine, action, moveAll, skip, guide, close })
        {
            row.ColumnStyles.Add(new(SizeType.AutoSize));
            button.Anchor = AnchorStyles.Right;
            row.Controls.Add(button, row.ColumnStyles.Count - 1, 0);
        }
        return row;
    }

    Control ReviewBar()
    {
        guideBar.ColumnCount = 2;
        guideBar.ColumnStyles.Add(new(SizeType.Percent, 100));
        totals.Name = "ReviewTotals";
        totals.AutoSize = false;
        totals.AutoEllipsis = true;
        totals.Dock = DockStyle.Fill;
        totals.TextAlign = ContentAlignment.MiddleLeft;
        totals.MinimumSize = new(0, AppTheme.Body.Height + 6);
        guideBar.Controls.Add(totals, 0, 0);
        guideBar.ColumnStyles.Add(new(SizeType.AutoSize));
        errors.Anchor = AnchorStyles.Right;
        errors.Margin = new(4, 0, 0, 0);
        guideBar.Controls.Add(errors, 1, 0);
        errors.Click += (_, _) => Choose(Category.Errors);
        download.Click += async (_, _) => await CheckDownload();
        ControlHelp.Set(
            download,
            "Check downloads",
            "Choose saved maps to match against the checked releases by publisher hash. Without checkmarks, choose one file for the current row. Existing files stay in place."
        );
        guide.Click += (_, _) =>
        {
            if (busy)
                return;
            if (guiding || flaggedCount + nameCount + progress.Missing.Count == 0)
            {
                EndGuide();
                ShowEntry();
                return;
            }
            if (Cleanup.All(c => Pending(c) == 0))
                progress.ReviewAgain();
            StartStep(Category.Flagged);
        };
        skip.Click += (_, _) =>
        {
            if (busy || !guiding || Selected is not { } row)
                return;
            void Skip(Entry entry)
            {
                if (entry.Item is { } item)
                    progress.Skip(item);
                else if (entry.Offer is { } offer)
                    progress.Skip(offer);
            }
            if (marked.Count == 0)
                Skip(row);
            else
                foreach (var entry in MarkedRows())
                    Skip(entry);
            marked.Clear();
            if (Pending(View) == 0)
                Bind(advance: true);
            else
            {
                eligibleCount = rows.Count(CanMark);
                grid.InvalidateColumn(pick.Index);
                SelectPending(grid.CurrentCellAddress.Y + 1);
                ShowEntry();
            }
            if (!finished)
                grid.Focus();
        };
        ControlHelp.Set(
            skip,
            "Skip suggestions",
            "Leave the checked maps unchanged, or skip just the current row when nothing is checked. Skips last only while this review is open."
        );
        ControlHelp.Set(
            errors,
            "Files that could not be checked",
            "Show check errors. Unreadable files are not verified."
        );
        return guideBar;
    }

    void UpdateReviewBar()
    {
        guideBar.Enabled = download.Enabled = guide.Enabled = !busy;
        headingLabel.Text =
            startupUpdates ? "Map updates"
            : guiding ? "Cleanup"
            : finished ? "Review summary"
            : "Folder check";
        guideBar.SetVisible(View != Category.Catalog || finished);
        catalogSearch.SetVisible(View == Category.Catalog && !finished);
        filters.SetVisible(!startupUpdates && !guiding);
        steps.SetVisible(guiding);
        steps.Enabled = !busy;
        UpdateSelectionTools();
        download.Text = marked.Count > 0 ? "Check downloads…" : "Check download…";
        download.SetVisible(
            !finished
                && (
                    !guiding && (!simple || View is Category.Catalog or Category.Downloads || downloadTarget != null)
                    || View == Category.Missing
                    || marked.Count == 0 && Selected?.Item?.Replacement is { Release: null, Url.Length: > 0 }
                )
        );
        if (startupUpdates)
        {
            errors.SetVisible(false);
            skip.SetVisible(false);
            guide.SetVisible(false);
            totals.Text = "Check a saved download before adding it to your maps.";
            return;
        }
        int suggestions = flaggedCount + nameCount + progress.Missing.Count;
        int left = Cleanup.Sum(Pending);
        if (guiding)
        {
            foreach (var (category, button) in stepButtons)
            {
                string label = category switch
                {
                    Category.Flagged => "1. Flagged files",
                    Category.Names => "2. Restore names",
                    _ => "3. Missing maps",
                };
                button.Text = $"{label} ({Pending(category):N0})";
                button.Selected = View == category;
                button.Enabled = Pending(category) > 0;
            }
        }
        errors.Text = $"Couldn’t check {unreadable:N0}";
        errors.SetVisible(unreadable > 0 && !guiding && !finished);
        errors.ForeColor = AppTheme.Warning;
        skip.SetVisible(guiding);
        skip.Text = marked.Count > 0 ? $"Skip ({marked.Count:N0})" : "Skip";
        skip.Enabled = !busy && guiding && (marked.Count > 0 || Selected is { } row && !Skipped(row));
        guide.Text =
            guiding ? "Finish review"
            : suggestions == 0 ? "Summary"
            : left == 0 ? "Review again"
            : left < suggestions ? "Resume cleanup"
            : "Guided cleanup";
        guide.SetVisible(!finished || suggestions > 0);
        ControlHelp.Set(
            guide,
            guide.Text,
            guiding || suggestions == 0
                ? "Show changes, unresolved warnings and files still needing a check."
                : "Review flagged files, restore verified filenames and get missing official maps. Check several maps to confirm them together."
        );
        totals.Text =
            guiding ? $"{Pending(View):N0} left   ·   {progress.Changed:N0} changed"
            : finished ? $"{flaggedCount:N0} still flagged"
            : (
                progress.Missing.Count > 0 ? $"{progress.Missing.Count:N0} missing   ·   "
                : flaggedCount == 0 ? "None flagged   ·   "
                : ""
            )
                + $"{verified:N0} official   ·   {unknown:N0} unknown"
                + (pendingHashes > 0 ? $" ({pendingHashes:N0} pending)" : "");
        totals.AccessibleName = totals.Text;
        ControlHelp.SetDetail(totals, totals.Text + Environment.NewLine + review.Root);
        if (!busy)
            close.Text = finished ? "Done" : "Close";
    }

    void SelectPending(int start)
    {
        for (int offset = 0; offset < rows.Count; offset++)
        {
            int i = (Math.Max(0, start) + offset) % rows.Count;
            if (Skipped(rows[i]))
                continue;
            grid.CurrentCell = grid.Rows[i].Cells[0];
            return;
        }
    }

    void EndGuide()
    {
        marked.Clear();
        guiding = false;
        finished = true;
    }

    IEnumerable<EvidenceBlock> Summary()
    {
        yield return new EvidenceTitle("Checked folder", review.Root);
        yield return new EvidenceField(
            "Files checked",
            $"{review.Files.Count - unreadable:N0} of {review.Files.Count:N0}",
            Note: $"{verified:N0} official · {unknown:N0} unknown · {pendingHashes:N0} awaiting a release hash"
        );
        yield return new EvidenceField(
            "Changes",
            $"{progress.Recycled:N0} recycled · {progress.Quarantined:N0} quarantined · "
                + $"{progress.Renamed:N0} renamed · {progress.Archived:N0} archived · {progress.Imported:N0} added"
        );
        if (progress.Quarantined > 0)
            yield return new EvidenceField(
                "Quarantine",
                Path.Combine(review.Root, "Quarantine"),
                true,
                Note: "To restore a file, move it back and remove the final .disabled extension."
            );
        foreach (var reason in batchErrors.Values)
            yield return new EvidenceField("Last batch", reason, Tone: AppTheme.Warning.ToArgb());
        if (unreadable > 0)
            yield return new EvidenceField(
                "Couldn’t check",
                unreadable == 1 ? "1 file" : $"{unreadable:N0} files",
                Tone: AppTheme.Warning.ToArgb(),
                Note: "Review check errors before trusting this folder."
            );
        yield return new EvidenceField(
            "Still flagged",
            $"{flaggedCount:N0} · {progress.Skipped:N0} skipped",
            Note: flaggedCount > 0
                ? "Skipped files were left in place. You can review them again."
                : "No current warnings. Unknown files may still need verification."
        );
        yield return new EvidenceField(
            "Official names",
            $"{review.Files.Count(f => f.Finding == MapReviewFinding.Rename):N0} available · "
                + $"{review.Files.Count(f => f.Finding == MapReviewFinding.NameTaken):N0} already taken · {progress.SkippedNames:N0} skipped"
        );
        string copies =
            progress.Missing.Count == 1 ? "1 official copy" : $"{progress.Missing.Count:N0} official copies";
        yield return new EvidenceField(
            "Missing maps",
            $"{copies} · {progress.SkippedDownloads:N0} skipped",
            Note: progress.Missing.Count > 0 ? "Choose More views → Missing maps to get the listed releases." : ""
        );
        if (advancedMode)
        {
            yield return new EvidenceTitle("Suggestions by type", "A file can appear in more than one view.");
            yield return new EvidenceField("Identical copies", $"{Count(Category.Copies):N0}");
            yield return new EvidenceField(
                "Older releases",
                $"{Count(Category.Older):N0}",
                Note: "Choose Older to preview the files and destinations."
            );
        }
    }
}
