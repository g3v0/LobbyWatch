using LobbyWatch;

internal sealed partial class SettingsForm
{
    readonly MapCatalogs? catalogPreferences;

    internal Form CompareDefaults()
    {
        var rows = SettingsComparison.Differences(ReadEditedSettings(), catalogPreferences);
        var dialog = new Form
        {
            Name = "SettingsDifferences",
            Text = "Differences from defaults",
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new(800, 510),
            MinimumSize = new(650, 380),
            Font = AppTheme.Body,
            Padding = new(18),
            ShowInTaskbar = false,
        };
        var title = AppTheme.Label(
            rows.Count switch
            {
                0 => "All settings match the shipped defaults",
                1 => "1 difference from defaults",
                _ => $"{rows.Count} differences from defaults",
            },
            AppTheme.Brand
        );
        title.AutoSize = true;
        var info = AppTheme.Label(
            "Includes unsaved edits. Close this window to keep editing.",
            AppTheme.Body,
            AppTheme.Muted
        );
        info.AutoSize = true;
        info.Margin = new(3, 4, 0, 14);
        var grid = CatalogWorkspace.Grid(
            "DifferenceGrid",
            new System.ComponentModel.BindingList<SettingDifference>(rows),
            ("Section", "Section", 95),
            ("Setting", "Setting", 170),
            ("Current", "Your choice", 175),
            ("Default", "Shipped default", 140)
        );
        foreach (DataGridViewColumn column in grid.Columns)
            column.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        ControlHelp.SetGridDetail(grid, (i, _) =>
            i < 0 || i >= rows.Count
                ? null
                : $"{rows[i].Setting}\nYour choice   {rows[i].Current}\nShipped default   {rows[i].Default}"
        );
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        grid.RowTemplate.MinimumHeight = AppTheme.Body.Height * 2;
        grid.Columns["Current"]!.DefaultCellStyle.Font = AppTheme.Strong;
        grid.Columns["Current"]!.DefaultCellStyle.ForeColor = AppTheme.Info;
        var close = new WardButton
        {
            Text = "Close",
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            Margin = new(0, 14, 0, 0),
            DialogResult = DialogResult.Cancel,
        };
        dialog.CancelButton = close;
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 4,
            ColumnCount = 1,
        };
        panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.Percent, 100));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.Controls.Add(title, 0, 0);
        panel.Controls.Add(info, 0, 1);
        panel.Controls.Add(grid, 0, 2);
        panel.Controls.Add(close, 0, 3);
        dialog.Controls.Add(panel);
        AppTheme.Window(dialog);
        AppTheme.Apply(dialog);
        return dialog;
    }

    Control BuildSettingsHeader()
    {
        var row = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            Margin = new(0, 0, 0, 12),
        };
        row.ColumnStyles.Add(new(SizeType.AutoSize));
        row.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 2; i < 6; i++)
            row.ColumnStyles.Add(new(SizeType.AutoSize));
        var title = AppTheme.Label("Settings", AppTheme.Brand);
        title.AutoSize = true;
        title.Margin = new(0, 0, 18, 0);
        var search = new TextBox
        {
            Name = "FindSetting",
            AccessibleName = "Find a setting",
            PlaceholderText = "Find   Ctrl+F",
        };
        var count = AppTheme.Label("", AppTheme.Small, AppTheme.Muted);
        count.Dock = DockStyle.None;
        count.Anchor = AnchorStyles.Left;
        count.Size = TextRenderer.MeasureText("No matches  ", count.Font);
        count.TextAlign = ContentAlignment.MiddleCenter;
        count.AccessibleRole = AccessibleRole.StatusBar;
        var find = new WardButton
        {
            Name = "NextSetting",
            Text = "Find next",
            AutoSize = true,
            Enabled = false,
            Anchor = AnchorStyles.Left,
        };
        var setup = new WardButton
        {
            Name = "RunSetup",
            Text = "Run setup…",
            Symbol = WardIcon.Guard,
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            Margin = new(12, 0, 0, 0),
        };
        setup.Click += (_, _) =>
        {
            using var wizard = new SetupWizard(ReadEditedSettings(), firstRun: false);
            if (wizard.ShowDialog(this) == DialogResult.OK)
                UseSetup(wizard.Choices);
        };
        ControlHelp.Set(
            setup,
            "Run setup again",
            "Review monitoring, your map folder and in-game displays. Use choices returns to this draft."
        );
        ControlHelp.Set(
            find,
            "Find the next setting",
            "Search the setting name or one of its options. Press Enter to go to a match or F3 to advance."
        );
        row.Controls.Add(title, 0, 0);
        row.Controls.Add(AppTheme.ClearableSearchField(search, "ClearSettingSearch"), 1, 0);
        row.Controls.Add(count, 2, 0);
        row.Controls.Add(find, 3, 0);
        var compare = new WardButton
        {
            Name = "CompareDefaults",
            Text = "Compare defaults…",
            AutoSize = true,
            Anchor = AnchorStyles.Right,
        };
        compare.Click += (_, _) =>
        {
            using var dialog = CompareDefaults();
            dialog.ShowDialog(this);
        };
        ControlHelp.Set(
            compare,
            "Show differences from defaults",
            "Compare your current choices, including unsaved edits, with a new profile."
        );
        row.Controls.Add(compare, 4, 0);
        row.Controls.Add(setup, 5, 0);

        Control[] results = [];
        int index = -1;
        search.TextChanged += (_, _) =>
        {
            var terms = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            results =
                terms.Length == 0
                    ? []
                    : editors
                        .Keys.Where(field =>
                        {
                            string text =
                                field.AccessibleName
                                + " "
                                + field.Name
                                + " "
                                + (
                                    field switch
                                    {
                                        CheckBox => field.Text,
                                        WardComboBox choices => string.Join(" ", choices.Items.Cast<object>()),
                                        _ => "",
                                    }
                                );
                            return terms.All(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));
                        })
                        .ToArray();
            index = -1;
            HighlightSetting(null);
            find.Enabled = results.Length != 0;
            count.Text =
                terms.Length == 0
                    ? ""
                    : results.Length switch
                    {
                        0 => "No matches",
                        1 => "1 match",
                        _ => $"{results.Length} matches",
                    };
        };
        void Jump()
        {
            if (results.Length == 0)
                return;
            index = (index + 1) % results.Length;
            RevealSetting(results[index]);
            count.Text = $"{index + 1} of {results.Length}";
        }
        find.Click += (_, _) => Jump();
        tabs.SelectedIndexChanged += (_, _) => HighlightSetting(null);
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
                e.IsInputKey = true;
        };
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyData == (Keys.Control | Keys.F))
            {
                search.Focus();
                search.SelectAll();
                e.SuppressKeyPress = true;
            }
            else if (e.KeyData == Keys.F3 || search.Focused && e.KeyCode == Keys.Enter)
            {
                Jump();
                e.SuppressKeyPress = true;
            }
        };
        return row;
    }

    void UseSetup(Settings choices)
    {
        monitoring.Checked = choices.MonitoringEnabled;
        mapFolder.Text = choices.MapsFolder;
        mapUpdates.Checked = choices.Presentation.OfferMapUpdates;
        roomAnnotations.Checked = choices.Presentation.JoinedLobbyAnnotations;
        hudShortcut.Checked = choices.Presentation.HudShortcut;
        postGame.Checked = choices.Presentation.PostGameReview;
    }

    void ConfirmReset()
    {
        if (tabs.SelectedTab is not { } page)
            return;
        using var dialog = ResetPrompt(page);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            ResetPage(page);
    }

    internal Form ResetPrompt(TabPage page)
    {
        string impact =
            page == generalPage
                ? "Monitoring will turn on. This can enable game memory and local map checks. Window, player and match preferences will return to their defaults."
            : page == mapsPage
                ? "The default download folder and automatic game detection will replace custom paths. Startup offers will turn off."
            : page == updatesPage
                ? "Daily stable app checks will turn on. Updating or rolling back from Settings will restart LobbyWatch. Catalog subscriptions stay as they are."
            : page == observationPage
                ? "This enables menu, local file and game memory checks. LobbyWatch will connect without asking when monitoring is on."
            : page == displaysPage
                ? "The desktop badge will stop appearing automatically. Placement and opacity will return to their defaults."
            : page == gamePage
                ? "Lobby icons, joined-lobby annotations and the HUD shortcut will turn on. Automatic host warnings will turn off."
            : "Custom labels, colors, tray notifications and sounds will return to their defaults.";
        var dialog = new Form
        {
            Text = "LobbyWatch · Reset settings",
            Name = "ResetSettingsPrompt",
            AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new(96, 96),
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        AppTheme.Window(dialog);
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new(20),
        };
        void Line(string text, Font font, Color color) =>
            layout.Controls.Add(
                new Label
                {
                    Text = text,
                    AutoSize = true,
                    Font = font,
                    ForeColor = color,
                    MaximumSize = new(450, 0),
                    Margin = new(0, 0, 0, 12),
                }
            );
        Line($"Reset {page.Text}?", AppTheme.Brand, AppTheme.Ink);
        Line(impact, AppTheme.Body, AppTheme.Ink);
        Line(
            "Only this page’s draft will change. Apply or Save to keep it. Your notes, history and files stay intact.",
            AppTheme.Body,
            AppTheme.Muted
        );
        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            Margin = Padding.Empty,
        };
        var cancel = new WardButton
        {
            Text = "Cancel",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
        };
        var reset = new WardButton
        {
            Name = "ConfirmReset",
            Text = "Reset page",
            AutoSize = true,
            DialogResult = DialogResult.OK,
        };
        AppTheme.Button(reset, primary: true);
        actions.Controls.AddRange([cancel, reset]);
        layout.Controls.Add(actions);
        dialog.Controls.Add(layout);
        AppTheme.Apply(dialog);
        dialog.CancelButton = dialog.AcceptButton = cancel;
        dialog.ActiveControl = cancel;
        return dialog;
    }

    // Write the same editors used for manual changes. Their saved baselines,
    // validation and per-tab indicators stay intact until Apply succeeds.
    void ResetPage(TabPage page)
    {
        var defaults = new Settings();
        var p = defaults.Presentation;
        if (page == generalPage)
        {
            monitoring.Checked = defaults.MonitoringEnabled;
            minimizeBehavior.SelectedIndex = p.MinimizeToTray ? 1 : 0;
            closeBehavior.SelectedIndex = p.CloseToTray ? 1 : 0;
            mainTop.Checked = p.MainAlwaysOnTop;
            playerStyle.SelectedIndex = (int)p.BattleTagStyle;
            postGame.Checked = p.PostGameReview;
            reviewTop.Checked = p.ReviewAlwaysOnTop;
            localSkill.Checked = p.LocalSkill;
        }
        else if (page == mapsPage)
        {
            mapFolder.Text = defaults.MapsFolder;
            gamePath.Text = defaults.GameExecutable;
            mapLocations.Checked = p.ShowMapLocationCount;
            playedTime.SelectedIndex = (int)p.PlayedTime;
            latestSelection.Checked = p.OnlyLatestSelected;
            splitSearch.Checked = p.SplitLocalMapSearch;
            mapArtwork.SelectedIndex = (int)p.MapArtwork;
            mapUpdates.Checked = p.OfferMapUpdates;
        }
        else if (page == updatesPage)
        {
            appFrequency.SelectedItem = defaults.AppSchedule;
            updateChannel.SelectedIndex = 0;
            restartUpdatedApp.Checked = defaults.RestartAfterUpdate;
        }
        else if (page == gamePage)
        {
            lobbyRows.SelectedIndex = (int)p.LobbyRows;
            LoadHostWarnings(p.HostWarnings);
            roomAnnotations.Checked = p.JoinedLobbyAnnotations;
            hudShortcut.Checked = p.HudShortcut;
            hudShowsCard.Checked = p.HudShowsCard;
        }
        else if (page == displaysPage)
        {
            StopPreview();
            badgeMode.SelectedIndex = (int)p.BadgeMode;
            duration.Value = p.DurationSeconds;
            monitor.SelectedIndex = p.MonitorIndex;
            corner.SelectedItem = corner.Items.Cast<CornerChoice>().First(c => c.Value == p.Corner);
            opacity.Value = (decimal)p.Opacity * 100;
        }
        else if (page == categoryPage)
        {
            foreach (var (category, editor) in categories)
            {
                var style = p.Style(category);
                editor.Label.Text = style.Label;
                editor.ColorRgb = style.ColorRgb;
                PaintColor(editor);
                UpdateEditor(editor.Color);
                editor.Tray.Checked = style.TrayEnabled;
                editor.Sound.Checked = style.SoundEnabled;
            }
        }
        else if (page == observationPage)
            observationPage.Restore(defaults.Observation);
        if (!apply.Enabled)
            ShowChangeStatus("Page defaults restored");
    }
}
