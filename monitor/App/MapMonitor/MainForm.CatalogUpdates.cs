using System.ComponentModel;
using LobbyWatch;

internal sealed partial class MainForm
{
    sealed record SubscriptionRow(CatalogSource Source)
    {
        public string Label => Source.Name;
        public string Type =>
            Source.Id switch
            {
                MapCatalogs.Signed => "Signed definitions",
                MapCatalogs.Personal => "Personal decisions",
                _ => Source.Type,
            };
        public string State => Source.Enabled ? "On" : "Off";
        public string Schedule =>
            !Source.Enabled
                ? "Paused"
                : Source.Id switch
                {
                    MapCatalogs.Personal => "Local only",
                    _ when !Source.CanCheck => "Offline",
                    _ => Source.Schedule.Label,
                };
        public string Entries => Source.Count.ToString("N0") + (Source.Count == 1 ? " entry" : " entries");
        public string Checked =>
            Source.Error != "" ? "Check failed"
            : Source.CheckedUtc != default ? Source.CheckedUtc.ToLocalTime().ToString("MMM d, HH:mm")
            : Source.CanCheck ? "Not checked"
            : "";
    }

    sealed class SchedulePicker : WardComboBox
    {
        readonly MainForm owner;
        CatalogSource? current;
        bool binding;

        public SchedulePicker(MainForm owner, string name)
        {
            this.owner = owner;
            Name = name;
            AccessibleName = "Check frequency";
            DropDownStyle = ComboBoxStyle.DropDownList;
            Width = TextRenderer.MeasureText("Every 30 min (default)", AppTheme.Body).Width + 52;
            ChosenChanged += (_, _) =>
            {
                if (
                    binding
                    || owner.sourceRefreshing
                    || current is not { CanCheck: true } item
                    || ChosenItem is not CheckSchedule choice
                    || choice == item.Schedule
                )
                    return;
                try
                {
                    owner.catalogs.SetSchedule(item.Id, choice.Minutes);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    owner.ShowError(e);
                }
                owner.RefreshCatalogPages();
            };
            ControlHelp.Set(
                this,
                "Check frequency",
                "Save how often to check this source while monitoring. Manual keeps saved matches active. Choose the default option to restore the shipped schedule."
            );
        }

        public void Bind(CatalogSource? source)
        {
            this.SetVisible(source is { Address.Length: > 0 });
            Enabled = !owner.sourceRefreshing && source?.CanCheck == true;
            binding = true;
            try
            {
                var previous = current;
                current = source;
                if (source == null || source.Address.Length == 0)
                    return;
                if (previous?.Schedule != source.Schedule)
                {
                    Items.Clear();
                    Items.AddRange(source.Schedule.Choices().Cast<object>().ToArray());
                }
                if (!Equals(ChosenItem, source.Schedule))
                    SelectedItem = source.Schedule;
            }
            finally
            {
                binding = false;
            }
        }
    }

    string NextCheck(CatalogSource source) => CheckSchedule.Describe(source.NextCheck, settings.MonitoringEnabled);

