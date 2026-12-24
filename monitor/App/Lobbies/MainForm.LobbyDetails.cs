using LobbyWatch;

// Show the verdict, lobby, matching file and publisher evidence in that order.
// After joining, distinguish the map in use from the earlier listing.
internal sealed partial class MainForm
{
    sealed record LobbyMapVerdict(
        EvidencePresentation Display,
        KnownMapReputation? File,
        AdvertisedMapReputation? Advertisement,
        string Reason
    );

    const string UnconfirmedLobbyMap = "Lobby map unconfirmed";

    LobbyMapVerdict AssessLobbyMap(MapIdentityReport report, bool joined = false)
    {
        if (report.ObservedWithoutAdvertisement is { } observed)
        {
            var local = reputation.Value.LookupSha256(observed.Sha256);
            return new(
                PresentationPolicy.ForClaim(
                    PresentationPolicy.ForLocal(local, observed, settings.Presentation),
                    report.Official,
                    settings.Presentation
                ),
                local,
                null,
                "LobbyWatch checked the file Warcraft used. " + local.Detail
            );
        }
        var ad = VisitReputation(report.AdvertisedSha1);
        var file = ad?.Matches is [var single] ? single : null;
        string reason = file?.Detail ?? MapReputationLookup.UnknownReason;
        if (ad == null)
            reason = joined
                ? "LobbyWatch has no confirmed lobby hash or checked game file for this visit."
                : MapReputationLookup.MissingHash;
        else if (ad.IsAmbiguous)
            reason = "Several files share this SHA-1. Their SHA-256 hashes differ.";
        else if (ad.Held == null)
            reason += " " + MapReputationLookup.AdvertisedOnly;
        return new(
            PresentationPolicy.ForClaim(
                advertisedVerdicts.Get(ad, settings.Presentation),
                report.Official,
                settings.Presentation
            ),
            file,
            ad,
            reason
        );
    }

    IEnumerable<EvidenceBlock> LobbyVerdict(
        EvidenceBadge badge,
        LobbyMapVerdict verdict,
        MapIdentityReport report,
        MapFlags flags,
        PublisherComparison? comparison,
        bool joined
    )
    {
        var ad = verdict.Advertisement;
        bool identified = report.ObservedWithoutAdvertisement != null || ad is { IsAmbiguous: false };
        return VerdictSection(
            badge,
            verdict.File,
            report,
            identified,
            ad is { IsAmbiguous: false } ? ad.Held != null : null,
            flags,
            comparison,
            joined ? CheckScope.Visit : CheckScope.Listing
        );
    }

    /// <summary>The scanner's coverage code in words; an unknown code is shown as it is.</summary>
    internal static string CoverageText(string coverage) =>
        coverage switch
        {
            "all_enumerated_live_members" => "The scanner read every file in the map",
            "partial_unreadable_members" => "Part of the map could not be read",
            "incomplete" => "The scan did not finish",
            _ => coverage,
        };

    /// <summary>What the publisher lists under the map's name, with the result as a short coloured value.</summary>
    static IEnumerable<EvidenceBlock> PublisherFields(OfficialNameCheck check)
    {
        if (check.Result == OfficialNameResult.None)
            yield break;
        yield return new EvidenceHeading("Publisher", PublisherSection: true);
        if (check.Basis.Length > 0)
            yield return new EvidenceField("Compared by", check.Basis);
        else if (check.Result is OfficialNameResult.CannotCompare or OfficialNameResult.UnpublishedVersion)
            yield return new EvidenceField("Comparison", check.Conclusion);
        yield return new EvidenceField("Found by", check.By.Length > 0 ? "The " + check.By : "The file name");
        foreach (var listed in check.Files)
        {
            yield return new EvidenceField(
                listed.Superseded ? "Earlier upload" : "Lists",
                listed.Name + " · " + listed.Version
            );
            yield return listed.Sha256.Length == 64
                ? new EvidenceField("SHA-256", listed.Sha256, true)
                : new EvidenceField("SHA-256", "Not published", Tone: AppTheme.Muted.ToArgb());
            yield return listed.Sha1.Length == 40
                ? new EvidenceField(
                    "SHA-1",
                    listed.Sha1,
                    true,
                    Note: char.ToUpperInvariant(listed.Sha1From[0]) + listed.Sha1From[1..] + "."
                )
                : new EvidenceField(
                    "SHA-1",
                    "Not known here",
                    Tone: AppTheme.Muted.ToArgb(),
                    Note: "The publisher gives only SHA-256. LobbyWatch can calculate SHA-1 from a local copy."
                );
        }
        if (check.DefinitionsRevision > 0)
            yield return new EvidenceField("LobbyWatch definitions", $"Signed revision {check.DefinitionsRevision}");
        else if (check.ListReadUtc != default)
            yield return new EvidenceField(
                "List read",
                check.ListReadUtc.ToLocalTime().ToString("MMM d, yyyy · HH:mm"),
                Tone: check.Stale ? AppTheme.Warning.ToArgb() : 0,
                Note: check.Stale ? "Over a day old. Choose Settings → Maps → Refresh publisher list to check now." : ""
            );
        yield return new EvidenceField("Source", check.Source);
    }

