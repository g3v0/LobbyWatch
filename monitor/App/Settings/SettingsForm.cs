using LobbyWatch;

internal sealed partial class SettingsForm : Form
{
    readonly Settings draft;
    readonly Func<Settings>? latest;
    readonly Func<Settings, Task>? persist;
    readonly ObservationPage? observationPage;
    readonly WardComboBox minimizeBehavior = new()
    {
        Name = "MinimizeBehaviorSetting",
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 340,
    };
    readonly WardComboBox closeBehavior = new()
    {
        Name = "CloseBehaviorSetting",
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 340,
    };

    sealed record WindowBehaviorChoice(bool ToTray, string Label)
    {
        public override string ToString() => Label;
    }

    readonly WardComboBox playerStyle = new() { Name = "PlayerNamesSetting", Width = 340 };
    readonly WardComboBox playedTime = new() { Name = "PlayedHistoryTimeSetting", Width = 340 };
    readonly WardComboBox badgeMode = new()
    {
        Name = "BadgeModeSetting",
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 400,
    };
    readonly WardComboBox lobbyRows = new()
    {
        Name = "LobbyRowPlacement",
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 400,
    };
    readonly WardToggle hostWarnings = new()
    {
        Name = "AutomaticHostWarnings",
        Text = "Show automatic host warnings for repeated fake maps (experimental)",
        AutoSize = true,
    };
    readonly WardNumericUpDown hostMinimum = new()
    {
        Name = "HostMinimumSessions",
        Minimum = 1,
        Maximum = HostWarningSettings.MaxMinimumSessions,
    };
    readonly WardNumericUpDown hostPercent = new()
    {
        Name = "HostFakePercent",
        Minimum = 0,
        Maximum = 100,
    };
    readonly WardNumericUpDown hostRecent = new()
    {
        Name = "HostRecentFake",
        Minimum = 0,
        Maximum = HostRecord.RecentWindow,
    };
    readonly WardToggle hudShortcut = new()
    {
        Name = "HudShortcutSetting",
        Text = $"Open the players HUD with {GameHudForm.ShortcutText} while Warcraft has focus",
        AutoSize = true,
    };
    readonly WardToggle roomAnnotations = new()
    {
        Name = "JoinedLobbyAnnotations",
        Text = "Show player ratings, notes and the map verdict in joined lobbies",
        AutoSize = true,
    };
    readonly WardToggle hudShowsCard = new()
    {
        Name = "HudShowsCardSetting",
        Text = "Show the map card inside the HUD",
        AutoSize = true,
    };
    readonly WardToggle mapLocations = new()
    {
        Name = "MapLocationCountSetting",
        Text = "Show map location counts",
        AutoSize = true,
    };
    readonly WardToggle postGame = new()
    {
        Name = "PostGameReviewSetting",
        Text = "Show match review after a game (without taking focus)",
        AutoSize = true,
    };
    readonly WardToggle mainTop = new()
    {
        Name = "MainAlwaysOnTopSetting",
        Text = "Keep the main window always on top",
        AutoSize = true,
    };
    readonly WardToggle reviewTop = new()
    {
        Name = "ReviewAlwaysOnTopSetting",
        Text = "Keep match review always on top",
        AutoSize = true,
    };
    readonly WardToggle localSkill = new()
    {
        Name = "LocalSkillSetting",
        Text = "Show local skill estimates (experimental)",
        AutoSize = true,
    };

    sealed record CornerChoice(DisplayCorner Value, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record DisplayChoice(int Index, string Label)
    {
        public override string ToString() => Label;
    }

    readonly WardComboBox monitor = new()
    {
        Name = "InitialDisplaySetting",
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 340,
    };
    readonly WardComboBox corner = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };
    readonly WardNumericUpDown opacity = new()
    {
        Name = "DisplayOpacitySetting",
        Minimum = 35,
        Maximum = 100,
        Increment = 5,
        Width = 80,
    };
    readonly WardNumericUpDown duration = new()
    {
        Name = "AlertDurationSetting",
        Minimum = 2,
        Maximum = 60,
        Width = 80,
    };
    readonly Dictionary<MapDisplayCategory, CategoryEditor> categories = [];
    readonly System.Windows.Forms.Timer previewTimer = new() { Interval = 8000 };
    readonly Font tabFont = new("Segoe UI Semibold", 11);
    readonly LobbyWatchTabs tabs;
    readonly TabPage generalPage,
        displaysPage,
        categoryPage,
        gamePage,
        mapsPage,
        updatesPage;
    readonly WardToggle monitoring = new()
    {
        Name = "MonitoringSetting",
        Text = "Monitor Warcraft III",
        AutoSize = true,
    };
    readonly WardButton apply = new()
    {
        Name = "ApplySettings",
        Text = "Apply",
        Enabled = false,
    };
    readonly WardButton save = new()
    {
        Name = "SaveSettings",
        Text = "Save",
        AutoSize = true,
        MinimumSize = new(100, 38),
        Margin = new(8, 0, 0, 0),
    };
    readonly WardButton cancel = new()
    {
        Name = "CancelSettings",
        Text = "Cancel",
        DialogResult = DialogResult.Cancel,
        AutoSize = true,
        MinimumSize = new(100, 38),
        Margin = new(8, 0, 0, 0),
    };
    readonly WardButton reset = new()
    {
        Name = "ResetPage",
        Text = "Reset page…",
        AutoSize = true,
        Margin = new(0, 0, 14, 0),
        Anchor = AnchorStyles.Left,
    };
    CategoryPreviewStrip? categoryPreview;
    readonly LinkLabel changeStatus = new()
    {
        Name = "SettingsChangeStatus",
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        ForeColor = AppTheme.Info,
        UseMnemonic = false,
        Margin = Padding.Empty,
        AccessibleRole = AccessibleRole.StatusBar,
    };
    bool saving;
    readonly Label previewStatus = new() { AutoSize = true, MaximumSize = new(680, 0) };
    StatusDisplayForm? preview;
    bool resourcesDisposed;
    public Settings? EditedSettings { get; private set; }
    public bool DiagnosticEditsIsolated { get; }

