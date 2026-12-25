using LobbyWatch;

// The formatted evidence shown beside the history, in the details window and
// for the current map. Everything about which file a map is comes from one
// MapIdentityReport; this file only turns it into blocks to draw.
internal sealed partial class MainForm
{
    readonly WardEvidence evidenceView = new()
    {
        Name = "SelectionEvidence",
        Dock = DockStyle.Top,
        AlignFieldLabels = true,
        Compact = true,
    };
    ScanSummary? selectionScan;
    string selectionRawText = "";

    void SetSelectionText(string text, ScanSummary? scan = null, MapIdentityReport? identity = null)
    {
        selectionRawText = text;
        selectionScan = scan;
        RenderSelectionText();
    }

    void RenderSelectionText()
    {
        string report =
            selectionScan != null && rawTab != null && evidenceTabs?.SelectedTab == rawTab ? ReadSelectionReport() : "";
        details.Text =
            report.Length == 0
                ? selectionRawText
                : selectionRawText + "\r\n\r\n" + GameText.Plain(report.ReplaceLineEndings("\r\n"));
    }

    string ReadSelectionReport()
    {
        if (selectionScan is not { } scan)
            return "";
        try
        {
            return catalog.FindScan(scan.Sha256, scan.EngineVersion, scan.RulesVersion)?.ReportText ?? "";
        }
        catch (IOException e)
        {
            status.Text = "Could not read the saved report. " + e.Message;
            return "";
        }
    }

    internal static WardIcon VerdictIcon(SelectedLobbyDisplay display) =>
        VerdictIcon(display.Category, display.ReputationKind, display.Suspicious);

    static WardIcon VerdictIcon(MapDisplayCategory category, MapReputationKind? kind, bool suspicious) =>
        category switch
        {
            _ when suspicious => WardIcon.Warning,
            MapDisplayCategory.KnownCheat => WardIcon.Warning,
            MapDisplayCategory.ReviewRequired => WardIcon.Review,
            MapDisplayCategory.Trusted => WardIcon.Shield,
            _ when kind == MapReputationKind.UnofficialVariant => WardIcon.Source,
            _ when kind == MapReputationKind.NoKnownSignatureMatch => WardIcon.Search,
            _ when kind == MapReputationKind.PartlyScanned => WardIcon.Dash,
            _ when kind == MapReputationKind.ScanIncomplete => WardIcon.Cross,
            _ => WardIcon.Question,
        };

    static EvidenceBadge VerdictBadge(
        string caption,
        string colorRgb,
        MapDisplayCategory category,
        string note,
        bool strong,
        bool suspicious,
        MapReputationKind? kind,
        MapFlags flags = MapFlags.None
    )
    {
        var color = WardChip.VerdictColor(
            category,
            ColorTranslator.FromHtml(colorRgb),
            strong,
            suspicious,
            kind,
            flags
        );
        return new(caption, color.ToArgb(), VerdictIcon(category, kind, suspicious), note);
    }

    /// <summary>The icon that stands for one warning, in badges and in the history list.</summary>
    static WardIcon FlagIcon(MapFlags flag) => WardFlagIcons.For(flag);

    static IEnumerable<EvidenceBlock> FlagBadges(MapFlags flags, MapIdentityReport? report = null)
    {
        var flag = MapFlagText.Primary(flags);
        if (flag == MapFlags.None)
            yield break;
        string note = flag switch
        {
            MapFlags.OfficialNameDifferentHash when report?.Official.Result == OfficialNameResult.UnrecognizedFile =>
                "No release in the enabled catalogs matches this file.",
            MapFlags.OfficialNameDifferentHash => "The publisher lists a different hash for this name.",
            _ => MapFlagText.Explain(flag),
        };
        yield return new EvidenceBadge(
            MapFlagText.Headline(flag),
            WardFlagIcons.Color(flag).ToArgb(),
            FlagIcon(flag),
            note,
            Flag: flag
        );
    }

    enum CheckScope
    {
        LocalFile,
        Listing,
        Visit,
    }

