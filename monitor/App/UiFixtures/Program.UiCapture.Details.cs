using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    static Button ScrollToNamesakeHeading(Form details)
    {
        details.PerformLayout();
        var scroll = details.Controls.OfType<WardScrollPanel>().Single();
        var toggle = details.Controls.Find("ToggleSameNameFiles", true).OfType<Button>().Single();
        int y = scroll.PointToClient(toggle.PointToScreen(Point.Empty)).Y - scroll.AutoScrollPosition.Y;
        scroll.AutoScrollPosition = new(0, Math.Max(0, y - 16));
        return toggle;
    }

    static async Task CaptureLobbyMapFile(string state, Size size, Func<Form, string, Task> shot)
    {
        var (fixture, observed, _) = WriteObservedLobbyFileFixture(state);
        using var form = new MainForm(true, state, false);
        form.DiagnosticAdvanced(true);
        form.Size = size;
        form.Show();
        void ScrollToFile(WardScrollPanel scroll, string path, int contextHeight)
        {
            var reveal = scroll.Controls.Find("RevealEvidenceFile", true).First(c => Equals(c.Tag, path));
            int pathTop = scroll.PointToClient(reveal.PointToScreen(Point.Empty)).Y - scroll.AutoScrollPosition.Y;
            scroll.AutoScrollPosition = new(0, Math.Max(0, pathTop - WardChip.Px(contextHeight, scroll.DeviceDpi)));
        }
        async Task CaptureModal(string name, string relation, string? expectedPath = null, bool playing = false)
        {
            var open = form.Controls.Find("CurrentMapEvidence", true).OfType<Button>().Single();
            form.BeginInvoke(open.PerformClick);
            await Task.Delay(500);
            var dialog = Application.OpenForms.Cast<Form>().Single(w => w.Modal && w.Owner == form);
            try
            {
                dialog.Size = new(740, 790);
                var scroll = dialog.Controls.OfType<WardScrollPanel>().Single();
                var evidence = scroll.Controls.OfType<WardEvidence>().Single();
                string title = playing ? "This game's map file" : "This lobby's map file";
                var first = evidence.Document.OfType<EvidenceFile>().FirstOrDefault();
                if (
                    !evidence.Document.OfType<EvidenceHeading>().Any(h => h.Text == title)
                    || first == null
                    || first.Relation != relation
                    || first.Sha256 != observed.Sha256
                    || expectedPath != null && first.Path != expectedPath
                    || relation == "Matches the advertised hash"
                        && !evidence
                            .Document.OfType<EvidenceField>()
                            .Any(f => f is { Label: "Local match", Value: "2 copies of the same file", Note: "" })
                    || playing && dialog.Text != "LobbyWatch · Current game evidence"
                )
                    throw new InvalidOperationException(
                        $"Capture {name} did not show {title} with {relation}; first file: {first?.Relation ?? "none"}."
                    );
                ScrollToFile(scroll, first.Path, relation == "Matches the advertised hash" ? 230 : 176);
                await shot(dialog, name);
            }
            finally
            {
                dialog.Close();
            }
        }
        form.DiagnosticMonitoringView(fixture.Highlighted(observed.Sha1));
        await CaptureModal("details-lobby-map-match-only", "Matches the advertised hash");
        var joined = fixture.Joined(observed.Sha1);
        SettleObservedLobbyFileFixture(form, joined, observed);
        await CaptureModal("details-lobby-map-observed", "Observed in use by Warcraft III", observed.Path);

        form.Size = form.MinimumSize;
        ((WardSplit)form.Controls.Find("MonitorSplit", true).Single()).Share = 0.75;
        form.DiagnosticMonitoringView(joined);
        form.PerformLayout();
        var narrow = (WardScrollPanel)form.Controls.Find("DetailsScroll", true).Single();
        ScrollToFile(narrow, observed.Path, 82);
        await shot(form, "details-lobby-map-observed-narrow");
        var fileToggle = narrow
            .Controls.Find("ToggleFileEvidence", true)
            .OfType<Button>()
            .First(b => Equals(b.Tag, observed.Path));
        fileToggle.PerformClick();
        ScrollToFile(narrow, observed.Path, 12);
        await shot(form, "details-lobby-map-hashes-narrow");
        form.DiagnosticMonitoringView(fixture.Joined(observed.Sha1, MenuPhase.Playing));
        await CaptureModal(
            "details-game-map-observed",
            "Observed in use by Warcraft III",
            observed.Path,
            playing: true
        );
    }

    static async Task CaptureDownloadedOfficialGame(string state, Size size, Func<Form, string, Task> shot)
    {
        const string verdict = "Official release (Verified)";
        var (fixture, file) = WriteDownloadedOfficialFixture(state);
        using var form = new MainForm(true, state, false);
        form.DiagnosticAdvanced(true);
        form.Size = size;
        form.Show();
        var highlighted = fixture.Highlighted(file.Sha1);
        if (form.DiagnosticMonitoringView(highlighted).Badge != verdict)
            throw new InvalidOperationException(
                "The downloaded-file capture needs a verified listing before the join."
            );
        var joined = fixture.Joined("");
        joined = joined with
        {
            Menu = joined.Menu with
            {
                Host = "",
                JoinedListing = null,
                BeforeJoin = new(
                    IdentityFixture.Lobby,
                    IdentityFixture.Listed,
                    file.Sha1,
                    highlighted.Highlight.Selection!.ObservedUtc
                ),
            },
        };
        if (form.DiagnosticMonitoringView(joined).Badge != "Lobby map unconfirmed")
            throw new InvalidOperationException("The unbound join must wait until the settled local file is checked.");
        SettleObservedLobbyFileFixture(form, joined, file);
        form.DiagnosticMonitoringView(joined with { Menu = joined.Menu with { Phase = MenuPhase.Playing } });

        var grid = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
        var played = grid.Rows.Cast<DataGridViewRow>().Single(r => r.DataBoundItem is LobbyVisit { Stage: "Played" });
        grid.CurrentCell = played.Cells[0];
        var card = form.Controls.Find("CurrentMapCard", true).OfType<CurrentMapCard>().Single();
        if (
            played.DataBoundItem is not LobbyVisit visit
            || visit.Sha1.Length != 0
            || visit.CheckedFileInUse != file
            || form.StateFor(visit).Verdict != verdict
            || card.Display is not { Body: verdict, Activity: "Checks paused", Flags: MapFlags.None } display
            || display.SavedAs != Path.GetFileName(file.Path)
        )
            throw new InvalidOperationException(
                "The capture needs the green in-game verdict and the numbered file without a recorded game hash."
            );
        await shot(form, "monitor-played-downloaded-official");

        var open = form.Controls.Find("InspectFile", true).OfType<Button>().Single();
        form.BeginInvoke(open.PerformClick);
        await Task.Delay(500);
        var dialog = Application.OpenForms.Cast<Form>().Single(w => w.Modal && w.Owner == form);
        try
        {
            dialog.Size = new(780, 880);
            var scroll = dialog.Controls.OfType<WardScrollPanel>().Single();
            var evidence = scroll.Controls.OfType<WardEvidence>().Single();
            if (
                scroll.AutoScrollPosition.Y != 0
                || evidence.Document.OfType<EvidenceBadge>().FirstOrDefault()?.Text != verdict
                || !evidence
                    .Document.OfType<EvidenceCheck>()
                    .Any(c => c.Label == "Catalog" && c.Value.Contains("Team OZE") && c.State == WardIcon.Check)
                || !evidence
                    .Document.OfType<EvidenceCheck>()
                    .Any(c => c.Label == "File used by Warcraft" && c.State == WardIcon.Check)
                || !evidence
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "Lobby SHA-1" && f.Value == "Unconfirmed")
                || !evidence
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "Selected listing SHA-1" && f.Value == file.Sha1)
                || !evidence
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "File comparison" && f.Value == "Matches the selected listing’s SHA-1")
                || evidence.Document.OfType<EvidenceFile>().FirstOrDefault()
                    is not { Relation: "Observed in use by Warcraft III" } observed
                || observed.Path != file.Path
                || observed.Sha1 != file.Sha1
                || observed.Sha256 != file.Sha256
            )
                throw new InvalidOperationException(
                    "Played Details must show the checked publisher file separately from the missing game hash."
                );
            await shot(dialog, "details-played-downloaded-official");
        }
        finally
        {
            dialog.Close();
        }
    }

    static async Task CaptureVerdictDetails(string state, Size size, Func<Form, string, Task> shot)
    {
        // A separate catalog keeps the scans and personal trust choices out of the other capture scenes.
        var fixture = WriteIdentityFixture(state);
        var scenes = new (string Name, string? Scan, string? Catalog, string Expected)[]
        {
            ("catalog-cheat", null, "known_cheat", "Known cheat (Verified)"),
            ("trusted-release", null, "trusted_release", "Trusted release (Verified)"),
            ("personal-trust", null, "personal_trust", "Personally trusted (Verified)"),
            ("unknown", null, null, "Unknown map"),
        };
        var files = new Dictionary<string, FileFingerprint>();
        using (var catalog = new Catalog(Path.Combine(state, "catalog.sqlite")))
        {
            foreach (var scene in scenes)
            {
                string path = Path.Combine(fixture.Maps, "Sample-" + scene.Name + ".w3x");
                File.WriteAllText(path, "Synthetic capture file " + scene.Name);
                var file = await Fingerprints.Hash(path, requiredRoot: fixture.Maps);
                files.Add(scene.Name, file);
                catalog.RecordFingerprint(file);
                if (scene.Catalog != null)
                    catalog.Import(
                        new(1, [new(file.Sha256, "Sample release", "1", "https://example.test/sample", scene.Catalog)])
                    );
            }
        }
        using var form = new MainForm(true, state, false);
        form.DiagnosticAdvanced(true);
        form.Size = size;
        form.Show();
        var grid = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
        var page = (WardEvidence)form.Controls.Find("SelectionEvidence", true).Single();
        var divider = (WardSplit)form.Controls.Find("MonitorSplit", true).Single();
        divider.Share = 0.35;
        async Task Scene(
            string name,
            string path,
            string sha1,
            string caption,
            MapFlags warning = MapFlags.None,
            FileFingerprint? inUse = null,
            string stage = "Joined"
        )
        {
            var visit = new LobbyVisit(
                "fixture-" + name,
                "Sample Lobby",
                "SampleAlder#4127",
                Path.GetFileNameWithoutExtension(path),
                path,
                sha1,
                stage,
                DateTimeOffset.UtcNow
            );
            if (inUse != null)
                visit = visit with { WrongFileInUse = inUse };
            form.DiagnosticLobbyArrives(visit);
            grid.CurrentCell = grid
                .Rows.Cast<DataGridViewRow>()
                .Single(r => r.DataBoundItem is LobbyVisit row && row.Id == visit.Id)
                .Cells[0];
            if (
                inUse != null
                && (
                    form.DiagnosticLobbyCard(visit).Warning != MapFlags.NotTheAdvertisedFile
                    || !page
                        .Document.OfType<EvidenceCheck>()
                        .Any(c => c.Label == "File used by Warcraft" && c.State == WardIcon.Cross)
                    || form.DiagnosticLobbyCard(visit).VerdictBar != AppTheme.Danger
                    || page.Document.OfType<EvidenceBadge>().Count() != 1
                    || !page
                        .Document.OfType<EvidenceField>()
                        .Any(f => f.Label == "Lobby hash" && f.Value == "Matches an official release")
                )
            )
                throw new InvalidOperationException("Wrong-file evidence missing from history card");
            if (
                name == "official-release"
                && !page
                    .Document.OfType<EvidenceCheck>()
                    .Any(c =>
                        c.Label == "File used by Warcraft" && c.State == WardIcon.Dash && c.Value == "Unconfirmed"
                    )
            )
                throw new InvalidOperationException(
                    "A verified local copy does not confirm the file used by Warcraft."
                );
            if (name == "ascension-variant" && form.StateFor(visit).Icon != WardIcon.Source)
                throw new InvalidOperationException(
                    "The reviewed unofficial variant needs its source icon in lobby history"
                );
            var badges = page.Document.OfType<EvidenceBadge>().ToArray();
            if (
                badges.FirstOrDefault()?.Text != caption
                || !page.Document.OfType<EvidenceCheck>().Any()
                || badges.Any(b => b.Note.Length > 240)
                || !badges
                    .Select(b => b.Flag | b.Reason)
                    .Where(f => f != MapFlags.None)
                    .SequenceEqual(MapFlagText.Each(warning))
            )
                throw new InvalidOperationException("Unexpected Details page for " + name);
            if (page.Parent is ScrollableControl scroll)
                scroll.AutoScrollPosition = Point.Empty;
            await shot(form, "details-" + name);
            if (inUse != null)
            {
                var card = form.DiagnosticLobbyCard(visit);
                // Exercise the minimum pane at both sizes without moving the pointer.
                divider.Share = 0.1;
                foreach (var window in new[] { size, form.MinimumSize })
                {
                    form.Size = window;
                    if (window == form.MinimumSize)
                        await shot(form, "history-minimum-split");
                    foreach (var sample in new[] { card, card with { When = "Highlighted @ 21:27" } })
                    {
                        var layout = sample.Measure(
                            new(0, 0, grid.Columns[0].Width, grid.CurrentRow!.Height),
                            grid.DeviceDpi
                        );
                        if (
                            layout.Map.Width < grid.LogicalToDeviceUnits(135)
                            || layout.Stage.Bottom > layout.Warning.Top
                            || layout.Stage.Width
                                < TextRenderer
                                    .MeasureText(sample.When, AppTheme.Small, Size.Empty, TextFormatFlags.NoPadding)
                                    .Width
                        )
                            throw new InvalidOperationException(
                                $"Narrow History lost the map name or time. {sample.When} {layout}"
                            );
                    }
                }
                form.Size = size;
                divider.Share = 0.35;
            }
        }
        foreach (var scene in scenes)
        {
            var file = files[scene.Name];
            if (scene.Scan != null)
            {
                string coverage = scene.Scan switch
                {
                    "scan_error" => "incomplete",
                    "partial_no_known_signature_match" => "partial_unreadable_members",
                    _ => "all_enumerated_live_members",
                };
                form.DiagnosticSaveScan(file.Sha256, file.Sha1, scene.Scan, coverage, "Synthetic scan report.");
            }
            await Scene(scene.Name, file.Path, file.Sha1, scene.Expected);
        }
        await Scene(
            "official-release",
            fixture.OfficialPath,
            IdentityFixture.OfficialSha1,
            "Official release (Verified)"
        );
        await Scene("missing-hash", "Sample Ridge.w3x", "", "Map hash unavailable");
        await Scene(
            "advertised",
            "Sample Summit.w3x",
            LobbyWatch.Replays.LegionReplayMaps.Supported[0].Sha1,
            "Official release (Advertised)"
        );
        await Scene(
            "ascension-gold",
            "TowerSurvivors-EndlessAscension-v3.2.w3x",
            "b8e8b1973b4f97474d06522ac926ea96c55f814d",
            "Known cheat (Advertised)",
            stage: "Selected"
        );
        await Scene(
            "ascension-variant",
            "TowerSurvivors-EndlessAscension-v3.4.w3x",
            "97c1ae9e90c0c0ca82e8eba8e8e708876d1d10ac",
            "Unofficial variant (Advertised)",
            stage: "Selected"
        );
        await Scene(
            "wrong-file",
            fixture.OfficialPath,
            IdentityFixture.OfficialSha1,
            "Wrong file in use",
            MapFlags.NotTheAdvertisedFile,
            fixture.Saved
        );
        await Scene(
            "hash-failure",
            IdentityFixture.File,
            IdentityFixture.OtherSha1,
            CompactMapStatus.SuspiciousCaption,
            MapFlags.OfficialNameDifferentHash
        );
        await Scene(
            "unlisted-series",
            "Legion_TD_11_2c-hf1_TeamOZE.w3x",
            files["unknown"].Sha1,
            "Fake map",
            MapFlags.OfficialNameDifferentHash
        );
        var releaseToggle = (WardButton)page.Controls.Find("TogglePublisher", false).Single();
        if (
            releaseToggle.Symbol != WardIcon.ChevronRight
            || !page.PlainText().Contains("No matching release")
            || page.Document.OfType<EvidenceField>().Any(f => f.Label == "Lists")
            || !page
                .Document.OfType<EvidenceField>()
                .Any(f => f.Label == "Source" && f.Value == OfficialSources.LegionPage)
        )
            throw new InvalidOperationException(
                "A missing series hash must explain the mismatch without inventing an official version."
            );
        int shortHeight = page.Height;
        releaseToggle.PerformClick();
        if (releaseToggle.Symbol != WardIcon.ChevronDown || page.Height <= shortHeight)
            throw new InvalidOperationException("The publisher evidence did not expand.");
        if (page.Parent is ScrollableControl expandedScroll)
            expandedScroll.AutoScrollPosition = new(0, page.Height);
        await shot(form, "details-unlisted-series-source");
        releaseToggle.PerformClick();
        await Scene(
            "same-name",
            files["unknown"].Path,
            new string('f', 40),
            "Unknown map",
            MapFlags.SameNameDifferentFile
        );
    }

    static SelectedLocalMap WriteCreateGameFixture(string state, bool suspicious = false)
    {
        const string name = "Sample Crossing.w3x";
        string maps = Path.Combine(state, "Maps");
        Directory.CreateDirectory(maps);
        List<OfficialRelease> releases = [];
        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        string folder = "";
        for (int i = 0; i < 5; i++)
        {
            folder = Directory.CreateDirectory(Path.Combine(maps, $"Copy {i + 1}")).FullName;
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, $"Synthetic map contents {i + 1}");
            var fp = Task.Run(() => Fingerprints.Hash(path, requiredRoot: maps)).GetAwaiter().GetResult();
            catalog.RecordFingerprint(fp);
            if (i < 2)
                releases.Add(
                    new(
                        name,
                        $"sample-{i}",
                        fp.Sha256,
                        OfficialSources.LegionPage + "/tag/sample-" + i,
                        OfficialSources.LegionPage + "/download/sample-" + i + "/" + name,
                        i + 1,
                        DateTime.UtcNow,
                        false
                    )
                );
            else if (!suspicious || i < 4)
                catalog.Import(new(1, [new(fp.Sha256, "Sample cheat", "1", "sample", "known_cheat")]));
        }
        File.WriteAllText(
            Path.Combine(state, "official-sources.json"),
            Json.Write(new OfficialSnapshot(DateTime.UtcNow, releases))
        );
        new SettingsStore(Path.Combine(state, "settings.json")).Save(new Settings { MapsFolder = maps });
        // Only the fifth copy is in this displayed folder.
        return new(folder, name, 0, 1);
    }

    static void SettleCreateGameFixture(MainForm form, SelectedLocalMap selection, bool suspicious = false)
    {
        var view = new MenuActivityView(
            new(MenuPhase.Browser),
            new(null, null, "fixture", false)
            {
                CreateGameOpen = true,
                LocalMap = selection,
                LocalMapRevision = 1,
            },
            true,
            1,
            1
        );
        var pending = form.DiagnosticMonitoringView(view, localChecks: false);
        var analyze = form.Controls.Find("AnalyzeCurrentLobby", true).OfType<Button>().SingleOrDefault();
        if (analyze?.Enabled == true)
            throw new InvalidOperationException("Create Game offered to scan a file before its selection was verified");
        if (!pending.Card.Contains("Hashing…") || pending.Card.Contains("(Verified)"))
            throw new InvalidOperationException("The selection inherited a verdict before hashing");
        form.DiagnosticDiscoveryTick();
        var limit = Environment.TickCount64 + 6000;
        while (form.DiagnosticWork.Hashing && Environment.TickCount64 < limit)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        var shown = form.DiagnosticMonitoringView(view, localChecks: false);
        if (analyze?.Enabled == true || form.Controls.Find("AnalysisOffer", true).Length != 0)
            throw new InvalidOperationException("Create Game displayed an unexpected action");
        var copies = form.CurrentEvidencePage()
            .OfType<EvidenceFile>()
            .Where(copy => copy.Relation == "Doesn’t match the selected file (different SHA-256)")
            .ToArray();
        if (
            !form.Controls.Find("CurrentMapCard", true).OfType<CurrentMapCard>().Single().Display!.CreateGameFile
            || !shown.Card.Contains(
                suspicious ? CompactMapStatus.SuspiciousCaption : "Known cheat (Verified)",
                StringComparison.OrdinalIgnoreCase
            )
            || !shown.Color.Equals(
                suspicious ? CompactMapStatus.FakeMapRgb : form.DiagnosticSettings.Presentation.KnownCheat.ColorRgb,
                StringComparison.OrdinalIgnoreCase
            )
            || form.DiagnosticWork.HashStarts != 1
            || copies.Length != 4
            || copies.Count(copy => copy.StandingArgb == AppTheme.Good.ToArgb()) != 2
            || copies.Count(copy => copy.StandingArgb == AppTheme.Danger.ToArgb()) != 2
        )
            throw new InvalidOperationException(
                "Create Game did not show the selected verdict and four separately classified namesakes"
            );
    }

    static StatusDisplayForm PreviewBadge()
    {
        var badge = new StatusDisplayForm();
        badge.Configure(new());
        badge.Render(BadgeScenes()["official-verified"]);
        return badge;
    }

    static (
        SelectedLobbyDisplay Card,
        LobbyPlayer[] Players,
        PlayerNotesStore Notes,
        MatchHistoryStore History
    ) HudScene(string scratch)
    {
        var notes = new PlayerNotesStore(Path.Combine(scratch, "hud-" + Guid.NewGuid().ToString("N"), "players.json"));
        string[] names =
        [
            "SampleBirch",
            "SampleWren",
            "SampleAsh",
            "SampleFern",
            "SampleElm",
            "SamplePine",
            "SampleIris",
            "SampleReed",
        ];
        var roster = names
            .Select(
                (name, i) =>
                {
                    BattleTag.TryParse(name + "#" + (3100 + i), out var tag);
                    return new LobbyPlayer(i, i + 1, i / 4, tag!.Display, tag, i == 1, false, "", "")
                    {
                        ColorIndex = i,
                    };
                }
            )
            .ToArray();
        notes.SaveWithRating(roster[0].Identity!, "", true, 1, null);
        notes.SaveWithRating(roster[1].Identity!, "Calls waves early.", false, 4, null);
        for (int rating = 2; rating <= 5; rating++)
            notes.SaveWithRating(roster[rating].Identity!, "", false, rating, null);
        var history = new MatchHistoryStore(
            Path.Combine(scratch, "hud-history-" + Guid.NewGuid().ToString("N") + ".json")
        );
        history.SavePreferences(new() { OwnBattleTag = roster[1].Identity!.Display });
        AddHudFixtureMatch(history, roster.Take(6));
        history.Observe(new(1, 1, 1, "Sample.w3x", DateTimeOffset.UtcNow.AddDays(-1), false, roster));
        history.Observe(new(2, 1, 2, "Sample.w3x", DateTimeOffset.UtcNow, false, [roster[^1]]));
        return (
            new("Sample Lobby", "Official release (Verified)", "", "#237A48", true)
            {
                Category = MapDisplayCategory.Trusted,
                Strong = true,
                Flags = MapFlags.SameNameDifferentFile,
                MapName = ColouredMapName,
                HostName = roster[0].Name,
            },
            roster,
            notes,
            history
        );
    }

}
