using System.ComponentModel;
using LobbyWatch;

internal sealed partial class MainForm
{
    sealed record CatalogChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record SeriesRow(string Family, int Count)
    {
        public string Label => Family == "" ? "All series" : Family;
    }

    sealed record CatalogRow(CatalogMap Map, string List, bool Community, string Local, string Alias, bool ShowHash)
    {
        public string Name => Map.Title;
        public string Version => Map.Version;
        public bool Verified { get; init; }
        public bool PublisherRelease { get; init; }
        public string Claim =>
            (Age != null, Verified) switch
            {
                (true, true) => CompactMapStatus.OlderVerified,
                (true, false) => "Older release",
                (false, true) => "Official release (Verified)",
                _ when PublisherRelease => "Official release",
                _ when Community && Map.Decision == "Trusted release" => "Claimed release",
                _ => Map.Decision,
            };
        public ReleaseStatus? Age { get; init; }
        public string? Current { get; init; }
        public (Color Tone, WardIcon Icon) Style =>
            Community
                ? (AppTheme.Info, WardIcon.Source)
                : Map.Classification switch
                {
                    "known_cheat" => (AppTheme.Danger, WardIcon.Warning),
                    "trusted_release" or "Official release" => (
                        WardChip.ReleaseColor(AppTheme.Good, Age?.Flag ?? MapFlags.None),
                        WardIcon.Shield
                    ),
                    "unofficial_variant" => (AppTheme.Info, WardIcon.Source),
                    "Replaced upload" => (AppTheme.Warning, WardIcon.Warning),
                    "personal_trust" => (AppTheme.Good, WardIcon.Shield),
                    _ => (AppTheme.Info, WardIcon.Clock),
                };
        public string Subtitle =>
            (Community || Map.CatalogId == MapCatalogs.Personal ? List + "  ·  " : "")
            + (ShowHash ? Map.Sha256[..8] + "  ·  " : "")
            + Name;
        public object Key => (Map.CatalogId, Map.Sha256, Map.Classification, Map.Name, Map.Version);
    }