    IEnumerable<EvidenceBlock> VerdictSection(
        EvidenceBadge verdict,
        KnownMapReputation? known,
        MapIdentityReport report,
        bool identified,
        bool? held,
        MapFlags flags,
        PublisherComparison? comparison = null,
        CheckScope scope = CheckScope.LocalFile
    )
    {
        // A publisher mismatch is already a finding about these bytes.
        if (comparison != null && verdict.Note.StartsWith(MapReputationLookup.UnknownReason, StringComparison.Ordinal))
            verdict = verdict with { Note = verdict.Note[MapReputationLookup.UnknownReason.Length..].TrimStart() };
        if (MapFlagText.Fraud(report.Official.Flag) && known?.Kind != MapReputationKind.KnownCheat)
            verdict = verdict with
            {
                Note =
                    report.Official.Result == OfficialNameResult.DifferentHash
                        ? "The hash differs from the official release."
                        : report.Official.Conclusion,
            };
        else if (known?.VerifiedPublisher == true && held != null)
            verdict = verdict with
            {
                Note =
                    report.WrongFileInUse != null
                        ? "The official release matches the recorded hash. Warcraft used a different file."
                    : held == true ? "A copy on this PC matches the official release."
                    : report.HashFromReplay ? "The replay hash matches an official release."
                    : "The lobby hash matches an official release.",
            };
        // Fold the reason into the verdict. Keep it in copied evidence even when no second chip is needed.
        var primary = MapFlagText.Primary(flags);
        bool combined = MapFlagText.Fraud(primary);
        bool mismatch = primary == MapFlags.NotTheAdvertisedFile;
        if (mismatch)
        {
            foreach (var warning in FlagBadges(primary, report))
                yield return warning;
        }
        else if (report.Official.Status is { } age && !combined && known?.Kind != MapReputationKind.KnownCheat)
        {
            if (
                age.Flag == MapFlags.OlderRelease
                && known?.VerifiedPublisher == true
                && (held != null || scope != CheckScope.LocalFile)
            )
                yield return verdict with
                {
                    Note = age.Detail,
                    Argb = WardChip.ReleaseColor(Color.FromArgb(verdict.Argb), age.Flag).ToArgb(),
                };
            else if (
                age.Flag != MapFlags.OlderRelease
                && identified
                && known?.Kind is (null or MapReputationKind.KnownLocalFile)
            )
                yield return new EvidenceBadge(
                    MapFlagText.Label(age.Flag),
                    AppTheme.Info.ToArgb(),
                    FlagIcon(age.Flag),
                    age.Detail,
                    Flag: age.Flag
                );
            else
            {
                yield return verdict;
                yield return new EvidenceField("Version", age.Detail);
            }
        }
        else
            yield return combined ? verdict with { Reason = primary } : verdict;
        yield return new EvidenceHeading("Verification");
        if (mismatch)
            yield return new EvidenceField(
                report.HashFromReplay ? "Replay hash" : "Lobby hash",
                known?.VerifiedPublisher == true ? "Matches an official release" : verdict.Text,
                Tone: AppTheme.Muted.ToArgb(),
                Note: known?.VerifiedPublisher == true ? "Warcraft used a different file." : verdict.Note
            );
        if (identified)
        {
            var publisher = known?.OfficialSource;
            bool listed = publisher?.Kind == SourceKind.Exact || report.Official.Result == OfficialNameResult.Match;
            string release = publisher?.ReleaseName is { Length: > 0 } name ? name : report.Official.Name;
            bool different = report.Official.Result is OfficialNameResult.DifferentHash or OfficialNameResult.Accepted;
            bool supported = LobbyWatch.Replays.LegionReplayMaps.VersionFromFileName(report.File) != null;
            bool hasList = official.Snapshot.CheckedUtc != DateTime.MinValue;
            var publisherCheck = new EvidenceCheck("Catalog", "No catalog match", WardIcon.Dash);
            if (publisher?.Kind == SourceKind.ReviewedCheat)
                publisherCheck = publisherCheck with
                {
                    Value = "LobbyWatch reviewed definitions · Known cheat",
                    State = WardIcon.Cross,
                };
            else if (publisher?.Kind == SourceKind.UnofficialVariant)
                publisherCheck = publisherCheck with
                {
                    Value = "LobbyWatch reviewed definitions · Unofficial variant",
                    State = WardIcon.Source,
                };
            else if (report.Official.Result == OfficialNameResult.UnpublishedVersion)
                publisherCheck = publisherCheck with { Value = "Unpublished version", State = WardIcon.Cross };
            else if (report.Official is { Result: OfficialNameResult.UnrecognizedFile, Status: { } status })
                publisherCheck = publisherCheck with
                {
                    Value = $"{report.Official.Name} {status.Version} · No hash on file",
                    State = WardIcon.Clock,
                };
            else if (report.Official.Result == OfficialNameResult.UnrecognizedFile)
                publisherCheck = publisherCheck with
                {
                    Value = report.Official.Name + " · No matching release",
                    State = WardIcon.Cross,
                };
            else if (listed && !different)
            {
                string source = publisher?.Source ?? report.Official.Source;
                string label = OfficialSources.PublisherLabel(source, publisher?.Release?.Publisher);
                publisherCheck = publisherCheck with
                {
                    Value = label + " · " + release,
                    State = mismatch ? WardIcon.Source : WardIcon.Check,
                };
            }
            else if (
                different
                || supported && hasList && known != null && report.Official.Result == OfficialNameResult.None
            )
                publisherCheck = publisherCheck with { Value = "Not on the publisher’s list", State = WardIcon.Cross };
            else if (report.Official.Result == OfficialNameResult.CannotCompare)
                publisherCheck = publisherCheck with { Value = "Cannot compare the hashes yet" };
            else if (supported)
                publisherCheck = publisherCheck with
                {
                    Value = hasList ? "Need the file to compare SHA-256" : "List unavailable",
                };
            var entries = known?.CatalogEntries ?? [];
            if (
                entries.Count == 0
                || listed
                || different
                || supported
                || MapFlagText.Fraud(report.Official.Flag)
                || publisher?.Kind is SourceKind.ReviewedCheat or SourceKind.UnofficialVariant
                || report.Official.Result == OfficialNameResult.CannotCompare
            )
                yield return publisherCheck;
            foreach (
                var entry in entries
                    .Select(e =>
                        (
                            Finding: Catalog.MatchLabel([e]),
                            e.Source,
                            Cheat: e.Classification == "known_cheat",
                            Bundled: catalog.IsBundled(e)
                        )
                    )
                    .Distinct()
            )
            {
                string origin = string.IsNullOrWhiteSpace(entry.Source) ? "" : " · " + entry.Source;
                string list = entry.Bundled ? "Built-in" : "Personal catalog";
                yield return new EvidenceCheck(
                    "Catalog",
                    list + " · " + entry.Finding + origin,
                    entry.Cheat ? WardIcon.Cross
                        : mismatch ? WardIcon.Source
                        : WardIcon.Check
                );
            }
        }
        if (!identified && held == null && report.ObservedWithoutAdvertisement == null)
            yield return new EvidenceCheck(
                "File on this PC",
                report.Ambiguous ? "Several files share this SHA-1" : "Not verified",
                WardIcon.Dash
            );
        if (held == true)
            yield return new EvidenceCheck(
                "File on this PC",
                scope == CheckScope.LocalFile ? "File hashed here" : "Matching copy verified",
                mismatch ? WardIcon.File : WardIcon.Check
            );
        else if (held == false)
            yield return new EvidenceCheck("File on this PC", "No matching copy found now", WardIcon.Dash);
        if (report.WrongFileInUse != null)
            yield return new EvidenceCheck("File used by Warcraft", "Different hash", WardIcon.Cross);
        else if (scope == CheckScope.Visit && report.MatchingFileInUse != null)
            yield return new EvidenceCheck(
                "File used by Warcraft",
                report.HashFromReplay ? "Matches the replay hash" : "Matches the lobby hash",
                WardIcon.Check
            );
        else if (report.ObservedWithoutAdvertisement != null)
            yield return new EvidenceCheck(
                "File used by Warcraft",
                "Checked during this visit. Lobby hash unknown.",
                WardIcon.Check
            );
        else if (scope == CheckScope.Visit)
            yield return new EvidenceCheck("File used by Warcraft", "Unconfirmed", WardIcon.Dash);
        if (!combined && !mismatch && (primary & MapFlagText.VersionInfo) == 0)
            foreach (var warning in FlagBadges(flags, report))
                yield return warning;
        if (comparison?.VerifiedPath is { } path)
            yield return new EvidenceField(
                "Separate official copy",
                MapFileNames.Leaf(path),
                Tone: AppTheme.Good.ToArgb(),
                ReferencePath: path
            );
    }

