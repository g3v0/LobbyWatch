using LobbyWatch;

internal sealed partial class MainForm
{
    WardButton settingsButton = null!;
    readonly WardCard updateBanner = new()
    {
        Name = "AppUpdateBanner",
        Dock = DockStyle.Fill,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Margin = new(12, 10, 12, 0),
        Padding = new(10, 6, 6, 6),
        BackColor = AppTheme.RailHover,
        Visible = false,
    };
    readonly Label updateTitle = AppTheme.Label("", AppTheme.Strong);
    WardButton remindLater = null!;
    (string? Version, bool Busy) displayedOffer;
    AppUpdateSession? appUpdates;
    SettingsForm? openSettings;
    ToolStripMenuItem? updateItem;
    internal bool NormalExit { get; private set; }
    internal bool UpdateNow { get; private set; }

    Control BuildUpdateBanner()
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 4,
            RowCount = 1,
            Margin = Padding.Empty,
            BackColor = updateBanner.BackColor,
        };
        row.ColumnStyles.Add(new(SizeType.AutoSize));
        row.ColumnStyles.Add(new(SizeType.Percent, 100));
        row.ColumnStyles.Add(new(SizeType.AutoSize));
        row.ColumnStyles.Add(new(SizeType.AutoSize));
        var icon = new WardSymbol
        {
            Symbol = WardIcon.ArrowUp,
            ForeColor = AppTheme.Info,
            Size = new(28, 28),
            Anchor = AnchorStyles.None,
            Margin = new(0, 0, 8, 0),
        };
        updateTitle.AutoEllipsis = true;
        var view = Button("View update", () => ShowSettings(true));
        view.Name = "ViewAppUpdate";
        AppTheme.Button(view, primary: true);
        remindLater = Button("Later", () => appUpdates?.Dismiss(later: true));
        remindLater.Name = "RemindAppLater";
        ControlHelp.Set(view, "View update", "Read the release notes and choose whether to install this update.");
        ControlHelp.Set(remindLater, "Remind me later", "Hide this version’s notification for 24 hours.");
        foreach (var button in new[] { view, remindLater })
        {
            button.Anchor = AnchorStyles.Right;
            button.Margin = new(6, 0, 0, 0);
        }
        row.Controls.Add(icon, 0, 0);
        row.Controls.Add(updateTitle, 1, 0);
        row.Controls.Add(view, 2, 0);
        row.Controls.Add(remindLater, 3, 0);
        updateBanner.Controls.Add(row);
        return updateBanner;
    }

    // Preview windows stay offline unless the isolated update runner supplies
    // its own session and loopback transport.
    internal AppUpdateSession ConnectUpdates(PortableUpdates installation, AppUpdateSession? isolated = null)
    {
        var session = appUpdates = isolated
            ?? new AppUpdateSession(state, installation, Application.ProductVersion.Split('+')[0], () => settings);
        updateItem = new ToolStripMenuItem("Updates…", null, (_, _) =>
        {
            Restore();
            ShowSettings(true);
        });
        tray.ContextMenuStrip!.Items.Insert(tray.ContextMenuStrip.Items.Count - 1, updateItem);
        session.Changed += RefreshUpdateNotice;
        Shown += (_, _) =>
        {
            installation.Acknowledge();
            RefreshUpdateNotice();
            session.Tick();
        };
        clock.Tick += (_, _) =>
        {
            session.Tick();
            RefreshUpdateNotice();
        };
        FormClosed += (_, e) =>
        {
            NormalExit = e.CloseReason is CloseReason.UserClosing or CloseReason.ApplicationExitCall;
            session.Changed -= RefreshUpdateNotice;
        };
        return session;
    }

    void RefreshUpdateNotice()
    {
        if (appUpdates == null || updateItem == null || servicesDisposed)
            return;
        string? offer = appUpdates.Notify ? appUpdates.Offer?.Version : null;
        string caption = appUpdates.Pending != null ? "Settings · Ready" : "Settings";
        if (settingsButton.Text != caption)
            settingsButton.Text = caption;
        string trayText =
            appUpdates.Pending != null ? appUpdates.Pending + " · Ready…"
            : offer != null ? $"Update available · {offer}…"
            : "Updates…";
        if (updateItem.Text != trayText)
            updateItem.Text = trayText;
        RenderUpdateBanner(appUpdates.CanCancel ? null : offer, appUpdates.Busy);
    }

    void RenderUpdateBanner(string? version, bool busy)
    {
        // A match only hides the offer. It must not start the 24-hour reminder.
        if (
            version != null
            && (previewMenuView?.Menu ?? menuObserver.Snapshot).Phase is MenuPhase.Loading or MenuPhase.Playing
        )
            version = null;
        if (displayedOffer == (version, busy))
            return;
        displayedOffer = (version, busy);
        if (version != null)
        {
            string title = $"LobbyWatch {version} is available";
            if (updateTitle.Text != title)
            {
                updateTitle.Text = title;
                ControlHelp.SetDetail(updateTitle, title);
            }
            remindLater.Enabled = !busy;
        }
        updateBanner.SetVisible(version != null);
    }
}
