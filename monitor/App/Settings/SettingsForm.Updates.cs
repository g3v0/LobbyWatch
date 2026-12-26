using LobbyWatch;

internal sealed partial class SettingsForm
{
    internal const DialogResult UpdateNow = DialogResult.Yes;

    readonly WardComboBox appFrequency = new()
    {
        Name = "AppFrequency",
        Width = 340,
        DropDownStyle = ComboBoxStyle.DropDownList,
    };
    readonly WardToggle restartUpdatedApp = new()
    {
        Name = "RestartAfterUpdate",
        Text = "Restart LobbyWatch when updating or rolling back from Settings",
        AutoSize = true,
    };
    readonly WardComboBox updateChannel = new()
    {
        Name = "AppUpdateChannel",
        Width = 340,
        DropDownStyle = ComboBoxStyle.DropDownList,
    };
    readonly WardButton checkApp = UpdateButton("CheckAppNow", "Check now");
    readonly WardButton installApp = UpdateButton("InstallApp", "Download and install…");
    readonly WardButton remind = UpdateButton("RemindApp", "Remind me later");
    readonly WardButton skip = UpdateButton("SkipApp", "Skip version");
    readonly WardButton cancelUpdate = UpdateButton("CancelUpdate", "Cancel update");
    readonly WardButton finishUpdate = UpdateButton("FinishUpdate", "Update and restart");
    readonly WardButton cleanup = UpdateButton("CleanUpdates", "Remove unused versions…");
    readonly WardButton rollback = UpdateButton("RollbackApp", "Roll back…");
    readonly WardButton checkDefinitions = UpdateButton("CheckDefinitions", "Check definitions");
    readonly Label appStatus = UpdateLabel("AppUpdateStatus"),
        appMessage = UpdateLabel("AppUpdateMessage"),
        definitionStatus = UpdateLabel("DefinitionUpdateStatus"),
        definitionMessage = UpdateLabel("DefinitionUpdateMessage");
    readonly RichTextBox releaseNotes = new()
    {
        Name = "AppReleaseNotes",
        AccessibleName = "Release notes",
        ReadOnly = true,
        DetectUrls = false,
        TabStop = true,
        Width = 610,
        Height = 100,
        Visible = false,
        BorderStyle = BorderStyle.FixedSingle,
        ScrollBars = RichTextBoxScrollBars.Vertical,
        BackColor = AppTheme.Surface,
        ForeColor = AppTheme.Ink,
    };
    FlowLayoutPanel offerActions = null!;
    AppUpdateSession? session;
    Func<CatalogSource>? definitionSource;
    Func<bool>? checkingDefinitions;
    Func<Task>? refreshDefinitions;

    static WardButton UpdateButton(string name, string caption) =>
        new()
        {
            Name = name,
            Text = caption,
            AutoSize = true,
            Enabled = false,
        };

    static Label UpdateLabel(string name) =>
        new()
        {
            Name = name,
            AutoSize = true,
            ForeColor = AppTheme.Ink,
            MaximumSize = new(650, 0),
            UseMnemonic = false,
            AccessibleRole = AccessibleRole.StatusBar,
            Margin = new(0, 2, 0, 6),
        };

    TabPage UpdatesPage()
    {
        var page = new TabPage("Updates");
        var content = Vertical();
        page.Controls.Add(content);
        FlowLayoutPanel Actions(params Control[] buttons)
        {
            var row = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MaximumSize = new(660, 0),
                WrapContents = true,
                Margin = Padding.Empty,
            };
            row.Controls.AddRange(buttons);
            content.Controls.Add(row);
            return row;
        }