    sealed record PublisherComparison(EvidenceFileFinding FileFinding, string? VerifiedPath, EvidenceFile? RenamedCopy);

    static bool CanComparePublisher(MapIdentityReport report) =>
        !report.Ambiguous
        && (!report.Advertised || report.AdvertisedSha1.Length == 40 || report.ObservedWithoutAdvertisement != null)
        && report.Official.Result is OfficialNameResult.DifferentHash or OfficialNameResult.Accepted;

    PublisherComparison? ComparePublisher(MapIdentityReport report, KnownMapReputation? known, string? verifiedPath)
    {
        if (!CanComparePublisher(report))
            return null;
        bool accepted = report.Official.Result == OfficialNameResult.Accepted;
        bool cheat = known?.Kind == MapReputationKind.KnownCheat;
        int tone = 0;
        if (cheat)
            tone = AppTheme.Danger.ToArgb();
        else if (!accepted)
            tone = AppTheme.FakeMap.ToArgb();
        var fileFinding = new EvidenceFileFinding("Differs from the official release", tone);
        var renamedCopy = verifiedPath == null ? FindRenamedPublisherCopy(report) : null;
        return new(fileFinding, verifiedPath ?? renamedCopy?.Path, renamedCopy);
    }

    static IEnumerable<PublisherFile> ListedPublisherFiles(MapIdentityReport report)
    {
        // A file name and a map title can point to two different releases.
        if (report.Official.Files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
            return [];
        return report.Official.Files.Where(file => !file.Superseded && file.Sha256.Length == 64);
    }

    EvidenceFile? FindRenamedPublisherCopy(MapIdentityReport report)
    {
        string? subjectPath = report.Advertised ? report.Match?.Path : report.File;
        foreach (var release in ListedPublisherFiles(report))
        {
            var known = reputation.Value.LookupSha256(release.Sha256);
            if (
                known.OfficialSource?.Kind != SourceKind.Exact
                || known.Kind
                    is not (
                        MapReputationKind.OfficialRelease
                        or MapReputationKind.TrustedRelease
                        or MapReputationKind.PersonalTrust
                    )
            )
                continue;
            foreach (var sha in catalog.Sha1For(release.Sha256))
            foreach (var file in catalog.Locations(sha))
                if (
                    file.Sha256.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)
                    && (subjectPath == null || !MapHistoryView.SamePath(file.Path, subjectPath))
                    && !MapFileNames.SameRelease(file.Path, report.File)
                    && LocalMapPaths.IsCandidate(file.Path, report.Root)
                    && Fingerprints.IsCurrent(file, report.Root)
                )
                    return FileCard(
                        new(file.Path, file.Sha1, file.Sha256, Standing(file.Sha256, MapFlags.None)),
                        "Verified publisher copy",
                        known: known
                    ) with
                    {
                        RelationNote = "Saved under a different file name.",
                    };
        }
        return null;
    }

