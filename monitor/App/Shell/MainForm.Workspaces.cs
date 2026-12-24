using LobbyWatch;

internal sealed partial class MainForm
{
    enum WorkspaceId
    {
        Monitor,
        Players,
        History,
        LocalMaps,
        Listings,
        Catalog,
        Sources,
        Status,
        FolderCheck,
    }

    static bool RequiresAdvancedMode(WorkspaceId page) => page is not (WorkspaceId.Monitor or WorkspaceId.FolderCheck);

    readonly Panel workspaceHost = new()
    {
        Name = "WorkspaceHost",
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
    };
    readonly Panel workspaceBody = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    readonly Dictionary<WorkspaceId, WardButton> navigation = [];
    readonly Dictionary<WorkspaceId, WorkspaceForm> workspaces = [];
    readonly Dictionary<WorkspaceId, (Size Size, Size Minimum)> workspaceSizes = [];
    readonly WardButton windowAction = new()
    {
        Name = "WorkspaceWindow",
        Text = "Open in window",
        Symbol = WardIcon.PopOut,
    };
    readonly Label detachedNote = AppTheme.Label(
        "This workspace is open in a separate window.\nChoose Bring back to return it here.",
        color: AppTheme.Muted
    );
    Control? monitorPage;
    TableLayoutPanel? workspacePage;
    WorkspaceId activeWorkspace = WorkspaceId.Monitor;
    bool exiting;