    WorkspaceForm CreateSources()
    {
        var rows = new BindingList<SubscriptionRow>();
        var grid = CatalogWorkspace.Grid(
            "CatalogSources",
            rows,
            ("Label", "Catalog", 175),
            ("State", "Status", 85),
            ("Schedule", "Updates", 120),
            ("Checked", "Last check", 125)
        );
        grid.RowTemplate.Height = AppTheme.Body.Height * 2 + 24;
        grid.Columns["Label"]!.MinimumWidth = TextRenderer.MeasureText("Personal decisions", AppTheme.Small).Width + 20;
        grid.Columns["State"]!.MinimumWidth = WardChip.Width("Always", WardIcon.Check, grid.DeviceDpi) + 16;
        grid.Columns["Schedule"]!.MinimumWidth = TextRenderer.MeasureText("Every 30 min", AppTheme.Body).Width + 22;
        grid.Columns["Checked"]!.MinimumWidth = Math.Max(
            TextRenderer.MeasureText("Sept 30, 23:59", AppTheme.Body).Width + 20,
            WardChip.Width("Check failed", WardIcon.Warning, grid.DeviceDpi) + 16
        );
        ControlHelp.SetGridDetail(grid, (i, _) => i >= 0 && i < rows.Count ? rows[i].Source.Name : null);
        grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not SubscriptionRow row)
                return;
            string column = grid.Columns[e.ColumnIndex].Name;
            if (column == "Label")
                WardRosterPaint.TwoLine(e, row.Label, row.Type);
            if (column == "Schedule")
                WardRosterPaint.TwoLine(e, row.Schedule, row.Entries);
            if (column == "State")
                WardRosterPaint.Badge(
                    e,
                    row.State,
                    row.Source.Enabled ? AppTheme.Good : AppTheme.Muted,
                    row.Source.Enabled ? WardIcon.Check : WardIcon.Pause
                );
            if (column == "Checked" && row.Source.Error.Length > 0)
                WardRosterPaint.Badge(e, row.Checked, AppTheme.Danger, WardIcon.Warning);
        };
        CatalogWorkspace page = null!;
        var details = CatalogWorkspace.Readout("SubscriptionDetails");
        CatalogSource? Current() => (grid.CurrentRow?.DataBoundItem as SubscriptionRow)?.Source;
        var browse = Button("View maps", () =>
        {
            if (Current() is not { } item)
                return;
            var browser = (CatalogWorkspace)OpenWorkspace(WorkspaceId.Catalog, CreateCatalog);
            browser.Reload(item.Id);
        });
        browse.Name = "ViewCatalog";
        var toggle = Button("Disable", () =>
        {
            if (Current() is not { } item)
                return;
            if (
                item is { Id: MapCatalogs.Signed, Enabled: true }
                && MessageBox.Show(
                    page,
                    "Disable signed release and known-cheat matches? Your saved definitions will stay on disk.",
                    "Disable LobbyWatch definitions",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning
                ) != DialogResult.OK
            )
                return;
            catalogs.Enable(item.Id, !item.Enabled);
            ResetReleaseOffers();
            CatalogsChanged();
        });
        toggle.Name = "ToggleCatalog";
        var check = Button("Check selected", async () =>
        {
            if (Current() is { CanCheck: true } item)
                await RefreshOfficial(true, item.Id);
        });
        var checkAll = Button("Check enabled", async () => await RefreshOfficial(true));
        AppTheme.Button(checkAll, primary: true);
        var tabs = new LobbyWatchTabs(AppTheme.Strong) { Name = "CatalogUpdateTabs", Dock = DockStyle.Fill };
        var subscribe = Button("Add link…", async () =>
        {
            using var editor = new CatalogEditor("Add a community catalog");
            var name = editor.Input("Label");
            var address = editor.Input("Catalog URL");
            string? added = null;
            if (
                !editor.Edit(
                    page,
                    "Subscribe",
                    "Use a direct HTTPS link to a JSON list. The default check interval is six hours while monitoring. Claims appear as community information only.",
                    () => added = catalogs.Subscribe(name.Text, address.Text)
                )
            )
                return;
            tabs.SelectedIndex = 0;
            page.Reload(added);
            await RefreshOfficial(true, added);
        });
        subscribe.Name = "SubscribeCatalog";
        var feed = Button("Signed feed…", () =>
        {
            using var editor = new CatalogEditor("LobbyWatch signed feed");
            var address = editor.Input("Override URL", catalogs.SignedOverride);
            address.PlaceholderText = "Use the default signed feed";
            if (
                editor.Edit(
                    page,
                    "Save address",
                    "Leave blank to use the default feed. Environment and portable settings take priority over GitHub. Overrides must use HTTPS and provide LobbyWatch-signed definitions.",
                    () => catalogs.SetSignedUrl(address.Text)
                )
            )
                page.Reload(MapCatalogs.Signed);
        });
        feed.Name = "SignedFeed";
        var remove = Button("Unsubscribe", () =>
        {
            if (Current() is not { Community: true } item)
                return;
            if (
                MessageBox.Show(
                    page,
                    $"Remove {item.Name} and its cached list? This leaves local maps and personal decisions in place.",
                    "Unsubscribe",
                    MessageBoxButtons.OKCancel
                ) != DialogResult.OK
            )
                return;
            catalogs.Unsubscribe(item.Id);
            CatalogsChanged();
        });
        check.Name = "CheckCatalog";
        remove.Name = "UnsubscribeCatalog";
        ControlHelp.Set(
            checkAll,
            "Refresh enabled catalogs",
            "Check configured feeds, releases and patch notes. Local files and hashes stay on this computer."
        );
        ControlHelp.Set(remove, "Unsubscribe", "Forget this community list and its cached data.", () =>
            "Only community subscriptions can be removed."
        );
        var schedule = new SchedulePicker(this, "CatalogFrequency");
        var coverage = Button("Map sources", () => tabs.SelectedIndex = 1);
        tabs.TabPages.Add(
            CatalogWorkspace.UpdateTab(
                "Catalogs",
                grid,
                details,
                browse,
                coverage,
                check,
                schedule,
                feed,
                toggle,
                remove
            )
        );
        var reloadCoverage = AddCoverageTab(tabs);
        var commands = CatalogWorkspace.Actions(subscribe, checkAll);
        commands.WrapContents = false;
        commands.Anchor = AnchorStyles.Right;
        page = new(tabs, commands);
        foreach (TabPage tab in tabs.TabPages)
            tab.BackColor = AppTheme.Canvas;
        void Describe()
        {
            var item = Current();
            bool idle = !sourceRefreshing;
            toggle.Text = item?.Enabled == true ? "Disable" : "Enable";
            toggle.SetVisible(item != null);
            toggle.Enabled = idle;
            coverage.SetVisible(item?.Id == MapCatalogs.Signed);
            schedule.Bind(item);
            browse.Enabled = item != null;
            remove.SetVisible(item?.Community == true);
            feed.SetVisible(item?.Id == MapCatalogs.Signed);
            check.SetVisible(item?.Address.Length > 0);
            check.Enabled = idle && item?.CanCheck == true;
            subscribe.Enabled = feed.Enabled = remove.Enabled = idle;
            checkAll.Enabled = idle && catalogs.Sources().Any(s => s.CanCheck);
            var lines = new List<EvidenceBlock>();
            if (sourceRefreshing)
                lines.Add(new EvidenceText("Checking for updates…"));
            if (catalogs.ScheduleError.Length > 0)
                lines.Add(new EvidenceText(catalogs.ScheduleError));
            if (catalogs.SettingsError.Length > 0)
                lines.Add(new EvidenceText(catalogs.SettingsError));
            if (item != null)
            {
                lines.Add(
                    new EvidenceTitle(item.Name, item.Revision is long revision ? $"Revision {revision:N0}" : item.Type)
                );
                lines.Add(
                    new EvidenceText(
                        item.Id switch
                        {
                            MapCatalogs.Personal =>
                                "My catalog holds your own SHA-256 decisions. Use Map catalogs to add, import or export entries.",
                            MapCatalogs.Signed =>
                                "One signed list covers multiple map series. Each update brings release hashes, known cheats and variants for all of them.",
                            _ =>
                                "Community claims appear in Map catalogs and file details. They cannot verify a release or change a verdict.",
                        },
                        Muted: false
                    )
                );
                if (item.Id == MapCatalogs.Signed)
                {
                    var entries = catalogs.Maps(item.Id).ToArray();
                    var series = entries
                        .Select(m => m.Series)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Order()
                        .ToArray();
                    lines.Add(new EvidenceHeading($"{series.Length} map series"));
                    lines.Add(new EvidenceText(string.Join(", ", series), Muted: false));
                    lines.Add(
                        new EvidenceText(
                            "Map sources shows publisher links and separate checks for individual series. Built-in release hashes and warnings stay active offline, even if you disable this feed."
                        )
                    );
                    lines.Add(new EvidenceHeading("In this revision"));
                    lines.Add(
                        new EvidenceField(
                            "Releases",
                            entries.Count(m => m.Classification == "trusted_release").ToString("N0")
                        )
                    );
                    lines.Add(
                        new EvidenceField(
                            "Known cheats",
                            entries.Count(m => m.Classification == "known_cheat").ToString("N0")
                        )
                    );
                    lines.Add(
                        new EvidenceField(
                            "Variants",
                            entries.Count(m => m.Classification == "unofficial_variant").ToString("N0")
                        )
                    );
                }
                if (item.Address.Length != 0)
                    lines.Add(new EvidenceHeading("Checks on this PC"));
                if (item.Id == MapCatalogs.Signed && item.Address == "")
                    lines.Add(new EvidenceText("Using offline definitions. Choose Signed feed to configure updates."));
                if (!item.Enabled)
                    lines.Add(new EvidenceText("Disabled. Saved entries remain available for browsing."));
                else if (item.CanCheck)
                {
                    lines.Add(new EvidenceField("Schedule", item.Schedule.Label));
                    if (!item.Schedule.Manual)
                        lines.Add(new EvidenceField("Next check", NextCheck(item)));
                }
                if (item.CheckedUtc != default)
                    lines.Add(new EvidenceField("Last success", item.CheckedUtc.ToLocalTime().ToString("f")));
                if (item.Error.Length != 0)
                    lines.Add(new EvidenceField("Check failed", item.Error, Tone: AppTheme.Danger.ToArgb()));
                if (item.Address.Length != 0)
                    lines.Add(new EvidenceField("Address", item.Address, true));
            }
            if (!details.Document.SequenceEqual(lines))
            {
                ((ScrollableControl)details.Parent!).AutoScrollPosition = Point.Empty;
                details.SetDocument(lines);
            }
        }
        // SelectionChanged runs while CurrentRow still points to the prior source.
        grid.CurrentCellChanged += (_, _) => Describe();
        page.Reload = selected =>
        {
            var sources = catalogs.Sources().ToArray();
            var next = sources
                .Where(s => s.Subscription)
                .OrderBy(s =>
                    s.Id == MapCatalogs.Signed ? 0
                    : s.Community ? 2
                    : 1
                )
                .Select(s => new SubscriptionRow(s))
                .ToList();
            grid.SyncRows(rows, next, r => r.Source.Id, selected);
            Describe();
            reloadCoverage(sources);
        };
        return page;
    }
}
