using System.Diagnostics;
using LobbyWatch;
using static LobbyWatch.MapReviewFinding;

internal sealed partial class MapReviewForm
{
    internal bool ConfirmArchive(List<MapReviewItem> targets) =>
        Confirm(
            "Which older files should move?",
            "Move selected",
            [
                new EvidenceField("Move to", Path.Combine(review.Root, "older"), true),
                new EvidenceText(
                    "Only checked files will move. Subfolders stay intact and existing files won’t be replaced."
                ),
            ],
            archive: targets
        )
        && targets.Count > 0;

    Control ArchivePicker(Form dialog, List<MapReviewItem> archive, WardButton confirm)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
        };
        panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.Percent, 100));
        var tools = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        var all = new WardButton
        {
            Name = "ArchiveAll",
            Text = "Select all",
            AutoSize = true,
        };
        var clear = new WardButton
        {
            Name = "ArchiveClear",
            Text = "Clear all",
            AutoSize = true,
        };
        var total = AppTheme.Label("", AppTheme.Strong, AppTheme.Info);
        total.Name = "ArchiveCount";
        total.AutoSize = true;
        total.Anchor = AnchorStyles.Left;
        total.Margin = new(12, 0, 0, 0);
        tools.Controls.AddRange([all, clear]);
        var choices = new CheckedListBox
        {
            Name = "ArchiveFiles",
            AccessibleName = "Files to move to older",
            CheckOnClick = true,
            HorizontalScrollbar = true,
            IntegralHeight = false,
            Dock = DockStyle.Fill,
            BackColor = AppTheme.Surface,
            ForeColor = AppTheme.Ink,
            BorderStyle = BorderStyle.FixedSingle,
            Font = AppTheme.Body,
        };
        // Keep a single index order for display, selection and the confirmed operations.
        var numeric = StringComparer.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering
        );
        var ordered = archive
            .OrderBy(f => f.Older!.Family, numeric)
            .ThenBy(f => f.Older!.Version, numeric)
            .ThenBy(f => f.Map.Path, numeric)
            .ToArray();
        foreach (var file in ordered)
            choices.Items.Add(
                $"{file.Older!.Family} {file.Older.Version}   ·   {Path.GetRelativePath(review.Root, file.Map.Path)}",
                true
            );

        int selected = ordered.Length;
        void ShowCount()
        {
            total.Text = $"{selected:N0} of {ordered.Length:N0} selected";
            confirm.Text = $"Move selected ({selected:N0})";
            confirm.Enabled = selected > 0;
        }
        ShowCount();
        bool updating = false;
        choices.ItemCheck += (_, e) =>
        {
            if (e.NewValue == e.CurrentValue)
                return;
            selected += e.NewValue == CheckState.Checked ? 1 : -1;
            if (!updating)
                ShowCount();
        };
        void SelectFiles(Func<MapReviewItem, bool> include)
        {
            updating = true;
            choices.BeginUpdate();
            try
            {
                int first = -1;
                for (int i = 0; i < ordered.Length; i++)
                {
                    bool check = include(ordered[i]);
                    if (check && first < 0)
                        first = i;
                    if (choices.GetItemChecked(i) != check)
                        choices.SetItemChecked(i, check);
                }
                if (first >= 0)
                    choices.TopIndex = first;
            }
            finally
            {
                choices.EndUpdate();
                updating = false;
                ShowCount();
            }
        }
        all.Click += (_, _) => SelectFiles(_ => true);
        clear.Click += (_, _) => SelectFiles(_ => false);
        var families = ordered.Select(f => f.Older!.Family).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (families.Length > 1)
        {
            var series = new WardComboBox
            {
                Name = "ArchiveSeries",
                AccessibleName = "Select only one map series",
                Width = 205,
                Anchor = AnchorStyles.Left,
            };
            series.Items.Add("Select one series…");
            series.Items.AddRange(families);
            series.SelectedIndex = 0;
            series.ChosenChanged += (_, _) =>
            {
                if (series.ChosenIndex <= 0)
                    return;
                string family = families[series.ChosenIndex - 1];
                SelectFiles(f => f.Older!.Family.Equals(family, StringComparison.OrdinalIgnoreCase));
                series.SelectedIndex = 0;
            };
            tools.Controls.Add(series);
        }
        tools.Controls.Add(total);
        panel.Controls.Add(tools, 0, 0);
        panel.Controls.Add(choices, 0, 1);
        dialog.FormClosing += (_, _) =>
        {
            if (dialog.DialogResult != DialogResult.OK)
                return;
            archive.Clear();
            foreach (int index in choices.CheckedIndices)
                archive.Add(ordered[index]);
        };
        return panel;
    }

    bool Confirm(
        string title,
        string verb,
        IEnumerable<EvidenceBlock> facts,
        bool afterMove = false,
        List<MapReviewItem>? archive = null,
        IReadOnlyList<IEnumerable<EvidenceBlock>>? changes = null
    )
    {
        using var dialog = new Form
        {
            Name = "ReviewConfirmation",
            Text = afterMove ? "LobbyWatch · " + title : "LobbyWatch · Confirm",
            StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false,
            MinimizeBox = false,
            MaximizeBox = false,
        };
        AppTheme.Window(dialog);
        dialog.ClientSize = new(
            700,
            archive == null ? 320
                : archive.Count > 5 ? 500
                : 380
        );
        dialog.MinimumSize = dialog.Size;
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new(18, 14, 18, 12),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        var question = AppTheme.Label(title, AppTheme.Brand);
        question.AutoSize = true;
        question.Margin = new(0, 0, 0, 10);
        layout.Controls.Add(question, 0, 0);
        var scroll = new WardScrollPanel
        {
            AutoScroll = true,
            Dock = DockStyle.Fill,
            BackColor = AppTheme.Surface,
        };
        var body = new WardEvidence
        {
            Name = "ReviewFacts",
            Dock = DockStyle.Top,
            Compact = true,
            AlignFieldLabels = true,
        };
        scroll.Controls.Add(body);
        layout.Controls.Add(WardScrollTrack.Wrap(scroll), 0, 1);
        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            Margin = new(0, 10, 0, 0),
        };
        var cancel = new WardButton
        {
            Name = "ReviewCancel",
            Text = afterMove ? "Skip download" : "Cancel",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
        };
        var confirm = new WardButton
        {
            Name = "ReviewConfirm",
            Text = verb,
            AutoSize = true,
            DialogResult = DialogResult.OK,
        };
        // Bound the height and number of copy controls in a Select all preview.
        // Paging only changes the visible facts, never the scope of the confirmation.
        const int pageSize = 10;
        int first = 0;
        void ShowPage()
        {
            scroll.AutoScrollPosition = Point.Empty;
            body.SetDocument(
                changes == null ? facts : facts.Concat(changes.Skip(first).Take(pageSize).SelectMany(blocks => blocks))
            );
            body.AccessibleName = body.PlainText();
        }
        if (changes is { Count: > pageSize })
        {
            var back = new WardButton
            {
                Name = "PreviewBack",
                Text = "←",
                AccessibleName = "Previous page",
                AutoSize = true,
                Enabled = false,
            };
            var forward = new WardButton
            {
                Name = "PreviewNext",
                Text = "→",
                AccessibleName = "Next page",
                AutoSize = true,
            };
            var page = AppTheme.Label("", AppTheme.Strong);
            page.Anchor = AnchorStyles.Left;
            page.AutoSize = true;
            void Navigate(int start)
            {
                first = start;
                back.Enabled = first > 0;
                forward.Enabled = first + pageSize < changes.Count;
                page.Text =
                    first + 1 == changes.Count
                        ? $"{changes.Count:N0} of {changes.Count:N0}"
                        : $"{first + 1:N0}–{Math.Min(first + pageSize, changes.Count):N0} of {changes.Count:N0}";
                ShowPage();
            }
            back.Click += (_, _) => Navigate(first - pageSize);
            forward.Click += (_, _) => Navigate(first + pageSize);
            actions.Controls.AddRange([back, page, forward]);
            dialog.Load += (_, _) => Navigate(0);
        }
        actions.Controls.AddRange([cancel, confirm]);
        if (archive != null)
        {
            layout.RowStyles[1].SizeType = SizeType.Absolute;
            layout.RowStyles[1].Height = 130;
            layout.RowStyles[2].SizeType = SizeType.Percent;
            layout.RowStyles[2].Height = 100;
            layout.Controls.Add(ArchivePicker(dialog, archive, confirm), 0, 2);
        }
        layout.Controls.Add(actions, 0, 3);
        dialog.Controls.Add(layout);
        AppTheme.Apply(dialog);
        bool destructiveConfirm =
            verb.StartsWith("Recycle", StringComparison.OrdinalIgnoreCase)
            || verb.Contains("Recycle Bin", StringComparison.OrdinalIgnoreCase);
        AppTheme.Button(confirm, primary: !destructiveConfirm, danger: destructiveConfirm);
        ShowPage();
        dialog.Load += (_, _) =>
        {
            int growth = body.Height - scroll.ClientSize.Height + dialog.LogicalToDeviceUnits(10);
            int limit = Math.Min(
                dialog.LogicalToDeviceUnits(520),
                Screen.FromControl(this).WorkingArea.Height - dialog.LogicalToDeviceUnits(60)
            );
            if (growth > 0 && limit > dialog.Height)
                dialog.Height = Math.Min(dialog.Height + growth, limit);
        };
        dialog.AccessibleName = title;
        dialog.CancelButton = dialog.AcceptButton = cancel;
        dialog.ActiveControl = cancel;
        return dialog.ShowDialog(this) == DialogResult.OK;
    }

    void OpenPublisher(
        string url,
        bool direct,
        OfficialRelease? release,
        bool collision = false,
        MapReviewItem? moved = null
    )
    {
        if (
            !Uri.TryCreate(url, UriKind.Absolute, out var address)
            || address.Scheme != Uri.UriSchemeHttps
            || address.UserInfo.Length != 0
        )
            return;
        var facts = new List<EvidenceBlock>();
        if (moved != null)
        {
            string result = moved.Finding == Review ? "Moved fake copy to Recycle Bin" : "Moved file to Recycle Bin";
            facts.Add(
                new EvidenceBadge(result, AppTheme.Good.ToArgb(), WardIcon.Check, MapFileNames.Leaf(moved.Map.Path))
            );
        }
        if (release != null)
        {
            facts.Add(new EvidenceTitle($"Official {release.Version}   ·   {address.Host}"));
            facts.Add(new EvidenceField(direct ? "Download" : "Release file", release.Name));
        }
        else
            facts.Add(new EvidenceField("Website", address.Host));
        facts.Add(new EvidenceField("Link", url, true));
        if (release != null)
            facts.Add(new EvidenceField("SHA-256", release.Sha256, true));
        if (collision)
            facts.Add(new EvidenceText(CollisionHint));
        facts.Add(new EvidenceField("Map folder", review.Root, true));
        bool hive = HiveMapBrowser.Supports(address);
        facts.Add(
            new EvidenceText(
                hive
                    ? "Hive opens in LobbyWatch. Download a map there to check it before adding it to this folder. If Hive doesn’t load, use Open in browser."
                    : "Your browser will open. Save the map in Downloads, then choose Check download… here. "
                        + "If you saved it in this folder, use Re-check folder."
            )
        );
        string question =
            !direct ? "Open the publisher’s page?"
            : moved != null ? "Download the official copy?"
            : "Open the official download?";
        if (!Confirm(question, hive ? "Open Hive" : "Open in browser", facts, afterMove: moved != null))
            return;
        try
        {
            if (hive)
            {
                using var browser = new HiveMapBrowser(address, service, review, release?.Sha256);
                browser.ShowDialog(this);
                if (browser.InstalledHash is { } hash)
                {
                    progress.FileImported();
                    downloadTarget = hash;
                    // A replacement can be offered in the middle of another action. Let it finish first.
                    BeginInvoke(
                        new Action(async () =>
                        {
                            if (!IsDisposed && !closing.IsCancellationRequested)
                                await Act(recheckOnly: true);
                        })
                    );
                    return;
                }
                downloadTarget = release?.Sha256;
                status.Text = browser.CatalogChanged
                    ? "Saved the Hive download in My catalog. Nothing was copied."
                    : "For a file saved in your browser, choose Check download…";
                return;
            }
            Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
            downloadTarget = release?.Sha256;
            status.Text = "After saving, choose Check download… or Re-check folder.";
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(
                this,
                error.Message,
                "Could not open the browser",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning
            );
        }
    }

    bool ConfirmChange(MapReviewItem item, bool older, string? quarantineTo)
    {
        var title = new EvidenceTitle(MapFileNames.Leaf(item.Map.Path), item.Map.Title);
        var path = new EvidenceField("File", item.Map.Path, true);
        if (older)
            return Confirm(
                "Move this older release?",
                "Move to older",
                [title, path, new EvidenceField("Move to", item.Older!.Destination, true)]
            );
        if (item.Finding == Rename)
            return Confirm(
                "Restore the official filename?",
                "Rename",
                [
                    title,
                    path,
                    new EvidenceField("New name", Path.GetFileName(item.Destination)),
                    new EvidenceText(
                        "Only the filename changes. Contents stay the same and existing files won’t be replaced."
                    ),
                ]
            );
        if (!item.CanRecycle)
            return false;
        var facts = new List<EvidenceBlock>();
        if (item.Finding == KnownCheat)
            facts.Add(
                new EvidenceBadge("Known cheat", AppTheme.Danger.ToArgb(), WardIcon.Warning, item.Reputation!.Detail)
            );
        if (item.Mismatch != null)
            facts.Add(WarningBadge(item.Mismatch));
        if (item.Keep != null)
            facts.Add(new EvidenceText(CompareNames(item.Keep.Path, item.Map.Path)));
        string? keep = item.Keep?.Path ?? item.Replacement?.LocalPath;
        if (quarantineTo != null)
        {
            if (!string.IsNullOrEmpty(keep))
                facts.Add(new EvidenceField("Keep", keep, true));
            facts.Add(new EvidenceField("From", item.Map.Path, true));
            facts.Add(new EvidenceField("Move to", quarantineTo, true));
            facts.Add(
                new EvidenceText(
                    "The .disabled extension keeps this copy out of map lists. To restore it, move it back and remove the final .disabled extension."
                )
            );
            return Confirm("Move this file to Quarantine?", "Move to Quarantine", facts);
        }
        if (!string.IsNullOrEmpty(keep))
            facts.AddRange(FilePair(keep, item.Map.Path));
        else
        {
            facts.Add(title);
            facts.Add(new EvidenceField("Recycle", item.Map.Path, true));
            facts.Add(new EvidenceText("Only this file will move. No replacement will be installed."));
        }
        return Confirm("Move this file to the Recycle Bin?", "Move to Recycle Bin", facts);
    }
}