    Control BuildWorkspaceHost(Control dashboard)
    {
        monitorPage = dashboard;
        workspaceHost.Controls.Add(dashboard);
        workspacePage = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 1,
            Margin = Padding.Empty,
            Visible = false,
        };
        workspacePage.ColumnStyles.Add(new(SizeType.Percent, 100));
        workspacePage.RowStyles.Add(new(SizeType.Percent, 100));
        windowAction.Click += (_, _) =>
        {
            try
            {
                ToggleWorkspaceWindow();
            }
            catch (Exception error)
            {
                ShowError(error);
            }
        };
        ControlHelp.Set(
            windowAction,
            "Move this workspace",
            "Open the same workspace in a separate resizable window, keeping its selection and unsaved edits. Close that window or choose Bring back to return it here."
        );
        detachedNote.TextAlign = ContentAlignment.MiddleCenter;
        workspaceBody.Controls.Add(detachedNote);
        detachedNote.Visible = false;
        workspacePage.Controls.Add(workspaceBody, 0, 0);
        workspaceHost.Controls.Add(workspacePage);
        return workspaceHost;
    }

    WorkspaceForm OpenWorkspace(WorkspaceId key, Func<WorkspaceForm> create)
    {
        // A direct link such as Match History from a review belongs in the full workspace.
        if (RequiresAdvancedMode(key) && !advancedMode.Checked)
            advancedMode.Checked = true;
        if (!workspaces.TryGetValue(key, out var page) || page.IsDisposed)
        {
            page = create();
            RememberDividers(page);
            workspaces[key] = page;
            workspaceSizes[key] = (page.Size, page.MinimumSize);
            EmbedWorkspace(page);
        }
        ShowWorkspace(key);
        return page;
    }

    // Bind once when the workspace is created. Docking, tab switches and window
    // resizing reuse the same controls and never write a transient size to disk.
    void RememberDividers(Control root)
    {
        var bound = new HashSet<WardSplit>();
        void Bind(Control parent)
        {
            // The replay archive can first appear after reloading saved ratings.
            if (parent is TabControl tabs)
                tabs.ControlAdded += (_, e) =>
                {
                    if (e.Control is TabPage tab)
                        Bind(tab);
                };
            if (parent is WardSplit split && split.Name.Length > 0 && bound.Add(split))
            {
                if (settings.Presentation.WorkspaceSplits.TryGetValue(split.Name, out double share))
                    split.Share = share;
                split.ShareChosen += value =>
                {
                    var saved = settings.Presentation.WorkspaceSplits;
                    if (split.HasChosenShare)
                        saved[split.Name] = value;
                    else
                        saved.Remove(split.Name);
                    if (preview)
                        return;
                    try
                    {
                        SaveSettings();
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        status.Text = error.Message;
                    }
                };
            }
            foreach (Control child in parent.Controls)
                Bind(child);
        }
        Bind(root);
    }

    void ShowWorkspace(WorkspaceId key)
    {
        activeWorkspace = key;
        UpdateProgressVisibility();
        workspaceHost.SuspendLayout();
        try
        {
            SetNavigationSelection();
            foreach (var (name, page) in workspaces)
                if (!page.TopLevel)
                    page.Visible = name == key;
            monitorPage!.Visible = key == WorkspaceId.Monitor;
            workspacePage!.Visible = key != WorkspaceId.Monitor;
            windowAction.Visible = key != WorkspaceId.Monitor;
            if (key == WorkspaceId.Monitor)
            {
                monitorPage.BringToFront();
                RefreshQuickPlayers();
            }
            else
            {
                workspacePage.BringToFront();
                var page = workspaces[key];
                detachedNote.Visible = page.TopLevel;
                if (page.TopLevel)
                {
                    detachedNote.BringToFront();
                    ActivateWindow(page);
                }
                else
                {
                    page.BringToFront();
                    page.Show();
                }
                SetWindowActionCaption();
            }
        }
        finally
        {
            workspaceHost.ResumeLayout(true);
        }
    }

    void EmbedWorkspace(WorkspaceForm page)
    {
        page.ReturnToWorkspace = null;
        page.Hide();
        page.Owner = null;
        page.TopLevel = false;
        page.FormBorderStyle = FormBorderStyle.None;
        page.MinimumSize = Size.Empty;
        page.Dock = DockStyle.Fill;
        page.Margin = Padding.Empty;
        workspaceBody.Controls.Add(page);
        page.Show();
    }

    void ToggleWorkspaceWindow()
    {
        if (!workspaces.TryGetValue(activeWorkspace, out var page))
            return;
        WorkspaceId key = activeWorkspace;
        if (page.TopLevel)
        {
            EmbedWorkspace(page);
            ShowWorkspace(key);
            return;
        }
        var sizes = workspaceSizes[key];
        page.Hide();
        workspaceBody.Controls.Remove(page);
        page.Dock = DockStyle.None;
        page.TopLevel = true;
        page.FormBorderStyle = FormBorderStyle.Sizable;
        page.MinimumSize = sizes.Minimum;
        page.Size = sizes.Size;
        page.StartPosition = FormStartPosition.CenterParent;
        page.ReturnToWorkspace = () =>
        {
            if (IsDisposed || servicesDisposed || page.IsDisposed)
                return;
            EmbedWorkspace(page);
            ShowWorkspace(advancedMode.Checked || !RequiresAdvancedMode(key) ? key : WorkspaceId.Monitor);
        };
        page.Show(this);
        ShowWorkspace(key);
    }

    void DisposeWorkspaces()
    {
        foreach (var page in workspaces.Values)
        {
            page.ReturnToWorkspace = null;
            page.Dispose();
        }
        workspaces.Clear();
    }

    void RequestExit()
    {
        exiting = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing && settings.Presentation.CloseToTray && tray.Visible)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (e.CloseReason is CloseReason.UserClosing or CloseReason.ApplicationExitCall)
        {
            if (postGameWindow is { IsDisposed: false } review && !review.CanLeaveEditor())
            {
                e.Cancel = true;
                exiting = false;
                return;
            }
            foreach (var page in workspaces.Values.OfType<PlayersForm>())
                if (!page.CanLeaveEditor())
                {
                    e.Cancel = true;
                    exiting = false;
                    return;
                }
        }
        base.OnFormClosing(e);
    }

    internal string DiagnosticActiveWorkspace => activeWorkspace.ToString();

    internal WorkspaceForm? DiagnosticWorkspace(string name) =>
        Enum.TryParse<WorkspaceId>(name, out var page) && page.ToString() == name
            ? workspaces.GetValueOrDefault(page)
            : null;

    internal void DiagnosticTray(bool enabled)
    {
        settings.Presentation.CloseToTray = enabled;
        tray.Visible = true;
    }

    internal void DiagnosticMinimizeToTray(bool enabled)
    {
        settings.Presentation.MinimizeToTray = enabled;
        tray.Visible = true;
    }

    internal void DiagnosticExit() => RequestExit();
}