        AddText(content, "LobbyWatch   " + Application.ProductVersion.Split('+')[0], true);
        appFrequency.Items.AddRange(CheckSchedule.Application.Choices().Cast<object>().ToArray());
        appFrequency.SelectedItem = draft.AppSchedule;
        restartUpdatedApp.Checked = draft.RestartAfterUpdate;
        updateChannel.Items.AddRange(["Stable", "Stable and release candidates"]);
        updateChannel.SelectedIndex = draft.IncludeReleaseCandidates ? 1 : 0;
        content.Controls.Add(Field("Release channel", updateChannel));
        content.Controls.Add(Field("Check for updates", appFrequency));
        content.Controls.AddRange([restartUpdatedApp, appStatus, appMessage]);
        AppTheme.Button(finishUpdate, primary: true);
        offerActions = Actions(checkApp, installApp, remind, skip);
        Actions(cancelUpdate, finishUpdate, rollback, cleanup);
        content.Controls.Add(releaseNotes);
        AddText(content, "Signed map definitions", true);
        content.Controls.AddRange([definitionStatus, definitionMessage, checkDefinitions]);
        AddText(
            content,
            "Definitions apply automatically. Manage sources in Advanced → Catalog updates. Map file downloads are separate under Maps."
        );
        ControlHelp.Set(
            appFrequency,
            "Automatic app checks",
            "Get signed release details from GitHub. Only your approval starts a download."
        );
        ControlHelp.Set(
            updateChannel,
            "Release channel",
            "Stable includes final releases. Release candidates are preview builds. Changing channels never downgrades the app."
        );
        ControlHelp.Set(
            restartUpdatedApp,
            "Restart after updating",
            "This changes the button shown when an update is ready. A normal exit leaves LobbyWatch closed."
        );
        ControlHelp.Set(remind, "Remind me later", "Hide this version’s notification for 24 hours.");
        ControlHelp.Set(
            skip,
            "Skip version",
            "Hide this version’s notification. You can still install it from this page."
        );
        ControlHelp.Set(
            checkDefinitions,
            "Check definitions",
            "Refresh only the signed LobbyWatch catalog. Local map files stay on your computer."
        );

