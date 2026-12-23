using LobbyWatch;

internal static partial class Program
{
    static void CheckSetupAndReset(string root, Action<bool, string> check)
    {
        var initial = new Settings
        {
            MapsFolder = @"C:\Fixture\Downloads",
            GameExecutable = @"C:\Fixture\Warcraft.exe",
            MonitoringEnabled = false,
            Presentation = new()
            {
                AdvancedMode = true,
                CloseToTray = true,
                LocalSkill = true,
                HudOffset = new(37, 18),
                OfferMapUpdates = true,
                HudShortcut = false,
            },
            Observation = new() { MenuTransport = MenuTransportKind.Disabled, RequireMenuConfirmation = true },
        };
        initial.Presentation.Unknown.Label = "Mine";
        initial.Presentation.Unknown.ColorRgb = "#225599";
        var before = Json.Write(initial);
        using var form = new SettingsForm(initial) { ShowInTaskbar = false };
        form.Show();
        var tabs = (TabControl)form.Controls.Find("SettingsTabs", true).Single();
        Button Action(string name) => (Button)form.Controls.Find(name, true).Single();
        CheckBox Toggle(string name) => (CheckBox)form.Controls.Find(name, true).Single();
        void Modal<T>(Action open, Action<T> respond)
            where T : Form
        {
            Exception? failure = null;
            form.BeginInvoke(() =>
            {
                var dialog = Application.OpenForms.OfType<T>().Single(f => f.Modal);
                try
                {
                    respond(dialog);
                }
                catch (Exception error)
                {
                    failure = error;
                    dialog.Close();
                }
            });
            open();
            if (failure != null)
                throw failure;
        }
        void Click(Form dialog, string name) => ((Button)dialog.Controls.Find(name, true).Single()).PerformClick();
        string profile = Path.Combine(root, "setup-profile");
        var store = new SettingsStore(Path.Combine(profile, "settings.json"));
        Modal<SetupWizard>(
            () => check(!SetupWizard.Startup(profile), "Cancel exits first use before monitoring"),
            wizard =>
            {
                check(
                    ((CheckBox)wizard.Controls.Find("SetupMonitoring", true).Single()).Checked,
                    "First use explains the normal monitoring default"
                );
                Click(wizard, "SetupCancel");
            }
        );
        check(store.Load().Missing, "Cancel leaves the first launch available");
        Modal<SetupWizard>(
            () => check(SetupWizard.Startup(profile), "Completing setup permits startup"),
            wizard =>
            {
                wizard.Size = wizard.MinimumSize;
                ((CheckBox)wizard.Controls.Find("SetupMonitoring", true).Single()).Checked = false;
                Click(wizard, "SetupNext");
                var offers = (CheckBox)wizard.Controls.Find("SetupUpdates", true).Single();
                check(!offers.Checked && offers.Visible, "Startup offers require opt-in");
                offers.Checked = true;
                Click(wizard, "SetupBack");
                Click(wizard, "SetupNext");
                check(offers.Checked, "Going back preserves choices");
                Click(wizard, "SetupNext");
                Click(wizard, "SetupNext");
            }
        );
        check(
            store.Load() is { Missing: false, Value.MonitoringEnabled: false, Value.Presentation.OfferMapUpdates: true }
                && SetupWizard.Startup(profile),
            "Saved setup choices skip subsequent prompts"
        );
        var label = form.Controls.Find("CategoryLabel.Unknown", true).Single();
        label.Text = "Pending";
        Modal<SetupWizard>(Action("RunSetup").PerformClick, wizard =>
        {
            check(
                !wizard.Choices.MonitoringEnabled && wizard.Choices.Presentation.Unknown.Label == "Pending",
                "Setup starts with pending edits"
            );
            Click(wizard, "SetupNext");
            ((CheckBox)wizard.Controls.Find("SetupUpdates", true).Single()).Checked = false;
            Click(wizard, "SetupNext");
            Click(wizard, "SetupNext");
        });
        check(
            !Toggle("MapUpdatesSetting").Checked && label.Text == "Pending" && Json.Write(initial) == before,
            "Reopened setup edits the draft only"
        );
        var query = (TextBox)form.Controls.Find("FindSetting", true).Single();
        check(
            GameHudForm.ShortcutKey == Keys.G && Toggle("HudShortcutSetting").Text.Contains("Ctrl+Shift+G"),
            "Settings names the registered Ctrl+Shift+G HUD shortcut"
        );
        query.Text = "HUD shortcut";
        Action("NextSetting").PerformClick();
        check(
            tabs.SelectedTab?.Text == "In game" && Toggle("HudShortcutSetting").Focused,
            "Search selects and focuses the matching field"
        );
        query.Text = "no such preference";
        check(!Action("NextSetting").Enabled, "An unmatched query cannot navigate to stale results");
        void Reset(bool confirm)
        {
            Modal<Form>(Action("ResetPage").PerformClick, dialog =>
            {
                check(
                    dialog.Name == "ResetSettingsPrompt" && dialog.AcceptButton == dialog.CancelButton,
                    "Reset confirmation defaults to Cancel"
                );
                if (confirm)
                    Click(dialog, "ConfirmReset");
                else
                    ((Button)dialog.CancelButton!).PerformClick();
            });
        }
        Reset(false);
        check(!Toggle("HudShortcutSetting").Checked, "Cancel reset leaves this tab and its draft intact");
        Reset(true);
        check(
            Toggle("HudShortcutSetting").Checked && !Toggle("MonitoringSetting").Checked && label.Text == "Pending",
            "Confirmed reset affects just the active page"
        );
        foreach (TabPage page in tabs.TabPages)
        {
            tabs.SelectedTab = page;
            Reset(true);
        }
        var expected = new Settings
        {
            Presentation = new() { AdvancedMode = true, HudOffset = new(37, 18) },
        };
        check(
            Json.Write(form.DiagnosticDraftSnapshot) == Json.Write(expected)
                && Json.Write(initial) == before
                && Action("ApplySettings").Enabled,
            "All pages restore defaults while preserving mode, HUD position and live settings"
        );
        Action("ApplySettings").PerformClick();
        check(
            form.Visible && !Action("ApplySettings").Enabled && Json.Write(form.EditedSettings) == Json.Write(expected),
            "Apply accepts reset choices without closing Settings"
        );
        form.Close();
    }
}
