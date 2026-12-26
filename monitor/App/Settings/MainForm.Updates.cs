using LobbyWatch;

internal sealed partial class MainForm
{
    WardButton settingsButton = null!;
    AppUpdateSession? appUpdates;
    SettingsForm? openSettings;
    ToolStripMenuItem? updateItem;
    internal bool NormalExit { get; private set; }
    internal bool UpdateNow { get; private set; }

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
        string caption =
            appUpdates.Pending != null ? "Settings · Ready"
            : appUpdates.Notify ? "Settings · Update"
            : "Settings";
        if (settingsButton.Text != caption)
            settingsButton.Text = caption;
        string trayText =
            appUpdates.Pending != null ? appUpdates.Pending + " · Ready…"
            : appUpdates.Notify ? $"Update available · {appUpdates.Offer!.Version}…"
            : "Updates…";
        if (updateItem.Text != trayText)
            updateItem.Text = trayText;
    }
}