    sealed class CategoryEditor(TextBox label, WardButton color, CheckBox tray, CheckBox sound)
    {
        public TextBox Label { get; } = label;
        public WardButton Color { get; } = color;
        public string? ColorName { get; } = color.AccessibleName;
        public CheckBox Tray { get; } = tray;
        public CheckBox Sound { get; } = sound;
        public string ColorRgb = "#697C95";
    }

    public SettingsForm(Func<Settings> latest, Func<Settings, Task> persist, MapCatalogs? catalogs = null)
        : this(latest())
    {
        this.latest = latest;
        this.persist = persist;
        catalogPreferences = catalogs;
    }

    public SettingsForm(Settings current, Screen[]? connectedScreens = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        draft = current.DeepClone();
        DiagnosticEditsIsolated =
            !ReferenceEquals(draft, current)
            && !ReferenceEquals(draft.Observation, current.Observation)
            && !ReferenceEquals(draft.Presentation, current.Presentation)
            && !ReferenceEquals(draft.Presentation.KnownCheat, current.Presentation.KnownCheat);
        Text = "LobbyWatch · Settings";
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = AppTheme.Body;
        ClientSize = new(848, 682);
        MinimumSize = SizeFromClientSize(new(800, 580));
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 3,
            ColumnCount = 1,
            Padding = new(16),
            Margin = Padding.Empty,
        };
        root.ColumnStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.AutoSize));
        tabs = new LobbyWatchTabs(tabFont)
        {
            Name = "SettingsTabs",
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        tabs.TabPages.Add(generalPage = GeneralPage());
        tabs.TabPages.Add(mapsPage = MapsPage());
        tabs.TabPages.Add(gamePage = GamePage());
        tabs.TabPages.Add(displaysPage = DisplayPage(connectedScreens ?? Screen.AllScreens));
        tabs.TabPages.Add(categoryPage = CategoriesPage());
        tabs.TabPages.Add(updatesPage = UpdatesPage());
        if (draft.Presentation.AdvancedMode)
        {
            observationPage = new ObservationPage(draft.Observation);
            tabs.TabPages.Add(observationPage);
        }
        foreach (TabPage page in tabs.TabPages)
        {
            page.Font = AppTheme.Body;
            // FlowLayoutPanel includes the last child's margin in its scroll range.
            var content = page.Controls.OfType<FlowLayoutPanel>().Single();
            content.Controls[^1].Margin += new Padding(0, 0, 0, content.Padding.Vertical);
        }
        root.Controls.Add(BuildSettingsHeader(), 0, 0);
        root.Controls.Add(tabs, 0, 1);
        // Measure the themed buttons instead of squeezing them into a fixed row.
        // Keep the footer outside the scrolling pages at every supported size/DPI.
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        AppTheme.Button(cancel);
        AppTheme.Button(save, primary: true);
        apply.AutoSize = true;
        apply.MinimumSize = save.MinimumSize;
        apply.Margin = save.Margin;
        AppTheme.Button(apply);
        save.Click += async (_, _) => await CommitChanges(close: true);
        apply.Click += async (_, _) => await CommitChanges(close: false);
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(apply);
        buttons.Controls.Add(save);
        var footer = new TableLayoutPanel
        {
            Name = "SettingsActions",
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = new(0, 12, 0, 0),
        };
        footer.ColumnStyles.Add(new(SizeType.AutoSize));
        footer.ColumnStyles.Add(new(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new(SizeType.AutoSize));
        reset.Click += (_, _) => ConfirmReset();
        ControlHelp.Set(
            reset,
            "Restore defaults",
            "Review the defaults for the current page. Save or Apply commits them with your other edits."
        );
        footer.Controls.Add(reset, 0, 0);
        changeStatus.LinkColor = changeStatus.ActiveLinkColor = AppTheme.Info;
        changeStatus.LinkClicked += (_, _) => JumpToChange();
        ControlHelp.Set(changeStatus, "Unsaved changes", "Jump to the next setting you changed.");
        footer.Controls.Add(changeStatus, 1, 0);
        footer.Controls.Add(buttons, 2, 0);
        footer.SizeChanged += (_, _) =>
            changeStatus.MaximumSize = new(Math.Max(160, buttons.Left - reset.Right - reset.Margin.Right), 0);
        root.Controls.Add(footer, 0, 2);
        Controls.Add(root);
        CancelButton = cancel;
        AcceptButton = save;
        ActiveControl = tabs;
        ControlHelp.Set(
            save,
            "Save settings",
            "Apply your monitoring, display and alert choices. The app keeps a backup of the previous saved settings."
        );
        ControlHelp.Set(apply, "Apply settings", "Save all pending changes and keep Settings open.");
        ControlHelp.Set(
            cancel,
            "Discard settings changes",
            "Close Settings and discard edits made since the last save or Apply."
        );
        ControlHelp.Set(
            hudShortcut,
            "Game HUD",
            $"While Warcraft has focus, open the Players window with {GameHudForm.ShortcutText}."
        );
        ControlHelp.Set(
            hudShowsCard,
            "HUD map card",
            "When this is off, the desktop badge shows the current map while the HUD is open, in every badge mode."
        );
        ControlHelp.Set(
            monitor,
            "Initial display",
            "Choose where the desktop badge appears. When the saved display number is unavailable, LobbyWatch uses a connected screen. Your saved choice is kept."
        );
        ControlHelp.Set(corner, "Screen corner", "Choose the screen corner for the desktop badge.");
        ControlHelp.Set(
            opacity,
            "Display opacity",
            "Set how solid or transparent the desktop badge appears. Higher values are easier to read."
        );
        ControlHelp.Set(
            duration,
            "Alert duration",
            "How long a highlight, lobby or verdict change stays on the desktop badge in brief mode. Also requests this duration for tray notifications. Display previews last eight seconds."
        );
        AppTheme.Window(this);
        AppTheme.Apply(this);
        foreach (TabPage page in tabs.TabPages)
            TrackEditors(page, page);
        previewTimer.Tick += (_, _) => StopPreview();
        FormClosed += (_, _) => StopPreview();
    }

    TabPage GeneralPage()
    {
        var page = new TabPage("General");
        var content = Vertical();
        page.Controls.Add(content);
        AddText(content, "Game activity", true);
        monitoring.Checked = draft.MonitoringEnabled;
        content.Controls.Add(monitoring);
        AddText(
            content,
            "Follow lobbies, verify maps and look for a saved replay after each game. Matches → Replay options controls separate periodic folder imports. Both checks stay offline."
        );
        AddText(content, "Main window", true);
        minimizeBehavior.Items.AddRange(
            new object[]
            {
                new WindowBehaviorChoice(false, "Minimize to taskbar"),
                new WindowBehaviorChoice(true, "Minimize to tray"),
            }
        );
        closeBehavior.Items.AddRange(
            new object[]
            {
                new WindowBehaviorChoice(false, "Close application"),
                new WindowBehaviorChoice(true, "Close to tray"),
            }
        );
        minimizeBehavior.SelectedIndex = draft.Presentation.MinimizeToTray ? 1 : 0;
        closeBehavior.SelectedIndex = draft.Presentation.CloseToTray ? 1 : 0;
        content.Controls.Add(Field("When minimized (−)", minimizeBehavior));
        content.Controls.Add(Field("When closed (×)", closeBehavior));
        mainTop.Checked = draft.Presentation.MainAlwaysOnTop;
        content.Controls.Add(mainTop);
        ControlHelp.Set(
            mainTop,
            "Main window always on top",
            "Keep the main LobbyWatch window above ordinary windows while it is open."
        );
        AddText(content, "From the tray, double-click to reopen LobbyWatch or right-click and choose Exit to quit.");
        ControlHelp.Set(
            minimizeBehavior,
            "Minimize behavior",
            "Choose whether minimizing LobbyWatch leaves it on the taskbar or moves it to the tray by the Windows clock. Monitoring continues in both cases."
        );
        ControlHelp.Set(
            closeBehavior,
            "Close behavior",
            "Close application stops LobbyWatch after checking for unsaved notes. Close to tray keeps monitoring running in the background."
        );
        AddText(content, "Players and matches", true);
        playerStyle.Items.AddRange([
            new WardComboBox.ItalicExample("Name, ", "#1234", " in italics"),
            new WardComboBox.ItalicExample("", "Name", " in italics, #1234 plain"),
            "No italics",
        ]);
        playerStyle.SelectedIndex = (int)draft.Presentation.BattleTagStyle;
        content.Controls.Add(Field("Player names", playerStyle));
        postGame.Checked = draft.Presentation.PostGameReview;
        content.Controls.Add(postGame);
        reviewTop.Checked = draft.Presentation.ReviewAlwaysOnTop;
        content.Controls.Add(reviewTop);
        ControlHelp.Set(
            reviewTop,
            "Match review always on top",
            "Keep the match review above ordinary windows. You can also open a review from Matches or the tray."
        );
        localSkill.Checked = draft.Presentation.LocalSkill;
        content.Controls.Add(localSkill);
        ControlHelp.Set(
            localSkill,
            "Local skill estimates (experimental)",
            "Show a calculated skill estimate in Players, Matches and match review. It uses recorded match results on this computer. You can keep private notes, Avoid flags and personal ratings with this option off."
        );
        AddText(content, "Local skill uses match results. Your private 1–5 ratings stay separate.");
        return page;
    }

    TabPage GamePage()
    {
        var page = new TabPage("In game");
        var content = Vertical();
        page.Controls.Add(content);
        AddText(content, "Custom Games", true);
        lobbyRows.Items.AddRange(["Before lobby name", "After ping", "Off"]);
        lobbyRows.SelectedIndex = (int)draft.Presentation.LobbyRows;
        content.Controls.Add(Field("Lobby verdict icons", lobbyRows));
        ControlHelp.Set(
            lobbyRows,
            "Lobby verdict icons",
            "In Custom Games, enable listing hash reads for map verdicts and host icons. In Create Game, enable highlight following for local map verdicts. Off hides all row icons."
        );
        AddText(
            content,
            "An outline shows the advertised map status. A filled icon means a matching file was checked on this PC. Hover over a host icon to see your rating and note. A slashed person means Avoid."
        );
        AddText(content, "Joined lobbies", true);
        roomAnnotations.Checked = draft.Presentation.JoinedLobbyAnnotations;
        content.Controls.Add(roomAnnotations);
        ControlHelp.Set(
            roomAnnotations,
            "Joined-lobby annotations",
            "Read visible lobby field positions while Warcraft or its HUD has focus. Hover a note to read it. Click a note or plus to edit that player's comment."
        );
        AddText(content, "Players HUD", true);
        hudShortcut.Checked = draft.Presentation.HudShortcut;
        content.Controls.Add(hudShortcut);
        hudShowsCard.Checked = draft.Presentation.HudShowsCard;
        content.Controls.Add(hudShowsCard);
        AddText(
            content,
            "With the map card off, opening the HUD shows the desktop badge alongside it in every badge mode."
        );
        var hostCard = new WardCard
        {
            Name = "HostWarningsCard",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new(14, 10, 14, 12),
            Margin = new(0, 12, 0, 4),
        };
        var hostContent = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Dock = DockStyle.Fill,
            BackColor = AppTheme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        hostContent.ControlAdded += (_, e) =>
        {
            if (e.Control is CheckBox check)
                check.Margin = new(0, 5, 0, 5);
        };
        AddText(hostContent, "Advanced host warnings", true);
        hostContent.Controls.Add(hostWarnings);
        ControlHelp.Set(
            hostWarnings,
            "Automatic host warnings (experimental)",
            $"A red person warns about past fake listings. Rehosts within {HostRecord.SessionMinutes} minutes count together. This setting leaves your notes, ratings, Avoid flags and the map verdict alone."
        );
        AddText(
            hostContent,
            "Once the host reaches the session minimum, either rule can trigger a red icon. Your notes, ratings and Avoid flags still show when warnings are off."
        );
        hostContent.Controls.Add(Field("Minimum sessions", hostMinimum));
        hostContent.Controls.Add(Field("Overall fake rate above (%)", hostPercent));
        hostContent.Controls.Add(Field($"Fake in last {HostRecord.RecentWindow} (at least)", hostRecent));
        AddText(
            hostContent,
            $"Rehosts within {HostRecord.SessionMinutes} minutes count together. One fake listing makes the session count as fake. Set the percentage to 100 to disable the overall rule or the recent count to 0 to disable the recent rule."
        );
        hostCard.Controls.Add(hostContent);
        content.Controls.Add(hostCard);
        hostWarnings.CheckedChanged += (_, _) => EnableHostThresholds();
        LoadHostWarnings(draft.Presentation.HostWarnings);
        return page;
    }

    void LoadHostWarnings(HostWarningSettings value)
    {
        hostWarnings.Checked = value.Enabled;
        hostMinimum.Value = value.MinimumSessions;
        hostPercent.Value = value.OverallPercent;
        hostRecent.Value = value.RecentFake;
        EnableHostThresholds();
    }

    void EnableHostThresholds() =>
        hostMinimum.Enabled = hostPercent.Enabled = hostRecent.Enabled = hostWarnings.Checked;

    TabPage DisplayPage(Screen[] screens)
    {
        var page = new TabPage("Displays");
        var content = Vertical();
        page.Controls.Add(content);
        AddText(content, "Desktop badge", true);
        AddText(content, "The badge lets clicks pass through to Warcraft. Exclusive fullscreen can hide it.");
        badgeMode.Items.AddRange([
            "Show for a few seconds when something changes",
            "Show while in the custom game list and lobby",
            "Never show automatically",
        ]);
        badgeMode.SelectedIndex = (int)draft.Presentation.BadgeMode;
        duration.Enabled = draft.Presentation.BadgeMode == BadgeMode.Brief;
        badgeMode.ChosenChanged += (_, _) => duration.Enabled = badgeMode.ChosenIndex == (int)BadgeMode.Brief;
        content.Controls.Add(Field("Show badge", badgeMode));
        duration.Value = Math.Clamp(draft.Presentation.DurationSeconds, 2, 60);
        content.Controls.Add(Field("Badge duration (seconds)", duration));
        AddText(content, "Placement and appearance", true);
        for (int i = 0; i < screens.Length; i++)
        {
            Screen screen = screens[i];
            monitor.Items.Add(
                new DisplayChoice(
                    i,
                    $"Display {i + 1}: {screen.Bounds.Width} × {screen.Bounds.Height}{(screen.Primary ? " (primary)" : "")}"
                )
            );
        }
        int savedIndex = draft.Presentation.MonitorIndex;
        if (savedIndex >= screens.Length)
            monitor.SelectedIndex = monitor.Items.Add(
                new DisplayChoice(savedIndex, $"Display {savedIndex + 1} (unavailable)")
            );
        else
            monitor.SelectedIndex = savedIndex;
        // Items initialize immediately, including before a handle/BindingContext
        // exists. DataSource selection can otherwise reset the loaded corner.
        corner.Items.AddRange(
            new object[]
            {
                new CornerChoice(DisplayCorner.TopLeft, "Top left"),
                new CornerChoice(DisplayCorner.TopRight, "Top right"),
                new CornerChoice(DisplayCorner.BottomLeft, "Bottom left"),
                new CornerChoice(DisplayCorner.BottomRight, "Bottom right"),
            }
        );
        corner.SelectedItem = corner.Items.Cast<CornerChoice>().First(c => c.Value == draft.Presentation.Corner);
        opacity.Value = (decimal)Math.Clamp(draft.Presentation.Opacity * 100, 35, 100);
        content.Controls.Add(Field("Initial display", monitor));
        content.Controls.Add(Field("Screen corner", corner));
        content.Controls.Add(Field("Opacity (%)", opacity));
        var badge = new WardButton { Text = "Preview badge (8 seconds)", AutoSize = true };
        badge.Click += (_, _) => PreviewBadge();
        ControlHelp.Set(
            badge,
            "Preview the badge",
            "Show fictional map status for eight seconds using your draft display choices. This does not save settings or enable monitoring."
        );
        content.Controls.Add(badge);
        content.Controls.Add(previewStatus);
        AddText(content, "Preview your choices with a sample map before saving.");
        return page;
    }

    TabPage CategoriesPage()
    {
        var page = new TabPage("Labels and alerts");
        var content = Vertical();
        page.Controls.Add(content);
        AddText(content, "Map results and notifications", true);
        AddText(
            content,
            "Choose a label, color and alerts for each result. LobbyWatch still shows whether a hash was advertised by a lobby or verified against a local file."
        );
        var table = new TableLayoutPanel
        {
            Name = "CategorySettings",
            AutoSize = true,
            ColumnCount = 5,
            RowCount = 5,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.None,
            Padding = new(0, 4, 0, 4),
            Margin = new(0, 8, 0, 16),
        };
        table.ColumnStyles.Add(new(SizeType.Absolute, 145));
        table.ColumnStyles.Add(new(SizeType.Absolute, 236));
        table.ColumnStyles.Add(new(SizeType.Absolute, 164));
        table.ColumnStyles.Add(new(SizeType.Absolute, 80));
        table.ColumnStyles.Add(new(SizeType.Absolute, 80));
        table.CellPaint += (_, e) =>
        {
            if (e.Row == 0)
                return;
            using var pen = new Pen(AppTheme.Border);
            e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Top, e.CellBounds.Right - 1, e.CellBounds.Top);
        };
        foreach (string heading in new[] { "Category", "Display label", "Accent", "Tray", "Sound" })
            table.Controls.Add(
                new Label
                {
                    Text = heading,
                    AutoSize = true,
                    Font = AppTheme.Small,
                    ForeColor = AppTheme.Muted,
                    Margin = new(0, 4, 0, 12),
                    Anchor = heading is "Tray" or "Sound" ? AnchorStyles.None : AnchorStyles.Left,
                }
            );
        foreach (var category in Enum.GetValues<MapDisplayCategory>())
        {
            var style = draft.Presentation.Style(category);
            var label = new TextBox
            {
                Name = "CategoryLabel." + category,
                Text = style.Label,
                MaxLength = 48,
                AccessibleName = CategoryName(category) + " display label",
            };
            var labelFrame = new WardInputFrame(label)
            {
                Width = 234,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new(12, 9, 12, 9),
            };
            var color = new WardButton
            {
                Name = "CategoryAccent." + category,
                AccessibleName = "Change " + CategoryName(category) + " accent",
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Height = 36,
                Margin = new(0, 9, 8, 9),
            };
            AppTheme.Button(color);
            var tray = new WardToggle
            {
                Checked = style.TrayEnabled,
                AutoSize = true,
                Anchor = AnchorStyles.None,
                AccessibleName = CategoryName(category) + " tray alerts",
            };
            var sound = new WardToggle
            {
                Checked = style.SoundEnabled,
                AutoSize = true,
                Anchor = AnchorStyles.None,
                AccessibleName = CategoryName(category) + " sound alerts",
            };
            var editor = new CategoryEditor(label, color, tray, sound) { ColorRgb = style.ColorRgb };
            categories[category] = editor;
            label.TextChanged += (_, _) => categoryPreview?.RefreshPreview();
            PaintColor(editor);
            color.Click += (_, _) => ChooseColor(editor);
            ControlHelp.Set(
                color,
                "Choose a result color",
                "Change the display color for "
                    + CategoryName(category)
                    + ". This changes presentation only; it does not alter the evidence or classification."
            );
            ControlHelp.Set(
                tray,
                "Tray alerts for " + CategoryName(category),
                "Show a local tray notification for this result category. This does not enable sound."
            );
            ControlHelp.Set(
                sound,
                "Sound for " + CategoryName(category),
                "Play a local system sound for this result category. Sounds share a five-second minimum interval."
            );
            table.Controls.Add(
                new Label
                {
                    Text = CategoryName(category),
                    AutoSize = true,
                    Anchor = AnchorStyles.Left,
                    Margin = new(0, 6, 8, 6),
                }
            );
            table.Controls.Add(labelFrame);
            table.Controls.Add(color);
            table.Controls.Add(tray);
            table.Controls.Add(sound);
        }
        content.Controls.Add(table);
        var previewCard = new WardCard
        {
            Name = "CategoryPreviewCard",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new(12, 8, 12, 10),
            Margin = new(0, 0, 0, 12),
        };
        var previewLayout = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Dock = DockStyle.Fill,
            BackColor = AppTheme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        previewLayout.Controls.Add(
            new Label
            {
                Text = "Live badge preview",
                Font = AppTheme.Small,
                ForeColor = AppTheme.Muted,
                AutoSize = true,
                Margin = new(0, 0, 0, 6),
                UseMnemonic = false,
            }
        );
        var strip = new CategoryPreviewStrip(categories);
        categoryPreview = strip;
        previewLayout.Controls.Add(strip);
        previewCard.Controls.Add(previewLayout);
        content.Controls.Add(previewCard);
        var soundPreview = new WardButton { Text = "Preview alert sound", AutoSize = true };
        ControlHelp.Set(
            soundPreview,
            "Preview alert sound",
            "Play one Windows system sound. This does not enable future alerts. Wait at least five seconds between previews."
        );
        var soundNote = new Label
        {
            AutoSize = true,
            MaximumSize = new(650, 0),
            ForeColor = AppTheme.Muted,
            Margin = new(0, 4, 0, 6),
        };
        soundPreview.Click += (_, _) =>
            soundNote.Text = StatusAlertSound.TryPlay(MapDisplayCategory.ReviewRequired, true)
                ? "Played the Windows alert sound."
                : "Wait five seconds before playing another sound.";
        content.Controls.Add(soundPreview);
        content.Controls.Add(soundNote);
        AddText(
            content,
            "Tray shows a Windows notification. Sound plays a Windows system sound, at most once every five seconds."
        );
        return page;
    }

    Settings ReadEditedSettings()
    {
        // Other windows can move the HUD or save their layout between Apply clicks.
        // Carry those live preferences through each save.
        var next = (latest?.Invoke() ?? draft).DeepClone();
        ReadPresentationControls(next.Presentation);
        observationPage?.ApplyTo(next.Observation);
        next.MonitoringEnabled = monitoring.Checked;
        if (appFrequency.ChosenItem is CheckSchedule schedule)
        {
            next.CheckAppUpdates = !schedule.Manual;
            next.AppCheckMinutes = schedule.Manual ? CheckSchedule.Application.Minutes : schedule.Minutes;
        }
        next.IncludeReleaseCandidates = updateChannel.ChosenIndex == 1;
        next.RestartAfterUpdate = restartUpdatedApp.Checked;
        next.MapsFolder = mapFolder.Text;
        next.GameExecutable = gamePath.Text;
        next.Presentation.OnlyLatestSelected = latestSelection.Checked;
        next.Presentation.SplitLocalMapSearch = splitSearch.Checked;
        next.Presentation.MapArtwork = (MapArtworkMode)mapArtwork.ChosenIndex;
        next.Presentation.OfferMapUpdates = mapUpdates.Checked;
        return next;
    }

    void ReadPresentationControls(PresentationSettings display)
    {
        display.BattleTagStyle = (BattleTagStyle)playerStyle.ChosenIndex;
        display.BadgeMode = (BadgeMode)badgeMode.ChosenIndex;
        display.LobbyRows = (LobbyRowPlacement)lobbyRows.ChosenIndex;
        display.HostWarnings = new()
        {
            Enabled = hostWarnings.Checked,
            MinimumSessions = (int)hostMinimum.Value,
            OverallPercent = (int)hostPercent.Value,
            RecentFake = (int)hostRecent.Value,
        };
        display.JoinedLobbyAnnotations = roomAnnotations.Checked;
        display.HudShortcut = hudShortcut.Checked;
        display.HudShowsCard = hudShowsCard.Checked;
        display.ShowMapLocationCount = mapLocations.Checked;
        if (playedTime.ChosenIndex >= 0)
            display.PlayedTime = (PlayedTimeDisplay)playedTime.ChosenIndex;
        display.MainAlwaysOnTop = mainTop.Checked;
        display.ReviewAlwaysOnTop = reviewTop.Checked;
        display.PostGameReview = postGame.Checked;
        display.LocalSkill = localSkill.Checked;
        if (minimizeBehavior.ChosenItem is WindowBehaviorChoice minimizeChoice)
            display.MinimizeToTray = minimizeChoice.ToTray;
        if (closeBehavior.ChosenItem is WindowBehaviorChoice closeChoice)
            display.CloseToTray = closeChoice.ToTray;
        // An unavailable selection retains the loaded draft value; it must not
        // silently become the first enum option or alter another permission.
        if (monitor.ChosenItem is DisplayChoice selectedDisplay)
            display.MonitorIndex = selectedDisplay.Index;
        if (corner.ChosenItem is CornerChoice selectedCorner)
            display.Corner = selectedCorner.Value;
        display.Opacity = (double)opacity.Value / 100;
        display.DurationSeconds = (int)duration.Value;
        foreach (var (category, editor) in categories)
        {
            var style = display.Style(category);
            style.Label = editor.Label.Text.Trim();
            style.ColorRgb = editor.ColorRgb;
            style.TrayEnabled = editor.Tray.Checked;
            style.SoundEnabled = editor.Sound.Checked;
        }
        display.Normalize();
    }

    async Task CommitChanges(bool close)
    {
        if (saving)
            return;
        foreach (var editor in categories.Values)
            if (string.IsNullOrWhiteSpace(editor.Label.Text))
            {
                tabs.SelectedTab = categoryPage;
                editor.Label.Focus();
                ShowChangeStatus("Enter a display label for each category.");
                return;
            }
        if (EditedSettings == null || apply.Enabled)
        {
            var next = ReadEditedSettings();
            // Applying a provider change can yield after the write. The user may
            // keep editing while we wait, so only accept the submitted values.
            var submitted = editors.ToDictionary(pair => pair.Key, pair => pair.Value.Read());
            saving = true;
            save.Enabled = apply.Enabled = cancel.Enabled = reset.Enabled = false;
            ShowChangeStatus("Saving…");
            try
            {
                if (persist != null)
                    await persist(next);
                EditedSettings = next.DeepClone();
                RefreshUpdates();
                RefreshDefinitions();
                foreach (var (category, editor) in categories)
                {
                    if (!Equals(editors[editor.Label].Read(), submitted[editor.Label]))
                        continue;
                    editor.Label.Text = next.Presentation.Style(category).Label;
                    submitted[editor.Label] = editors[editor.Label].Read();
                }
                foreach (var (field, value) in submitted)
                {
                    editors[field].Saved = value;
                    UpdateEditor(field);
                }
            }
            catch (Exception error)
            {
                ShowChangeStatus("Could not apply settings. " + error.Message);
                return;
            }
            finally
            {
                saving = false;
                save.Enabled = cancel.Enabled = reset.Enabled = true;
                apply.Enabled = editors.Values.Any(editor => editor.Changed);
            }
            ShowPendingChanges("Changes saved");
            if (apply.Enabled)
                return;
        }
        if (close)
        {
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        WardText.ClearCache();
        base.OnDpiChanged(e);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (saving && e.CloseReason == CloseReason.UserClosing)
            e.Cancel = true;
        base.OnFormClosing(e);
    }

    void PreviewBadge()
    {
        StopPreview();
        var display = ReadEditedSettings().Presentation;
        var style = display.Style(MapDisplayCategory.Unknown);
        preview = new StatusDisplayForm();
        preview.Configure(display);
        preview.Render(
            new SelectedLobbyDisplay("Sample Lobby", "Unknown map", "Waiting for hash", style.ColorRgb, true)
        );
        preview.SetDisplayVisible(true);
        previewTimer.Start();
        previewStatus.Text = "Showing a sample lobby for eight seconds. Monitoring stays as you set it.";
    }

    void StopPreview()
    {
        previewTimer.Stop();
        preview?.Dispose();
        preview = null;
        previewStatus.Text = "";
    }

    void ChooseColor(CategoryEditor editor)
    {
        using var dialog = new ColorDialog { Color = StatusDisplayForm.ParseColor(editor.ColorRgb), FullOpen = true };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        editor.ColorRgb = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
        PaintColor(editor);
        UpdateEditor(editor.Color);
    }

    void PaintColor(CategoryEditor editor)
    {
        editor.Color.SwatchColor = StatusDisplayForm.ParseColor(editor.ColorRgb);
        editor.Color.Text = $"Edit {editor.ColorRgb}";
        editor.Color.AccessibleName = $"{editor.ColorName} ({editor.ColorRgb})";
        ControlHelp.SetDetail(editor.Color, "Current accent " + editor.ColorRgb);
        editor.Color.Invalidate();
        categoryPreview?.RefreshPreview();
    }

    sealed class CategoryPreviewStrip(Dictionary<MapDisplayCategory, CategoryEditor> editors) : Control
    {
        const int Gap = 8;

        public CategoryPreviewStrip()
            : this([]) { }

        internal void RefreshPreview()
        {
            int height = MeasureHeight(Math.Max(LogicalToDeviceUnits(180), Width));
            if (Height != height)
                Height = height;
            Invalidate();
        }

        protected override void OnCreateControl()
        {
            base.OnCreateControl();
            SetStyle(
                ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer
                    | ControlStyles.UserPaint
                    | ControlStyles.ResizeRedraw,
                true
            );
            BackColor = AppTheme.Surface;
            AccessibleName = "Live category badge preview";
            TabStop = false;
        }

        static WardIcon IconFor(MapDisplayCategory category) =>
            category switch
            {
                MapDisplayCategory.KnownCheat or MapDisplayCategory.ReviewRequired => WardIcon.Warning,
                MapDisplayCategory.Trusted => WardIcon.Shield,
                _ => WardIcon.Clock,
            };

        int MeasureHeight(int maxWidth)
        {
            int dpi = DeviceDpi;
            int chipHeight = WardChip.Height(dpi);
            int gap = LogicalToDeviceUnits(Gap);
            int x = 0,
                rows = 1;
            foreach (var (category, editor) in editors)
            {
                string label = string.IsNullOrWhiteSpace(editor.Label.Text)
                    ? CategoryName(category)
                    : editor.Label.Text.Trim();
                int w = WardChip.Width(label, IconFor(category), dpi);
                if (x > 0 && x + w > maxWidth)
                {
                    rows++;
                    x = 0;
                }
                x += w + gap;
            }
            return rows * chipHeight + (rows - 1) * gap;
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            int width = proposedSize.Width > 0 ? proposedSize.Width : Math.Max(LogicalToDeviceUnits(240), Width);
            return new(width, MeasureHeight(width));
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            int height = MeasureHeight(Math.Max(LogicalToDeviceUnits(180), Width));
            if (Height != height)
                Height = height;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using var back = new SolidBrush(BackColor);
            e.Graphics.FillRectangle(back, ClientRectangle);
            int dpi = DeviceDpi;
            int chipHeight = WardChip.Height(dpi);
            int gap = LogicalToDeviceUnits(Gap);
            int x = 0,
                y = 0;
            foreach (var (category, editor) in editors)
            {
                string label = string.IsNullOrWhiteSpace(editor.Label.Text)
                    ? CategoryName(category)
                    : editor.Label.Text.Trim();
                var icon = IconFor(category);
                int w = Math.Min(Width, WardChip.Width(label, icon, dpi));
                if (x > 0 && x + w > Width)
                {
                    x = 0;
                    y += chipHeight + gap;
                }
                Color accent = StatusDisplayForm.ParseColor(editor.ColorRgb);
                WardChip.Draw(e.Graphics, new(x, y, w, chipHeight), label, icon, accent, dpi);
                x += w + gap;
            }
        }
    }

    static FlowLayoutPanel Vertical()
    {
        var content = new WardFlowPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new(14),
        };
        content.ControlAdded += (_, e) =>
        {
            if (e.Control is CheckBox check)
                check.Margin = new(0, 5, 0, 5);
        };
        content.SizeChanged += (_, _) =>
        {
            int width = Math.Max(
                240,
                content.ClientSize.Width - content.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 8
            );
            foreach (var label in content.Controls.OfType<Label>())
                label.MaximumSize = new(width, 0);
            foreach (var check in content.Controls.OfType<CheckBox>())
                check.MaximumSize = new(width, 0);
            foreach (var card in content.Controls.OfType<WardCard>())
            {
                int inner = Math.Max(180, width - card.Padding.Horizontal - 4);
                card.MaximumSize = new(width, 0);
                card.MinimumSize = new(width, 0);
                foreach (Control child in card.Controls)
                {
                    if (child is FlowLayoutPanel nested)
                    {
                        foreach (var label in nested.Controls.OfType<Label>())
                            label.MaximumSize = new(inner, 0);
                        foreach (var check in nested.Controls.OfType<CheckBox>())
                            check.MaximumSize = new(inner, 0);
                        foreach (var strip in nested.Controls.OfType<CategoryPreviewStrip>())
                            strip.Width = inner;
                    }
                }
            }
        };
        return content;
    }

    static void AddText(FlowLayoutPanel parent, string text, bool heading = false) =>
        parent.Controls.Add(
            new Label
            {
                Text = text,
                Font = heading ? AppTheme.Strong : AppTheme.Body,
                ForeColor = heading ? AppTheme.Info : AppTheme.Muted,
                AutoSize = true,
                MaximumSize = new(650, 0),
                Margin = new(0, heading && parent.Controls.Count > 0 ? 16 : 3, 0, 6),
                UseMnemonic = false,
            }
        );

    static Control Field(string text, Control control)
    {
        control.AccessibleName ??= text;
        if (control is NumericUpDown)
            control = new WardInputFrame(control) { Width = 124 };
        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Margin = new(0, 6, 0, 4),
        };
        var label = new Label
        {
            Text = text,
            Width = 195,
            Height = control.Height,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new(0, 0, 8, 0),
            UseMnemonic = false,
        };
        control.SizeChanged += (_, _) => label.Height = control.Height;
        row.Controls.Add(label);
        control.Margin = Padding.Empty;
        row.Controls.Add(control);
        return row;
    }

    static string CategoryName(MapDisplayCategory category) =>
        category switch
        {
            MapDisplayCategory.KnownCheat => "Known cheat",
            MapDisplayCategory.ReviewRequired => "Review required",
            MapDisplayCategory.Trusted => "Trusted identity",
            _ => "Unknown",
        };

    public Settings DiagnosticDraftSnapshot => ReadEditedSettings();
    public (bool Badge, int Categories, bool Saved) DiagnosticSnapshot =>
        (badgeMode.ChosenIndex != (int)BadgeMode.Never, categories.Count, EditedSettings != null);

    protected override void Dispose(bool disposing)
    {
        if (disposing && !resourcesDisposed)
        {
            resourcesDisposed = true;
            StopPreview();
            previewTimer.Dispose();
            tabFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