    static void PaintCatalogRow(WardGrid grid, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not CatalogRow row)
            return;
        switch (grid.Columns[e.ColumnIndex].Name)
        {
            case "Name":
                WardRosterPaint.TwoLine(e, row.Map.Series, row.Subtitle);
                break;
            case "Version":
                WardRosterPaint.TwoLine(
                    e,
                    row.Version,
                    row.Current ?? row.Map.PublishedUtc?.ToString("d MMM yyyy") ?? ""
                );
                break;
            case "Claim":
                var (tone, icon) = row.Style;
                WardRosterPaint.Badge(e, row.Claim, tone, icon);
                break;
        }
    }

    void OpenLocalCatalog(CatalogTarget link)
    {
        if (!settings.Presentation.AdvancedMode)
            return;
        // Resolve again on click. The user may have disabled a source since the folder was read.
        foreach (var source in catalogs.Sources().Where(s => s.Enabled && s.PublisherFileList))
        {
            var id = source.Id;
            var entry = catalogs
                .Maps(id)
                .FirstOrDefault(m =>
                    m.Sha256.Equals(link.File.Sha256, StringComparison.OrdinalIgnoreCase)
                    && m.Classification is "trusted_release" or "Official release" or "Replaced upload"
                );
            if (entry == null)
                continue;
            var page = (CatalogWorkspace)OpenWorkspace(WorkspaceId.Catalog, CreateCatalog);
            page.SelectMap!(entry, link);
            return;
        }
        MessageBox.Show(
            workspaces[WorkspaceId.LocalMaps],
            "This release is no longer in an enabled catalog. Refresh Local maps to check it again.",
            "Map catalogs",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information
        );
    }

    WorkspaceForm CreateCatalog() => new CatalogBrowser(this).Page;

    // One browser owns a workspace's filters, selection, and outstanding index request.
    sealed class CatalogBrowser
    {
        readonly MainForm owner;
        public CatalogWorkspace Page { get; }
        readonly WardComboBox sourceFilter = new()
        {
            Name = "CatalogFilter",
            AccessibleName = "Catalog source",
            Dock = DockStyle.Fill,
            DropDownWidth = 380,
        };
        readonly WardComboBox verdictFilter = new()
        {
            Name = "CatalogVerdict",
            AccessibleName = "Catalog verdict",
            Dock = DockStyle.Fill,
            DropDownWidth = 200,
        };
        readonly TextBox query = new()
        {
            Name = "CatalogSearch",
            AccessibleName = "Search catalog entries",
            PlaceholderText = "Map, version or hash",
        };
        readonly CheckBox localOnly = new()
        {
            Text = "On this PC",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
        };
        readonly BindingList<SeriesRow> groups = new();
        readonly BindingList<CatalogRow> rows = new();
        readonly WardEvidence details = new()
        {
            Name = "CatalogDetails",
            Dock = DockStyle.Top,
            AlignFieldLabels = true,
            Compact = true,
            FileDetailsBesideSummary = true,
        };

        readonly WardGrid series;
        readonly WardGrid grid;
        readonly WardButton source;
        readonly WardButton download;
        readonly WardButton remove;

        CatalogListing[] listings = [];
        HashSet<(string Series, string Version)> sharedVersions = [];
        Dictionary<string, FileFingerprint[]> copies = [];
        bool loading = false,
            rebuilding = false;
        int indexGeneration = 0;
        string indexedRoot = "";
        FileFingerprint? linkedFile = null;

        public CatalogBrowser(MainForm owner)
        {
            this.owner = owner;
            verdictFilter.Items.AddRange([
                "All verdicts",
                "Known cheat",
                "Releases",
                "Unofficial variant",
                "Personal trust",
                "Awaiting hash",
                "Replaced upload",
            ]);
            verdictFilter.SelectedIndex = 0;

            series = CreateSeriesGrid();
            grid = CreateMapGrid();
            source = owner.Button("Open source", OpenSource);
            download = owner.Button("Download", DownloadEntry);
            remove = owner.Button("Remove entry…", RemovePersonalEntry);
            Page = CreateWorkspace();
            ConnectEvents();
        }

        CatalogWorkspace CreateWorkspace()
        {
            var filter = CreateFilters();
            source.Name = "OpenCatalogSource";
            download.Name = "DownloadCatalogEntry";
            var add = owner.Button("Add…", () => owner.EditPersonal(Page, null));
            add.AccessibleName = "Add personal entry";
            add.Name = "AddCatalogEntry";

            remove.Name = "RemoveCatalogEntry";
            var recheck = owner.Button("Recheck files", () => Page.Reload(null));
            recheck.Name = "RecheckCatalogFiles";
            filter.Controls.Add(recheck, 4, 0);

            SetButtonHelp(add, recheck);
            var personal = owner.PersonalCatalogMenu(() => Page);
            return new CatalogWorkspace(
                owner.Button("Catalog updates", owner.ShowSources),
                filter,
                series,
                personal,
                add,
                grid,
                details,
                source,
                download,
                remove
            );
        }

        void ConnectEvents()
        {
            Page.Reload = Reload;
            Page.SelectSeries = (id, family) =>
            {
                Reload(id);
                SelectGroup(family);
            };
            Page.SelectMap = SelectMap;
            grid.CurrentCellChanged += (_, _) => DescribeSelection();
            series.CurrentCellChanged += (_, _) => Filter(first: true);
            sourceFilter.ChosenChanged += (_, _) =>
            {
                if (!rebuilding)
                    Page.Reload(null);
            };
            query.TextChanged += (_, _) => Filter(first: true);
            verdictFilter.ChosenChanged += (_, _) => Filter(first: true);
            localOnly.CheckedChanged += (_, _) => Filter(first: true);
        }

        WardGrid CreateSeriesGrid()
        {
            var series = CatalogWorkspace.Grid(
                "CatalogSeries",
                groups,
                ("Label", "Map series", 180),
                ("Count", "#", 46)
            );
            series.Columns["Label"]!.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            series.Columns["Label"]!.DefaultCellStyle.Font = AppTheme.Strong;
            series.Columns["Label"]!.DefaultCellStyle.Padding = new(6, 0, 0, 0);
            series.Columns["Count"]!.DefaultCellStyle.ForeColor = AppTheme.Info;
            series.Columns["Count"]!.DefaultCellStyle.Padding = new(3, 0, 3, 0);
            series.Columns["Count"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            series.Columns["Count"]!.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            series.RowTemplate.Height = 2 * AppTheme.Strong.Height + 8;
            series.AllowUserToResizeColumns = false;
            return series;
        }

        WardGrid CreateMapGrid()
        {
            var grid = CatalogWorkspace.Grid(
                "CatalogMaps",
                rows,
                ("Name", "Map / file", 320),
                ("Version", "Version ↓", 130),
                ("Claim", "Catalog status", 165),
                ("Local", "On this PC", 105)
            );
            grid.RowTemplate.Height = AppTheme.Body.Height * 2 + 14;
            grid.Columns["Claim"]!.MinimumWidth =
                WardChip.Width("Official release (Verified)", WardIcon.Shield, grid.DeviceDpi) + 16;
            grid.Columns["Local"]!.DefaultCellStyle.ForeColor = AppTheme.Muted;
            grid.Columns["Local"]!.DefaultCellStyle.SelectionForeColor = AppTheme.Muted;
            grid.CellPainting += (_, e) => PaintCatalogRow(grid, e);
            return grid;
        }

        TableLayoutPanel CreateFilters()
        {
            var filter = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 5,
                AutoSize = true,
                Margin = Padding.Empty,
            };
            filter.ColumnStyles.Add(new(SizeType.Percent, 33));
            filter.ColumnStyles.Add(new(SizeType.Percent, 28));
            filter.ColumnStyles.Add(new(SizeType.Percent, 39));
            filter.ColumnStyles.Add(new(SizeType.AutoSize));
            filter.ColumnStyles.Add(new(SizeType.AutoSize));
            filter.Controls.Add(sourceFilter, 0, 0);
            filter.Controls.Add(verdictFilter, 1, 0);
            var searchBox = AppTheme.ClearableSearchField(query, "ClearCatalogSearch");
            searchBox.MinimumSize = new(0, query.PreferredHeight + 18);
            filter.Controls.Add(searchBox, 2, 0);
            filter.Controls.Add(localOnly, 3, 0);
            return filter;
        }

        void SetButtonHelp(WardButton add, WardButton recheck)
        {
            ControlHelp.Set(
                add,
                "Add to My catalog",
                "Record a personal decision for a map by its SHA-256. This does not change the publisher's catalog."
            );
            ControlHelp.Set(
                recheck,
                "Recheck indexed copies",
                "Check whether files already hashed in the maps folder are still current. Use Local maps to hash new files."
            );
            ControlHelp.Set(source, "Source link", "Open the source page supplied for this entry or its map series.");
            ControlHelp.Set(download, "Download link", "Open the download link for this entry.");
            ControlHelp.Set(
                remove,
                "Remove a personal decision",
                "Remove this entry from My catalog. Files are left in place."
            );
            ControlHelp.Set(
                localOnly,
                "Local matches",
                "Current SHA-256 matches in your indexed maps folder, including renamed copies. Use Local maps to index more files."
            );
        }

        CatalogRow? SelectedEntry() => grid.CurrentRow?.DataBoundItem as CatalogRow;

        void OpenSource()
        {
            if (SelectedEntry() is { } row)
                owner.OpenCatalogLink(Page, row.Map.PublicSource, row.Community);
        }

        void DownloadEntry()
        {
            if (SelectedEntry() is { } row)
                owner.OpenCatalogLink(Page, row.Map.Download, row.Community, row.Map.Sha256);
        }

        void RemovePersonalEntry()
        {
            if (SelectedEntry()?.Map is not { CatalogId: MapCatalogs.Personal } entry)
                return;
            if (
                MessageBox.Show(
                    Page,
                    $"Remove {entry.Title} ({entry.Decision}) from My catalog?\n\nSHA-256   {entry.Sha256}",
                    "Remove decision",
                    MessageBoxButtons.OKCancel
                ) != DialogResult.OK
            )
                return;
            owner.catalog.RemoveEntry(entry.Sha256, entry.Classification);
            owner.CatalogsChanged();
        }

        void SelectMap(CatalogMap entry, CatalogTarget link)
        {
            linkedFile = link.File;
            Page.Reload(MapCatalogs.Signed);
            if (!link.SelectRelease)
                verdictFilter.SelectedIndex = verdictFilter.Items.IndexOf("Releases");
            SelectGroup(entry.Series);
            if (!link.SelectRelease)
                return;
            int at = rows.ToList()
                .FindIndex(r => r.Map.Sha256.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase));
            if (at >= 0)
                grid.CurrentCell = grid.Rows[at].Cells[0];
        }

        void SelectGroup(string family)
        {
            int group = groups.ToList().FindIndex(s => s.Family.Equals(family, StringComparison.OrdinalIgnoreCase));
            if (group >= 0)
                series.CurrentCell = series.Rows[group].Cells[0];
        }

        void Reload(string? wanted)
        {
            var lists = owner.catalogs.Sources().Where(s => s.Subscription);
            var next = new[] { new CatalogChoice("", "All enabled") }
                .Concat(
                    lists.Select(l => new CatalogChoice(
                        l.Id,
                        l.Id == MapCatalogs.Signed
                            ? (l.Enabled ? "LobbyWatch" : "LobbyWatch (signed feed off)")
                            : (l.Community ? "Link · " : "") + $"{l}  ({l.Count:N0})"
                    ))
                )
                .ToArray();
            string id = wanted ?? (sourceFilter.ChosenItem as CatalogChoice)?.Id ?? "";
            rebuilding = true;
            try
            {
                if (!sourceFilter.Items.Cast<CatalogChoice>().SequenceEqual(next))
                {
                    sourceFilter.Items.Clear();
                    sourceFilter.Items.AddRange(next);
                }
                int index = Math.Max(0, Array.FindIndex(next, c => c.Id == id));
                if (sourceFilter.ChosenIndex != index)
                    sourceFilter.SelectedIndex = index;
                if (wanted != null)
                {
                    query.Clear();
                    localOnly.Checked = false;
                    verdictFilter.SelectedIndex = 0;
                    if (series.Rows.Count > 0)
                        series.CurrentCell = series.Rows[0].Cells[0];
                }
                listings = owner.catalogs.Browse(next[index].Id, combine: true).ToArray();
                sharedVersions = listings
                    .Select(row => row.Map)
                    .Where(m => m.Sha256.Length == 64)
                    .GroupBy(VersionGroup)
                    .Where(g => g.Skip(1).Any())
                    .Select(g => g.Key)
                    .ToHashSet();
            }
            finally
            {
                rebuilding = false;
            }
            if (indexedRoot != owner.settings.MapsFolder)
            {
                indexedRoot = owner.settings.MapsFolder;
                copies = [];
            }
            loading = copies.Count == 0;
            Filter(wanted != null);
            LoadIndexAsync();
        }

        static (string Series, string Version) VersionGroup(CatalogMap map) =>
            (map.Series.ToUpperInvariant(), map.Version.TrimStart('v', 'V').ToUpperInvariant());

        async void LoadIndexAsync()
        {
            int run = ++indexGeneration;
            string root = owner.settings.MapsFolder;
            var token = owner.closing.Token;
            var hashes = listings.Select(item => item.Map.Sha256).Where(h => h.Length == 64).Distinct().ToArray();
            var linked = linkedFile;
            try
            {
                var found = await Task.Run(() => FindLocalCopies(root, hashes, linked, token), token);
                if (
                    run != indexGeneration
                    || Page.IsDisposed
                    || token.IsCancellationRequested
                    || root != owner.settings.MapsFolder
                )
                    return;
                copies = found;
                loading = false;
                Filter();
            }
            catch (Exception) when (token.IsCancellationRequested || Page.IsDisposed) { }
            catch (Exception e)
            {
                if (run != indexGeneration)
                    return;
                loading = false;
                copies = [];
                Filter();
                details.SetDocument([new EvidenceText(e.Message)]);
            }
        }

        Dictionary<string, FileFingerprint[]> FindLocalCopies(
            string root,
            string[] hashes,
            FileFingerprint? linked,
            CancellationToken token
        )
        {
            var current = owner.catalogs.LocalCopies(root, hashes, token);
            // Browse can select a folder outside the configured download directory.
            // Recheck only the file the user followed, never enumerate that folder.

            if (linked == null || !hashes.Contains(linked.Sha256, StringComparer.OrdinalIgnoreCase))
                return current;

            var matches = current.GetValueOrDefault(linked.Sha256) ?? [];
            if (matches.Any(f => MapHistoryView.SamePath(f.Path, linked.Path)))
                return current;
            if (Fingerprints.IsCurrent(linked, Path.GetDirectoryName(linked.Path)!))
                current[linked.Sha256] = [.. matches, linked];
            return current;
        }

        void Filter(bool first = false)
        {
            if (rebuilding)
                return;
            var terms = query.Text.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            List<CatalogRow> next = [];
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var listing in listings)
            {
                var map = listing.Map;
                // Keep series with no matching rows available in the sidebar.
                counts.TryAdd(map.Series, 0);
                var decision = map.Decision == "Trusted release" ? "Releases" : map.Decision;
                if (verdictFilter.ChosenIndex > 0 && !Equals(verdictFilter.ChosenItem, decision))
                    continue;
                var files = copies.GetValueOrDefault(map.Sha256);
                if (localOnly.Checked && files == null)
                    continue;
                var entry = CreateRow(listing, files);
                if (terms.Length > 0 && !MatchesSearch(entry, listing.Sources, terms))
                    continue;
                counts[map.Series]++;
                next.Add(entry);
            }
            BindRows(next, counts, first);
            DescribeSelection();
        }

        CatalogRow CreateRow(CatalogListing listing, FileFingerprint[]? files)
        {
            var (map, list, community) = listing;
            bool published =
                !community
                && (
                    map.CatalogId == MapCatalogs.Signed && map.Classification == "trusted_release"
                    || map.CatalogId != MapCatalogs.Personal && map.Classification == "Official release"
                );
            var age = published ? owner.official.Snapshot.OlderRelease(map.Sha256) : null;
            string? current = published ? owner.official.Snapshot.CurrentRelease(map.Sha256) : null;
            return new CatalogRow(
                map,
                community ? "Link · " + list : list,
                community,
                LocalStatus(map, files),
                files?.FirstOrDefault()?.Sha1 ?? "",
                map.Sha256.Length == 64 && sharedVersions.Contains(VersionGroup(map))
            )
            {
                Age = age,
                Current = current,
                PublisherRelease = published,
                Verified = published && files is { Length: > 0 },
            };
        }

        string LocalStatus(CatalogMap map, FileFingerprint[]? files)
        {
            if (map.Sha256.Length == 0)
                return "No hash";
            if (files == null)
                return loading ? "Checking" : "No match";
            return files.Length == 1 ? "1 copy" : $"{files.Length:N0} copies";
        }

        static bool MatchesSearch(CatalogRow entry, string list, string[] terms)
        {
            var map = entry.Map;
            string text =
                $"{map.Title} {map.Version} {map.Series} {map.Metadata?.SeriesId} {map.Edition} {map.Tileset} "
                + $"{map.Publisher} {map.Metadata?.Channel} {map.Metadata?.UpdateLabel} {map.Sha256} {map.Sha1} "
                + $"{map.Decision} {list} {entry.Alias} {entry.Current} {entry.Claim}";
            return terms.All(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        void BindRows(List<CatalogRow> next, Dictionary<string, int> counts, bool first)
        {
            rebuilding = true;
            try
            {
                var families = new List<SeriesRow> { new("", next.Count) };
                families.AddRange(counts.Select(pair => new SeriesRow(pair.Key, pair.Value)));
                series.SyncRows(groups, families, g => g.Family);
                if (series.CurrentRow?.DataBoundItem is SeriesRow { Family.Length: > 0 } selectedGroup)
                    next.RemoveAll(row =>
                        !row.Map.Series.Equals(selectedGroup.Family, StringComparison.OrdinalIgnoreCase)
                    );
                grid.SyncRows(rows, next, r => r.Key, first ? next.FirstOrDefault()?.Key : null);
                if (first && grid.Rows.Count > 0 && grid.FirstDisplayedScrollingRowIndex > 0)
                    grid.FirstDisplayedScrollingRowIndex = 0;
            }
            finally
            {
                rebuilding = false;
            }
        }

        void DescribeSelection()
        {
            if (rebuilding)
                return;
            var row = SelectedEntry();
            var map = row?.Map;

            UpdateActions(row);
            var lines = new List<EvidenceBlock>();
            if (row == null || map == null)
                lines.Add(
                    new EvidenceText(
                        loading
                            ? "Checking indexed files…"
                            : "No entries match. Change the filters or add an entry to My catalog."
                    )
                );
            else
            {
                AddReleaseDetails(lines, row);
                AddSources(lines, row);
                if (HasHashes(map))
                    AddHashes(lines, row);
                AddLocalCopies(lines, row);
                AddLinks(lines, map);
            }
            if (!details.Document.SequenceEqual(lines))
            {
                ((ScrollableControl)details.Parent!).AutoScrollPosition = Point.Empty;
                details.SetDocument(lines);
            }
        }

        void UpdateActions(CatalogRow? row)
        {
            var map = row?.Map;
            bool hive =
                row is { Community: false }
                && Uri.TryCreate(map?.PublicSource, UriKind.Absolute, out var uri)
                && HiveMapBrowser.Supports(uri);
            source.Text = hive ? "Download on Hive…" : "Open source";
            source.SetVisible(MapCatalogs.CanOpen(map?.PublicSource));
            download.SetVisible(MapCatalogs.CanOpen(map?.Download) && !(hive && map!.Download == map.PublicSource));
            remove.SetVisible(map?.CatalogId == MapCatalogs.Personal);
        }

        static void AddReleaseDetails(List<EvidenceBlock> lines, CatalogRow row)
        {
            var map = row.Map;
            string title = map.Series;
            if (!map.ObservedName && map.Version.Length > 0)
                title += "  " + map.Version;
            lines.Add(new EvidenceTitle(title, map.ObservedName ? "Observed filename · " + row.Name : row.Name));
            var (tone, icon) = row.Style;
            lines.Add(
                new EvidenceBadge(
                    row.Claim,
                    tone.ToArgb(),
                    icon,
                    row.Community ? "Community claim only"
                        : row.Age is { } age ? $"Newest comparable release · {age.Latest}"
                        : row.Current ?? ""
                )
            );
            if (map.ObservedName)
                lines.Add(new EvidenceField("Claimed version", map.Version));
            if (map.Publisher.Length > 0)
                lines.Add(new EvidenceField(map.ObservedName ? "Reviewed by" : "Publisher", map.Publisher));
            if (map.Edition != null)
                lines.Add(new EvidenceField("Edition", map.Edition));
            if (map.Tileset != null)
                lines.Add(new EvidenceField("Tileset", map.Tileset));
            if (map.PublishedUtc is DateTime date)
                lines.Add(new EvidenceField("Published", date.ToString("d MMMM yyyy")));
        }

        static void AddSources(List<EvidenceBlock> lines, CatalogRow row)
        {
            var map = row.Map;
            lines.Add(new EvidenceHeading("Sources"));
            lines.Add(new EvidenceField("Listed by", row.List));
            if (map.Metadata is { } info)
                lines.Add(new EvidenceField("Release source", info.Channel));
            if (map.ObservedName)
                lines.Add(
                    new EvidenceText("This finding follows the file hash. A filename alone cannot identify this copy.")
                );
            if (map.Notes.Length > 0)
                lines.Add(new EvidenceText(map.Notes));
        }

        static bool HasHashes(CatalogMap map) => map.Sha256.Length > 0 || map.Sha1.Length > 0;

        static void AddHashes(List<EvidenceBlock> lines, CatalogRow row)
        {
            var map = row.Map;
            lines.Add(new EvidenceHeading("Catalog hashes", FileSection: true));
            if (map.Sha256.Length > 0)
                lines.Add(new EvidenceField("Catalog SHA-256", map.Sha256, true));
            if (map.Sha1.Length > 0)
                lines.Add(new EvidenceField("Catalog SHA-1", map.Sha1, true));
            else if (row.Alias.Length > 0)
                lines.Add(new EvidenceField("Local SHA-1", row.Alias, true));
            else
                lines.Add(new EvidenceField("Catalog SHA-1", "Not supplied"));
            if (
                map.Sha1.Length > 0
                && row.Alias.Length > 0
                && !map.Sha1.Equals(row.Alias, StringComparison.OrdinalIgnoreCase)
            )
                lines.Add(new EvidenceText("The listed SHA-1 differs from the local file with this SHA-256."));
        }

        void AddLocalCopies(List<EvidenceBlock> lines, CatalogRow row)
        {
            var map = row.Map;
            var files = copies.GetValueOrDefault(map.Sha256) ?? [];
            if (map.Sha256.Length > 0)
            {
                lines.Add(new EvidenceHeading(files.Length > 0 ? $"On this PC · {row.Local}" : "On this PC"));
                if (row.Verified)
                    lines.Add(new EvidenceText("The local SHA-256 matches the official release."));
                if (files.Length == 0)
                    lines.Add(
                        new EvidenceText(
                            loading
                                ? "Checking indexed files…"
                                : "No indexed copy found. Refresh Local maps to check the folder."
                        )
                    );
            }
            foreach (var file in files)
                lines.Add(new EvidenceFile(file.Path, file.Sha1, file.Sha256, ""));
        }

        static void AddLinks(List<EvidenceBlock> lines, CatalogMap map)
        {
            if (map.PublicSource.Length > 0 || map.Download.Length > 0)
                lines.Add(new EvidenceHeading("Links", FileSection: !HasHashes(map)));
            if (map.Source.Length != 0)
                lines.Add(
                    new EvidenceField(
                        map.ObservedName ? "Observed at" : "Source",
                        map.Source,
                        MapCatalogs.CanOpen(map.Source)
                    )
                );
            else if (map.PublicSource.Length > 0)
                lines.Add(
                    new EvidenceField(
                        map.PublicSource == map.Metadata?.Discord ? "Series Discord" : "Series page",
                        map.PublicSource,
                        true
                    )
                );
            if (map.Download.Length != 0)
                lines.Add(new EvidenceField("Download", map.Download, true));
        }
    }

    WardButton PersonalCatalogMenu(Func<CatalogWorkspace> owner)
    {
        var menu = new ContextMenuStrip
        {
            AccessibleName = "My catalog",
            ShowItemToolTips = false,
            ShowImageMargin = false,
            Font = AppTheme.Body,
        };
        ToolStripMenuItem Item(string caption, Action action)
        {
            var item = new ToolStripMenuItem(caption);
            item.Click += (_, _) =>
            {
                try
                {
                    action();
                }
                catch (Exception error)
                {
                    ShowError(error);
                }
            };
            menu.Items.Add(item);
            return item;
        }
        Item("View my entries", () => owner().Reload(MapCatalogs.Personal));
        var selected = Item("Add from Map monitor…", () =>
        {
            if (Selected is { Hash.Length: 64 } row)
                EditPersonal(owner(), row);
        });
        menu.Opening += (_, _) =>
        {
            selected.Enabled = Selected?.Hash.Length == 64;
            selected.Text = selected.Enabled
                ? "Add from Map monitor…"
                : "Add from Map monitor (select a hashed file first)";
        };
        menu.Items.Add(new ToolStripSeparator());
        Item("Import entries from JSON…", () => ImportPersonal(owner()));
        Item("Export entries to JSON…", () => ExportPersonal(owner()));
        var button = CreateButton("My catalog");
        button.Name = "PersonalCatalogMenu";
        button.Symbol = WardIcon.ChevronDown;
        button.ContextMenuStrip = menu;
        // This button sits at the bottom of the series list.
        button.Click += (_, _) => menu.Show(button, Point.Empty, ToolStripDropDownDirection.AboveRight);
        button.Disposed += (_, _) => menu.Dispose();
        ControlHelp.Set(
            button,
            "My catalog",
            "View your decisions, add the file selected in Map monitor, or import and export personal entries. Use Catalog updates for subscriptions."
        );
        return button;
    }

    void EditPersonal(CatalogWorkspace owner, MapRow? row)
    {
        using var editor = new CatalogEditor("Add to My catalog");
        var family = editor.Input("Map series");
        family.PlaceholderText = "Optional, e.g. Legion TD";
        var name = editor.Input("Map name", row?.Name ?? "");
        var hash = editor.Input("SHA-256", row?.Hash ?? "");
        hash.ReadOnly = row != null;
        var version = editor.Input("Version");
        var kind = new WardComboBox();
        kind.Items.AddRange(["Personal trust", "Trusted release", "Known cheat"]);
        kind.SelectedIndex = 0;
        editor.Field("Decision", kind);
        var url = editor.Input("Source URL");
        var notes = editor.Input("Notes");
        if (
            editor.Edit(
                owner,
                "Save decision",
                "Applies to this SHA-256 only. A trusted release needs a source URL. Saving replaces a matching decision of the same kind.",
                () =>
                {
                    string classification = kind.ChosenIndex switch
                    {
                        1 => "trusted_release",
                        2 => "known_cheat",
                        _ => "personal_trust",
                    };
                    catalog.Import(
                        new(
                            1,
                            [
                                new(
                                    hash.Text.Trim(),
                                    name.Text.Trim(),
                                    version.Text.Trim(),
                                    url.Text.Trim(),
                                    classification,
                                    notes.Text,
                                    family.Text.Trim()
                                ),
                            ]
                        )
                    );
                }
            )
        )
        {
            CatalogsChanged();
            owner.Reload(MapCatalogs.Personal);
        }
    }
}
