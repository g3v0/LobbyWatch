using LobbyWatch;

// Startup runs before MainForm creates any observers. Reopening setup edits only
// the controls shared with Settings, never a second copy of the live profile.
internal sealed class SetupWizard : Form
{
    readonly Settings initial;
    readonly bool firstRun;
    readonly Label progress = AppTheme.Label("", AppTheme.Strong, AppTheme.Info);
    readonly Label heading = AppTheme.Label("", AppTheme.Heading);
    readonly Panel body = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    readonly WardButton back = new()
    {
        Name = "SetupBack",
        Text = "Back",
        AutoSize = true,
    };
    readonly WardButton next = new() { Name = "SetupNext", AutoSize = true };
    readonly WardToggle monitoring = Choice("SetupMonitoring", "Monitor Warcraft III");
    readonly WardToggle updates = Choice("SetupUpdates", "Offer map updates on startup");
    readonly WardToggle hud = Choice("SetupHud", $"Open the players HUD with {GameHudForm.ShortcutText} in Warcraft");
    readonly WardToggle room = Choice("SetupRoom", "Show player notes, ratings and map verdicts in lobbies");
    readonly WardToggle review = Choice("SetupReview", "Show match review after a game");
    readonly TextBox folder = new()
    {
        Name = "SetupFolder",
        ReadOnly = true,
        AccessibleName = "Map download folder",
    };
    readonly (string Title, Control Page)[] steps;
    int step;

    internal static bool Startup(string state)
    {
        var store = new SettingsStore(Path.Combine(state, "settings.json"));
        var loaded = store.Load();
        // An existing catalog identifies a returning user even if settings were never saved.
        if (!loaded.Missing || File.Exists(Path.Combine(state, "catalog.sqlite")))
            return true;
        using var wizard = new SetupWizard(loaded.Value, firstRun: true);
        while (wizard.ShowDialog() == DialogResult.OK)
        {
            try
            {
                store.Save(wizard.Choices);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                MessageBox.Show(
                    "Setup could not save your choices. Check the folder permissions and try again.\n\n"
                        + error.Message,
                    "LobbyWatch setup",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning
                );
            }
        }
        return false;
    }

    internal Settings Choices
    {
        get
        {
            var result = initial.DeepClone();
            result.MonitoringEnabled = monitoring.Checked;
            result.MapsFolder = folder.Text;
            result.Presentation.OfferMapUpdates = updates.Checked;
            result.Presentation.HudShortcut = hud.Checked;
            result.Presentation.JoinedLobbyAnnotations = room.Checked;
            result.Presentation.PostGameReview = review.Checked;
            return result;
        }
    }

