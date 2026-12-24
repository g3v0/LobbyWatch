using LobbyWatch;

internal static partial class Program
{
    static void SettingsThemeSmoke(string destination)
    {
        string output = Path.GetFullPath(destination),
            root = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(root);
        int checks = 0;
        var sizes = new List<object>();
        void Check(bool ok, string message)
        {
            if (!ok)
                throw new Exception(message);
            checks++;
        }
        void Picture(Form form, string name)
        {
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(root, name + ".png"));
        }
        try
        {
            Check(
                Application.ColorMode == SystemColorMode.Dark,
                "Native controls opt into application dark mode before any windows open"
            );
            foreach (bool advanced in new[] { false, true })
            foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f })
            {
                var initial = new Settings
                {
                    Observation = new()
                    {
                        MenuTransport = MenuTransportKind.Disabled,
                        ListingIdentityEnabled = false,
                        OpenMapDetectionEnabled = false,
                    },
                };
                initial.Presentation.AdvancedMode = advanced;
                if (advanced)
                    initial.Presentation.Trusted.ColorRgb = "#DDDDDD"; // Wide hex digits must fit too.
                initial.Presentation.Corner = advanced ? DisplayCorner.BottomLeft : DisplayCorner.TopRight;
                using var form = new SettingsForm(initial) { ShowInTaskbar = false };
                form.Show();
                Application.DoEvents();
                // Exercise layout scaling without changing the user's display settings.
                // This is a geometry simulation, not a physical multi-DPI monitor test.
                if (scale != 1)
                {
                    form.Scale(new SizeF(scale, scale));
                    form.PerformLayout();
                }
                var tabs = (TabControl)form.Controls.Find("SettingsTabs", true).Single();
                Check(
                    form.Controls.Find("RunSetup", true).SingleOrDefault() is Button { Visible: true }
                        && form.Controls.Find("ResetPage", true).SingleOrDefault() is Button { Visible: true },
                    "Setup and page reset are available without scrolling in either mode"
                );
                if (!advanced && scale == 1)
                {
                    tabs.SelectedIndex = 3;
                    Application.DoEvents();
                    var page = tabs.SelectedTab!.Controls.OfType<FlowLayoutPanel>().Single();
                    var placement = (WardComboBox)page.Controls.Find("BadgeModeSetting", true).Single();
                    void Wheel(nint handle, Control at, bool insideList = false)
                    {
                        var point = at.PointToScreen(new Point(5, insideList ? at.Height + 8 : 5));
                        SendWindowMessage(
                            handle,
                            0x020A /* WM_MOUSEWHEEL */
                            ,
                            -120 << 16,
                            (point.Y << 16) | (ushort)point.X
                        );
                        Application.DoEvents();
                    }
                    // Displays can now fit without a scrollbar. Exercise wheel
                    // routing with overflow, then restore its actual layout.
                    var normalMinimum = page.AutoScrollMinSize;
                    page.AutoScrollMinSize = new(0, page.ClientSize.Height + 200);
                    page.PerformLayout();
                    placement.Focus();
                    Check(
                        page.VerticalScroll.Visible && page.AutoScrollPosition.Y == 0,
                        "The wheel fixture starts at the top of a scrollable page"
                    );
                    int chosen = placement.ChosenIndex;
                    Wheel(placement.Handle, placement);
                    Check(
                        placement.ChosenIndex == chosen,
                        "A wheel notch on the focused, closed drop-down must keep its choice"
                    );
                    Check(page.AutoScrollPosition.Y < 0, "Wheeling over a closed drop-down scrolls the settings page");
                    page.AutoScrollPosition = Point.Empty;
                    placement.DroppedDown = true;
                    var parts = new ComboParts { Size = System.Runtime.InteropServices.Marshal.SizeOf<ComboParts>() };
                    Check(
                        GetComboBoxInfo(placement.Handle, ref parts) && parts.List != 0,
                        "The open native list is available"
                    );
                    Wheel(parts.List, placement, insideList: true);
                    Wheel(placement.Handle, placement);
                    Check(
                        placement.DroppedDown && placement.ChosenIndex == chosen && placement.SelectedIndex == chosen,
                        "Wheel input on either half of an open drop-down keeps its highlighted and committed choices"
                    );
                    placement.DroppedDown = false;
                    Application.DoEvents();
                    var opacity = (NumericUpDown)page.Controls.Find("DisplayOpacitySetting", true).Single();
                    page.ScrollControlIntoView(opacity);
                    opacity.Focus();
                    decimal value = opacity.Value;
                    Wheel(opacity.Handle, opacity);
                    foreach (Control child in opacity.Controls)
                        Wheel(child.Handle, child);
                    Check(opacity.Value == value, "Wheeling on the numeric field, edit or arrows keeps its value");
                    page.AutoScrollPosition = Point.Empty;
                    page.AutoScrollMinSize = normalMinimum;
                    page.PerformLayout();
                    tabs.SelectedIndex = 0;
                }
                Check(
                    form.Controls.Find("LobbyRowPlacement", true).SingleOrDefault()
                        is ComboBox { SelectedIndex: 0, Items.Count: 3 },
                    "LobbyWatch’s lobby verdict column defaults to before the lobby name and offers two alternatives"
                );
                if (scale == 1)
                    Check(
                        tabs.SelectedTab?.Text == "General"
                            && tabs.TabPages.Cast<TabPage>()
                                .Select(p => p.Text)
                                .SequenceEqual(
                                    advanced
                                        ? new[]
                                        {
                                            "General",
                                            "Maps",
                                            "In game",
                                            "Displays",
                                            "Labels and alerts",
                                            "Updates",
                                            "Monitoring",
                                        }
                                        : new[]
                                        {
                                            "General",
                                            "Maps",
                                            "In game",
                                            "Displays",
                                            "Labels and alerts",
                                            "Updates",
                                        }
                                ),
                        "Common preferences open first and only Advanced adds Monitoring"
                    );
                if (advanced && scale == 1)
                {
                    var observation = tabs.TabPages.Cast<TabPage>().Single(p => p.Text == "Monitoring");
                    var iconTiming =
                        observation.Controls.Find("ListIconPollSetting", true).SingleOrDefault() as NumericUpDown;
                    var hashTiming =
                        observation.Controls.Find("ListingHashPollSetting", true).SingleOrDefault() as NumericUpDown;
                    Check(
                        iconTiming is { Value: 120, Minimum: 60, Maximum: 300 }
                            && hashTiming is { Value: 250, Minimum: 125, Maximum: 1000 },
                        "List icons and advertised hashes have independent intervals and bounds"
                    );
                    var highlightTiming =
                        observation.Controls.Find("HighlightPollSetting", true).SingleOrDefault() as NumericUpDown;
                    var boardTiming =
                        observation.Controls.Find("ScoreboardPollSetting", true).SingleOrDefault() as NumericUpDown;
                    Check(
                        highlightTiming is { Value: 500, Minimum: 250, Maximum: 1500 }
                            && boardTiming is { Value: 2000, Minimum: 250, Maximum: 5000 },
                        "Monitoring exposes independent highlighted-lobby and final-scoreboard intervals with bounded defaults"
                    );
                }
                var save = (Button)form.AcceptButton!;
                var cancel = (Button)form.CancelButton!;
                var apply = (Button)form.Controls.Find("ApplySettings", true).Single();
                var footer = form.Controls.Find("SettingsActions", true).Single();
                string scenario = (advanced ? "advanced" : "normal") + "-" + (int)(scale * 100);
                foreach (bool minimum in new[] { false, true })
                {
                    if (minimum)
                    {
                        form.Size = new(320, 240);
                        Application.DoEvents();
                        Check(
                            form.Width >= form.MinimumSize.Width && form.Height >= form.MinimumSize.Height,
                            scenario + " enforces minimum size"
                        );
                    }
                    for (int index = 0; index < tabs.TabCount; index++)
                    {
                        tabs.SelectedIndex = index;
                        form.PerformLayout();
                        Application.DoEvents();
                        foreach (string action in new[] { "RunSetup", "ResetPage", "ApplySettings", "CompareDefaults" })
                        {
                            var command = form.Controls.Find(action, true).Single();
                            Check(
                                command.Visible && command.Parent!.ClientRectangle.Contains(command.Bounds),
                                $"{scenario} fits {action} on {tabs.SelectedTab!.Text}"
                            );
                        }
                        Check(
                            MenuActionUnobscured(form, save),
                            scenario + " Save fits and receives hit tests at every corner: " + hitTestFailure
                        );
                        Check(
                            MenuActionUnobscured(form, cancel),
                            scenario + " Cancel fits and receives hit tests at every corner: " + hitTestFailure
                        );
                        Check(
                            footer
                                .RectangleToScreen(footer.ClientRectangle)
                                .Contains(apply.RectangleToScreen(apply.ClientRectangle))
                                && !apply.Bounds.IntersectsWith(save.Bounds)
                                && !apply.Bounds.IntersectsWith(cancel.Bounds),
                            scenario + " Apply fits between Save and Cancel"
                        );
                        Check(
                            tabs.Bottom <= footer.Top && !save.Bounds.IntersectsWith(cancel.Bounds),
                            scenario + " pages and footer actions do not overlap"
                        );
                        var content = tabs.SelectedTab!.Controls.OfType<FlowLayoutPanel>().Single();
                        Check(
                            !content.HorizontalScroll.Visible,
                            scenario + " settings page needs no horizontal scrolling: " + tabs.SelectedTab.Text
                        );
                        // Switch types are fixed at construction. Layout geometry below varies by size and scale.
                        if (scale == 1 && !minimum)
                        {
                            var stock = Descendants(content)
                                .OfType<CheckBox>()
                                .FirstOrDefault(toggle => toggle is not WardToggle);
                            Check(
                                stock == null,
                                $"{scenario} / {tabs.SelectedTab.Text}: unexpected stock checkbox {stock?.Text}"
                            );
                        }
                        foreach (var select in Descendants(content).OfType<ComboBox>())
                            Check(
                                select is WardComboBox && select.ItemHeight >= select.Font.Height + 8,
                                "Settings dropdowns retain native selection with padded readable rows"
                            );
                        foreach (var frame in Descendants(content).OfType<WardInputFrame>())
                            Check(
                                frame.Controls.Count == 1 && frame.ClientRectangle.Contains(frame.Controls[0].Bounds),
                                "Padded numeric and text editors fit their field at " + scenario
                            );
                        if (content.VerticalScroll.Visible)
                        {
                            content.AutoScrollPosition = new(0, content.VerticalScroll.Maximum);
                            Application.DoEvents();
                            Check(
                                content.ClientRectangle.Contains(content.Controls[^1].Bounds),
                                scenario
                                    + " scrolling to the bottom shows the entire last setting or help text on "
                                    + tabs.SelectedTab.Text
                            );
                            Check(
                                MenuActionUnobscured(form, save) && MenuActionUnobscured(form, cancel),
                                scenario + " scrolling content leaves both footer actions available"
                            );
                            if (tabs.SelectedTab.Text == "Monitoring")
                            {
                                var frame = content.Controls.Find("ScoreboardPollSetting", true).Single().Parent!;
                                Check(
                                    content
                                        .RectangleToScreen(content.ClientRectangle)
                                        .Contains(frame.RectangleToScreen(frame.ClientRectangle)),
                                    scenario + " scrolling Monitoring shows the whole final scoreboard field"
                                );
                            }
                            content.AutoScrollPosition = Point.Empty;
                        }
                        // Committed choices are independent of DPI and window size.
                        // Geometry, scroll reachability and hit tests still run for every layout.
                        if (!advanced && scale == 1 && !minimum)
                        {
                            foreach (
                                var combo in Descendants(content).OfType<WardComboBox>().Where(c => c.Items.Count > 1)
                            )
                            {
                                string before = Json.Write(form.DiagnosticDraftSnapshot.Presentation);
                                int alternate = combo.ChosenIndex == 0 ? 1 : 0;
                                combo.Focus();
                                combo.DroppedDown = true;
                                Check(
                                    PointAtListItem(combo, alternate),
                                    "Can highlight a different option in " + combo.AccessibleName
                                );
                                Check(
                                    Json.Write(form.DiagnosticDraftSnapshot.Presentation) == before,
                                    "Highlighting an option keeps the saved choice in " + combo.Name
                                );
                                combo.DroppedDown = false;
                                Application.DoEvents();
                            }
                        }
                        if (!advanced && scale == 1 && !minimum && tabs.SelectedTab.Text == "Updates")
                        {
                            var frequency = (WardComboBox)content.Controls.Find("AppFrequency", true).Single();
                            frequency.SelectedItem = CheckSchedule.Application.Select(0);
                            using var comparison = form.CompareDefaults();
                            var differences = (DataGridView)comparison.Controls.Find("DifferenceGrid", true).Single();
                            Check(
                                !form.DiagnosticDraftSnapshot.CheckAppUpdates
                                    && initial.CheckAppUpdates
                                    && ((IEnumerable<SettingDifference>)differences.DataSource!).Any(d =>
                                        d.Setting == "App checks" && d.Current == "Manual"
                                    ),
                                "comparison includes the pending app frequency without saving it"
                            );
                            frequency.SelectedItem = CheckSchedule.Application;
                        }
                        if (!advanced && scale == 1 && !minimum && tabs.SelectedTab.Text == "General")
                        {
                            var names = (WardComboBox)content.Controls.Find("PlayerNamesSetting", true).Single();
                            foreach (var style in Enum.GetValues<BattleTagStyle>())
                            {
                                names.SelectedIndex = (int)style;
                                var choice = form.DiagnosticDraftSnapshot.Presentation.BattleTagStyle;
                                AppTheme.ApplyPlayerStyle(choice);
                                var runs = WardText.Player("SampleBirch#3100");
                                var name = AppTheme.RunStyle(runs[0].Role);
                                var tag = AppTheme.RunStyle(runs[1].Role);
                                Check(
                                    choice == style
                                        && name.Font.Italic == (style == BattleTagStyle.NameItalic)
                                        && tag.Font.Italic == (style == BattleTagStyle.TagItalic)
                                        && tag.Color != name.Color,
                                    scenario + " player name and tag follow the committed style " + style
                                );
                            }
                            AppTheme.ApplyPlayerStyle(initial.Presentation.BattleTagStyle);
                        }
                        if (scale == 1 && !minimum && tabs.SelectedTab.Text == "In game")
                        {
                            var warnings = (WardToggle)content.Controls.Find("AutomaticHostWarnings", true).Single();
                            var sessions = (NumericUpDown)content.Controls.Find("HostMinimumSessions", true).Single();
                            var percent = (NumericUpDown)content.Controls.Find("HostFakePercent", true).Single();
                            var recent = (NumericUpDown)content.Controls.Find("HostRecentFake", true).Single();
                            Check(
                                !warnings.Checked && !sessions.Enabled && !percent.Enabled && !recent.Enabled,
                                "Automatic warnings and threshold editors start off"
                            );
                            warnings.Checked = true;
                            sessions.Value = 9;
                            percent.Value = 80;
                            recent.Value = 4;
                            Check(
                                sessions.Enabled
                                    && percent.Enabled
                                    && recent.Enabled
                                    && form.DiagnosticDraftSnapshot.Presentation.HostWarnings
                                        is { Enabled: true, MinimumSessions: 9, OverallPercent: 80, RecentFake: 4 }
                                    && !initial.Presentation.HostWarnings.Enabled,
                                "Opting in edits only the draft thresholds"
                            );
                            warnings.Checked = false;
                            Check(
                                form.DiagnosticDraftSnapshot.Presentation.HostWarnings
                                    is { Enabled: false, MinimumSessions: 9, OverallPercent: 80, RecentFake: 4 },
                                "Turning off host warnings retains custom thresholds"
                            );
                        }
                        if (!advanced && scale == 1 && !minimum && tabs.SelectedTab.Text == "Displays")
                        {
                            var mode = (WardComboBox)content.Controls.Find("BadgeModeSetting", true).Single();
                            var icons = (WardComboBox)form.Controls.Find("LobbyRowPlacement", true).Single();
                            var annotations = (WardToggle)form.Controls.Find("JoinedLobbyAnnotations", true).Single();
                            annotations.Checked = false;
                            Check(
                                !form.DiagnosticDraftSnapshot.Presentation.JoinedLobbyAnnotations
                                    && initial.Presentation.JoinedLobbyAnnotations,
                                "Joined-room annotations can be disabled independently in the draft"
                            );
                            annotations.Checked = true;
                            foreach (var where in Enum.GetValues<LobbyRowPlacement>())
                            {
                                icons.SelectedIndex = (int)where;
                                Check(
                                    form.DiagnosticDraftSnapshot.Presentation.LobbyRows == where
                                        && initial.Presentation.LobbyRows == LobbyRowPlacement.BeforeGameName,
                                    "Draft preserves row placement " + where
                                );
                            }
                            icons.SelectedIndex = 0;
                            var duration = content.Controls.Find("AlertDurationSetting", true).Single();
                            foreach (var choice in Enum.GetValues<BadgeMode>())
                            {
                                mode.SelectedIndex = (int)choice;
                                Check(
                                    mode.Items.Count == 3
                                        && duration.Enabled == (choice == BadgeMode.Brief)
                                        && form.DiagnosticDraftSnapshot.Presentation.BadgeMode == choice,
                                    scenario + " duration and saved badge mode follow the committed choice " + choice
                                );
                            }
                        }
                        if (tabs.SelectedTab.Text == "Labels and alerts")
                            foreach (var category in Enum.GetValues<MapDisplayCategory>())
                            {
                                var colorButton = (WardButton)
                                    form.Controls.Find("CategoryAccent." + category, true).Single();
                                using var sample = new Bitmap(colorButton.Width, colorButton.Height);
                                colorButton.DrawToBitmap(sample, new(Point.Empty, colorButton.Size));
                                var chip = colorButton.SwatchBounds;
                                var rgb = initial.Presentation.Style(category).ColorRgb;
                                Check(
                                    colorButton.Text.Contains(rgb)
                                        && colorButton.CanShowText(colorButton.Text, colorButton.Width)
                                        && colorButton.AccessibleName!.Contains(rgb)
                                        && ControlHelp.DetailFor(colorButton).Contains(rgb),
                                    $"The {category} accent is readable without color at scale {scale}"
                                );
                                Check(
                                    sample.GetPixel(chip.Left + chip.Width / 2, chip.Top + chip.Height / 2).ToArgb()
                                        == ColorTranslator
                                            .FromHtml(initial.Presentation.Style(category).ColorRgb)
                                            .ToArgb()
                                        && colorButton.BackColor == AppTheme.Surface,
                                    $"Neutral edit button preserves {category} exact accent in its color chip at scale {scale}"
                                );
                            }
                        if (scale == 1)
                            Picture(form, scenario + (minimum ? "-minimum-" : "-default-") + index);
                    }
                    sizes.Add(
                        new
                        {
                            advanced,
                            scale,
                            minimum,
                            form.Size,
                            form.MinimumSize,
                            form.DeviceDpi,
                            save.Bounds,
                            footer = footer.Bounds,
                        }
                    );
                }
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) && !SystemInformation.HighContrast)
                {
                    // DWM does not expose reliable getters for caption colors.
                    // The framework retains these properties and reapplies them
                    // to the native frame across its lifecycle.
                    Check(
                        form.FormCaptionBackColor == AppTheme.Rail && form.FormBorderColor == AppTheme.Border,
                        "Native frame color settings survive resizing"
                    );
                    Check(
                        form.FormCaptionTextColor == AppTheme.Ink,
                        "Native caption text uses the readable theme color"
                    );
                }
                Check(
                    Json.Write(form.DiagnosticDraftSnapshot.Observation) == Json.Write(initial.Observation),
                    "Resizing and changing tabs preserve observation choices"
                );
                if (advanced && scale == 1)
                {
                    var observeMenus = (WardToggle)form.Controls.Find("MenuObservationSetting", true).Single();
                    var confirmation = (WardToggle)form.Controls.Find("MenuConfirmationSetting", true).Single();
                    Check(
                        !observeMenus.Checked && !confirmation.Enabled,
                        "A disabled connection leaves session confirmation unavailable"
                    );
                    observeMenus.Checked = true;
                    Check(confirmation.Enabled, "Enabling the menu connection makes session confirmation available");
                    Check(
                        tabs.TabPages[^1].AccessibleDescription == "Unsaved changes",
                        "The advanced Monitoring tab describes its pending changes"
                    );
                    confirmation.Checked = true;
                    Check(
                        form.DiagnosticDraftSnapshot.Observation
                            is {
                                MenuTransport: MenuTransportKind.DirectSocket,
                                ListingIdentityEnabled: false,
                                OpenMapDetectionEnabled: false
                            },
                        "Enabling menu observation selects the direct socket and preserves the other observation choices"
                    );
                    observeMenus.Checked = false;
                    Check(
                        !confirmation.Enabled
                            && form.DiagnosticDraftSnapshot.Observation
                                is { MenuTransport: MenuTransportKind.Disabled, RequireMenuConfirmation: true },
                        "Turning off the connection retains the confirmation preference for next time"
                    );
                    ((NumericUpDown)form.Controls.Find("HighlightPollSetting", true).Single()).Value = 1000;
                    ((NumericUpDown)form.Controls.Find("ScoreboardPollSetting", true).Single()).Value = 4250;
                }
                Check(
                    form.DiagnosticDraftSnapshot.Presentation.Corner == initial.Presentation.Corner,
                    "Human-readable corner labels preserve the loaded setting"
                );
                cancel.PerformClick();
                Check(
                    form.DialogResult == DialogResult.Cancel && form.EditedSettings == null,
                    "Cancel still discards the draft"
                );
                Check(
                    initial.Observation is { HighlightPollMilliseconds: 500, ScoreboardPollMilliseconds: 2000 },
                    "Cancel retains the previous observation intervals"
                );
            }
            // Simulate a saved third display with only the first currently connected.
            Screen[] connectedScreens = [Screen.AllScreens[0]];
            CheckSetupAndReset(root, Check);
            var timed = new Settings
            {
                Observation = new() { MenuTransport = MenuTransportKind.Disabled },
                Presentation = new() { AdvancedMode = true, MonitorIndex = 2 },
            };
            using (var timingForm = new SettingsForm(timed, connectedScreens) { ShowInTaskbar = false })
            {
                timingForm.Show();
                ((NumericUpDown)timingForm.Controls.Find("ListIconPollSetting", true).Single()).Value = 80;
                ((NumericUpDown)timingForm.Controls.Find("ListingHashPollSetting", true).Single()).Value = 200;
                ((NumericUpDown)timingForm.Controls.Find("HighlightPollSetting", true).Single()).Value = 1000;
                ((NumericUpDown)timingForm.Controls.Find("ScoreboardPollSetting", true).Single()).Value = 3250;
                ((Button)timingForm.AcceptButton!).PerformClick();
                timed = timingForm.EditedSettings!;
                Check(timed.Presentation.MonitorIndex == 2, "Saving unrelated settings retains an unavailable display");
                using var reopened = new SettingsForm(timed, connectedScreens) { ShowInTaskbar = false };
                reopened.Show();
                Check(
                    ((NumericUpDown)reopened.Controls.Find("ListIconPollSetting", true).Single()).Value == 80
                        && ((NumericUpDown)reopened.Controls.Find("ListingHashPollSetting", true).Single()).Value == 200
                        && ((NumericUpDown)reopened.Controls.Find("HighlightPollSetting", true).Single()).Value == 1000
                        && ((NumericUpDown)reopened.Controls.Find("ScoreboardPollSetting", true).Single()).Value
                            == 3250,
                    "Reopening Settings restores each chosen observation interval"
                );
                var initialDisplay = (WardComboBox)reopened.Controls.Find("InitialDisplaySetting", true).Single();
                Check(
                    initialDisplay.ChosenItem?.ToString() == "Display 3 (unavailable)",
                    "A saved display missing from this desktop is identified by number"
                );
                initialDisplay.SelectedIndex = 0;
                ((Button)reopened.CancelButton!).PerformClick();
                Check(
                    reopened.EditedSettings == null && timed.Presentation.MonitorIndex == 2,
                    "Cancel discards a replacement for an unavailable display"
                );
            }
            timed.Presentation.AdvancedMode = false;
            // The running monitor can await a provider change after writing the settings.
            // Keep edits made in that interval distinct from the submitted values.
            var pendingSave = new TaskCompletionSource();
            using (var form = new SettingsForm(() => timed, _ => pendingSave.Task) { ShowInTaskbar = false })
            {
                form.Show();
                var apply = (Button)form.Controls.Find("ApplySettings", true).Single();
                var status = form.Controls.Find("SettingsChangeStatus", true).Single();
                var label = (TextBox)form.Controls.Find("CategoryLabel.Unknown", true).Single();
                var skill = (CheckBox)form.Controls.Find("LocalSkillSetting", true).Single();
                label.Text = "First label";
                ((Button)form.AcceptButton!).PerformClick();
                Check(!apply.Enabled && status.Text == "Saving…", "Save shows its pending state");
                label.Text = "Second label";
                skill.Checked = !skill.Checked;
                pendingSave.SetResult();
                Application.DoEvents();
                Check(
                    form.Visible
                        && apply.Enabled
                        && label.Text == "Second label"
                        && form.EditedSettings?.Presentation.Unknown.Label == "First label"
                        && status.Text == "2 unsaved changes",
                    "Finishing a save must leave later edits pending and the dialog open"
                );
                apply.PerformClick();
                Check(
                    !apply.Enabled
                        && form.EditedSettings?.Presentation.Unknown.Label == "Second label"
                        && form.EditedSettings.Presentation.LocalSkill == skill.Checked,
                    "Apply persists the edits made during the last save"
                );
            }
            var store = new SettingsStore(Path.Combine(root, "apply-settings.json"));
            int writes = 0;
            bool failWrite = false;
            Task Persist(Settings edited)
            {
                if (failWrite)
                    throw new IOException("Fixture write failure");
                store.Save(edited);
                writes++;
                return Task.CompletedTask;
            }
            using (var form = new SettingsForm(() => timed, Persist) { ShowInTaskbar = false })
            {
                form.Show();
                var apply = (Button)form.Controls.Find("ApplySettings", true).Single();
                var status = form.Controls.Find("SettingsChangeStatus", true).Single();
                var tabs = (TabControl)form.Controls.Find("SettingsTabs", true).Single();
                var skill = (CheckBox)form.Controls.Find("LocalSkillSetting", true).Single();
                var names = (WardComboBox)form.Controls.Find("PlayerNamesSetting", true).Single();
                var label = (TextBox)form.Controls.Find("CategoryLabel.Unknown", true).Single();
                bool Marked(Control field) => field.AccessibleDescription?.StartsWith("Unsaved change.") == true;
                // Sample the middle of the tab strip, away from its blue selection underline.
                string[] MarkedTabs()
                {
                    using var image = new Bitmap(tabs.Width, tabs.Height);
                    tabs.DrawToBitmap(image, tabs.ClientRectangle);
                    var marked = new List<string>();
                    for (int i = 0; i < tabs.TabCount; i++)
                    {
                        var bounds = tabs.GetTabRect(i);
                        int y = bounds.Top + bounds.Height / 2;
                        if (
                            Enumerable
                                .Range(bounds.Left + bounds.Width / 2, bounds.Width / 2 - 3)
                                .Any(x =>
                                    image.GetPixel(x, y).ToArgb() == AppTheme.Info.ToArgb()
                                    && image.GetPixel(x + 1, y).ToArgb() == AppTheme.Info.ToArgb()
                                )
                        )
                            marked.Add(tabs.TabPages[i].Text);
                    }
                    return marked.ToArray();
                }
                Check(!apply.Enabled && status.Text == "", "All settings start clean");
                Check(MarkedTabs().Length == 0, "Clean tabs show no change markers");
                CheckFieldMarkerDamage((CheckBox)form.Controls.Find("MonitoringSetting", true).Single(), Check);
                var split = (CheckBox)form.Controls.Find("SplitMapSearchSetting", true).Single();
                var artwork = (WardComboBox)form.Controls.Find("MapArtworkSetting", true).Single();
                Check(
                    artwork.ChosenIndex == (int)MapArtworkMode.VerifiedOnly,
                    "Automatic artwork defaults to verified releases"
                );
                artwork.SelectedIndex = (int)MapArtworkMode.Manual;
                var updates = (CheckBox)form.Controls.Find("MapUpdatesSetting", true).Single();
                Check(split.Checked && !updates.Checked, "Word search defaults on and map updates require opt-in");
                split.Checked = false;
                updates.Checked = true;
                Check(
                    MarkedTabs().SequenceEqual(["Maps"])
                        && Marked(split)
                        && Marked(updates)
                        && form.DiagnosticDraftSnapshot.Presentation
                            is { SplitLocalMapSearch: false, OfferMapUpdates: true, MapArtwork: MapArtworkMode.Manual },
                    "Map preferences are tracked independently in the unsaved draft"
                );
                split.Checked = true;
                artwork.SelectedIndex = (int)MapArtworkMode.VerifiedOnly;
                updates.Checked = false;
                var cleanBounds = Enumerable.Range(0, tabs.TabCount).Select(tabs.GetTabRect).ToArray();
                skill.Checked = !skill.Checked;
                Check(
                    Marked(skill) && apply.Enabled && !Marked(names),
                    "Editing marks just that field and enables Apply"
                );
                Check(MarkedTabs().SequenceEqual(["General"]), "The edited General tab paints a blue dot");
                Check(
                    Enumerable.Range(0, tabs.TabCount).Select(tabs.GetTabRect).SequenceEqual(cleanBounds),
                    "Marking a tab keeps every tab title and hit area in place"
                );
                skill.Checked = !skill.Checked;
                Check(!Marked(skill) && !apply.Enabled, "Reverting the edit clears its marker and disables Apply");
                Check(MarkedTabs().Length == 0, "Reverting a tab's last edit clears its dot");
                names.SelectedIndex = 1;
                skill.Checked = !skill.Checked;
                skill.Checked = !skill.Checked;
                tabs.SelectedIndex = 4;
                string savedLabel = label.Text;
                label.Text = "   ";
                Check(
                    MarkedTabs().SequenceEqual(["General", "Labels and alerts"]),
                    "The current and background tabs with remaining edits both show dots"
                );
                if (status is LinkLabel jump)
                {
                    ((IButtonControl)jump).PerformClick();
                    Check(tabs.SelectedIndex == 0 && names.Focused, "Unsaved count jumps to the first changed field");
                    ((IButtonControl)jump).PerformClick();
                    Check(tabs.SelectedIndex == 4 && label.Focused, "The next change is reachable across tabs");
                }
                else
                    Check(false, "The unsaved count is keyboard accessible");
                apply.PerformClick();
                Check(
                    writes == 0 && apply.Enabled && Marked(names) && Marked(label) && label.Focused,
                    "Validation keeps edits across tabs and takes the user to the empty label"
                );
                label.Text = "  Edited label  ";
                failWrite = true;
                apply.PerformClick();
                Check(
                    writes == 0
                        && form.Visible
                        && status.Text.Contains("Fixture write failure")
                        && Marked(label)
                        && apply.Enabled,
                    "A failed Apply keeps all edits available for retry"
                );
                Check(
                    MarkedTabs().SequenceEqual(["General", "Labels and alerts"]),
                    "A failed Apply keeps both tab dots"
                );
                label.Text = savedLabel;
                Check(
                    MarkedTabs().SequenceEqual(["General"]),
                    "Reverting the last edit on one tab keeps the other tab marked"
                );
                label.Text = "  Edited label  ";
                failWrite = false;
                timed.Presentation.HudOffset = new Point(37, 41);
                timed.Presentation.HudGuideDismissed = true;
                apply.PerformClick();
                var first = store.Load().Value.Presentation;
                Check(
                    writes == 1
                        && form.Visible
                        && tabs.SelectedIndex == 4
                        && !apply.Enabled
                        && !Marked(label)
                        && !Marked(names)
                        && first.HudGuideDismissed
                        && first.HudOffset == new Point(37, 41)
                        && label.Text == first.Unknown.Label
                        && first.Unknown.Label == "Edited label"
                        && first.BattleTagStyle == BattleTagStyle.NameItalic,
                    "Apply persists both tabs, shows the saved label, clears the marks and stays on the current tab"
                );
                Check(MarkedTabs().Length == 0, "A successful Apply clears all tab dots");
                var number = (NumericUpDown)form.Controls.Find("DisplayOpacitySetting", true).Single();
                tabs.SelectedIndex = 3;
                number.Focus();
                number.Text = "75";
                Check(apply.Enabled && Marked(number), "Typing a number enables Apply before leaving the editor");
                apply.PerformClick();
                Check(
                    writes == 2 && !apply.Enabled && store.Load().Value.Presentation.Opacity == 0.75,
                    "A second Apply saves the numeric edit"
                );
                label.Text = "Discard me";
                ((Button)form.CancelButton!).PerformClick();
                Check(
                    writes == 2 && store.Load().Value.Presentation.Unknown.Label == "Edited label",
                    "Cancel discards only edits since Apply"
                );
            }
            using (var form = new SettingsForm(() => store.Load().Value, Persist) { ShowInTaskbar = false })
            {
                form.Show();
                ((CheckBox)form.Controls.Find("LocalSkillSetting", true).Single()).Checked = true;
                ((Button)form.Controls.Find("ApplySettings", true).Single()).PerformClick();
                ((Button)form.AcceptButton!).PerformClick();
                Check(
                    writes == 3 && form.DialogResult == DialogResult.OK && store.Load().Value.Presentation.LocalSkill,
                    "Save closes after Apply without replacing the previous backup with an identical write"
                );
            }
            using (var form = new SettingsForm(timed, connectedScreens) { ShowInTaskbar = false })
            {
                form.Show();
                Application.DoEvents();
                form.Size = new(1, 1);
                Application.DoEvents();
                ((ComboBox)form.Controls.Find("CloseBehaviorSetting", true).Single()).SelectedIndex = 1;
                ((ComboBox)form.Controls.Find("MinimizeBehaviorSetting", true).Single()).SelectedIndex = 0;
                var playedTime = (WardComboBox)form.Controls.Find("PlayedHistoryTimeSetting", true).Single();
                Check(
                    playedTime.ChosenItem?.ToString() == "Start and end"
                        && playedTime.Items.Cast<string>().SequenceEqual(["Start and end", "Start only", "End only"]),
                    "Played history defaults to a range and offers both single-time choices"
                );
                playedTime.SelectedIndex = 2;
                ((WardComboBox)form.Controls.Find("InitialDisplaySetting", true).Single()).SelectedIndex = 0;
                var number = (NumericUpDown)form.Controls.Find("DisplayOpacitySetting", true).Single();
                number.Value = 80;
                number.UpButton();
                Check(number.Value == 85, "Framed numeric editor keeps native increment behavior");
                var skill = (CheckBox)form.Controls.Find("LocalSkillSetting", true).Single();
                Check(
                    !skill.Checked && !new Settings().Presentation.LocalSkill && skill.Text.Contains("experimental"),
                    "Local skill is an experimental setting and starts off"
                );
                skill.Checked = true;
                var edit = (TextBox)form.Controls.Find("CategoryLabel.Unknown", true).Single();
                edit.Text = "My unknown map";
                edit.Select(0, 2);
                Check(edit.SelectedText == "My", "Framed label editor keeps ordinary selection and text editing");
                ((Button)form.AcceptButton!).PerformClick();
                Check(
                    form.DialogResult == DialogResult.OK
                        && form.EditedSettings?.Observation.MenuTransport == MenuTransportKind.Disabled
                        && form.EditedSettings.Presentation.CloseToTray
                        && !form.EditedSettings.Presentation.MinimizeToTray,
                    "Save retains independent window choices at the enforced minimum without enabling a provider"
                );
                Check(
                    form.EditedSettings!.Presentation.Opacity == 0.85
                        && form.EditedSettings.Presentation.Unknown.Label == "My unknown map",
                    "Restyled editors save their actual numeric and text values"
                );
                using var reopened = new SettingsForm(form.EditedSettings);
                Check(
                    form.EditedSettings.Presentation.MonitorIndex == 0
                        && ((WardComboBox)reopened.Controls.Find("InitialDisplaySetting", true).Single()).ChosenIndex
                            == 0,
                    "Explicitly choosing a connected display replaces the unavailable preference and survives reopening"
                );
                Check(
                    form.EditedSettings.Observation
                        is { HighlightPollMilliseconds: 1000, ScoreboardPollMilliseconds: 3250 },
                    "Saving display preferences in normal mode keeps the hidden observation intervals"
                );
                var reopenedTime = (WardComboBox)reopened.Controls.Find("PlayedHistoryTimeSetting", true).Single();
                Check(
                    reopenedTime.ChosenItem?.ToString() == "End only",
                    "Reopening Settings restores the chosen Played card time"
                );
                Check(
                    form.EditedSettings.Presentation.LocalSkill
                        && Json.Read<Settings>(Json.Write(form.EditedSettings))
                            .Normalize()
                            .DeepClone()
                            .Presentation.LocalSkill
                        && !Json.Read<Settings>("{\"presentation\":{}}").Normalize().Presentation.LocalSkill,
                    "The local skill choice is saved, survives a round trip, and is off in a settings file that predates it"
                );
            }
            File.WriteAllText(
                output,
                Json.Write(
                    new
                    {
                        passed = true,
                        checks,
                        sizes,
                        nativeDark = Application.SystemColorMode.ToString(),
                        windows = Environment.OSVersion.Version.ToString(),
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
                        sizes,
                        error = error.ToString(),
                    }
                )
            );
        }
    }

    static void CheckFieldMarkerDamage(CheckBox field, Action<bool, string> check)
    {
        // Switching tabs paints the entire dot. Reverting the edit must then
        // invalidate even its faint outer pixels in the field's right margin.
        var panel = field.Parent!;
        using var clean = new Bitmap(panel.Width, panel.Height);
        using var edited = new Bitmap(panel.Width, panel.Height);
        panel.DrawToBitmap(clean, panel.ClientRectangle);
        var damage = new List<Rectangle>();
        void Record(object? sender, InvalidateEventArgs e) => damage.Add(e.InvalidRect);
        panel.Invalidated += Record;
        try
        {
            field.Checked = !field.Checked;
            panel.DrawToBitmap(edited, panel.ClientRectangle);
            var ink = new List<Point>();
            for (int y = field.Top; y < field.Bottom; y++)
            for (int x = field.Right; x < field.Right + field.Margin.Right; x++)
                if (clean.GetPixel(x, y) != edited.GetPixel(x, y))
                    ink.Add(new(x, y));
            bool Covered() => ink.Count > 0 && ink.All(p => damage.Any(r => r.Contains(p)));
            check(Covered(), "Editing repaints the full field marker");
            damage.Clear();
            field.Checked = !field.Checked;
            check(Covered(), "Reverting an edit clears the full field marker");
        }
        finally
        {
            panel.Invalidated -= Record;
        }
    }
}
