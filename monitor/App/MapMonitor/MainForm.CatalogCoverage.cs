using System.ComponentModel;
using LobbyWatch;

internal sealed partial class MainForm
{
    // Counts come from the accepted catalog, even when it is disabled. The
    // publishing rules describe eligibility, never the health of a remote job.
    sealed record CoverageRow(
        string Series,
        string CatalogId,
        int Releases,
        int Cheats,
        int Variants,
        string Page,
        string Version,
        CatalogSeries? Metadata,
        string PatchVersion = "",
        bool PatchCovered = false
    )
    {
        public CatalogSource? Direct { get; init; }
        public string Announced { get; init; } = "";
        public string Pending { get; init; } = "";
        public string Coverage =>
            CatalogId == MapCatalogs.DirectStrike ? "Version only"
            : Releases == 0 ? "Warnings only"
            : Releases == 1 ? "1 release"
            : $"{Releases:N0} releases";
        public string Updates { get; init; } = "";
        public string ExtraCheck { get; init; } = "";
        public string Origin => Metadata?.Channel ?? "Signed definitions";
    }

    IEnumerable<CoverageRow> Coverage(CatalogSource[] sources)
    {
        var patch = catalogs.Maps(MapCatalogs.DirectStrike).Single();
        var signed = sources.Single(s => s.Id == MapCatalogs.Signed);
        bool listed = false;
        foreach (
            var group in catalogs.Maps(MapCatalogs.Signed).GroupBy(m => m.SeriesKey, StringComparer.OrdinalIgnoreCase)
        )
        {
            var info = group.First().Metadata;
            bool strike = group.Key.Equals(patch.SeriesKey, StringComparison.OrdinalIgnoreCase);
            listed |= strike;
            var direct =
                info?.ClientCheck == "hive"
                    ? catalogs.TowerSource
                    : sources.FirstOrDefault(s =>
                        strike
                            ? s.Id == MapCatalogs.DirectStrike
                            : s.GitHub && s.Metadata?.Family == group.First().Family
                    );
            var trusted = group.Where(m => m.Classification == "trusted_release").ToArray();
            var uploads =
                direct?.GitHub == true ? catalogs.Maps(direct.Id).Where(m => m.SeriesKey == group.Key).ToArray() : [];
            var active = (signed.Enabled ? trusted : []).Concat(direct?.Enabled == true ? uploads : []);
            var pending = uploads.Where(m =>
                m.Classification == "No digest"
                && !trusted.Any(t => t.Name == m.Name && t.Source == m.Source && t.Download == m.Download)
            );
            string page = info?.Page ?? trusted.Select(m => m.Source).FirstOrDefault(MapCatalogs.CanOpen) ?? "";
            yield return new(
                group.First().Series,
                MapCatalogs.Signed,
                trusted.Length,
                group.Count(m => m.Classification == "known_cheat"),
                group.Count(m => m.Classification == "unofficial_variant"),
                page,
                MapCatalogs.NewestListed(active),
                info,
                strike ? patch.Version : "",
                strike && trusted.Any(m => m.Version.Equals(patch.Version, StringComparison.OrdinalIgnoreCase))
            )
            {
                Direct = direct,
                Announced = MapCatalogs.NewestListed(uploads, announcements: true),
                Pending = string.Join(", ", pending.Select(m => m.Version).Distinct().Take(5)),
            };
        }
        if (!listed)
            yield return new(patch.Series, patch.CatalogId, 0, 0, 0, patch.Download, "", patch.Metadata, patch.Version)
            {
                Direct = sources.Single(s => s.Id == MapCatalogs.DirectStrike),
            };
    }