    static IEnumerable<EvidenceBlock> RenamedPublisherBlocks(PublisherComparison? comparison)
    {
        if (comparison?.RenamedCopy is not { } copy)
            yield break;
        yield return new EvidenceHeading("Verified publisher copy under a different name");
        yield return copy;
    }

    static EvidenceField LobbySha256Field(MapIdentityReport report)
    {
        if (report.AdvertisedFingerprint is { } file)
            return new(
                "SHA-256",
                file.Sha256,
                true,
                Note: report.Match != null
                    ? "Calculated from a local file with the lobby's hash."
                    : "From the recorded file in use."
            );
        if (report.ReviewedSha256.Length != 0)
            return new(
                "SHA-256",
                report.ReviewedSha256,
                true,
                Note: "Paired with this SHA-1 in signed LobbyWatch definitions."
            );
        int tone = AppTheme.Muted.ToArgb();
        if (report.Ambiguous)
            return new("SHA-256", "Not selected", Tone: tone, Note: "Different files share the lobby's SHA-1.");
        return new(
            "SHA-256",
            "Not known",
            Tone: tone,
            Note: "Warcraft reports only SHA-1. LobbyWatch can calculate SHA-256 from the downloaded file."
        );
    }

    /// <summary>What was advertised, what is on this computer, what the publisher lists: each value labelled with whose it is.</summary>
    IEnumerable<EvidenceBlock> IdentityBlocks(
        MapIdentityReport report,
        IReadOnlyList<EvidenceBlock> namesakes,
        PublisherComparison? comparison,
        bool mapName = true
    )
    {
        if (ReferenceEquals(report, MapIdentityReport.Empty))
            yield break;
        if (report.Advertised)
        {
            bool hashed = report.AdvertisedSha1.Length > 0;
            yield return new EvidenceHeading("Advertised by the host");
            if (mapName && report.MapName.Length > 0)
                yield return new EvidenceField("Map name", CompactMapStatus.SafeText(report.MapName));
            yield return new EvidenceField(
                "File name",
                report.File.Length > 0 ? CompactMapStatus.SafeText(report.File) : "Not available"
            );
            yield return new EvidenceField(
                "SHA-1",
                hashed ? report.AdvertisedSha1 : "Not available",
                hashed,
                Note: hashed ? "The hash Warcraft III advertises for the lobby's map." : ""
            );
            if (hashed)
                yield return LobbySha256Field(report);
            yield return new EvidenceHeading("This lobby's map file");
            if (!hashed)
                yield return new EvidenceText("The host's hash is missing.");
            else if (report.SameHash.Count == 0)
                yield return new EvidenceText("No file with the advertised hash is in " + report.Root + ".");
            foreach (var copy in LobbyMapFiles(report, "Matches the advertised hash", comparison, joined: false))
                yield return copy;
        }
        else if (report.SameHash.Count + report.SameName.Count > 0)
        {
            if (report.SameHash.Count > 0)
                yield return new EvidenceHeading("Identical copies on this computer");
            for (int i = 0; i < report.SameHash.Count; i++)
                yield return FileCard(report.SameHash[i], "Same contents", 0, i > 0 ? "" : "Other copies of this file");
        }
        foreach (var block in RenamedPublisherBlocks(comparison))
            yield return block;
        foreach (var block in namesakes)
            yield return block;
        foreach (var block in PublisherFields(report.Official))
            yield return block;
    }