    internal SetupWizard(Settings current, bool firstRun)
    {
        initial = current;
        this.firstRun = firstRun;
        Text = "LobbyWatch setup";
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AppTheme.Window(this);
        StartPosition = firstRun ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        ClientSize = new(636, 472);
        MinimumSize = SizeFromClientSize(new(568, 432));
        monitoring.Checked = current.MonitoringEnabled;
        folder.Text = current.MapsFolder;
        updates.Checked = current.Presentation.OfferMapUpdates;
        hud.Checked = current.Presentation.HudShortcut;
        room.Checked = current.Presentation.JoinedLobbyAnnotations;
        review.Checked = current.Presentation.PostGameReview;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new(24),
        };
        root.ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (var type in new[] { SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize })
            root.RowStyles.Add(new(type, 100));
        progress.AutoSize = heading.AutoSize = true;
        progress.Margin = Padding.Empty;
        heading.Margin = new(0, 4, 0, 16);
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 2,
            Margin = Padding.Empty,
        };
        header.ColumnStyles.Add(new(SizeType.Percent, 100));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.Controls.Add(progress, 0, 0);
        header.Controls.Add(heading, 0, 1);
        header.Controls.Add(stepIcon, 1, 0);
        header.SetRowSpan(stepIcon, 2);
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(body, 0, 1);

        var browse = new WardButton
        {
            Name = "SetupBrowse",
            Text = "Choose folder…",
            Symbol = WardIcon.Folder,
            AutoSize = true,
        };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                SelectedPath = folder.Text,
                Description = "Warcraft III downloads folder",
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                folder.Text = dialog.SelectedPath;
        };
        void ShowPath()
        {
            ControlHelp.SetDetail(folder, folder.Text);
            folder.Select(folder.TextLength, 0);
            folder.ScrollToCaret();
        }
        folder.HandleCreated += (_, _) => ShowPath();
        folder.TextChanged += (_, _) => ShowPath();
        var path = new TableLayoutPanel
        {
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Top,
            Margin = new(0, 4, 0, 12),
        };
        path.ColumnStyles.Add(new(SizeType.Percent, 100));
        path.ColumnStyles.Add(new(SizeType.AutoSize));
        path.Controls.Add(new WardInputFrame(folder) { Dock = DockStyle.Fill, Margin = new(0, 3, 8, 3) }, 0, 0);
        path.Controls.Add(browse, 1, 0);
        steps =
        [
            (
                firstRun ? "Welcome to LobbyWatch" : "Follow your games",
                Page(
                    Copy("Check maps before joining a lobby, keep private player notes and review past matches."),
                    monitoring,
                    Copy(
                        "LobbyWatch reads menu messages, specific parts of game memory and local maps. It saves lobby and player history on this PC and checks for map definitions online."
                    ),
                    Copy(
                        "Turn monitoring off to start paused. You can still use Check folder… to verify downloaded maps."
                    )
                )
            ),
            (
                "Find your maps",
                Page(
                    Copy(
                        "Choose the folder where Warcraft III saves downloaded maps. You can change it later in Settings → Maps."
                    ),
                    path,
                    updates,
                    Copy(
                        "With monitoring and local checks on, LobbyWatch can look for older maps while Warcraft is closed. You choose what to download."
                    )
                )
            ),
            (
                "While you play",
                Page(
                    room,
                    hud,
                    review,
                    firstAction,
                    Copy(
                        firstRun
                            ? "Use Advanced for Players, Matches, Local maps and catalogs. You can run setup again in Settings."
                            : "Apply or Save in Settings to use these choices. Other edits will stay in your draft."
                    )
                )
            ),
        ];
        foreach (var (_, page) in steps)
            body.Controls.Add(page);
        var cancel = new WardButton
        {
            Name = "SetupCancel",
            Text = firstRun ? "Exit setup" : "Cancel",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
            Anchor = AnchorStyles.Left,
        };
        var actions = new TableLayoutPanel
        {
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 1,
            Dock = DockStyle.Fill,
            Margin = new(0, 16, 0, 0),
        };
        actions.ColumnStyles.Add(new(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new(SizeType.AutoSize));
        actions.ColumnStyles.Add(new(SizeType.AutoSize));
        actions.Controls.Add(cancel, 0, 0);
        actions.Controls.Add(back, 1, 0);
        actions.Controls.Add(next, 2, 0);
        next.MinimumSize = new(112, 38);
        AppTheme.Button(next, primary: true);
        root.Controls.Add(actions, 0, 2);
        Controls.Add(root);
        AppTheme.Apply(this);
        CancelButton = cancel;
        AcceptButton = next;
        back.Click += (_, _) => ShowStep(step - 1);
        next.Click += (_, _) =>
        {
            if (step + 1 == steps.Length)
                DialogResult = DialogResult.OK;
            else
                ShowStep(step + 1);
        };
        ShowStep(0);
    }

    readonly WardSymbol stepIcon = new()
    {
        Size = new(52, 52),
        Margin = new(0, 0, 0, 12),
        Anchor = AnchorStyles.Right,
    };
    readonly Label firstAction = Copy("");

    void ShowStep(int index)
    {
        step = index;
        stepIcon.Symbol = index switch
        {
            0 => WardIcon.Logo,
            1 => WardIcon.Folder,
            _ => WardIcon.Players,
        };
        stepIcon.Invalidate();
        firstAction.Text = monitoring.Checked
            ? "Select a lobby in Custom Games to see its map status. Verified means LobbyWatch checked a matching file on this PC."
            : "Monitoring will be paused. Choose Resume monitoring when you want to follow Warcraft.";
        progress.Text = $"STEP  {index + 1}  OF  {steps.Length}";
        heading.Text = steps[index].Title;
        foreach (var (_, page) in steps)
            page.Visible = page == steps[index].Page;
        back.Enabled = index > 0;
        next.Text =
            index + 1 < steps.Length ? "Next"
            : firstRun ? "Start LobbyWatch"
            : "Use choices";
        ActiveControl = next;
    }

    static WardToggle Choice(string name, string text) =>
        new()
        {
            Name = name,
            Text = text,
            AutoSize = true,
            Margin = new(0, 4, 0, 6),
        };

    static Label Copy(string text) =>
        new()
        {
            AutoSize = true,
            Text = text,
            ForeColor = AppTheme.Muted,
            Dock = DockStyle.Top,
            Margin = new(0, 4, 0, 10),
            UseMnemonic = false,
        };

    static Control Page(params Control[] items)
    {
        var card = new WardCard
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Visible = false,
            Padding = new(18, 12, 18, 12),
        };
        var rows = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = items.Length,
        };
        rows.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < items.Length; i++)
        {
            rows.RowStyles.Add(new(SizeType.AutoSize));
            rows.Controls.Add(items[i], 0, i);
        }
        card.Controls.Add(rows);
        return card;
    }
}