    Action<CatalogSource[]> AddCoverageTab(LobbyWatchTabs tabs)
    {
        var rows = new BindingList<CoverageRow>();
        var grid = CatalogWorkspace.Grid(
            "SupportedMaps",
            rows,
            ("Series", "Map series", 215),
            ("Coverage", "Signed files", 115),
            ("Updates", "Checks on this PC", 158)
        );
        grid.RowTemplate.Height = AppTheme.Body.Height * 2 + 14;
        grid.Columns["Series"]!.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        grid.Columns["Series"]!.DefaultCellStyle.Font = AppTheme.Strong;
        grid.Columns["Series"]!.MinimumWidth =
            TextRenderer.MeasureText("Map series and edition", AppTheme.Strong).Width + 22;
        grid.Columns["Updates"]!.MinimumWidth =
            TextRenderer.MeasureText("Signed · every 30 min", AppTheme.Body).Width + 22;
        grid.Columns["Coverage"]!.MinimumWidth = TextRenderer.MeasureText("Warnings only", AppTheme.Body).Width + 22;
        grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not CoverageRow row)
                return;
            if (grid.Columns[e.ColumnIndex].Name == "Coverage")
                WardRosterPaint.TwoLine(e, row.Coverage, row.Origin);
            if (grid.Columns[e.ColumnIndex].Name == "Updates")
            {
                WardRosterPaint.TwoLine(e, row.Updates, row.ExtraCheck);
            }
        };
        var details = CatalogWorkspace.Readout("CoverageDetails");
        CoverageRow? Current() => grid.CurrentRow?.DataBoundItem as CoverageRow;
        var browse = Button("View maps", () =>
        {
            if (Current() is not { } row)
                return;
            var browser = (CatalogWorkspace)OpenWorkspace(WorkspaceId.Catalog, CreateCatalog);
            browser.SelectSeries!(row.CatalogId, row.Series);
        });
        browse.Name = "ViewSeries";
        var open = Button("Open source", () =>
        {
            if (Current() is { Page.Length: > 0 } row)
                OpenCatalogLink(tabs, row.Page);
        });
        open.Name = "OpenSeriesSource";
        var home = Button("Project site", () =>
        {
            if (Current()?.Metadata?.Homepage is { } url)
                OpenCatalogLink(tabs, url);
        });
        var discord = Button("Discord", () =>
        {
            if (Current()?.Metadata?.Discord is { } url)
                OpenCatalogLink(tabs, url);
        });
        home.Name = "SeriesWebsite";
        discord.Name = "SeriesDiscord";
        var check = Button("Check on Hive", () => RefreshOfficial(true, MapCatalogs.Tower));
        check.Name = "CheckHive";
        var patch = Button("Check patch", () => RefreshOfficial(true, MapCatalogs.DirectStrike));
        patch.Name = "CheckPatch";
        CatalogSource[] sources = [];
        var schedule = new SchedulePicker(this, "PublisherFrequency");
        var github = Button("Check GitHub", async () =>
        {
            if (Current()?.Direct is { GitHub: true, CanCheck: true } feed)
                await RefreshOfficial(true, feed.Id);
        });
        github.Name = "CheckGitHub";
        var toggle = Button("Pause GitHub", () =>
        {
            if (sourceRefreshing || Current()?.Direct is not { } feed)
                return;
            catalogs.Enable(feed.Id, !feed.Enabled);
            ResetReleaseOffers();
            CatalogsChanged();
        });
        toggle.Name = "TogglePublisher";
        tabs.TabPages.Add(
            CatalogWorkspace.UpdateTab(
                "Map sources",
                grid,
                details,
                browse,
                open,
                home,
                discord,
                github,
                check,
                patch,
                schedule,
                toggle
            )
        );
        void Describe()
        {
            if (Current() is not { } row)
                return;
            var source = sources.Single(s => s.Id == row.CatalogId);
            var info = row.Metadata;
            bool tower = info?.ClientCheck == "hive";
            bool strike = row.PatchVersion.Length > 0;
            var direct = row.Direct;
            var signed = sources.Single(s => s.Id == MapCatalogs.Signed);
            open.Text =
                Uri.TryCreate(row.Page, UriKind.Absolute, out var page) && HiveMapBrowser.Supports(page)
                    ? "Download on Hive…"
                : info?.Primary?.Kind == "discord"
                    ? row.Page == info.Homepage ? "Project site"
                        : "Other releases"
                : direct?.GitHub == true ? "GitHub downloads"
                : "Open source";
            open.SetVisible(row.Page.Length > 0 && row.Page != info?.Discord);
            home.SetVisible(info?.Homepage != null && info.Homepage != row.Page);
            discord.SetVisible(info?.Discord != null);
            check.SetVisible(tower);
            check.Enabled = !sourceRefreshing;
            patch.SetVisible(strike);
            schedule.Bind(direct);
            patch.Enabled = !sourceRefreshing && direct?.CanCheck == true;
            github.SetVisible(direct?.GitHub == true);
            github.Enabled = !sourceRefreshing && direct?.CanCheck == true;
            toggle.SetVisible(direct != null && !tower);
            toggle.Enabled = !sourceRefreshing;
            toggle.Text = (direct?.Enabled == true ? "Disable " : "Enable ") + (strike ? "patch checks" : "GitHub");
            browse.Enabled = row.CatalogId == MapCatalogs.Signed;
            List<EvidenceBlock> lines = [new EvidenceTitle(row.Series, row.Origin)];
            if (row.Version.Length > 0)
                lines.Add(new EvidenceField("Latest with hash", row.Version));
            if (
                direct?.GitHub == true
                && row.Announced.Length > 0
                && row.Announced != row.Version
                && row.Announced != row.Pending
            )
                lines.Add(new EvidenceField("GitHub lists", row.Announced));
            if (row.Pending.Length > 0)
                lines.Add(
                    new EvidenceField("Awaiting hash", row.Pending + " · GitHub", Tone: AppTheme.Warning.ToArgb())
                );
            if (direct == null && !tower)
                lines.Add(
                    new EvidenceText("New hashes arrive through LobbyWatch. This PC checks the signed catalog only.")
                );
            if (strike)
            {
                lines.Add(
                    new EvidenceField(direct!.CheckedUtc == default ? "Bundled patch" : "Saved patch", row.PatchVersion)
                );
                lines.Add(
                    new EvidenceField(
                        "File hashes",
                        row.PatchCovered
                            ? signed.Enabled
                                ? "Signed release available"
                                : "Signed release available · feed disabled"
                            : $"No verified release hash for {row.PatchVersion}",
                        Tone: row.PatchCovered ? 0 : AppTheme.Warning.ToArgb()
                    )
                );
            }
            lines.Add(new EvidenceHeading("Checks on this PC"));
            if (sourceRefreshing)
                lines.Add(new EvidenceText("Checking for updates…"));
            if (!source.Enabled)
                lines.Add(new EvidenceField("Disabled", source.Name, Tone: AppTheme.Warning.ToArgb()));
            CheckHistory("Signed feed", signed);
            if (direct != null)
                CheckHistory(
                    strike ? "Patch notes"
                        : tower ? "Hive version"
                        : "GitHub",
                    direct
                );
            if (direct?.GitHub == true)
                lines.Add(
                    new EvidenceText(
                        "GitHub supplies release names and available SHA-256 hashes. A version alone cannot verify a file. View maps to choose a specific download."
                    )
                );
            if (tower || direct?.GitHub == true)
                lines.Add(
                    new EvidenceText(
                        "Only publisher checks from the last 30 minutes can flag a version newer than the publisher lists."
                    )
                );
            if (tower && official.TowerCheckedUtc is DateTime when)
            {
                lines.Add(
                    new EvidenceField("Last version", official.TowerVersion!, Note: when.ToLocalTime().ToString("f"))
                );
                if (
                    !catalogs
                        .Maps(MapCatalogs.Signed)
                        .Any(m =>
                            m.Series == row.Series
                            && m.Classification == "trusted_release"
                            && m.Version == official.TowerVersion
                        )
                )
                    lines.Add(
                        new EvidenceField("Awaiting hash", official.TowerVersion!, Tone: AppTheme.Warning.ToArgb())
                    );
            }
            if (strike)
                lines.Add(
                    new EvidenceText(
                        "Patch announcements give a version only. Choose Download on Hive to review the file in LobbyWatch."
                    )
                );
            lines.Add(new EvidenceHeading("Publisher links"));
            if (info?.Publisher != null)
                lines.Add(new EvidenceField("Publisher", info.Publisher));
            if (info is { Editions.Length: > 0 })
                lines.Add(new EvidenceField("Editions", string.Join(" · ", info.Editions)));
            if (info?.Sources is { } links)
            {
                foreach (var link in links.OrderBy(s => s.Role != "primary"))
                {
                    string label = link.Role switch
                    {
                        "primary" => "Primary · " + info.Channel,
                        "contact" => "Community",
                        _ => link.Kind == "project" ? "Project site" : "Other releases",
                    };
                    lines.Add(new EvidenceField(label, link.Url, true));
                }
            }
            else
            {
                if (info?.Homepage != null)
                    lines.Add(new EvidenceField("Project", info.Homepage, true));
                if (info?.ReleasePage != null)
                    lines.Add(new EvidenceField("Releases", info.ReleasePage, true));
                if (info?.Discord != null)
                    lines.Add(new EvidenceField("Discord", info.Discord, true));
            }
            if (row.CatalogId == MapCatalogs.Signed)
            {
                lines.Add(new EvidenceHeading($"Signed definitions · revision {source.Revision}"));
                lines.Add(new EvidenceField("Releases", row.Releases.ToString("N0")));
                if (row.Cheats > 0)
                    lines.Add(new EvidenceField("Known cheats", row.Cheats.ToString("N0")));
                if (row.Variants > 0)
                    lines.Add(new EvidenceField("Variants", row.Variants.ToString("N0")));
            }
            lines.Add(new EvidenceHeading("How releases enter the signed list"));
            if (info != null)
                lines.Add(new EvidenceField("Publication", info.UpdateLabel));
            if (info?.UpdateMode == "manual")
                lines.Add(
                    new EvidenceText("LobbyWatch maintainers approve new releases. No action is needed on your PC.")
                );
            lines.Add(
                new EvidenceText(
                    info?.UpdateNote ?? "No signed update policy is available for this series.",
                    Muted: false
                )
            );
            if (info != null && !strike)
                lines.Add(new EvidenceText(info.Coverage));
            if (info?.UpdateMode == "automatic")
                lines.Add(new EvidenceText("Conflicting uploads and replacements go to a maintainer for review."));
            if (direct == null && info?.ClientNote != null)
                lines.Add(new EvidenceText(info.ClientNote));
            void CheckHistory(string name, CatalogSource feed)
            {
                string last =
                    feed.CheckedUtc == default
                        ? "No successful check yet"
                        : $"Last success   {feed.CheckedUtc.ToLocalTime():g}";
                lines.Add(new EvidenceField(name, new SubscriptionRow(feed).Schedule, Note: last));
                if (feed.CanCheck && !feed.Schedule.Manual)
                    lines.Add(new EvidenceField("Next check", NextCheck(feed)));
                if (feed.Error.Length > 0)
                    lines.Add(new EvidenceField(name + " error", feed.Error, Tone: AppTheme.Warning.ToArgb()));
            }
            if (!details.Document.SequenceEqual(lines))
            {
                ((ScrollableControl)details.Parent!).AutoScrollPosition = Point.Empty;
                details.SetDocument(lines);
            }
        }
        grid.CurrentCellChanged += (_, _) => Describe();
        return next =>
        {
            sources = next;
            string Schedule(string id) => new SubscriptionRow(next.Single(s => s.Id == id)).Schedule.ToLowerInvariant();
            grid.SyncRows(
                rows,
                Coverage(next)
                    .Select(r =>
                        r with
                        {
                            Updates =
                                r.CatalogId == MapCatalogs.Signed
                                    ? "Signed · " + Schedule(MapCatalogs.Signed)
                                    : "No signed files",
                            ExtraCheck = r.Direct is { } feed
                                ? (
                                    feed.GitHub ? "GitHub"
                                    : feed.Id == MapCatalogs.Tower ? "Hive"
                                    : "Patch"
                                )
                                    + " · "
                                    + (
                                        feed.Enabled && feed.Error != ""
                                            ? "check failed"
                                            : new SubscriptionRow(feed).Schedule.ToLowerInvariant()
                                    )
                                : "Catalog only",
                        }
                    )
                    .OrderBy(r => r.Series, StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                r => (r.CatalogId, r.Metadata?.SeriesId ?? r.Series)
            );
            Describe();
        };
    }
}