    static bool SameRecordedFile(LocalCopy copy, FileFingerprint file) =>
        MapHistoryView.SamePath(copy.Path, file.Path)
        && copy.Sha256.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)
        && copy.Sha1.Equals(file.Sha1, StringComparison.OrdinalIgnoreCase);

    IEnumerable<EvidenceBlock> LobbyMapFiles(
        MapIdentityReport report,
        string matchLabel,
        PublisherComparison? comparison,
        bool joined,
        string reportedPath = ""
    )
    {
        if (comparison != null && joined)
            matchLabel = "Matches the lobby, differs from the official release";
        var used = report.FileInUse;
        bool usedMatches = false;
        if (used == null && !report.Ambiguous && report.SameHash.Count > 0)
            yield return new EvidenceField(
                "Local match",
                report.SameHash.Count == 1
                    ? "One file matches the hash"
                    : $"{report.SameHash.Count} copies of the same file",
                Note: joined && reportedPath.Length == 0 ? "The exact path used by Warcraft was not recorded." : ""
            );
        if (used != null)
        {
            bool wrong = report.WrongFileInUse != null;
            usedMatches = report.MatchingFileInUse != null;
            string note;
            if (wrong)
                note = "Its hash differs from the lobby map.";
            else if (usedMatches)
                note = matchLabel + ".";
            else
                note = report.Ambiguous
                    ? "Several local files share the lobby's SHA-1."
                    : "LobbyWatch hashed this file during the visit.";
            var local = report.SameHash.Concat(report.SameName).FirstOrDefault(f => SameRecordedFile(f, used))
                ?? new LocalCopy(used.Path, used.Sha1, used.Sha256, report.InUseStanding);
            yield return FileCard(
                local,
                wrong ? "Wrong file in use" : "Observed in use by Warcraft III",
                wrong ? AppTheme.Danger.ToArgb() : 0
            ) with
            {
                RelationNote = note,
                Finding = usedMatches || report.ObservedWithoutAdvertisement != null ? comparison?.FileFinding : null,
            };
        }

        var copies = report
            .SameHash.OrderBy(f => f.Sha256, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Path, StringComparer.Ordinal);
        bool hasDifferentNames = report
            .SameHash.Select(f => MapFileNames.Leaf(f.Path))
            .Append(usedMatches ? MapFileNames.Leaf(used!.Path) : "")
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Skip(1)
            .Any();
        string caption = hasDifferentNames
            ? "You have this same file saved under different names"
            : "You have this same file saved in multiple locations";
        int index = 0;
        foreach (var file in copies)
        {
            if (used != null && SameRecordedFile(file, used))
                continue;
            if (report.Ambiguous)
                yield return FileCard(
                    file,
                    "SHA-1 match only",
                    AppTheme.Warning.ToArgb(),
                    index == 0 ? "These files share the lobby’s SHA-1 and have different SHA-256 hashes." : ""
                );
            else
            {
                yield return FileCard(
                    file,
                    matchLabel,
                    caption: index == 0 && (usedMatches || report.SameHash.Count > 1) ? caption : ""
                ) with
                {
                    Finding = comparison?.FileFinding,
                };
            }
            index++;
        }
    }

    // The relationship is about the selected file. The verdict on each card belongs to the bytes at that path.
    List<EvidenceBlock> NamesakeFiles(MapIdentityReport report, out string? verifiedPath, bool played = false)
    {
        verifiedPath = null;
        if (report.SameName.Count == 0)
            return [];
        bool lobby = report.Advertised,
            hashed = !lobby || report.AdvertisedSha1.Length > 0;
        var observed = lobby && !hashed ? report.FileInUse : null;
        var listed = ListedPublisherFiles(report).Select(f => f.Sha256).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var files = report
            .SameName.Select(file =>
            {
                var known = file.Sha256.Length == 64 ? reputation.Value.LookupSha256(file.Sha256) : null;
                bool officialCopy =
                    known?.OfficialSource?.Kind == SourceKind.Exact
                    && listed.Contains(file.Sha256)
                    && known.Kind
                        is MapReputationKind.OfficialRelease
                            or MapReputationKind.TrustedRelease
                            or MapReputationKind.PersonalTrust;
                int rank = known?.Kind switch
                {
                    _ when MapFlagText.Fraud(file.Flags) && known?.Kind != MapReputationKind.KnownCheat => 10,
                    _ when officialCopy => 0,
                    MapReputationKind.OfficialRelease => 1,
                    MapReputationKind.TrustedRelease => 2,
                    MapReputationKind.PersonalTrust => 3,
                    MapReputationKind.KnownCheat => 4,
                    MapReputationKind.UnofficialVariant => 5,
                    MapReputationKind.ReviewRequired => 6,
                    MapReputationKind.NoKnownSignatureMatch => 7,
                    MapReputationKind.PartlyScanned => 8,
                    MapReputationKind.ScanIncomplete => 9,
                    _ => 11,
                };
                string relation;
                if (observed != null && file.Sha256.Length == 64)
                    relation = file.Sha256.Equals(observed.Sha256, StringComparison.OrdinalIgnoreCase)
                        ? "Identical to the observed file"
                        : "Different from the observed file";
                else if (file.Sha256.Length == 0)
                    relation = "Contents not verified";
                else if (!lobby)
                    relation = "Doesn’t match the selected file (different SHA-256)";
                else if (!hashed)
                    relation = "Lobby hash unknown";
                else if (file.Sha1.Length != 40)
                    relation = "File SHA-1 unavailable";
                else
                    relation = played
                        ? "Doesn’t match this game’s map (different SHA-1)"
                        : "Doesn’t match the lobby map (different SHA-1)";
                var card = FileCard(file, relation, known: known);
                bool inUse = report.FileInUse is { } used && SameRecordedFile(file, used);
                string note = "";
                if (officialCopy)
                    note = "Verified publisher copy for this release.";
                else if (
                    known?.Kind == MapReputationKind.OfficialRelease
                    && known.OfficialSource?.ReleaseName is { Length: > 0 } release
                )
                {
                    note = $"Official file for {release}.";
                    if (listed.Count > 0 && !listed.Contains(file.Sha256))
                        note += " Its SHA-256 differs from the listed upload.";
                }
                return (
                    rank,
                    card: card with
                    {
                        RelationNote = note,
                        WhyListed = file.NameMatch,
                        MapTitle = GameText.Plain(file.Title),
                    },
                    officialCopy,
                    inUse
                );
            })
            .OrderBy(f => f.rank)
            .ThenBy(f => f.card.Standing, StringComparer.Ordinal)
            .ThenBy(f => f.card.Sha256, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.card.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.card.Path, StringComparer.Ordinal)
            .ToArray();

        verifiedPath = files.FirstOrDefault(f => f.officialCopy).card?.Path;
        if (report.FileInUse != null)
            files = files.Where(f => !f.inUse).ToArray();
        if (files.Length == 0)
            return [];
        var blocks = new List<EvidenceBlock>
        {
            new EvidenceHeading("Files with the same name on this computer", NamesakeSection: true),
        };
        if (observed != null)
            blocks.Add(
                new EvidenceField(
                    "Compared with",
                    "Observed file",
                    Note: "Each file is compared with the SHA-256 of the file Warcraft used."
                )
            );
        var repeated = files
            .GroupBy(f => MapFileNames.Leaf(f.card.Path), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var card = file.card;
            if (repeated.Contains(MapFileNames.Leaf(card.Path)))
                card = card with { FolderHint = Path.GetFileName(Path.GetDirectoryName(card.Path)) ?? "" };
            blocks.Add(card);
        }
        return blocks;
    }

    EvidenceFile FileCard(
        LocalCopy file,
        string relation = "",
        int relationArgb = 0,
        string caption = "",
        KnownMapReputation? known = null
    )
    {
        known ??= file.Sha256.Length == 64 ? reputation.Value.LookupSha256(file.Sha256) : null;
        var display = PresentationPolicy.ForLocal(known, file.Sha256, settings.Presentation);
        var compact = CompactMapStatus.From(display, flags: file.Flags);
        var badge = VerdictBadge(
            file.Standing,
            compact.ColorRgb,
            display.Category,
            "",
            compact.Strong,
            compact.Suspicious,
            display.ReputationKind,
            file.Flags
        );
        return new(
            file.Path,
            file.Sha1,
            file.Sha256,
            file.Standing,
            badge.Argb,
            relation,
            relationArgb,
            caption,
            StandingIcon: badge.Icon
        );
    }

    // History and listings share verdicts for the same evidence. A wrong file belongs to its stay.
    internal sealed record VisitState(
        MapFlags Flags,
        string Verdict,
        WardIcon Icon,
        Color Ink,
        bool AccentBar,
        MapDisplayCategory Category,
        bool Suspicious
    )
    {
        public bool LocalBytes { get; init; }
        public Color BadgeColor { get; init; } = Ink;
        public string PublisherFamily { get; init; } = "";
        public MapReputationKind? Kind { get; init; }
    }

    readonly Dictionary<
        (string File, string Sha1, string Map, FileFingerprint? ObservedFile, bool SelectedBeforeJoin),
        VisitState
    > visitStates = [];
    IdentityRevision? visitStateKey;

    long visitStateRevision;

    void RefreshVisitStates()
    {
        var key = IdentityRevisionAt(DateTime.UtcNow);
        if (visitStateKey == key)
            return;
        visitStateKey = key;
        visitStates.Clear();
        visitStateRevision++;
    }

    AdvertisedMapReputation? VisitReputation(string sha1) =>
        sha1.Length == 40 && sha1.All(char.IsAsciiHexDigit) ? reputation.Value.LookupSha1(sha1) : null;

    static FileFingerprint? ObservedVisitFile(LobbyVisit visit)
    {
        if (!visit.WasJoined)
            return null;
        if (visit.Sha1.Length > 0 && visit.WrongFileInUse is { } wrong)
            return wrong;
        return visit.CheckedFileInUse;
    }

    static string VisitDigest(LobbyVisit visit) =>
        Prefer(visit.Sha1, Prefer(visit.ReplayMapSha1, visit.Recovery?.RecordingSha1 ?? ""));

    internal VisitState StateFor(LobbyVisit visit) =>
        StateFor(
            visit.MapFile,
            VisitDigest(visit),
            visit.MapName,
            ObservedVisitFile(visit),
            visit.WasJoined && ReadSelection(visit.BeforeJoin) != null
        );

    VisitState StateFor(
        string file,
        string sha1,
        string map,
        FileFingerprint? observed = null,
        bool selectedBeforeJoin = false
    )
    {
        var key = (file, sha1, map, observed, selectedBeforeJoin);
        if (visitStates.TryGetValue(key, out var state))
            return state;
        var report = MapIdentityReport.Resolve(
            catalog,
            settings.MapsFolder,
            file,
            sha1,
            official.Snapshot,
            DateTime.UtcNow,
            inUse: observed,
            mapName: map,
            verifiedPublisher: VerifiedPublisher
        );
        var assessment = AssessLobbyMap(report);
        var result = assessment.Display;
        var compact = CompactMapStatus.From(result, flags: report.Flags);
        var (icon, color) = result.Category switch
        {
            MapDisplayCategory.Trusted => (WardIcon.Shield, AppTheme.Good),
            MapDisplayCategory.KnownCheat => (WardIcon.Warning, AppTheme.Danger),
            _ when compact.Suspicious => (WardIcon.Warning, AppTheme.FakeMap),
            MapDisplayCategory.ReviewRequired => (WardIcon.Review, AppTheme.Suspicious),
            _ when result.ReputationKind == MapReputationKind.UnofficialVariant => (WardIcon.Source, AppTheme.Variant),
            _ => (WardIcon.Question, AppTheme.Unverified),
        };
        if (visitStates.Count >= 2000)
            visitStates.Clear();
        string caption =
            selectedBeforeJoin && report.AdvertisedSha1.Length == 0 && report.FileInUse == null
                ? UnconfirmedLobbyMap
                : compact.Caption;
        return visitStates[key] = new(
            report.Flags,
            caption,
            icon,
            color,
            result.Category == MapDisplayCategory.KnownCheat || compact.Suspicious || report.WrongFileInUse != null,
            result.Category,
            compact.Suspicious
        )
        {
            LocalBytes = !result.IsAdvertised && result.Sha256 is { Length: 64 },
            BadgeColor = WardChip.VerdictColor(
                result.Category,
                ColorTranslator.FromHtml(compact.ColorRgb),
                compact.Strong,
                compact.Suspicious,
                result.ReputationKind,
                report.Flags
            ),
            Kind = result.ReputationKind,
            PublisherFamily =
                !compact.Suspicious && assessment.File is { VerifiedPublisher: true } fileMatch
                    ? fileMatch.OfficialSource!.ReleaseFamily
                    : "",
        };
    }

    internal MapFlags FlagsFor(LobbyVisit visit) => StateFor(visit).Flags;

    /// <summary>
    /// The current lobby as a page, in the layout of the Details tab: labelled facts, the verdict with
    /// its reason, then the map file. A lobby the user is in is described by its file; a listing that
    /// is only highlighted by what its host advertised.
    /// </summary>
    internal List<EvidenceBlock> CurrentEvidencePage()
    {
        if (createGameFile != null)
            return evidenceView.Document.ToList();
        var shown = renderedHighlight;
        var blocks = new List<EvidenceBlock>();
        if (shown == null)
            return blocks;
        var facts = currentEvidence;
        var report = facts.Report;
        void ExplainFileChecks()
        {
            if (shown.FileChecksPaused)
                blocks.Add(
                    new EvidenceField(
                        "File checks",
                        "Automatic map file checks pause during countdown, loading and play. Game monitoring continues."
                    )
                );
        }
        if (ReferenceEquals(report, MapIdentityReport.Empty))
        {
            blocks.Add(new EvidenceTitle(shown.Title));
            if (shown.MapName.Length > 0)
                blocks.Add(new EvidenceField("Map", shown.MapName, MapMarkup: facts.MapName));
            if (shown.HostName.Length > 0)
                blocks.AddRange(HostFields(shown.HostName));
            if (shown.SavedAs.Length > 0)
                blocks.Add(new EvidenceField("Saved as", shown.SavedAs));
            ExplainFileChecks();
            if (shown.LocalPath.Length > 0)
            {
                string digest = shown.LocalSha256;
                var file = digest.Length == 64 ? reputation.Value.LookupSha256(digest) : null;
                string reason = shown.Historical
                    ? "These results are from the last file check. A new check is pending."
                    : file?.Detail ?? MapReputationLookup.MissingHash;
                string sha1 = digest.Length == 64 ? catalog.Sha1For(digest).FirstOrDefault() ?? "" : "";
                var localReport =
                    digest.Length == 64
                        ? FileIdentity(new(shown.LocalPath, digest, 0, 0, "", sha1))
                        : MapIdentityReport.Empty;
                var localNamesakes = NamesakeFiles(localReport, out var localVerifiedPath);
                var localComparison = ComparePublisher(localReport, file, localVerifiedPath);
                blocks.AddRange(
                    VerdictSection(
                        VerdictBadge(
                            shown.Body,
                            shown.Color,
                            shown.Category,
                            reason,
                            shown.Strong,
                            shown.Suspicious,
                            shown.ReputationKind
                        ),
                        file,
                        localReport,
                        file != null,
                        shown.Historical || file == null ? null : true,
                        shown.Flags,
                        localComparison
                    )
                );
                blocks.Add(new EvidenceHeading(facts.Playing ? "This game's map file" : "This file"));
                blocks.Add(new EvidenceField("Path", shown.LocalPath, true, FilePath: true));
                if (digest.Length == 64)
                {
                    blocks.Add(new EvidenceField("SHA-1", sha1.Length > 0 ? sha1 : "Not recorded", true));
                    blocks.Add(new EvidenceField("SHA-256", digest, true));
                }
                blocks.AddRange(RenamedPublisherBlocks(localComparison));
                blocks.AddRange(localNamesakes);
                blocks.AddRange(PublisherFields(localReport.Official));
            }
            else
            {
                if (!shown.Flags.HasFlag(MapFlags.NotTheAdvertisedFile))
                    blocks.Add(
                        VerdictBadge(
                            shown.Body,
                            shown.Color,
                            shown.Category,
                            "",
                            shown.Strong,
                            shown.Suspicious,
                            shown.ReputationKind,
                            shown.Flags
                        )
                    );
                blocks.AddRange(FlagBadges(shown.SeparateFlags));
                if (facts.BeforeJoin != null)
                    blocks.AddRange(UnconfirmedListingFields(facts.BeforeJoin, null));
                if (facts.Playing)
                {
                    blocks.Add(new EvidenceHeading("This game's map file"));
                    blocks.Add(new EvidenceText("The file in use has not been observed."));
                }
            }
            return blocks;
        }
        string map = CompactMapStatus.SafeText(facts.MapName);
        var verdict = AssessLobbyMap(report, facts.Joined);
        string subject = facts.Playing ? "This game's map" : "This lobby's map";
        var namesakes = NamesakeFiles(report, out var verifiedPath, facts.Playing);
        PublisherComparison? comparison = null;
        if (verdict.Advertisement?.IsAmbiguous != true)
            comparison = ComparePublisher(report, verdict.File, verifiedPath);
        blocks.Add(new EvidenceTitle(shown.Title));
        blocks.Add(
            map.Length > 0
                ? new EvidenceField("Map", map, MapMarkup: facts.MapName)
                : new EvidenceField("Map", "Not reported", Tone: AppTheme.Muted.ToArgb())
        );
        blocks.AddRange(HostFields(facts.Host));
        blocks.Add(new EvidenceField("Activity", facts.Activity));
        ExplainFileChecks();
        blocks.AddRange(
            LobbyVerdict(
                VerdictBadge(
                    shown.Body,
                    shown.Color,
                    shown.Category,
                    verdict.Reason,
                    shown.Strong,
                    shown.Suspicious,
                    shown.ReputationKind
                ),
                verdict,
                report,
                shown.Flags,
                comparison,
                facts.Joined
            )
        );
        if (facts.Joined)
            blocks.AddRange(
                MapFileBlocks(
                    report,
                    subject,
                    facts.Playing,
                    namesakes,
                    comparison: comparison,
                    beforeJoin: facts.BeforeJoin
                )
            );
        else
        {
            blocks.AddRange(IdentityBlocks(report, namesakes, comparison, mapName: false));
        }
        return blocks;
    }

    void ShowCurrentEvidence()
    {
        string title = "Selected map file";
        if (createGameFile == null)
            title = currentEvidence.Playing ? "Current game evidence" : "Current lobby evidence";
        ShowEvidenceDialog(
            title,
            CurrentEvidencePage(),
            createGameFile == null
            && ReferenceEquals(currentEvidence.Report, MapIdentityReport.Empty)
            && currentEvidence.BeforeJoin == null
                ? renderedHighlight?.Details ?? ""
                : "",
            renderedHighlight
        );
    }

    /// <summary>The evidence as a page, with any long report text under it and a way to copy all of it.</summary>
    void ShowEvidenceDialog(
        string title,
        IEnumerable<EvidenceBlock> blocks,
        string report = "",
        SelectedLobbyDisplay? current = null,
        IWin32Window? owner = null
    )
    {
        using var dialog = new Form
        {
            Text = "LobbyWatch · " + GameText.Plain(title),
            Size = new(760, 680),
            MinimumSize = new(480, 360),
            StartPosition = FormStartPosition.CenterParent,
            Padding = new(20, 16, 20, 14),
            BackColor = AppTheme.Surface,
        };
        var document = blocks.ToList();
        if (report.Trim().Length > 0)
        {
            document.Add(new EvidenceHeading("Report"));
            document.Add(new EvidenceText(report.Trim(), Muted: false, Mono: true));
        }
        var view = new WardEvidence { Dock = DockStyle.Top, AlignFieldLabels = true };
        view.SetDocument(document);
        var scroll = new WardScrollPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = AppTheme.Surface,
        };
        scroll.Controls.Add(view);
        if (current != null)
        {
            var card = new CurrentMapCard { Dock = DockStyle.Top, Margin = Padding.Empty };
            card.ContentHeightChanged += () => card.Height = card.ContentHeight + card.Padding.Vertical;
            scroll.Controls.Add(card);
            // The file-check explanation below already covers the automatic pause.
            card.Render(current.FileChecksPaused ? current with { Activity = "" } : current);
            card.Height = card.ContentHeight + card.Padding.Vertical;
        }
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 46,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new(0, 8, 0, 0),
            BackColor = AppTheme.Surface,
        };
        var close = Button("Close", dialog.Close);
        var copy = Button("Copy as text", () =>
        {
            try
            {
                Clipboard.SetText(view.PlainText());
            }
            catch (System.Runtime.InteropServices.ExternalException) { }
        });
        copy.Name = "CopyEvidence";
        footer.Controls.AddRange([close, copy]);
        dialog.Controls.Add(scroll);
        WardScrollTrack.Attach(scroll);
        dialog.Controls.Add(footer);
        dialog.CancelButton = (IButtonControl)close;
        AppTheme.Window(dialog);
        AppTheme.Apply(dialog);
        view.BackColor = scroll.BackColor = footer.BackColor = dialog.BackColor = AppTheme.Surface;
        // Focusing the first path button on open scrolls past the verdict.
        dialog.ActiveControl = close;
        dialog.ShowDialog(owner ?? this);
    }
}