    /// <summary>The host and the user's separate private rating and note.</summary>
    IEnumerable<EvidenceField> HostFields(string raw, Wc3.SimpleApi.ListingActivity? activity = null)
    {
        string host = GameText.Plain(raw);
        var note = HostNote(raw);
        string text = note?.Note.ReplaceLineEndings(" ").Trim() ?? "";
        int? rating = note?.PersonalRating;
        Color? ratingInk = rating.HasValue ? AppTheme.PersonalRatingInk(rating) : null;
        yield return host.Length == 0
            ? new EvidenceField("Host", "Not reported", Tone: AppTheme.Muted.ToArgb())
            : new EvidenceField(
                "Host",
                host,
                Note: text.Length > 0 ? "Your record: " + text : "",
                Role: TextRole.Name,
                NoteInk: ratingInk
            );
        if (activity is { } stats)
            yield return new EvidenceField("Listing", ListingDisplayRow.ActivityText(stats));
        if (host.Length == 0)
            yield break;
        if (note?.Avoid == true)
            yield return new EvidenceField("Your flag", "Avoid", ValueInk: AppTheme.Warning);
        var hosting = HostingFor(raw, overlay: null);
        if (hosting.Record.Cheater)
            yield return new EvidenceField(
                "Host warning",
                hosting.Reason,
                ValueInk: AppTheme.Danger,
                Note: $"Rehosts within {HostRecord.SessionMinutes} minutes count together."
            );
        if (hosting.Record.Total > 0)
            yield return new EvidenceField(
                "Hosted maps",
                hosting.Counts,
                Note: hosting.Record.Uncredited == 0 ? "" : "Legit maps need at least two players for credit."
            );
        if (rating is int value)
            yield return new EvidenceField("Your rating", $"{value}/5", ValueInk: ratingInk);
    }

    List<EvidenceBlock> LobbyPage(
        MapIdentityReport report,
        LobbyVisit visit,
        LobbyMapVerdict verdict,
        Wc3.SimpleApi.ListingActivity? activity
    )
    {
        var result = verdict.Display;
        var compact = CompactMapStatus.From(result, flags: report.Flags);
        bool played = visit.Stage == LobbyVisitStage.Played;
        bool joined = visit.WasJoined;
        string subject = played ? "This game's map" : "This lobby's map";
        var namesakes = NamesakeFiles(report, out var verifiedPath, played);
        PublisherComparison? comparison = null;
        if (verdict.Advertisement?.IsAmbiguous != true)
            comparison = ComparePublisher(report, verdict.File, verifiedPath);
        // Which lobby or game this was, straight under its name: one labelled value per line.
        string map = CompactMapStatus.SafeText(visit.MapName);
        List<EvidenceBlock> page =
        [
            new EvidenceTitle(
                GameText.Plain(visit.Name),
                Scope: $"Selected history entry  ·  {(visit.Stage == LobbyVisitStage.Selected ? "Highlighted" : visit.Stage)} @ {visit.SeenUtc.ToLocalTime():HH:mm}"
            ),
            map.Length > 0
                ? new EvidenceField("Map", map)
                : new EvidenceField("Map", "Not reported", Tone: AppTheme.Muted.ToArgb()),
            .. HostFields(visit.Host, activity),
            new EvidenceField("Activity", joined ? visit.Stage : "Highlighted in the game list · not joined"),
            new EvidenceField("Seen", visit.SeenUtc.ToLocalTime().ToString("MMM d, yyyy · HH:mm")),
        ];
        if (visit.ReplaySavedUtc is { } saved && saved != visit.SeenUtc)
            page.Add(new EvidenceField("Replay saved", saved.ToLocalTime().ToString("MMM d, yyyy · HH:mm")));
        if (
            visit.Sha1.Length == 40
            && visit.ReplayMapSha1.Length == 40
            && !visit.Sha1.Equals(visit.ReplayMapSha1, StringComparison.OrdinalIgnoreCase)
        )
            page.Add(
                new EvidenceField(
                    "Replay map SHA-1",
                    visit.ReplayMapSha1,
                    true,
                    Note: "The live lobby recorded a different hash."
                )
            );
        page.AddRange(
            LobbyVerdict(
                VerdictBadge(
                    StateFor(visit).Verdict,
                    compact.ColorRgb,
                    result.Category,
                    verdict.Reason,
                    compact.Strong,
                    compact.Suspicious,
                    result.ReputationKind
                ),
                verdict,
                report,
                report.Flags,
                comparison,
                joined
            )
        );

        if (!joined)
        {
            // Never joined: all that is known is what the host advertised, so the page says so.
            page.AddRange(IdentityBlocks(report, namesakes, comparison, mapName: false));
            return page;
        }

        page.AddRange(
            MapFileBlocks(
                report,
                subject,
                played,
                namesakes,
                comparison,
                visit.BeforeJoin,
                reportedPath: visit.GameReportedPath
            )
        );
        return page;
    }

