using LobbyWatch;

internal static partial class Program
{
    static void LobbyWatchSmoke(string destination)
    {
        string output = Path.GetFullPath(destination),
            root = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(root);
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok)
                throw new Exception(message);
            checks++;
        }
        void Picture(Form form, string name)
        {
            PreviewHandles(form);
            form.PerformLayout();
            using var image = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
            image.Save(Path.Combine(root, name + ".png"));
        }
        try
        {
            Check(
                MainForm.MapIdentityCaption(MapDisplayCategory.KnownCheat, true, false) == "Known cheat",
                "Verified local cheat evidence remains a warning badge"
            );
            Check(
                MainForm.MapIdentityCaption(MapDisplayCategory.Trusted, false, true) == "Needs recheck",
                "Historical identity explains the pending file check without implying a previous lobby"
            );
            string state = Path.Combine(root, "isolated-state");
            var store = new SettingsStore(Path.Combine(state, "settings.json"));
            var initial = new Settings
            {
                MapsFolder = @"C:\Maps\Download",
                Observation = new()
                {
                    MenuTransport = MenuTransportKind.Disabled,
                    ListingIdentityEnabled = false,
                    FollowHighlightedLobby = false,
                },
            };
            store.Save(initial);
            var notes = new PlayerNotesStore(Path.Combine(state, "players.json"));
            foreach (
                var (name, note, avoid) in new[]
                {
                    ("SampleVetch#3136", "Coordinate lanes before starting.", false),
                    ("SampleSedge#3134", "Private reminder from an earlier match.", true),
                    ("SampleThyme#3135", "Good communication.", false),
                    ("SampleSage#3133", "Played Legion together.", false),
                }
            )
            {
                Wc3.SimpleApi.BattleTag.TryParse(name, out var tag);
                notes.Save(tag!, note, avoid, null);
            }
            using (var form = new MainForm(true, state, false))
            {
                form.DiagnosticClearRows();
                form.DiagnosticReviewRows();
                var mode = (CheckBox)form.Controls.Find("AdvancedMode", true).Single();
                Check(
                    !mode.Checked && !form.DiagnosticSettings.Presentation.AdvancedMode,
                    "Normal mode is the default"
                );
                Check(
                    form.Width <= 830
                        && form.Height == Math.Clamp(Screen.FromPoint(Cursor.Position).WorkingArea.Height, 580, 740)
                        && form.MinimumSize.Width <= 760
                        && form.Controls.Find("MenuAction.Recent", true).Length == 1
                        && form.Controls.Find("SimpleRoster", true).Length == 1,
                    "Simple opens on a compact current roster with a separate History destination"
                );
                form.ShowInTaskbar = false;
                form.Show();
                var initialBounds = form.Bounds;
                var workArea = Screen.FromControl(form).WorkingArea;
                foreach (var requested in new[] { new Size(1260, 800), new Size(1110, 820), new Size(1320, 660) })
                {
                    form.Bounds = new(workArea.Location, requested);
                    var before = form.Bounds;
                    mode.Checked = true;
                    var expected = new Size(
                        Math.Clamp(
                            before.Width,
                            form.MinimumSize.Width,
                            Math.Max(workArea.Width, form.MinimumSize.Width)
                        ),
                        Math.Clamp(
                            before.Height,
                            form.MinimumSize.Height,
                            Math.Max(workArea.Height, form.MinimumSize.Height)
                        )
                    );
                    Check(
                        form.Bounds == new Rectangle(before.Location, expected),
                        $"Advanced should keep resized Simple bounds {before} except for its minimum, got {form.Bounds}"
                    );
                    mode.Checked = false;
                    Check(form.Bounds == before, $"Back to Simple should restore {before}, got {form.Bounds}");
                }
                form.Bounds = initialBounds;
                foreach (bool advanced in new[] { false, true, false })
                {
                    mode.Checked = advanced;
                    var help = form.Controls.Find("OpenHelp", true).Single();
                    Check(
                        help.Text.Contains("Help (F1)")
                            && help.Text.Contains("v" + Application.ProductVersion.Split('+')[0])
                            && help.PreferredSize.Width <= help.Width,
                        $"Help and the running version fit in both modes ({help.Text}, {help.Width}px)"
                    );
                    var saved = store.Load().Value;
                    var monitoring = form.Controls.Find("MonitoringState", true).Single();
                    var footer = (TableLayoutPanel)monitoring.Parent!;
                    Check(
                        monitoring.Visible == advanced && (advanced || footer.Height <= 1),
                        $"Only Advanced reserves space for routine monitoring state ({footer.Height}px)"
                    );
                    Check(saved.Presentation.AdvancedMode == advanced, "Mode changes persist");
                    Check(
                        Json.Write(saved.Observation) == Json.Write(initial.Observation)
                            && saved.MonitoringEnabled == initial.MonitoringEnabled,
                        "Mode changes leave permissions and monitoring untouched"
                    );
                    foreach (
                        string name in new[]
                        {
                            "Players",
                            "History",
                            "LocalMaps",
                            "Listings",
                            "Catalog",
                            "Sources",
                            "Status",
                        }
                    )
                    {
                        var control = form.Controls.Find("MenuAction." + name, true).Single();
                        var parent = (TableLayoutPanel)control.Parent!;
                        Check(
                            (parent.RowStyles[parent.GetRow(control)].Height > 0) == advanced,
                            "Specialist navigation follows mode: " + name
                        );
                    }
                    foreach (var (name, size) in new[] { ("normal", new Size(1320, 880)), ("small", form.MinimumSize) })
                    {
                        form.Size = size;
                        form.RenderHighlightedStatus(
                            new("Legion TD 11.4c-hf9", "Official release (Verified)", "", "#187C5C", true)
                            {
                                Category = MapDisplayCategory.Trusted,
                            }
                        );
                        Picture(form, "lobbywatch-" + (advanced ? "advanced-" : "normal-") + name);
                        if (!advanced)
                        {
                            var rosterPane = form.Controls.Find("SimpleRoster", true).Single();
                            var map = form.Controls.Find("CurrentMapCard", true).Single();
                            Check(
                                map.Visible
                                    && rosterPane.Visible
                                    && map.Bottom <= rosterPane.Parent!.Top
                                    && !form.Controls.Find("MonitorSplit", true).Single().Visible,
                                "Simple isolates the live roster"
                            );
                            foreach (
                                var button in map
                                    .Controls.Find("CurrentMapActions", true)
                                    .Single()
                                    .Controls.OfType<WardButton>()
                                    .Where(b => b.Visible)
                            )
                                Check(
                                    button.CanShowText(button.Text, button.Width)
                                        && button.Parent!.ClientRectangle.Contains(button.Bounds),
                                    "Current action fits " + button.Text
                                );
                            Check(
                                map.Height <= map.LogicalToDeviceUnits(76),
                                $"Live verdict stays close to the height of the waiting card ({map.Height})"
                            );
                            var before = form.Bounds;
                            ((Button)form.Controls.Find("MenuAction.Recent", true).Single()).PerformClick();
                            Check(
                                form.Bounds == before
                                    && form.Controls.Find("ViewVisitPlayers", true).SingleOrDefault()
                                        is { Visible: true },
                                "History keeps the chosen bounds and offers the selected game's players"
                            );
                            Check(
                                !map.Visible
                                    && !rosterPane.Visible
                                    && !form.Controls.Find("MonitorSideTabs", true).Single().Visible,
                                "History replaces the live card and roster without the Advanced inspector"
                            );
                        }
                        var searchField = form.Controls.Find("MapSearch", true).Single();
                        Check(
                            searchField.Parent!.Parent!.ClientRectangle.Contains(searchField.Parent.Bounds),
                            "Search fits its dashboard row at " + name
                        );
                        Check(
                            searchField.Parent.ClientRectangle.Contains(searchField.Bounds),
                            "Search input fits its frame at " + name
                        );
                        var actions = form.Controls.Find("InspectFile", true).Single();
                        Check(
                            actions.Parent!.ClientRectangle.Contains(actions.Bounds),
                            "Primary file action fits " + name
                        );
                        if (!advanced)
                            ((Button)form.Controls.Find("MenuAction.Monitor", true).Single()).PerformClick();
                        Check(
                            form.Controls.Find("CurrentMapEvidence", true).Single().Visible
                                && form.Controls.Find("CurrentMapEvidence", true).Length == 1,
                            "Current-lobby evidence remains available in both modes"
                        );
                    }
                }
                var normal = new SettingsForm(store.Load().Value);
                using (normal)
                {
                    var tabs = normal
                        .Controls.OfType<TableLayoutPanel>()
                        .Single()
                        .Controls.OfType<TabControl>()
                        .Single();
                    Check(
                        !tabs.TabPages.Cast<TabPage>().Any(p => p.Text == "Monitoring"),
                        "Normal settings omit technical provider controls"
                    );
                    normal.ShowInTaskbar = false;
                    normal.Show();
                    Application.DoEvents();
                    ((Button)normal.AcceptButton!).PerformClick();
                    Check(
                        normal.EditedSettings != null
                            && Json.Write(normal.EditedSettings.Observation) == Json.Write(initial.Observation),
                        "Saving normal display settings preserves hidden provider permissions"
                    );
                }
                form.DiagnosticAdvanced(true);
                var lookup = (TextBox)form.Controls.Find("QuickPlayerSearch", true).Single();
                var roster = (DataGridView)form.Controls.Find("QuickPlayers", true).Single();
                lookup.Text = "samplesedge#3134";
                Check(roster.Rows.Count == 1, "Dashboard lookup filters a complete identity without changing history");
                lookup.Text = "absent";
                Check(roster.Rows.Count == 0, "Dashboard lookup clears stale results");
                lookup.Clear();
                Check(roster.Rows.Count == 4, "Dashboard lookup restores saved players");
                Check(form.DiagnosticWork.HashStarts == 0, "Presentation walkthrough never starts map verification");
            }

            string damagedState = Path.Combine(root, "damaged-note-state");
            Directory.CreateDirectory(damagedState);
            File.WriteAllText(Path.Combine(damagedState, "players.json"), "invalid fixture notes");
            using (var damaged = new MainForm(true, damagedState, false))
            {
                Check(
                    damaged.Controls.Find("QuickPlayers", true).Single() is DataGridView { RowCount: 0 },
                    "Unreadable player notes do not prevent the monitor from opening"
                );
                Check(
                    File.ReadAllText(Path.Combine(damagedState, "players.json")) == "invalid fixture notes",
                    "Dashboard preserves unreadable notes unchanged"
                );
            }

            using (var badge = new StatusDisplayForm())
            {
                badge.Configure(new());
                PreviewHandles(badge);
                Check(
                    !Descendants(badge).OfType<CheckBox>().Any() && badge.DiagnosticSnapshot.TopMost,
                    "Badge remains topmost and has no interactive pin control"
                );
            }
            File.WriteAllText(
                output,
                Json.Write(
                    new
                    {
                        passed = true,
                        checks,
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
                        error = error.ToString(),
                    }
                )
            );
        }
    }
}
