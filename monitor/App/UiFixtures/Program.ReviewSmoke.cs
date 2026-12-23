using LobbyWatch;

internal static partial class Program
{
    // Isolated UI walkthrough: no live process discovery, source refresh or user state.
    static void ReviewSmoke(string destination)
    {
        string output = Path.GetFullPath(destination),
            root = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(root);
        int checks = 0;
        nint foreground = GetForegroundWindow();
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
            Check(
                !form.Visible && GetForegroundWindow() == foreground,
                name + " stays hidden and preserves foreground"
            );
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(root, name + ".png"));
        }
        try
        {
            using var host = new MainForm(
                true,
                Path.Combine(root, "review-state-" + Guid.NewGuid().ToString("N")),
                false
            );
            host.DiagnosticShowLocalFiles();
            host.DiagnosticClearRows();
            Picture(host, "monitor-empty");
            Check(
                !host.Controls.Find("AnalyzeSelected", true).Any(c => c.Enabled),
                "empty history has no active analysis selection"
            );
            host.DiagnosticReviewRows();
            host.DiagnosticAdvanced(true);
            ((Button)host.Controls.Find("MenuAction.Connect", true).Single()).Enabled = true;
            foreach (var (name, size) in new[] { ("normal", host.Size), ("minimum", host.MinimumSize) })
            {
                host.Size = size;
                host.RenderHighlightedStatus(BadgeScenes()["official-verified"]);
                Picture(host, "monitor-" + name);
                var grid = host.Controls.Find("MapHistory", true).OfType<DataGridView>().Single();
                Check(grid.Width >= 350 && grid.Height >= 150, name + " retains usable map history: " + grid.Size);
                foreach (string action in new[] { "Connect", "Listings", "Players", "Status", "Settings" })
                {
                    var button = host.Controls.Find("MenuAction." + action, true).OfType<Button>().Single();
                    Check(
                        button.Parent!.ClientRectangle.Contains(button.Bounds),
                        name
                            + " action fits: "
                            + action
                            + " "
                            + button.Bounds
                            + " within "
                            + button.Parent.ClientRectangle
                    );
                    Check(
                        button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width,
                        name + " action caption fits: " + action
                    );
                }
                var verdict = host.Controls.Find("HighlightedLobby", true).OfType<Label>().Single();
                var measured = TextRenderer.MeasureText(
                    verdict.Text,
                    verdict.Font,
                    new Size(verdict.Width, 1000),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix
                );
                Check(measured.Height <= verdict.Height, name + " verdict fits");
            }
            var search = host.Controls.Find("MapSearch", true).OfType<TextBox>().Single();
            var maps = host.Controls.Find("MapHistory", true).OfType<DataGridView>().Single();
            search.Text = "legion";
            Check(maps.Rows.Count == 1, "search narrows local history");
            search.Text = "absent fixture";
            Check(
                maps.Rows.Count == 0 && host.DiagnosticSelectedPath == null,
                "empty search has no stale selected file"
            );
            Check(
                host.Controls.Find("FileEvidence", true).Single().Text.StartsWith("Select a local file"),
                "empty search clears stale evidence"
            );
            search.Clear();
            Check(maps.Rows.Count == 3, "clearing search restores all history");
            string alias = host.DiagnosticReviewAlias();
            Check(
                maps.Rows.Count == 3 && ((MapHistoryEntry)maps.CurrentRow!.DataBoundItem!).Locations.Count == 2,
                "A completed alias is shown in its existing map row, and selecting its path selects the group"
            );
            Check(
                host.Controls.Find("FileEvidence", true).Single().Text.Contains(alias)
                    && host.Controls.Find("FileEvidence", true).Single().Text.Contains("File locations (2)"),
                "Grouped details retain both locations"
            );
            search.Text = "Legion_TD";
            Check(
                maps.Rows.Count == 1 && ((MapHistoryEntry)maps.Rows[0].DataBoundItem!).Locations.Count == 2,
                "Searching an alternate filename keeps the whole grouped entry"
            );
            var binding = maps.DataSource;
            var work = host.DiagnosticWork;
            for (int i = 0; i < 50; i++)
                host.DiagnosticRefreshRows();
            Check(
                ReferenceEquals(binding, maps.DataSource)
                    && work.GridRebinds == host.DiagnosticWork.GridRebinds
                    && work.GridUpdates == host.DiagnosticWork.GridUpdates,
                "Unchanged grouped history ticks do not rebuild or repaint rows"
            );
            var originalEntry = (MapHistoryEntry)maps.Rows[0].DataBoundItem!;
            string originalName = originalEntry.Name;
            Check(
                originalEntry.LocationLabel == "" && !originalName.Contains("locations"),
                "Location counts are hidden by default in the bound row"
            );
            foreach (var row in originalEntry.Locations)
                row.BeginVerification("local_map_discovered");
            host.DiagnosticRefreshRows();
            foreach (var row in originalEntry.Locations)
            {
                row.StartVerification();
                host.DiagnosticRefreshRows();
                Check(
                    maps.Rows.Count == 1
                        && ReferenceEquals(binding, maps.DataSource)
                        && ((MapHistoryEntry)maps.Rows[0].DataBoundItem!).Name == originalName
                        && ((MapHistoryEntry)maps.Rows[0].DataBoundItem!).Status == "Official release (Verified)",
                    "Per-file checking preserves the actual grid binding, row count, name and last result"
                );
                Check(
                    host.DiagnosticLastCheckCaption == "Verified",
                    "The painted badge retains the saved result during routine checks"
                );
                row.Hash = row.LastVerified!.Sha256;
                row.Status = row.LastVerified.Status;
                row.AcceptVerification(DateTimeOffset.UtcNow);
                host.DiagnosticRefreshRows();
            }
            Check(
                work.GridRebinds == host.DiagnosticWork.GridRebinds && host.DiagnosticSelectedPath != null,
                "Sequential verification does not reset the table or lose its selection"
            );
            var newAlias = host.DiagnosticPendingReviewAlias();
            Check(
                maps.Rows.Count == 1 && ReferenceEquals(binding, maps.DataSource),
                "A new pending candidate does not create a second row"
            );
            newAlias.Hash = originalEntry.Primary.Hash;
            newAlias.Status = originalEntry.Primary.Status;
            newAlias.AcceptVerification(DateTimeOffset.UtcNow);
            host.DiagnosticRefreshRows();
            Check(
                maps.Rows.Count == 1
                    && ReferenceEquals(binding, maps.DataSource)
                    && ((MapHistoryEntry)maps.Rows[0].DataBoundItem!).Locations.Count == 3
                    && ((MapHistoryEntry)maps.Rows[0].DataBoundItem!).Name == originalName,
                "A completed new alias joins in place without a temporary row or filename swap"
            );
            Picture(host, "history-default");
            host.DiagnosticLocationCounts(true);
            Check(
                ((MapHistoryEntry)maps.Rows[0].DataBoundItem!).LocationLabel == "3 locations"
                    && ReferenceEquals(binding, maps.DataSource),
                "Opting into counts updates the row without rebuilding the table"
            );
            Picture(host, "history-counts-enabled");
            host.DiagnosticLocationCounts(false);
            var initialSettings = new Settings();
            using (var editor = new SettingsForm(initialSettings))
            {
                var toggle = (CheckBox)editor.Controls.Find("MapLocationCountSetting", true).Single();
                Check(!toggle.Checked, "The location count switch starts off");
                toggle.Checked = true;
                Check(
                    editor.DiagnosticDraftSnapshot.Presentation.ShowMapLocationCount
                        && !initialSettings.Presentation.ShowMapLocationCount,
                    "The location count switch edits the settings draft without changing the live setting"
                );
                using var reopened = new SettingsForm(editor.DiagnosticDraftSnapshot);
                Check(
                    ((CheckBox)reopened.Controls.Find("MapLocationCountSetting", true).Single()).Checked,
                    "Reopening settings retains the location count choice"
                );
            }
            search.Clear();
            host.Size = new(1320, 880);
            foreach (
                var (name, text, color, cue) in new[]
                {
                    ("advertised", "Official release (Advertised)", "#2165AC", "Selected lobby · Advertised hash"),
                    ("unknown", "Unknown map", "#697C95", "Local file · No matching release"),
                    ("cheat", "Known cheat", "#B42F39", "Local file · Known cheat hash"),
                    ("paused", "Official release (Verified)", "#187C5C", "Playing · Map checked in lobby"),
                }
            )
            {
                host.RenderHighlightedStatus(new("Example map.w3x", text, cue, color, true));
                Picture(host, "monitor-" + name);
            }
            using (var settings = new SettingsForm(new()))
                Picture(settings, "settings");
            using var observer = new MenuObserver(MenuTransports.Create(MenuTransportKind.Disabled));
            using (var listings = new ListingsForm(observer, identityAllowed: false))
                Picture(listings, "custom-games");
            using (var messages = new MenuMessagesForm(observer, false, _ => { }))
                Picture(messages, "game-status");
            File.WriteAllText(
                output,
                Json.Write(
                    new
                    {
                        passed = true,
                        checks,
                        game_access = false,
                        window_shown = false,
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

internal sealed partial class MainForm
{
    internal string DiagnosticLastCheckCaption
    {
        get
        {
            var row = SelectedHistory!.Result;
            return MapIdentityCaption(
                DisplayFor(row).Category,
                row.Hash.Length == 64 && !row.VerificationPending,
                row.HistoricalEvidence
            );
        }
    }

    internal MapRow DiagnosticPendingReviewAlias()
    {
        if (!preview || notifications)
            throw new InvalidOperationException("Review fixtures require isolated preview mode");
        var alias = new MapRow { Path = @"C:\Maps\Download\A Legion TD copy.w3x", LocalDiscovery = true };
        alias.BeginVerification("local_map_discovered");
        maps[alias.Path] = alias;
        RefreshRows();
        return alias;
    }

    internal void DiagnosticLocationCounts(bool enabled)
    {
        if (!preview || notifications)
            throw new InvalidOperationException("Review fixtures require isolated preview mode");
        settings.Presentation.ShowMapLocationCount = enabled;
        RefreshRows();
    }

    internal string DiagnosticReviewAlias()
    {
        if (!preview || notifications)
            throw new InvalidOperationException("Review fixtures require isolated preview mode");
        var original = maps.Values.Single(row => row.Name.Contains("Legion TD"));
        var alias = MapRow.RestoreHistory(Json.Write(original))!;
        alias.Path = original.Path.Replace("Legion TD", "Legion_TD");
        alias.Display = original.Display;
        maps[alias.Path] = alias;
        RefreshRows();
        SelectPath(alias.Path);
        return alias.Path;
    }

    internal void DiagnosticReviewRows()
    {
        if (!preview || notifications)
            throw new InvalidOperationException("Review fixtures require isolated preview mode");
        foreach (
            var (name, result, hash, kind) in new (string, string, string, MapReputationKind?)[]
            {
                (
                    "Legion TD Sample.w3x",
                    "Official release (Verified)",
                    new string('a', 64),
                    MapReputationKind.OfficialRelease
                ),
                ("Tower Survivors.w3x", "Unknown map", new string('b', 64), null),
                ("Example custom map.w3x", "Review required", new string('c', 64), MapReputationKind.ReviewRequired),
            }
        )
        {
            string path = @"C:\Maps\Download\" + name;
            KnownMapReputation? known = null;
            if (kind is { } reputationKind)
            {
                bool official = reputationKind == MapReputationKind.OfficialRelease;
                if (official)
                    catalog.Import(
                        new(1, [new(hash, name, "sample", "https://example.test/sample", "trusted_release")])
                    );
                known = new(
                    hash,
                    reputationKind,
                    official ? "Fictional release" : "Fictional review",
                    "Sample map",
                    null,
                    null,
                    null,
                    null,
                    []
                );
            }
            maps[path] = new()
            {
                Path = path,
                Status = result,
                Hash = hash,
                Seen = "2026-11-15 18:30:00",
                Observation = "Previously observed",
                Display = PresentationPolicy.ForLocal(known, hash, settings.Presentation),
            };
        }
        RefreshRows();
    }
}