    static SelectedListingEvidence? ReadSelection(SelectedListingEvidence? saved) =>
        saved?.Sha1 is { Length: 40 } sha && sha.All(char.IsAsciiHexDigit) ? saved : null;

    static IEnumerable<EvidenceField> UnconfirmedListingFields(
        SelectedListingEvidence? selected,
        FileFingerprint? observed
    )
    {
        selected = ReadSelection(selected);
        yield return new EvidenceField(
            "Lobby SHA-1",
            "Unconfirmed",
            Note: selected == null
                ? "No listing hash is confirmed for this visit."
                : "LobbyWatch read the hash below in the game list before you joined."
        );
        if (selected == null)
            yield break;
        string selection = string.Join(
            " · ",
            new[]
            {
                CompactMapStatus.SafeText(selected.LobbyName ?? ""),
                CompactMapStatus.SafeText(MapFileNames.Leaf(selected.MapFile ?? "")),
                selected.ReadUtc == default ? "" : selected.ReadUtc.ToLocalTime().ToString("MMM d, yyyy · HH:mm:ss"),
            }.Where(part => part.Length > 0)
        );
        yield return new EvidenceField("Selected listing SHA-1", selected.Sha1, true, Note: selection);
        string comparison = "Awaiting a checked file";
        if (observed != null)
            comparison = observed.Sha1.Equals(selected.Sha1, StringComparison.OrdinalIgnoreCase)
                ? "Matches the selected listing’s SHA-1"
                : "Differs from the selected listing’s SHA-1";
        yield return new EvidenceField("File comparison", comparison);
    }

    static string JoinedFileDescription(
        MapIdentityReport report,
        SelectedListingEvidence? selected,
        string newline,
        bool history = false
    )
    {
        if (report.HashFromReplay)
            return string.Join(
                newline,
                UnconfirmedListingFields(selected, report.FileInUse)
                    .Select(f => f.Label + ": " + f.Value)
                    .Append(report.Describe(newline, history: history))
            );
        if (report.AdvertisedSha1.Length > 0)
            return report.Describe(newline, history: history);
        var lines = UnconfirmedListingFields(selected, report.FileInUse)
            .Select(f => f.Label + ": " + f.Value + (f.Note.Length > 0 ? " (" + f.Note + ")" : ""));
        return string.Join(
            newline,
            lines.Append(report.Describe(newline, advertised: false, history: history)).Where(line => line.Length > 0)
        );
    }

    /// <summary>
    /// Show the joined map's matching file, files with the same name and the publisher's listing.
    /// </summary>
    /// <param name="mine">What the file is to the lobby: "This lobby's map" or "This game's map".</param>
    List<EvidenceBlock> MapFileBlocks(
        MapIdentityReport report,
        string mine,
        bool played,
        IReadOnlyList<EvidenceBlock> namesakes,
        PublisherComparison? comparison,
        SelectedListingEvidence? beforeJoin,
        string reportedPath = ""
    )
    {
        int amber = AppTheme.Warning.ToArgb();
        var page = new List<EvidenceBlock>();
        bool hashed = report.AdvertisedSha1.Length > 0;
        page.Add(new EvidenceHeading(mine + " file"));
        if (report.HashFromReplay)
        {
            page.Add(new EvidenceField("Replay map SHA-1", report.AdvertisedSha1, true));
            page.AddRange(UnconfirmedListingFields(beforeJoin, report.FileInUse));
        }
        if (
            reportedPath.Length > 0
            && (report.FileInUse == null || !MapHistoryView.SamePath(report.FileInUse.Path, reportedPath))
        )
            page.Add(new EvidenceField("Path reported by Warcraft", reportedPath, true));
        if (!hashed || report.SameHash.Count == 0)
        {
            page.Add(
                new EvidenceField(
                    "File name",
                    report.File.Length > 0 ? CompactMapStatus.SafeText(report.File) : "Not recorded"
                )
            );
            if (!hashed)
                page.AddRange(UnconfirmedListingFields(beforeJoin, report.FileInUse));
            else
            {
                if (!report.HashFromReplay)
                    page.Add(new EvidenceField("SHA-1", report.AdvertisedSha1, true));
                page.Add(LobbySha256Field(report));
                page.Add(
                    new EvidenceField(
                        "Matching local copy",
                        "None available",
                        Tone: amber,
                        Note: "No file with this hash is indexed in " + report.Root + "."
                    )
                );
            }
        }
        page.AddRange(
            LobbyMapFiles(
                report,
                played ? "Matches the game's hash" : "Matches the lobby's hash",
                comparison,
                joined: true,
                reportedPath: reportedPath
            )
        );

        page.AddRange(RenamedPublisherBlocks(comparison));
        page.AddRange(namesakes);
        page.AddRange(PublisherFields(report.Official));
        return page;
    }
}
