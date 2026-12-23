using LobbyWatch;

internal sealed partial class LocalMapsForm
{
    sealed record SavedAnalysis(
        string Engine,
        string Rules,
        string Verdict,
        string Coverage,
        DateTime UpdatedUtc,
        bool Earlier
    );

    sealed record PublisherEvidence(
        string Source,
        string Release,
        string ExpectedHashes = "",
        bool EarlierUpload = false,
        bool Verified = false,
        string Series = ""
    );

    sealed record Assessment(
        EvidenceBadge? First,
        EvidenceBadge? Second,
        SavedAnalysis? Scan,
        PublisherEvidence? Publisher,
        EvidenceBadge? SavedFinding = null,
        ReleaseStatus? VersionNote = null,
        bool VerifiedForArtwork = false
    );

    static readonly EvidenceBadge verifiedRelease = new(
        "Official release (Verified)",
        AppTheme.Good.ToArgb(),
        WardIcon.Shield,
        "This file’s SHA-256 matches the official release."
    );
    static readonly EvidenceBadge olderRelease = verifiedRelease with { Text = CompactMapStatus.OlderVerified };
    Color verifiedColor = AppTheme.Good;
    int fullHashDigits,
        abbreviatedHashDigits;

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal Color TrustedColor
    {
        set
        {
            var color = WardChip.VerdictColor(MapDisplayCategory.Trusted, value, true, false);
            if (verifiedColor == color)
                return;
            verifiedColor = color;
            if (grid.Columns.Count > AnalysisColumn)
                grid.InvalidateColumn(AnalysisColumn);
            if (detailedItem != null)
                ShowDetails(detailedItem, 1, refresh: true);
        }
    }