        appFrequency.ChosenChanged += (_, _) => RefreshUpdates();
        updateChannel.ChosenChanged += (_, _) => RefreshUpdates();
        restartUpdatedApp.CheckedChanged += (_, _) => RefreshUpdates();
        apply.EnabledChanged += (_, _) =>
        {
            if (session?.Pending != null)
                RefreshUpdates();
        };
        checkApp.Click += async (_, _) =>
        {
            if (session != null)
                await session.Check();
        };
        checkDefinitions.Click += async (_, _) =>
        {
            if (refreshDefinitions != null)
                await refreshDefinitions();
        };
        cancelUpdate.Click += (_, _) => session?.Cancel();
        finishUpdate.Click += (_, _) =>
        {
            if (session is not { Busy: false, Pending: not null } || saving || apply.Enabled)
                return;
            if (!session.GameClosed())
            {
                appMessage.Text = "Close Warcraft III and try again. The change is still queued.";
                appMessage.ForeColor = AppTheme.Danger;
                return;
            }
            DialogResult = UpdateNow;
        };
        installApp.Click += async (_, _) =>
        {
            if (session?.Offer is { } offer)
                await ConfirmAppChange(offer);
        };
        cleanup.Click += async (_, _) =>
        {
            if (
                session != null
                && MessageBox.Show(
                    this,
                    "Permanently remove verified, unused LobbyWatch versions? The original, current, rollback and backup versions stay available. Close Warcraft III first.",
                    "Remove unused versions",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2
                ) == DialogResult.OK
            )
                await session.CleanUnused();
        };
        rollback.Click += async (_, _) => await ConfirmAppChange(null);
        remind.Click += (_, _) => DismissUpdate(true);
        skip.Click += (_, _) => DismissUpdate(false);
        RefreshUpdates();
        RefreshDefinitions();
        return page;
    }

    internal void ConnectUpdates(
        AppUpdateSession? updates,
        Func<CatalogSource> source,
        Func<Task> refresh,
        Func<bool> busy,
        bool select
    )
    {
        session = updates;
        definitionSource = source;
        refreshDefinitions = refresh;
        checkingDefinitions = busy;
        if (updates != null)
        {
            updates.Changed += RefreshUpdates;
            Disposed += (_, _) => updates.Changed -= RefreshUpdates;
        }
        RefreshUpdates();
        RefreshDefinitions();
        if (select)
            tabs.SelectedTab = updatesPage;
    }

    static string LastChecked(DateTime utc) =>
        utc == default ? "No successful check yet" : $"Last success   {utc.ToLocalTime():g}";

    internal void RefreshDefinitions()
    {
        if (IsDisposed)
            return;
        if (definitionSource?.Invoke() is not { } source)
        {
            definitionStatus.Text = "Checks are unavailable in preview.";
            return;
        }
        bool checking = checkingDefinitions?.Invoke() == true;
        bool monitoringOn = (latest?.Invoke() ?? draft).MonitoringEnabled;
        definitionStatus.Text =
            $"Revision {source.Revision}   ·   {source.Count:N0} entries   ·   {LastChecked(source.CheckedUtc)}";
        definitionMessage.Text =
            !source.Enabled ? "Disabled in Catalog updates."
            : source.Error.Length > 0 ? source.Error
            : !source.CanCheck ? "Offline. No signed feed configured."
            : checking ? "Checking catalogs…"
            : source.Schedule.Manual ? "Manual checks only."
            : $"{source.Schedule.Label} while monitoring   ·   Next check   {CheckSchedule.Describe(source.NextCheck, monitoringOn)}";
        definitionMessage.ForeColor = source.Error.Length > 0 ? AppTheme.Danger : AppTheme.Muted;
        checkDefinitions.Enabled = session != null && source.CanCheck && !checking;
    }

    void RefreshUpdates()
    {
        if (IsDisposed)
            return;
        var current = latest?.Invoke() ?? draft;
        bool changes =
            (updateChannel.ChosenIndex == 1) != current.IncludeReleaseCandidates
            || restartUpdatedApp.Checked != current.RestartAfterUpdate
            || !Equals(appFrequency.ChosenItem, current.AppSchedule);
        var offer = session?.Offer;
        bool idle = session is { Busy: false, Pending: null } && !changes;
        bool ready = session is { Busy: false, Pending: not null };
        bool canCancel = session?.CanCancel == true;
        offerActions.SetVisible(!canCancel);
        cleanup.SetVisible(!canCancel);
        cleanup.Enabled = idle && session!.Packaged;
        checkApp.Enabled = idle;
        installApp.Enabled = idle && offer != null && session!.Packaged;
        remind.Enabled = skip.Enabled = idle && session!.Notify;
        cancelUpdate.SetVisible(canCancel);
        cancelUpdate.Enabled = canCancel;
        finishUpdate.SetVisible(ready);
        finishUpdate.Enabled = ready && !changes && !saving && !apply.Enabled;
        if (ready)
            finishUpdate.Text = FinishCaption(session!.RollbackPending);
        rollback.SetVisible(!canCancel && session?.Previous != null);
        rollback.Enabled = idle && session!.Previous != null;
        if (session == null)
        {
            appStatus.Text = "App checks are unavailable in preview.";
            return;
        }
        string available =
            session.RollbackPending ? $"Ready to roll back to {session.Previous}"
            : ready ? $"Update {offer?.Version} downloaded and verified"
            : offer != null ? $"Update available   {offer.Version}   ({offer.Size / 1048576d:N1} MB)"
            : session.Latest != null ? "No newer version on this channel"
            : session.LastCheck == default ? "No release details yet"
            : "No releases on this channel";
        appStatus.Text =
            available
            + "   ·   "
            + LastChecked(session.LastCheck)
            + (
                session.NextCheck is { } next && session.Pending == null && !session.Busy
                    ? $"   ·   Next check   {CheckSchedule.Describe(next)}"
                    : ""
            );
        appMessage.Text =
            ready && (saving || apply.Enabled) ? "Apply your unsaved settings before continuing."
            : changes ? "Apply the pending update preferences first."
            : session.Activity != "" ? session.Activity
            : ready ? "Close Warcraft III first. A normal exit applies the change and leaves LobbyWatch closed."
            : session.Error != "" ? session.Error
            : session.Muted != "" ? session.Muted
            : !session.Packaged ? "Install from an extracted Windows release to enable in-app upgrades."
            : session.Outcome != "" ? session.Outcome
            : "Downloads need your approval. You can install as soon as the download finishes or on exit.";
        appMessage.ForeColor = session.Error != "" && !changes && !ready ? AppTheme.Danger : AppTheme.Muted;
        string notes = offer == null || session.RollbackPending ? "" : $"What’s new in {offer.Version}\n{offer.Notes}";
        if (releaseNotes.Text != notes)
            releaseNotes.Text = notes;
        releaseNotes.SetVisible(notes != "");
    }

    string FinishCaption(bool rollingBack) =>
        (rollingBack ? "Roll back" : "Update") + (restartUpdatedApp.Checked ? " and restart" : " and exit");

    void DismissUpdate(bool later)
    {
        try
        {
            session?.Dismiss(later);
        }
        catch (Exception e)
        {
            appMessage.Text = "Could not save your reminder. " + e.Message;
        }
    }

    async Task ConfirmAppChange(AppRelease? offer)
    {
        if (session == null)
            return;
        string action =
            offer != null
                ? $"Download {offer.Version} and install it now or on exit?"
                : $"Roll back to {session.Previous} now or on exit?\nThis changes the app only. Older versions may be unable to read newer history.";
        string finish = FinishCaption(offer == null);
        if (
            MessageBox.Show(
                this,
                $"{action}\n\nClose Warcraft III first. When ready, choose “{finish}” here. A normal exit applies the change and leaves LobbyWatch closed.\n\nYou can cancel the change here before exiting.",
                "LobbyWatch updates",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2
            ) != DialogResult.Yes
        )
            return;
        try
        {
            await session.Queue(offer);
        }
        catch (Exception e)
        {
            if (!IsDisposed)
                appMessage.Text = e.Message;
        }
    }
}