    void MeasureHashColumn()
    {
        int room = grid.Columns[HashColumn].Width - grid.DefaultCellStyle.Padding.Horizontal - 4;
        int Fit(string suffix)
        {
            int low = 0,
                high = 64;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (
                    TextRenderer.MeasureText("SHA-256  " + new string('0', middle) + suffix, AppTheme.Mono).Width
                    <= room
                )
                    low = middle;
                else
                    high = middle - 1;
            }
            return low;
        }
        fullHashDigits = Fit("");
        abbreviatedHashDigits = Fit("…");
        grid.InvalidateColumn(HashColumn);
    }

    string HashText(FileFingerprint? file) =>
        string.Join(
            "\n",
            Digests(file)
                .Select(d =>
                    $"{d.Label, -7}  "
                    + (d.Value.Length <= fullHashDigits ? d.Value : d.Value[..abbreviatedHashDigits] + "…")
                )
        );

    internal static IEnumerable<(string Label, string Value)> Digests(FileFingerprint? file)
    {
        if (file?.Sha256 is { Length: 64 } sha256 && sha256.All(char.IsAsciiHexDigit))
            yield return ("SHA-256", sha256);
        if (file?.Sha1 is { Length: 40 } sha1 && sha1.All(char.IsAsciiHexDigit))
            yield return ("SHA-1", sha1);
    }

    MapItem Assess(MapItem item, FileFingerprint? file)
    {
        if (file?.Sha256 is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigit))
            return item with { File = file, Analysis = null };

        var known = reputation.LookupSha256(hash);
        SavedAnalysis? scan = null;

        EvidenceBadge? identity = null;
        PublisherEvidence? publisher = null;
        var name = MapIdentityReport.OfficialName(
            catalog,
            official.Snapshot,
            DateTime.UtcNow,
            item.Path,
            "",
            [hash],
            "This file",
            item.Metadata?.Title ?? ""
        );
        bool publisherMismatch = MapFlagText.Fraud(name.Flag);
        if (publisherMismatch)
        {
            string reason =
                name.Result == OfficialNameResult.DifferentHash
                    ? "This file’s SHA-256 differs from the official release. The comparison alone cannot confirm cheats."
                    : name.Conclusion;
            identity = new(MapFlagText.Fraudulent, AppTheme.FakeMap.ToArgb(), WardIcon.Warning, reason);
            publisher = new(
                OfficialSources.PublisherLabel(name.Source),
                name.Version,
                string.Join(
                    "\n",
                    name.Files.Select(f => f.Sha256)
                        .Where(h => h.Length == 64)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                ),
                Series: name.Result == OfficialNameResult.UnrecognizedFile ? name.Name : ""
            );
        }
        else if (known.VerifiedPublisher && known.OfficialSource is { } source)
        {
            identity = verifiedRelease;
            string label = OfficialSources.PublisherLabel(source.Source ?? "", source.Release?.Publisher);
            publisher = new(
                label,
                source.Release?.Version ?? source.ReleaseName,
                EarlierUpload: source.Release?.Superseded == true,
                Verified: true
            );
        }
        else if (known.Trusted)
            identity = new(known.Label, AppTheme.Good.ToArgb(), WardIcon.Shield, known.Detail);
        else if (known.OfficialSource is { Kind: SourceKind.UnofficialVariant } variant)
            identity = new(variant.Status, AppTheme.Info.ToArgb(), WardIcon.Source, variant.Detail);
        else if (known.Kind == MapReputationKind.KnownLocalFile && scan == null)
            identity = new(
                "Unknown map",
                AppTheme.Muted.ToArgb(),
                WardIcon.Question,
                "No enabled catalog identifies this file."
            );

        EvidenceBadge? finding = null;
        var savedFinding = finding;
        if (known.Kind == MapReputationKind.KnownCheat && known.ScanVerdict != ScanVerdict.KnownPackMatch)
            finding = new(known.Label, AppTheme.Danger.ToArgb(), WardIcon.Warning, known.Detail);
        bool cheat = known.Kind == MapReputationKind.KnownCheat || scan?.Verdict == ScanVerdict.KnownPackMatch;
        ReleaseStatus? versionNote = null;
        if (!cheat && name.Status is { } status)
        {
            if (known.VerifiedPublisher && status.Flag == MapFlags.OlderRelease)
            {
                identity = olderRelease;
                versionNote = status;
            }
            else if (
                known.Kind == MapReputationKind.KnownLocalFile
                && !publisherMismatch
                && status.Flag != MapFlags.OlderRelease
            )
                identity = new(
                    MapFlagText.Label(status.Flag),
                    AppTheme.Info.ToArgb(),
                    WardFlagIcons.For(status.Flag),
                    status.Detail,
                    Flag: status.Flag
                );
            else
                versionNote = status;
        }
        bool findingFirst =
            finding != null
            && (identity == null || cheat || !publisherMismatch && known.Kind == MapReputationKind.ReviewRequired);
        var result = findingFirst
            ? new Assessment(finding, identity, scan, publisher, savedFinding, versionNote)
            : new Assessment(identity, finding, scan, publisher, savedFinding, versionNote);
        return item with
        {
            File = file,
            Analysis = result with { VerifiedForArtwork = publisher?.Verified == true && !cheat && !findingFirst },
            Error = "",
        };
    }

    // Resolve the accent at display time without rechecking any file.
    EvidenceBadge DisplayBadge(EvidenceBadge badge, ReleaseStatus? version = null)
    {
        if (ReferenceEquals(badge, olderRelease))
            return badge with
            {
                Argb = WardChip.ReleaseColor(verifiedColor, MapFlags.OlderRelease).ToArgb(),
                Note = version?.Detail ?? badge.Note,
            };
        return ReferenceEquals(badge, verifiedRelease) ? badge with { Argb = verifiedColor.ToArgb() } : badge;
    }

    void PaintAnalysis(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (
            e.RowIndex < 0
            || e.Graphics == null
            || e.ColumnIndex is not (TitleColumn or AnalysisColumn)
            || VisibleItem(e.RowIndex) is not { } item
        )
            return;
        if (e.ColumnIndex == TitleColumn)
        {
            if (e.CellStyle is not { Font: { } font } style)
                return;
            var colors = Wc3.SimpleApi.WarcraftText.Colors(item.Metadata?.Title, item.SortTitle);
            var bounds = Rectangle.Inflate(e.CellBounds, -style.Padding.Left - 2, 0);
            if (!WardText.Fits(colors, font, bounds.Width))
                return;
            e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
            bool highlighted = (e.State & DataGridViewElementStates.Selected) != 0;
            WardText.DrawColors(
                e.Graphics,
                bounds,
                colors,
                font,
                highlighted ? style.SelectionForeColor : style.ForeColor,
                highlighted ? style.SelectionBackColor : style.BackColor
            );
            e.Handled = true;
            return;
        }
        if (item.Analysis?.First is not { } first)
            return;
        e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
        int dpi = grid.DeviceDpi;
        int height = WardChip.Height(dpi, compact: true);
        var cell = Rectangle.Inflate(e.CellBounds, -grid.DefaultCellStyle.Padding.Left, 0);
        var badge = DisplayBadge(first);
        WardChip.Draw(
            e.Graphics,
            new(cell.Left, cell.Top + (cell.Height - height) / 2, cell.Width, height),
            badge.Text,
            badge.Icon,
            Color.FromArgb(badge.Argb),
            dpi,
            badge.Flag,
            compact: true
        );
        e.Handled = true;
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal Action<CatalogTarget>? OpenCatalog
    {
        init
        {
            if (value != null)
                selected.NavigateCatalog += value;
        }
    }
    bool advancedMode;

    [System.ComponentModel.DefaultValue(false)]
    internal bool AdvancedMode
    {
        get => advancedMode;
        set
        {
            if (advancedMode == value)
                return;
            advancedMode = value;
            if (detailedItem != null)
                ShowDetails(detailedItem, 1, refresh: true);
        }
    }

    internal static EvidenceField? HeaderField(LocalMapMetadata? metadata) =>
        metadata?.HeaderTitle is { Length: > 0 } header
        && CompactMapStatus.SafeText(header, 256) is { Length: > 0 } title
            ? new EvidenceField("Map header", title, Note: "For reference only.")
            : null;

    // Keep paragraph boundaries from the map, including Warcraft line breaks.
    // Strip game markup, controls and direction overrides with the shared policy.
    static string Paragraphs(string raw) =>
        string.Join(
            "\n",
            raw.Replace("|n", "\n", StringComparison.OrdinalIgnoreCase)
                .ReplaceLineEndings("\n")
                .Split('\n')
                .Select(line => CompactMapStatus.SafeText(line, 4096).Trim())
                .Where(line => line.Length > 0)
                .Take(64)
        );

    IEnumerable<EvidenceBlock> MapDescription(Wc3.Mpq.MpqMapInfo info)
    {
        if (LoadingScreen)
        {
            yield return new EvidenceHeading("Loading screen");
            string title = CompactMapStatus.SafeText(info.LoadingTitle, 256);
            string subtitle = CompactMapStatus.SafeText(info.LoadingSubtitle, 256);
            string text = Paragraphs(info.LoadingText);
            if (title.Length > 0)
                yield return new EvidenceField("Title", title, MapMarkup: info.LoadingTitle);
            if (subtitle.Length > 0)
                yield return new EvidenceField("Subtitle", subtitle, MapMarkup: info.LoadingSubtitle);
            if (text.Length > 0)
                yield return new EvidenceText(text, Muted: false, MapMarkup: info.LoadingText);
            if (title.Length + subtitle.Length + text.Length == 0)
                yield return new EvidenceText("No loading text supplied.");
            if (advancedMode && CompactMapStatus.SafeText(info.LoadingPath, 260) is { Length: > 0 } model)
                yield return new EvidenceField("Map asset", model);
        }
        string author = CompactMapStatus.SafeText(info.Author, 256);
        string players = CompactMapStatus.SafeText(info.Players, 128);
        string description = Paragraphs(info.Description);
        if (author.Length + players.Length + description.Length == 0 && info.Width == 0)
            yield break;
        yield return new EvidenceHeading("About this map");
        if (author.Length > 0)
            yield return new EvidenceField("Author", author, MapMarkup: info.Author);
        if (players.Length > 0)
            yield return new EvidenceField("Suggested players", players, MapMarkup: info.Players);
        if (info.Width > 0)
            yield return new EvidenceField("Playable area", $"{info.Width} × {info.Height}");
        if (description.Length > 0)
            yield return new EvidenceText(description, Muted: false, MapMarkup: info.Description);
    }

    IEnumerable<EvidenceBlock> Details(MapItem row)
    {
        var meta = row.Metadata;
        string size = meta == null ? "" : $"{meta.Stamp.Length:N0} bytes";
        yield return new EvidenceTitle(
            row.SortTitle.Length > 0 ? row.SortTitle : Path.GetFileName(row.Path),
            meta is { Source.Length: > 0 } ? $"{size} · {meta.Source}" : size,
            MapMarkup: meta?.Title
        );
        if (row.Analysis?.First is { } first)
            yield return DisplayBadge(first, row.Analysis.VersionNote);
        var savedFinding = row.Analysis?.SavedFinding;
        if (row.Analysis?.Second is { } second && second != savedFinding)
            yield return DisplayBadge(second, row.Analysis.VersionNote);
        if (row.Analysis?.VersionNote is { } version && row.Analysis.Publisher?.Verified != true)
            yield return new EvidenceField("Version", version.Detail);
        if (row.Error.Length > 0)
            yield return new EvidenceField("File error", row.Error, ValueInk: AppTheme.Warning);
        var publisher = row.Analysis?.Publisher;
        if (publisher != null)
        {
            CatalogTarget? Link(bool release) =>
                advancedMode && publisher.Verified && row.File != null ? new(row.File, release) : null;
            if (publisher.Series.Length > 0)
                yield return new EvidenceField("Map series", publisher.Series);
            if (publisher.Source.Length > 0)
                yield return new EvidenceField(
                    publisher.Verified ? "Official publisher" : "Official source",
                    publisher.Source,
                    Catalog: Link(false)
                );
            if (publisher.Release.Length > 0)
                yield return new EvidenceField(
                    publisher.Verified ? "Official release" : "Compared with",
                    publisher.Release,
                    Note: publisher.EarlierUpload ? "The publisher later replaced this upload." : "",
                    Catalog: Link(true)
                );
        }
        if (advancedMode && HeaderField(meta) is { } header && header.Value != row.Title)
            yield return header with
            {
                Note = "",
            };
        if (meta != null && meta == previewed && mapInfo != null)
            foreach (var block in MapDescription(mapInfo))
                yield return block;
        yield return new EvidenceHeading("Local file", FileSection: true);
        foreach (var (label, value) in Digests(row.File))
        {
            if (label == "SHA-256" && publisher is { ExpectedHashes.Length: > 0 })
            {
                yield return new EvidenceField("File SHA-256", value, true);
                foreach (string expected in publisher.ExpectedHashes.Split('\n'))
                    yield return new EvidenceField("Official SHA-256", expected, true);
            }
            else
                yield return new EvidenceField(label, value, true);
        }
        yield return new EvidenceField("Path", row.Path, true, FilePath: true);
        if (row.File == null && row.Error.Length == 0 && meta != null)
            yield return new EvidenceField("File hashes", "Not available", Note: "Refresh to check the file again.");
    }

    string DetailsText(MapItem row) => WardEvidence.PlainText(Details(row));

    MapItem? detailedItem;

    void ShowDetails(MapItem? row, int count, bool refresh = false)
    {
        if (!refresh && row != null && row == detailedItem)
            return;
        if (row?.Path != detailedItem?.Path)
            detailScroll.AutoScrollPosition = Point.Empty;
        detailedItem = row;
        if (row != null)
            selected.SetDocument(Details(row));
        else if (count > 1)
            selected.SetDocument([new EvidenceTitle($"{count:N0} files selected")]);
        else
        {
            bool noMatches = filterTerms.Length > 0 && visiblePaths.Count == 0;
            selected.SetDocument([
                new EvidenceText(noMatches ? "No matching maps." : "Select a map to see its details."),
            ]);
        }
        selected.AccessibleDescription = selected.PlainText();
        ControlHelp.SetDetail(selected, selected.AccessibleDescription);
    }
}
