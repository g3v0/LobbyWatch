using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    static MenuActivityView QuietMapReportFixture()
    {
        var state = new MenuState();
        state.Apply(
            """{"messageType":"UpdateLoadingScreenInfo","payload":{"gameData":{"gameType":"custom","mapInfo":{"name":"|cff22ccffRiver Crossing|r","mapFile":"C:/Fixture/Maps/Download/River.w3x"}}}}"""
        );
        return new(state.Snapshot, new(null, null, "fixture", false), true, 1, 1);
    }

    static void SelectionLayoutSmoke(string destination)
    {
        string output = Path.GetFullPath(destination);
        string outputDirectory = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(outputDirectory);
        int checks = 0;
        try
        {
            string state = Path.Combine(outputDirectory, "layout-state-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(state);
            string sha1 = new('a', 40),
                sha256 = new('b', 64);
            using (var catalog = new Catalog(Path.Combine(state, "catalog.sqlite")))
            {
                catalog.Import(new(1, [new(sha256, "Fixture cheat", "1", "fixture", "known_cheat")]));
                catalog.RecordFingerprint(
                    new(@"C:\Fixture\Maps\Download\missing.w3x", sha256, 10, 100, "fixture", sha1, 200)
                );
            }
            BattleTag.TryParse("FixtureLongHarborName#4811", out var longHost);
            var notes = new PlayerNotesStore(Path.Combine(state, "players.json"));
            var hostNote = notes.SaveWithRating(longHost!, "Fixture host note", true, 4, null);
            using var host = new MainForm(true, state, false);
            var openingSize = host.Size;
            var display = new SelectedLobbyDisplay(
                "Sample Lobby",
                "Official release (Advertised)",
                "Not on this PC yet",
                "#5D6675",
                true
            );
            void Assert(bool ok, string reason)
            {
                if (!ok)
                    throw new Exception(reason);
                checks++;
            }

            CheckSelectionPanelLayout(host, outputDirectory, display, Assert);
            host.Size = openingSize;
            CheckMonitoringLine(Assert);
            var dashboardCard = (CurrentMapCard)host.Controls.Find("CurrentMapCard", true).Single();
            CheckDashboardMapContext(host, dashboardCard, display, Assert);
            CheckAdvertisedSelection(host, dashboardCard, sha1, Assert);
            CheckLobbyHistory(host, sha1, hostNote, Assert);

            foreach (bool cheat in new[] { false, true })
                CheckFlaggedLobby(outputDirectory, cheat, Assert);
            CheckHighlightAfterQuickLeave(state, Assert);
            CheckReopenedOfficialGame(state, Assert);

            string groupsState = Path.Combine(state, "file-groups");
            CheckOfficialAliases(state, Assert);
            var groups = WriteFileGroupsFixture(groupsState);
            using var grouped = new MainForm(true, groupsState, false);
            CheckGroupedFileEvidence(grouped, groups, Assert);
            CheckRenamedPublisherCopy(state, Assert);
            CheckObservedLobbyFile(state, Assert);
            CheckIndexedTitleMatches(state, Assert);
            CheckDownloadedFileVerdict(state, Assert);
            CheckHashlessReplayKeepsVisit(state, Assert);
            CheckMergedReplayDetails(Path.Combine(state, "replay-merged-details"), Assert);
            CheckHistoryVerdictBadges(state, Assert);
            CheckHashWarningLayout(Assert);
            File.WriteAllText(
                output,
                Json.Write(
                    new
                    {
                        passed = true,
                        checks,
                        game_access = false,
                        window_shown = true,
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

    static void CheckSelectionPanelLayout(
        MainForm host,
        string outputDirectory,
        SelectedLobbyDisplay display,
        Action<bool, string> check
    )
    {
        host.DiagnosticAdvanced(true);
        foreach (var (name, size) in new[] { ("normal", host.Size), ("minimum", host.MinimumSize) })
        {
            host.Size = size;
            host.RenderHighlightedStatus(display);
            PreviewHandles(host);
            host.PerformLayout();
            using var picture = new Bitmap(host.Width, host.Height);
            host.DrawToBitmap(picture, new Rectangle(Point.Empty, host.Size));
            var label = host.Controls.Find("HighlightedLobby", true).OfType<Label>().Single();
            var grid = host.Controls.Find("RecentLobbies", true).OfType<DataGridView>().Single();
            var card = host.Controls.Find("CurrentMapCard", true).Single();
            void Check(bool ok, string reason) => check(ok, name + ": " + reason);
            Check(!host.Visible, "fixture stays hidden and cannot take game focus");
            var actions = card
                .Controls.Find("CurrentMapActions", true)
                .Single()
                .Controls.OfType<WardButton>()
                .OrderBy(b => b.Left)
                .ToArray();
            Check(
                actions.Length == 2
                    && actions.All(b =>
                        b.Top == actions[0].Top
                        && b.CanShowText(b.Text, b.Width)
                        && b.Parent!.ClientRectangle.Contains(b.Bounds)
                    )
                    && actions.Zip(actions.Skip(1)).All(pair => pair.First.Right < pair.Second.Left),
                "The current map actions fit side by side without clipping or overlapping"
            );
            Check(
                label.Parent!.ClientRectangle.Contains(label.Bounds)
                    && card.RectangleToScreen(card.ClientRectangle).Bottom
                        <= grid.RectangleToScreen(grid.ClientRectangle).Top,
                "selection panel is inside its container and separate from local rows"
            );
            Check(grid.Height >= 30, "local-file grid retains usable space");
            var required = TextRenderer.MeasureText(
                label.Text,
                label.Font,
                new Size(label.Width - label.Padding.Horizontal, 1000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix
            );
            Check(
                required.Height <= label.Height - label.Padding.Vertical,
                "representative advertised result fits without clipped evidence"
            );
            picture.Save(Path.Combine(outputDirectory, "selection-layout-" + name + ".png"));
        }
        host.DiagnosticAdvanced(false);
    }

    static void CheckMonitoringLine(Action<bool, string> check)
    {
        foreach (
            var (phase, variant, expected) in new[]
            {
                (MenuPhase.Unknown, "", "Waiting for Warcraft III"),
                (MenuPhase.Unknown, "running", "Waiting for game state"),
                (MenuPhase.Menus, "", "Menus"),
                (MenuPhase.Browser, "", "Custom game list"),
                (MenuPhase.Browser, "create", "Create Game"),
                (MenuPhase.Lobby, "pending", "Lobby pending"),
                (MenuPhase.Lobby, "", "Lobby"),
                (MenuPhase.Loading, "", "Loading"),
                (MenuPhase.Playing, "", "Playing"),
                (MenuPhase.Results, "", "Score screen"),
                (MenuPhase.Playing, "paused", "Paused"),
                (MenuPhase.Lobby, "error", "Unavailable"),
            }
        )
        {
            var menu = new MenuSnapshot(phase, MapName: "|cff123456Fixture map|r")
            {
                LobbyName = "|cff654321Sample Lobby|r",
                LobbyPending = variant == "pending",
            };
            var runs = MainForm.MonitoringRuns(
                menu,
                variant != "paused",
                variant == "create",
                variant == "error",
                variant == "running"
            );
            check(
                runs.SequenceEqual([new TextRun("Monitoring:", TextRole.Label), new TextRun(expected, TextRole.Value)])
                    && !menu.Summary.Contains("|c")
                    && !menu.Summary.Contains("|r"),
                "plain monitoring state for " + phase + " " + variant
            );
        }
    }

    static void CheckDashboardMapContext(
        MainForm host,
        CurrentMapCard dashboardCard,
        SelectedLobbyDisplay display,
        Action<bool, string> check
    )
    {
        var report = QuietMapReportFixture();
        var reported = host.DiagnosticMonitoringView(report, localChecks: false);
        check(
            dashboardCard.Display
                is {
                    Current: false,
                    Title: "River Crossing",
                    Body: "Last map reported by Warcraft",
                    Activity: "Game state unconfirmed",
                    LocalPath: "",
                    LocalSha256: "",
                    Strong: false
                }
                && !dashboardCard.Summary.Contains("Fixture/")
                && !host.Controls.Find("AnalyzeCurrentLobby", true).Any(c => c.Enabled),
            "a quiet game shows the plain reported title and unconfirmed state with no local file action"
        );
        check(
            reported.Footer.Contains("Waiting for game state"),
            "a map report shows that Warcraft is running even before the next process check"
        );
        host.DiagnosticMonitoringView(report with { Connected = false });
        check(
            !dashboardCard.Summary.Contains("River Crossing"),
            "disconnect removes the last reported map from the current card"
        );
        var context = display with { MapName = "Fixture Crossing", HostName = "SampleHarbor#4821" };
        dashboardCard.Render(context);
        int simpleHeight = dashboardCard.ContentHeight;
        dashboardCard.Render(context with { SavedAs = "Fixture.w3x" });
        check(
            dashboardCard.ContentHeight == simpleHeight && dashboardCard.Summary.Contains("Fixture.w3x"),
            "Simple keeps the same height and preserves the saved name in the evidence"
        );
        host.DiagnosticAdvanced(true);
        dashboardCard.Render(context);
        int oneLine = dashboardCard.ContentHeight;
        string filename = "Fixture_Crossing_Expanded_Northern_Approach~1.w3x";
        dashboardCard.Render(context with { SavedAs = filename });
        host.PerformLayout();
        var mapFact = (StatusFact)dashboardCard.Controls.Find("Map", true).Single();
        var hostFact = (StatusFact)dashboardCard.Controls.Find("Host", true).Single();
        var fileFact = (StatusFact)dashboardCard.Controls.Find("Saved as", true).Single();
        check(
            SelectionScreenBounds(mapFact).Right <= SelectionScreenBounds(hostFact).Left
                && mapFact.NaturalWidth <= mapFact.Width
                && hostFact.NaturalWidth <= hostFact.Width
                && SelectionScreenBounds(fileFact).Top >= SelectionScreenBounds(mapFact).Bottom
                && SelectionScreenBounds(fileFact).Left == SelectionScreenBounds(mapFact).Left
                && fileFact.VisibleRuns()[1].Text == filename
                && fileFact.NaturalWidth <= fileFact.Width
                && dashboardCard.ContentHeight > oneLine,
            "Map and Host fit on line one; the complete saved filename uses line two and increases the card height"
        );
        string longFile = string.Concat(Enumerable.Repeat("FixtureCrossing_", 24)) + "~1.w3x";
        dashboardCard.Render(context with { SavedAs = longFile });
        string clipped = fileFact.VisibleRuns()[1].Text;
        check(
            clipped.StartsWith("Fixture")
                && clipped.Contains('…')
                && clipped.EndsWith("~1.w3x")
                && fileFact.AccessibleDescription == longFile,
            "narrow context uses a middle ellipsis and retains the full filename"
        );
        host.DiagnosticAdvanced(false);
    }

    static Rectangle SelectionScreenBounds(Control control) => control.RectangleToScreen(control.ClientRectangle);

    static MenuActivityView SelectionRecordView(string digest, bool native = true, int listingId = 7)
    {
        var now = DateTimeOffset.UtcNow;
        var row = new GameListing(
            listingId,
            listingId == 7 ? "Fixture selected lobby" : "Fixture second lobby",
            "Fixture map",
            "Maps/Download/missing.w3x",
            "FixtureHost",
            1,
            8,
            10,
            now,
            now,
            "fixture",
            1
        );
        // Synthetic fixture proof only; keep the library constructor
        // internal so ordinary callers cannot manufacture native evidence.
        var proof = native
            ? (NativeListingProof)
                typeof(NativeListingProof)
                    .GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Single(c => c.GetParameters().Length == 8)
                    .Invoke([
                        listingId,
                        "fixture",
                        1L,
                        "fixture",
                        0x1000UL,
                        0x2000UL,
                        new MapCandidate(row.MapFile, row.Host, digest, ""),
                        now,
                    ])
            : null;
        var association = new ListingAssociation(
            row,
            native ? AssociationStatus.ListingIdBound : AssociationStatus.Candidate,
            digest,
            "fixture",
            now
        )
        {
            NativeBinding = proof,
        };
        return new(new(MenuPhase.Browser), new(new(row, now), association, "fixture", true), true, 1, 1);
    }

    static void CheckAdvertisedSelection(
        MainForm host,
        CurrentMapCard dashboardCard,
        string sha1,
        Action<bool, string> check
    )
    {
        var warning = host.DiagnosticMonitoringView(SelectionRecordView(sha1));
        check(
            warning.Badge == "Known cheat (Advertised)" && !warning.BadgeVisible,
            "hidden badge renders the selected hash verdict: " + warning.Badge
        );
        check(
            warning.Card.Contains("Known cheat")
                && warning.Footer == "Monitoring: Custom game list"
                && warning.Color == "#C62828",
            "dashboard displays the selected verdict while the footer reports the browser phase"
        );
        var nextHighlight = SelectionRecordView(new string('c', 40), listingId: 8);
        host.DiagnosticQueueLobbyObservation(nextHighlight, nextHighlight);
        Application.DoEvents();
        check(
            dashboardCard.Display is { Title: "Fixture second lobby", Body: "Unknown map" }
                && host.DiagnosticBadgeDisplay?.DiagnosticSnapshot.Title == "Fixture second lobby",
            "a changed lobby highlight updates the card and badge before a dashboard tick"
        );
        var genericMenu = new MenuActivityView(new(MenuPhase.Menus), new(null, null, "", false), true, 2, 2);
        host.DiagnosticQueueLobbyObservation(nextHighlight, genericMenu);
        Application.DoEvents();
        check(
            dashboardCard.Display?.Title != "Fixture second lobby"
                && host.DiagnosticBadgeDisplay?.DiagnosticSnapshot.Title != "Fixture second lobby",
            "a queued highlight from a previous connection cannot become the current card"
        );
        var disabled = host.DiagnosticMonitoringView(SelectionRecordView(sha1), false);
        check(
            disabled.Badge == "Known cheat (Advertised)"
                && disabled.Card.Contains("Known cheat")
                && disabled.Footer == warning.Footer,
            "highlighted hash still identifies the listing with local checks off"
        );
        var unknown = host.DiagnosticMonitoringView(SelectionRecordView(new string('c', 40)));
        check(
            unknown.Badge == "Unknown map" && !unknown.BadgeVisible,
            "actual badge replaces the old cheat warning when the selected digest changes"
        );
        check(
            !unknown.Card.Contains("Known cheat") && !unknown.Footer.Contains("Known cheat"),
            "switching to an unknown digest clears the prior warning from both surfaces"
        );
        var heuristic = host.DiagnosticMonitoringView(SelectionRecordView(sha1, false));
        check(
            !heuristic.Card.Contains("Known cheat") && !heuristic.Footer.Contains("Known cheat"),
            "a heuristic hash association cannot manufacture a selected-lobby warning"
        );
        var expiredView = SelectionRecordView(sha1);
        var expired = host.DiagnosticMonitoringView(
            expiredView with
            {
                Highlight = expiredView.Highlight with
                {
                    Selection = expiredView.Highlight.Selection! with
                    {
                        ObservedUtc = DateTimeOffset.UtcNow.AddSeconds(-20),
                    },
                },
            }
        );
        check(
            !expired.Card.Contains("Known cheat") && !expired.Footer.Contains("Known cheat"),
            "expired selection cannot retain the advertised warning"
        );
        check(
            host.DiagnosticWork.HashStarts == 0 && !host.Visible && !host.ContainsFocus,
            "advertised warning workflow does not hash a local file or show a window"
        );
    }

    static void CheckLobbyHistory(MainForm host, string sha1, PlayerNote hostNote, Action<bool, string> check)
    {
        var selection = SelectionRecordView(sha1);
        host.DiagnosticMonitoringView(selection);
        var history = host.Controls.Find("RecentLobbies", true).OfType<DataGridView>().Single();
        var filter = host.Controls.Find("LobbyHistoryScope", true).OfType<ComboBox>().Single();
        LobbyVisit? Pick() => history.CurrentRow?.DataBoundItem as LobbyVisit;
        check(
            Pick() is { LobbyName: "Fixture selected lobby", Host: "FixtureHost", Stage: "Selected" }
                && Pick()!.Sha1 == sha1,
            "dashboard history identifies the selected room, host and digest"
        );
        var selectedStyle = host.DiagnosticLobbyCard(Pick()!);
        host.DiagnosticAdvanced(true);
        check(history.Columns.Count == 1 && !history.ColumnHeadersVisible, "Advanced mode keeps the same history card");
        host.DiagnosticAdvanced(false);
        check(
            history.Columns.Count == 1
                && !history.ColumnHeadersVisible
                && selectedStyle.SelectedOnly
                && selectedStyle.When == "Highlighted @ " + Pick()!.SeenUtc.ToLocalTime().ToString("HH:mm")
                && selectedStyle.OutlineStyle == System.Drawing.Drawing2D.DashStyle.Dash,
            "one headerless card column and a dashed never-joined outline"
        );
        filter.SelectedIndex = 1;
        check(history.Rows.Count == 0, "joined filter excludes highlights");
        var room = new MenuSnapshot(MenuPhase.Lobby, MapName: "Fixture map", MapFile: "Maps/Download/missing.w3x")
        {
            LobbyName = "Fixture selected lobby",
            Host = "FixtureHost",
            LobbySha1 = sha1,
            LobbyStay = 3,
        };
        // The lobby as the game first reports it: no players yet, so no host
        // or hash, and the map under the host's file name.
        var settling = host.DiagnosticMonitoringView(
            selection with
            {
                Menu = room with { Host = "", LobbySha1 = "", LobbyPending = true },
            }
        );
        check(
            history.Rows.Count == 0
                && settling.Card.Contains("Waiting for lobby details")
                && !settling.Card.Contains("Known cheat")
                && !settling.Footer.Contains("Known cheat"),
            "a lobby that has not settled is not a joined entry and is given no verdict"
        );
        filter.SelectedIndex = 0;
        check(
            history.Rows.Count == 1 && Pick() is { Stage: "Selected" },
            "while the lobby settles the highlighted entry is unchanged"
        );
        filter.SelectedIndex = 1;
        var settled = host.DiagnosticMonitoringView(
            selection with
            {
                Menu = room with { MapFile = "C:/Fixture/Maps/Download/missing~1.w3x" },
            }
        );
        check(
            Pick() is { Stage: "Joined", MapFile: "Maps/Download/missing.w3x" }
                && history.Rows.Count == 1
                && settled.Card.Contains("Known cheat"),
            "joining upgrades the selected room, also when the game saved the map under another name"
        );
        var joinedStyle = host.DiagnosticLobbyCard(Pick()!);
        check(
            joinedStyle.Joined
                && !joinedStyle.SelectedOnly
                && joinedStyle.When == "Joined @ " + Pick()!.SeenUtc.ToLocalTime().ToString("HH:mm"),
            "joining adds the neutral left accent and updates the stage"
        );
        host.DiagnosticMonitoringView(selection with { Menu = room });
        check(
            Pick() is { Stage: "Joined" } && history.Rows.Count == 1,
            "another path for the lobby's map adds no entry"
        );
        filter.SelectedIndex = 2;
        check(history.Rows.Count == 0, "played filter excludes an unplayed lobby");
        host.DiagnosticMonitoringView(selection with { Menu = room with { Phase = MenuPhase.Playing } });
        check(Pick() is { Stage: "Played" } && history.Rows.Count == 1, "playing promotes the same lobby");
        filter.SelectedIndex = 0;
        check(history.Rows.Count == 1, "one session remains one history row");
        var playedStyle = host.DiagnosticLobbyCard(Pick()!);
        check(
            playedStyle.OutlineStyle != selectedStyle.OutlineStyle
                && playedStyle.Background != selectedStyle.Background,
            "played and never-joined cards use different fill and border inputs"
        );
        var seen = DateTime.Today.AddDays(-1).AddHours(20).AddMinutes(34);
        var dated = Pick()! with
        {
            Id = "fixture-dated",
            Host = "FixtureLongHarborName#4811",
            SeenUtc = new DateTimeOffset(seen),
            ObservedStartUtc = new DateTimeOffset(seen),
            ObservedEndUtc = new DateTimeOffset(seen.AddMinutes(20)),
        };
        host.DiagnosticLobbyArrives(dated);
        var datedCard = host.DiagnosticLobbyCard(dated);
        // A fixed cell the size of a row: the new entry need not be scrolled into view.
        var geometry = datedCard.Measure(
            new Rectangle(0, 0, history.Columns[0].Width, history.RowTemplate.Height),
            history.DeviceDpi
        );
        check(
            datedCard.Host is { Avoid: true, Note: true, Rating: "4/5" }
                && datedCard.When
                    == "Played @ " + seen.ToString("MMM d · HH:mm") + " – " + seen.AddMinutes(20).ToString("HH:mm")
                && geometry.Stage.Right == geometry.Host.Right
                && geometry.Stage.Top >= geometry.Host.Bottom
                && geometry.Host.Width == datedCard.Host.Width(history.DeviceDpi)
                && geometry.Title.Right <= geometry.Host.Left,
            $"the host fits at default width and the dated stage occupies the bottom right: host {datedCard.Host} when {datedCard.When} stage {geometry.Stage} hostbox {geometry.Host} title {geometry.Title} want {datedCard.Host.Width(history.DeviceDpi)}"
        );

        history.CurrentCell = history
            .Rows.Cast<DataGridViewRow>()
            .Single(r => r.DataBoundItem is LobbyVisit visit && visit.Id == dated.Id)
            .Cells[0];
        var datedEvidence = (WardEvidence)host.Controls.Find("SelectionEvidence", true).Single();
        var hostFields = datedEvidence.Document.OfType<EvidenceField>().ToArray();
        var lightGreen = Color.FromArgb(186, 230, 133);
        check(
            hostFields.Any(f =>
                f.Label == "Host" && f.Value == dated.Host && f.Note.Contains(hostNote.Note) && f.NoteInk == lightGreen
            )
                && hostFields.Any(f => f.Label == "Your rating" && f.Value == "4/5" && f.ValueInk == lightGreen)
                && hostFields.Any(f => f.Label == "Your flag" && f.Value == "Avoid" && f.ValueInk == AppTheme.Warning),
            "the Details host note and rating use light green and the Avoid flag has its own warning color"
        );

        var ownHost = LobbyCard.From(dated, datedCard.State, hostNote, true, DateTime.Today);
        check(
            ownHost.Host is { Owner: true, Avoid: false, Note: false, Rating: "(You)" }
                && !ownHost.HelpText.Contains(hostNote.Note)
                && !ownHost.HelpText.Contains("4/5"),
            "a saved record for the owner's host tag is absent from the card and its help"
        );
    }

    // The listing advertises the file name of the publisher's release
    // already on disk, with a different hash. The warnings
    // are their own badges beside the verdict, also when the verdict is a cheat.
    static void CheckFlaggedLobby(string outputDirectory, bool cheat, Action<bool, string> check)
    {
        string identityState = Path.Combine(outputDirectory, "identity-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(identityState);
        var fixture = WriteIdentityFixture(identityState, cheat);
        using var flagged = new MainForm(true, identityState, false);
        flagged.DiagnosticUseFixturePublisher();
        var officialListing = fixture.Highlighted(IdentityFixture.OfficialSha1).Highlight.Association!;
        var otherListing = fixture.Highlighted(IdentityFixture.OtherSha1).Highlight.Association!;
        check(
            flagged.LobbyMark(officialListing) is { Icon: WardIcon.Check, Filled: true },
            "A verified release has a filled check in its lobby row"
        );
        var greenInk = flagged.LobbyMark(officialListing).Color;
        check(greenInk.G >= 200 && greenInk.G - greenInk.R >= 110, "The verified row uses a vivid green check");
        if (cheat)
        {
            var redInk = flagged.LobbyMark(otherListing).Color;
            check(redInk.R >= 200 && redInk.R - redInk.G >= 110, "The known-cheat row uses a vivid red cross");
        }
        check(
            flagged.LobbyMark(otherListing).Icon == (cheat ? WardIcon.Cross : WardIcon.Warning),
            "The known-cheat row glyph takes precedence over a publisher-name warning"
        );
        check(
            flagged.LobbyMark(officialListing with { Status = AssociationStatus.Candidate })
                is { Icon: WardIcon.Question, Filled: false },
            "A heuristic association cannot borrow the cached release verdict"
        );
        using (var observer = new MenuObserver(MenuTransports.Create(MenuTransportKind.Disabled)))
        using (var browser = new ListingsForm(observer, markFor: flagged.LobbyMark))
        {
            browser.ShowInTaskbar = false;
            browser.Show();
            var grid = Descendants(browser).OfType<WardGrid>().Single();
            var sameName = officialListing with
            {
                Listing = officialListing.Listing with { Id = 8 },
                Status = AssociationStatus.Missing,
                NativeBinding = null,
                EvidenceUtc = null,
                Sha1 = null,
            };
            string[] Labels() =>
                grid.Rows.Cast<DataGridViewRow>().Select(r => ((ListingDisplayRow)r.DataBoundItem!).Verdict).ToArray();
            bool stable = true;
            for (int i = 0; i < 40; i++)
            {
                var live = officialListing with
                {
                    Listing = officialListing.Listing with { Players = i % 8, Ping = 30 + i },
                };
                browser.RefreshRows([sameName, live], new(live.Listing, DateTimeOffset.UtcNow));
                stable &= Labels().SequenceEqual(["Official", "Pending"]);
            }
            check(stable, "Forty listing updates and repeated highlights preserve the verdict on its exact ID");
            var gap = officialListing with
            {
                Status = AssociationStatus.Missing,
                NativeBinding = null,
                EvidenceUtc = null,
                Sha1 = null,
            };
            browser.RefreshRows([gap, sameName], null);
            check(
                Labels().SequenceEqual(["Official", "Pending"]),
                "A brief read gap keeps the same row’s previous proof"
            );
            flagged.DiagnosticMonitoringView(fixture.Highlighted(""));
            browser.RefreshRows([gap, sameName], new(gap.Listing, DateTimeOffset.UtcNow));
            check(
                Labels().SequenceEqual(["Official", "Pending"]),
                "Joining with a pending selection must not erase the row's verified hash"
            );
            browser.RefreshRows([otherListing, sameName], null);
            browser.RefreshRows([gap, sameName], null);
            check(
                Labels()[0] == flagged.LobbyMark(otherListing).Label,
                "A newer red or warning verdict survives another blank selection refresh"
            );
            browser.RefreshRows([gap with { Listing = gap.Listing with { Generation = 2 } }, sameName], null);
            check(
                Labels().SequenceEqual(["Pending", "Pending"]),
                "A recycled ID immediately loses the previous lobby’s verdict"
            );
        }
        // Print the real hierarchy on the runner's hidden desktop. WinForms
        // can omit a reparented child when its entire form stays hidden.
        flagged.DiagnosticAdvanced(true);
        flagged.ShowInTaskbar = false;
        flagged.Show();
        Application.DoEvents();
        PreviewHandles(flagged);
        var strip = (WardFlags)flagged.Controls.Find("CurrentMapFlags", true).Single();
        var verdict = flagged.Controls.Find("HighlightedLobby", true).OfType<Label>().Single();
        var rows = flagged.Controls.Find("RecentLobbies", true).OfType<DataGridView>().Single();
        var page = (WardEvidence)flagged.Controls.Find("SelectionEvidence", true).Single();
        // The warnings of the selected lobby: a badge each on the Details page, with what it
        // means, and the same warnings as icons on its row in the list.
        bool Badged(MapFlags flags) =>
            rows!.CurrentRow?.DataBoundItem is LobbyVisit chosen
            && flagged.FlagsFor(chosen) == flags
            && page.Document.OfType<EvidenceBadge>()
                .Select(b => b.Flag | b.Reason)
                .Where(f => f != MapFlags.None)
                .SequenceEqual(MapFlagText.Each(MapFlagText.Primary(flags)));
        const MapFlags both = MapFlags.OfficialNameDifferentHash | MapFlags.SameNameDifferentFile;
        string which = cheat ? "cheat verdict: " : "no finding: ";
        foreach (var (name, size) in new[] { ("normal", flagged.Size), ("minimum", flagged.MinimumSize) })
        {
            flagged.Size = size;
            var card = flagged.DiagnosticMonitoringView(fixture.Highlighted(IdentityFixture.OtherSha1));
            var waiting = otherListing with
            {
                Status = AssociationStatus.Missing,
                EvidenceUtc = null,
                Sha1 = null,
                NativeBinding = null,
            };
            var selectedMark = flagged.LobbyMark(waiting);
            check(
                selectedMark.Icon == (cheat ? WardIcon.Cross : WardIcon.Warning)
                    && (cheat || selectedMark.Color.ToArgb() == AppTheme.FakeMap.ToArgb()),
                "The selected row uses the card's exact verdict during a brief refresh of the same listing"
            );
            check(
                flagged.LobbyMark(
                    waiting with
                    {
                        Listing = waiting.Listing with { Generation = waiting.Listing.Generation + 1 },
                    }
                )
                    is { Icon: WardIcon.Question, Filled: false },
                "A new listing lifetime cannot inherit the selected card's mark"
            );
            flagged.PerformLayout();
            check(
                card.Footer == "Monitoring: Custom game list",
                which + "flagged listing stays out of monitoring state"
            );
            check(
                card.Card.Contains(MapFlagText.OfficialName)
                    && !card.Card.Contains(MapFlagText.SameName)
                    && card.Card.Contains("Known cheat") == cheat
                    && card.Badge.Contains("Known cheat") == cheat
                    && strip.Flags == both,
                which + name + ": an official file name with another hash is warned about before joining"
            );
            check(
                cheat
                    || card.Badge == CompactMapStatus.SuspiciousCaption
                        && verdict.ForeColor == AppTheme.FakeMap
                        && card.Color.Equals(CompactMapStatus.FakeMapRgb, StringComparison.OrdinalIgnoreCase),
                which + name + ": an unknown flagged verdict has the suspicious caption and accent"
            );
            check(
                page.Document.OfType<EvidenceBadge>().Single()
                    is { Reason: MapFlags.OfficialNameDifferentHash, Argb: not 0 } badge
                    && (
                        cheat
                            ? badge.Text.StartsWith("Known cheat")
                            : badge.Text == "Fake map"
                                && badge.Argb == AppTheme.FakeMap.ToArgb()
                                && badge.Note.Contains("official release")
                    )
                    && page.PlainText().Contains(MapFlagText.OfficialName),
                which + "one prominent verdict, with the hash comparison preserved in copied text"
            );
            CheckChipPaint(flagged.Controls.Find("CurrentMapCard", true).Single(), both);
            CheckChipPaint(page);
            CheckChipPaint(rows, compact: true);
            var drawnCard = flagged.DiagnosticLobbyCard((LobbyVisit)rows.CurrentRow!.DataBoundItem!);
            var bounds = drawnCard.Measure(
                new Rectangle(0, 0, rows.Columns[0].Width, rows.RowTemplate.Height),
                rows.DeviceDpi
            );
            check(
                drawnCard.Warning == MapFlagText.Primary(both)
                    && bounds.Warning.Width > 0
                    && bounds.Map.Right <= bounds.Stage.Left
                    && bounds.Card.Contains(bounds.Warning)
                    && (
                        bounds.Warning.Top >= bounds.Stage.Bottom
                        || bounds.Map.Right <= bounds.Warning.Left
                            && bounds.Warning.Right <= bounds.Stage.Left
                            && bounds.Warning.Top == bounds.Stage.Top
                            && bounds.Warning.Bottom <= bounds.Stage.Bottom
                    ),
                which
                    + $"the history badge fits beside or below the map and timestamp: warning {drawnCard.Warning} map {bounds.Map} chip {bounds.Warning} stage {bounds.Stage} cell {rows.GetCellDisplayRectangle(0, rows.CurrentRow.Index, false)}"
            );
            check(
                strip.Visible
                    && strip.Shown.Length > 0
                    && strip.Shown.All(pill =>
                        pill.Bounds.Width >= pill.Needed && strip.ClientRectangle.Contains(pill.Bounds)
                    )
                    && strip.Parent!.ClientRectangle.Contains(strip.Bounds)
                    && strip.Shown[0].Text.StartsWith(MapFlagText.Headline(MapFlags.OfficialNameDifferentHash))
                    && strip.Shown.Length == 1,
                which
                    + name
                    + ": every warning badge shown is whole and inside the card, and only the primary warning is visible"
            );
            check(
                ((WardPill)verdict).NeededWidth <= verdict.Width + 1
                    && !SelectionScreenBounds(verdict).IntersectsWith(SelectionScreenBounds(strip)),
                which + name + ": the verdict keeps its full width and is separate from the warning"
            );
            using var picture = new Bitmap(flagged.Width, flagged.Height);
            flagged.DrawToBitmap(picture, new Rectangle(Point.Empty, flagged.Size));
            picture.Save(Path.Combine(outputDirectory, $"selection-layout-flags-{(cheat ? "cheat-" : "")}{name}.png"));
        }
        check(strip.Shown.Length == 1, which + "the card shows only the primary warning even with room for more");
        string shown = flagged.DiagnosticCurrentEvidence;
        check(
            shown.Contains("Advertised by the host")
                && shown.Contains("File name: " + IdentityFixture.File)
                && shown.Contains("SHA-1: " + IdentityFixture.OtherSha1)
                && shown.Contains("Same hash as advertised")
                && shown.Contains(fixture.SavedPath)
                && shown.Contains("Same name, different hash")
                && shown.Contains(fixture.OfficialPath)
                && shown.Contains("Publisher (")
                && shown.Contains(IdentityFixture.OfficialSha256),
            which
                + "the card's evidence says what was advertised, which local file has that hash, which has only the name, and what the publisher lists"
        );
        check(
            rows.CurrentRow?.DataBoundItem is LobbyVisit { Stage: "Selected" }
                && Badged(both)
                && flagged.DiagnosticRawEvidence.Contains("Advertised by the host")
                && flagged.DiagnosticRawEvidence.Contains("  SHA-1: " + IdentityFixture.OtherSha1)
                && flagged.DiagnosticRawEvidence.Contains(fixture.SavedPath)
                && flagged.DiagnosticRawEvidence.Contains(fixture.OfficialPath)
                && flagged.DiagnosticRawEvidence.Contains("is not one the publisher lists under this name"),
            which + "the lobby's own details carry the same warnings and the same labelled files"
        );
        // A lobby that was only looked at: its facts are labelled one per line, and its map is still described as what the host advertised.
        bool Has(WardEvidence view, string label, string value) =>
            view.Document.OfType<EvidenceField>().Any(f => f.Label == label && f.Value == value);
        check(
            page.Document[0] is EvidenceTitle { Text: IdentityFixture.Lobby, Detail: "" }
                && Has(page, "Host", IdentityFixture.Host)
                && Has(page, "Map", IdentityFixture.MapName)
                && Has(page, "Activity", "Highlighted in the game list · not joined")
                && page.Document.OfType<EvidenceField>().Any(f => f.Label == "Seen" && f.Value.Contains(" · "))
                && page.Document.OfType<EvidenceHeading>()
                    .Select(h => h.Text)
                    .Take(2)
                    .SequenceEqual(["Verification", "Advertised by the host"]),
            which
                + "a highlighted lobby's details label the map, host, activity and time, and say what the host advertised"
        );
        // The card's Evidence window has the same layout. For a listing that is only highlighted it says what the host advertised.
        var window = flagged.CurrentEvidencePage();
        foreach (var doc in new[] { page.Document, window })
        {
            check(
                doc.OfType<EvidenceHeading>().Any(h => h.Text == "This lobby's map file")
                    && doc.OfType<EvidenceFile>().First() is { Relation: "Matches the advertised hash" } match
                    && match.Path == fixture.SavedPath
                    && doc.OfType<EvidenceField>().Single(f => f.Label == "Local match")
                        is { Value: "One file matches the hash", Note: "" }
                    && doc.OfType<EvidenceFile>().All(f => f.Relation != "Observed in use by Warcraft III"),
                which
                    + "a highlighted listing titles the map file and identifies the checked match without saying Warcraft used it"
            );
            check(
                doc.OfType<EvidenceFile>().First().Finding?.Text == "Differs from the official release"
                    && doc.OfType<EvidenceField>()
                        .Any(f =>
                            f.Label == "Separate official copy"
                            && f.Value == IdentityFixture.File
                            && f.ReferencePath == fixture.OfficialPath
                            && f.Tone == AppTheme.Good.ToArgb()
                        ),
                which + "verification links the separate official copy and the finding stays with the advertised file"
            );
            check(
                doc.OfType<EvidenceCheck>()
                    .Select(c => c.Label)
                    .SequenceEqual(
                        cheat ? new[] { "Catalog", "Catalog", "File on this PC" } : ["Catalog", "File on this PC"]
                    ),
                which + "the verdict shows the applicable checks in order"
            );
            check(
                doc.OfType<EvidenceBadge>()
                    .All(b => b.Note.Length <= 240 && !b.Note.Contains(MapReputationLookup.UnknownReason))
                    && doc.OfType<EvidenceBadge>()
                        .Select(b => b.Reason)
                        .SequenceEqual([MapFlags.OfficialNameDifferentHash]),
                which + "one identity warning and readable verdict paragraphs"
            );
        }
        check(
            window[0] is EvidenceTitle { Text: IdentityFixture.Lobby, Detail: "" }
                && window.OfType<EvidenceField>().Any(f => f.Label == "Host" && f.Value == IdentityFixture.Host)
                && window.OfType<EvidenceField>().Any(f => f.Label == "Activity" && f.Value.StartsWith("Highlighted"))
                && window
                    .OfType<EvidenceHeading>()
                    .Select(h => h.Text)
                    .Take(2)
                    .SequenceEqual(["Verification", "Advertised by the host"])
                && window
                    .OfType<EvidenceFile>()
                    .Any(f => f.Path == fixture.SavedPath && f.Finding?.Text == "Differs from the official release"),
            which + "the Evidence window for a highlighted listing labels its facts and says what the host advertised"
        );
        var inside = flagged.DiagnosticMonitoringView(fixture.Joined(IdentityFixture.OtherSha1));
        window = flagged.CurrentEvidencePage();
        check(
            window
                .OfType<EvidenceHeading>()
                .Select(h => h.Text)
                .SequenceEqual([
                    "Verification",
                    "This lobby's map file",
                    "Files with the same name on this computer",
                    "Publisher",
                ])
                && window.OfType<EvidenceField>().Any(f => f.Label == "Activity" && f.Value == "In the lobby")
                && window.OfType<EvidenceFile>().First()
                    is { Relation: "Matches the lobby, differs from the official release" } own
                && own.Path == fixture.SavedPath
                && own.Finding
                    == new EvidenceFileFinding(
                        "Differs from the official release",
                        (cheat ? AppTheme.Danger : AppTheme.FakeMap).ToArgb()
                    )
                && window.OfType<EvidenceFile>().Single(f => f.Path == fixture.OfficialPath)
                    is { RelationNote: "Verified publisher copy for this release.", Finding: null }
                && !window.OfType<EvidenceText>().Any()
                && !string.Join("\n", window.Select(b => b.ToString())).Contains("dvertised"),
            which + "the Evidence window for a lobby the owner is in shows its map file and never says advertised"
        );
        check(
            inside.Card.Contains(MapFlagText.OfficialName)
                && !inside.Card.Contains(MapFlagText.SameName)
                && inside.Card.Contains("Saved as: Legion_TD_11.5-beta2_Team_OZE~1.w3x")
                && inside.Card.Contains("Known cheat") == cheat
                && rows.Rows.Count == 1
                && rows.CurrentRow?.DataBoundItem is LobbyVisit { Stage: "Joined" }
                && Badged(both),
            which + "joining keeps the warnings, names the saved copy and stays one lobby"
        );

        CheckFlaggedLobbyAnalysisOffer(flagged, fixture, page, cheat, which, check);

        // Once joined, the Details page is about the lobby and its map file. Nothing is called "advertised",
        // the verdict's reason sits under its badge, and no paragraph of reasoning closes the page.
        string[] captions = page.Document.OfType<EvidenceHeading>().Select(h => h.Text).ToArray();
        var cards = page.Document.OfType<EvidenceFile>().ToArray();
        var evidenceChecks = page.Document.OfType<EvidenceCheck>();
        bool scanMatches = !evidenceChecks.Any(f => f.Label == "Scan");
        check(
            page.Document[0] is EvidenceTitle { Text: IdentityFixture.Lobby, Detail: "" }
                && captions.SequenceEqual([
                    "Verification",
                    "This lobby's map file",
                    "Files with the same name on this computer",
                    "Publisher",
                ])
                && page.Document[1] is EvidenceField { Label: "Map" }
                && Has(page, "Host", IdentityFixture.Host)
                && Has(page, "Map", IdentityFixture.MapName)
                && Has(page, "Activity", "Joined")
                && cards.Select(f => f.Path).SequenceEqual([fixture.SavedPath, fixture.OfficialPath])
                && cards[0] is { Relation: "Matches the lobby, differs from the official release", Sha256.Length: 64 }
                && cards[0].Sha1 == IdentityFixture.OtherSha1
                &&
                // A card is coloured by its file's verdict. Having the lobby's hash is not good news: a known cheat's card is red, never green.
                cards[1].Relation == "Doesn’t match the lobby map (different SHA-1)"
                && cards.All(f => f.RelationArgb == 0)
                && (
                    cheat
                        ? cards[0].StandingArgb == AppTheme.Danger.ToArgb()
                        : cards[0].Standing == CompactMapStatus.SuspiciousCaption
                            && cards[0].StandingArgb == AppTheme.FakeMap.ToArgb()
                )
                && cards.All(f =>
                    f.StandingArgb != AppTheme.Good.ToArgb()
                    || f.Standing.StartsWith("Official")
                    || f.Standing.StartsWith("Trusted")
                )
                && !page.PlainText().Contains("dvertised")
                && !page.Document.OfType<EvidenceText>().Any()
                && page.Document.OfType<EvidenceBadge>().First().Text.Contains("Known cheat") == cheat
                && cards[0].Finding?.Text == "Differs from the official release"
                && page.Document.OfType<EvidenceCheck>()
                    .Any(f =>
                        f.Label == "Catalog" && f.Value == "Not on the publisher’s list" && f.State == WardIcon.Cross
                    )
                && scanMatches
                && page.Height > 200,
            which
                + "a joined lobby's Details page labels the lobby's facts, shows its map file with both hashes, and never says advertised: "
                + string.Join(" | ", captions)
        );
        flagged.DiagnosticAdvanced(true);
        check(flagged.Controls.Find("CompareOriginal", true).Length == 0, which + "Details has no comparison action");
        flagged.DiagnosticAdvanced(false);
        var scope = (ComboBox)flagged.Controls.Find("LobbyHistoryScope", true).Single();
        var files = (DataGridView)flagged.Controls.Find("MapHistory", true).Single();
        scope.SelectedIndex = 4;
        check(files.Rows.Count > 0, which + "the fixture has local files to show: " + files.Rows.Count);
        files.CurrentCell = files.Rows[0].Cells[0];
        check(
            page.Document[0] is EvidenceTitle { Detail: "" }
                && page.Document.OfType<EvidenceHeading>()
                    .Select(h => h.Text)
                    .Take(2)
                    .SequenceEqual(["Verification", "This file"])
                && !page.Document.OfType<EvidenceText>().Any()
                && page.Document.OfType<EvidenceBadge>().Any(),
            which
                + "a local file shows the verdict and the file under their own captions: "
                + string.Join(" | ", page.Document.OfType<EvidenceHeading>().Select(h => h.Text))
        );
        scope.SelectedIndex = 0;
        flagged.DiagnosticMonitoringView(fixture.Joined(IdentityFixture.OtherSha1));
        CheckFlaggedLobbySidePanel(flagged, which, check);
        var genuine = flagged.DiagnosticMonitoringView(fixture.Highlighted(IdentityFixture.OfficialSha1));
        check(
            strip.Flags == MapFlags.None
                && Badged(MapFlags.None)
                && !page.Document.OfType<EvidenceBadge>().Any(b => b.Argb == AppTheme.Warning.ToArgb())
                && !genuine.Card.Contains(MapFlagText.OfficialName)
                && !genuine.Card.Contains(MapFlagText.SameName)
                && flagged.DiagnosticCurrentEvidence.Contains("is one the publisher lists"),
            which + "a listing of the publisher's own file carries no warning, with the other copy still on disk"
        );
        // Verified (bright) once a file with the advertised hash is here; advertised (faded) when only the hash is known.
        var pill = (WardPill)verdict;
        string green = flagged.DiagnosticSettings.Presentation.Trusted.ColorRgb;
        check(
            genuine.Card.Contains("Official release (Verified)")
                && pill.ForeColor == AppTheme.Good
                && page.Document.OfType<EvidenceBadge>().First() is { Text: "Official release (Verified)" } greenBadge
                && greenBadge.Argb == AppTheme.Good.ToArgb(),
            which + "the card and Details use the bright verified shield for the publisher's file on this computer"
        );
        check(
            page.Document.OfType<EvidenceCheck>()
                .Any(c => c.Label == "File on this PC" && c.Value == "Matching copy verified")
                && page.Document.OfType<EvidenceCheck>().All(c => c.Label != "File used by Warcraft"),
            which + "a matching copy alone never claims Warcraft used the file"
        );
        var otherVersion = flagged.DiagnosticMonitoringView(
            fixture.Highlighted(LobbyWatch.Replays.LegionReplayMaps.Supported[0].Sha1)
        );
        check(
            otherVersion.Card.Contains(MapFlagText.Fraudulent),
            which + "an official hash from a different release cannot authenticate this listing"
        );
        var pinnedView = fixture.Highlighted(
            LobbyWatch.Replays.LegionReplayMaps.Supported.Single(p => p.Version == "11.5-beta2").Sha1
        );
        var pinned = flagged.DiagnosticMonitoringView(pinnedView);
        check(
            pinned.Card.Contains("Official release (Advertised)")
                && pill.ForeColor != AppTheme.Good
                && pinned.Color.Equals(CompactMapStatus.Faded(green), StringComparison.OrdinalIgnoreCase)
                && rows.CurrentRow?.DataBoundItem is LobbyVisit advertised
                && flagged.DiagnosticLobbyCard(advertised).State.BadgeColor == pill.ForeColor
                && page.Document.OfType<EvidenceBadge>().First() is { Text: "Official release (Advertised)" } faded
                && faded.Argb == pill.ForeColor.ToArgb()
                && strip.Flags == MapFlags.SameNameDifferentFile,
            which
                + "an official hash with no file here is the faded, advertised form of the same badge: "
                + pinned.Card
                + " "
                + pinned.Color
        );
        var pinnedListing = pinnedView.Highlight.Association!;
        var outlined = flagged.LobbyMark(pinnedListing);
        check(
            !outlined.Filled && outlined.Color == greenInk,
            "An advertised check has the verified check's hue and an outline"
        );
        var edited = flagged.DiagnosticSettings;
        edited.Presentation.Trusted.ColorRgb = "#151348";
        flagged.DiagnosticApplySettings(edited).GetAwaiter().GetResult();
        flagged.DiagnosticMonitoringView(pinnedView);
        var custom = flagged.LobbyMark(
            pinnedListing with
            {
                Status = AssociationStatus.Missing,
                EvidenceUtc = null,
                Sha1 = null,
                NativeBinding = null,
            }
        );
        var background = flagged.LobbyMark(fixture.Highlighted(IdentityFixture.OfficialSha1).Highlight.Association!);
        check(
            !custom.Filled
                && background.Filled
                && custom.Color.ToArgb() == Color.FromArgb(21, 19, 72).ToArgb()
                && background.Color == custom.Color,
            "Selected and background rows both honor the exact custom verdict color"
        );
        flagged.DiagnosticMonitoringView(fixture.Highlighted(IdentityFixture.OfficialSha1));
        check(
            pill.ForeColor == custom.Color
                && rows.CurrentRow?.DataBoundItem is LobbyVisit verified
                && flagged.DiagnosticLobbyCard(verified).State.BadgeColor == custom.Color
                && page.Document.OfType<EvidenceBadge>().First().Argb == custom.Color.ToArgb()
                && page.Document.OfType<EvidenceFile>().First().StandingArgb == custom.Color.ToArgb(),
            "Changing the trusted color updates the card, History and both Details badges together"
        );
        using (var image = new Bitmap(24, 24))
        {
            using (var g = Graphics.FromImage(image))
                custom.Paint(g, new(2, 2, 20, 20));
            check(
                image.GetPixel(12, 6).GetBrightness() > .85f && image.GetPixel(0, 0).A == 0,
                "A dark custom outline has a light backing only inside its icon"
            );
        }
        check(
            WardFlagIcons.Color(MapFlags.NotTheAdvertisedFile) == AppTheme.Danger
                && WardFlagIcons.Color(MapFlags.SameNameDifferentFile) == AppTheme.Info
                && WardFlagIcons.Color(MapFlags.OfficialNameDifferentHash) == AppTheme.Suspicious
                && AppTheme.Suspicious != AppTheme.Warning
                && AppTheme.Suspicious != AppTheme.Danger,
            which
                + "red identifies a wrong file in use, dark orange a publisher-name mismatch and blue a shared file name"
        );
    }

    static void CheckFlaggedLobbyAnalysisOffer(
        MainForm flagged,
        IdentityFixture fixture,
        WardEvidence page,
        bool cheat,
        string which,
        Action<bool, string> check
    )
    {
        check(
            flagged.Controls.Find("AnalysisOffer", true).Length == 0,
            which + "verification has no additional file prompt"
        );
    }

    static void CheckFlaggedLobbySidePanel(MainForm flagged, string which, Action<bool, string> check)
    {
        // The side panel keeps the player lookup in both modes; Advanced adds to it.
        var side = (TabControl)flagged.Controls.Find("MonitorSideTabs", true).Single();
        string[] Tabs() => side.TabPages.Cast<TabPage>().Select(tab => tab.Text).ToArray();
        check(
            !side.Visible
                && flagged
                    .Controls.Find("SimpleRoster", true)
                    .Single()
                    .Contains(flagged.Controls.Find("QuickPlayers", true).Single()),
            which + "Simple puts the player editor under the current map and hides the inspector"
        );
        flagged.DiagnosticAdvanced(true);
        check(
            Tabs().SequenceEqual(["Details", "Players", "Raw text"])
                && flagged.Controls.Find("QuickPlayers", true).Length == 1
                && flagged.Controls.Find("CompareMap", true).Length == 0,
            which + "Advanced mode adds the raw text and the specialist actions and keeps the player lookup"
        );
        flagged.DiagnosticAdvanced(false);
        check(
            !side.Visible && Tabs().SequenceEqual(["Details", "Players"]),
            which + "leaving Advanced hides the inspector and removes Raw text"
        );
        flagged.DiagnosticAdvanced(true);
        // The bar between the list and the side panel can be dragged; both sides keep a usable width.
        var divider = (WardSplit)flagged.Controls.Find("MonitorSplit", true).Single();
        foreach (double share in new[] { 0.1, 0.45, 0.9 })
        {
            divider.Share = share;
            divider.PerformLayout();
            var list = divider.Controls.OfType<WardCard>().First(c => c.Name != "EvidencePane");
            var panel = divider.Controls.Find("EvidencePane", false).Single();
            check(
                list.Width >= 300
                    && panel.Width >= 280
                    && list.Right <= divider.BarBounds.Left
                    && divider.BarBounds.Right <= panel.Left
                    && panel.Right <= divider.ClientSize.Width,
                which + $"dragging the divider to {share:P0} keeps the list and the side panel usable and apart"
            );
        }
        divider.Share = 0.6;
    }

    static void CheckHighlightAfterQuickLeave(string state, Action<bool, string> check)
    {
        string leaveState = Path.Combine(state, "quick-leave");
        var leaveFixture = WriteIdentityFixture(leaveState);
        using (var returned = new MainForm(true, leaveState, false))
        {
            PreviewHandles(returned);
            var next = HighlightAfterQuickLeave(returned, leaveFixture);
            var shown = returned.DiagnosticMonitoringView(next);
            var heading = returned.Controls.Find("MonitorHeading", true).Single();
            check(
                heading.Text == "Selected Lobby — " + IdentityFixture.Lobby,
                "The Simple heading follows the confirmed selection after leaving a lobby"
            );
            var historyGrid = (DataGridView)returned.Controls.Find("RecentLobbies", true).Single();
            var page = (WardEvidence)returned.Controls.Find("SelectionEvidence", true).Single();
            check(
                shown.Footer == "Monitoring: Custom game list"
                    && shown.Card.Contains(IdentityFixture.Lobby)
                    && !shown.Card.Contains("Previous lobby")
                    && !shown.Card.Contains("SampleElm")
                    && returned.DiagnosticBadgeDisplay?.DiagnosticSnapshot.Title == IdentityFixture.Lobby
                    && shown.Badge == "Older release (Verified)",
                "a quick leave lets the monitor and badge follow the next highlighted game"
            );
            check(
                historyGrid.CurrentRow?.DataBoundItem
                    is LobbyVisit { Stage: "Selected", LobbyName: IdentityFixture.Lobby }
                    && historyGrid
                        .Rows.Cast<DataGridViewRow>()
                        .Count(r => r.DataBoundItem is LobbyVisit { Stage: "Joined", LobbyName: "Previous lobby" }) == 1
                    && page.PlainText().Contains(IdentityFixture.Lobby),
                "Details follows the new highlight and the lobby left unplayed remains Joined in history"
            );
            var joined = leaveFixture.Joined(IdentityFixture.OfficialSha1);
            foreach (
                var (phase, caption) in new[]
                {
                    (MenuPhase.Lobby, "In Lobby"),
                    (MenuPhase.Loading, "Loading"),
                    (MenuPhase.Playing, "In Game"),
                }
            )
            {
                var menu = joined.Menu with { Phase = phase, LobbyName = "|cff009900River & Valley|r" };
                var current = returned.DiagnosticMonitoringView(joined with { Menu = menu });
                check(
                    heading.Text == caption + " — River & Valley",
                    "The Simple heading includes the plain game name during " + phase
                );
                check(
                    current.Card.Contains("Older release (Verified)")
                        && !current.Card.Contains("Checks paused")
                        && returned
                            .CurrentEvidencePage()
                            .OfType<EvidenceField>()
                            .Any(f => f.Label == "File checks" && f.Value.Contains("Game monitoring continues"))
                            == (phase != MenuPhase.Lobby),
                    "Simple keeps the verdict and explains automatic file checks in Details during " + phase
                );
            }
            var card = (CurrentMapCard)returned.Controls.Find("CurrentMapCard", true).Single();
            returned.DiagnosticAdvanced(true);
            check(card.Summary.Contains("Checks paused"), "Advanced retains the file-check cue on the same game");
            returned.DiagnosticAdvanced(false);
            check(
                !card.Summary.Contains("Checks paused"),
                "Simple drops the routine cue immediately on switching back"
            );
            var idle = next with { Highlight = new(null, null, "", false) };
            returned.DiagnosticMonitoringView(idle);
            check(heading.Text == "Custom Games List", "Clearing a selection removes its name");
            returned.DiagnosticMonitoringView(idle with { Menu = new(MenuPhase.Menus) });
            check(heading.Text == "In Menus", "Menus never keep the last game name");
            returned.DiagnosticMonitoringView(idle with { Highlight = idle.Highlight with { CreateGameOpen = true } });
            check(heading.Text == "Create Game", "Choosing a map to host is distinct from browsing lobbies");
            returned.DiagnosticMonitoringView(joined);
            using (var probe = new UiStabilityProbe(heading))
            {
                returned.DiagnosticMonitoringView(joined);
                check(probe.ChangeCount == 0, "A repeated lobby update leaves the heading untouched");
            }
            returned.DiagnosticMonitoringView(QuietMapReportFixture());
            check(heading.Text == "Detecting game", "An unconfirmed map report does not claim the player is in a game");
        }
    }

    // The signed catalog now includes newer betas than the fixture's 11.5-beta2.
    // Age belongs to the verified release. A numbered copy is not a mismatch.
    static bool VerifiedOlderGame(LobbyCard card, IEnumerable<EvidenceBadge> badges) =>
        card.Warning == MapFlags.OlderRelease
        && badges.ToArray()
            is [{ Text: "Older release (Verified)", Flag: MapFlags.None, Icon: WardIcon.Shield, Note.Length: > 0 }];

    static void CheckReopenedOfficialGame(string state, Action<bool, string> check)
    {
        string playedState = Path.Combine(state, "played-official");
        var officialPlayed = WritePlayedOfficialFixture(playedState);
        using (var reopened = new MainForm(true, playedState, false))
        {
            PreviewHandles(reopened);
            var historyGrid = (DataGridView)reopened.Controls.Find("RecentLobbies", true).Single();
            var savedRow = historyGrid
                .Rows.Cast<DataGridViewRow>()
                .Single(r => r.DataBoundItem is LobbyVisit { Id: "fixture-played-official" });
            historyGrid.CurrentCell = savedRow.Cells[0];
            var played = (LobbyVisit)savedRow.DataBoundItem!;
            var evidence = (WardEvidence)reopened.Controls.Find("SelectionEvidence", true).Single();
            var local = evidence.Document.OfType<EvidenceFile>().ToArray();
            check(
                played.Stage == "Played"
                    && VerifiedOlderGame(
                        reopened.DiagnosticLobbyCard(played),
                        evidence.Document.OfType<EvidenceBadge>()
                    )
                    && !evidence
                        .Document.OfType<EvidenceField>()
                        .Any(f => f.Value == "Differs from the official release" || f.Label == "Separate official copy")
                    && !evidence.PlainText().Contains(MapFlagText.SameName)
                    && !reopened.DiagnosticRawEvidence.Contains(MapFlagText.SameName),
                "a reloaded official game keeps its verified verdict without a warning for numbered local variants"
            );
            check(
                local.Length == 5
                    && local[0].Path == officialPlayed.OfficialPath
                    && local[0].Relation == "Matches the game's hash"
                    && local[0].StandingIcon == WardIcon.Shield
                    && local.Skip(1).All(f => f.Relation == "Doesn’t match this game’s map (different SHA-1)")
                    && local.Count(f => f.Standing.StartsWith("Known cheat") && f.StandingIcon == WardIcon.Warning) == 2
                    && local.Count(f =>
                        f.Standing == CompactMapStatus.SuspiciousCaption && f.StandingIcon == WardIcon.Warning
                    ) == 2,
                "Details keeps all four numbered alternatives with their own verdict icons"
            );
            check(
                evidence.Document.OfType<EvidenceHeading>().Any(h => h.Text == "This game's map file")
                    && evidence
                        .Document.OfType<EvidenceField>()
                        .Single(f => f.Label == "Local match")
                        .Note.Contains("exact path used by Warcraft was not recorded")
                    && local.All(f => f.Relation != "Observed in use by Warcraft III"),
                "A reloaded game titles its map file without inferring the file Warcraft used from a matching hash"
            );
            // The compact inspector starts with this section closed. Check the expanded Details view.
            using var expanded = new WardEvidence { Width = 676 };
            expanded.SetDocument(evidence.Document);
            check(
                expanded
                    .Controls.Find("ToggleNamesakeDetails", false)
                    .Count(button => button.AccessibleName?.Contains(CompactMapStatus.SuspiciousCaption) == true) == 2,
                "Each suspicious filename must own its warning in the collapsed row"
            );
            check(
                local.Skip(1).Select(f => f.StandingArgb).Distinct().Count() == 2
                    && local
                        .Skip(3)
                        .All(f =>
                            f.Standing == CompactMapStatus.SuspiciousCaption
                            && f.StandingArgb == AppTheme.FakeMap.ToArgb()
                        ),
                "Known cheats and fake maps retain distinct warnings on their own rows"
            );
        }
    }

    static void CheckOfficialAliases(string state, Action<bool, string> check)
    {
        string aliasesState = Path.Combine(state, "official-aliases");
        var aliases = WriteOfficialAliasesFixture(aliasesState);
        using (var game = new MainForm(true, aliasesState, false))
        {
            PreviewHandles(game);
            var grid = (DataGridView)game.Controls.Find("RecentLobbies", true).Single();
            grid.CurrentCell = grid.Rows[0].Cells[0];
            var visit = (LobbyVisit)grid.CurrentRow!.DataBoundItem!;
            var doc = ((WardEvidence)game.Controls.Find("SelectionEvidence", true).Single()).Document;
            var matches = doc.OfType<EvidenceFile>().Where(f => f.Sha256 == IdentityFixture.OfficialSha256).ToArray();
            check(
                VerifiedOlderGame(game.DiagnosticLobbyCard(visit), doc.OfType<EvidenceBadge>())
                    && matches.Length == 2
                    && matches.All(f => f.Relation == "Matches the game's hash")
                    && matches.Select(f => f.Path).ToHashSet().SetEquals([aliases.SavedPath, aliases.OfficialPath])
                    && matches[0].Caption.Contains("different names")
                    && doc.OfType<EvidenceField>().Any(f => f.Value == "2 copies of the same file")
                    && doc.OfType<EvidenceFile>().Single(f => f.Sha256 == IdentityFixture.OtherSha256).Relation
                        == "Doesn’t match this game’s map (different SHA-1)",
                "Two verified aliases are equal matches and only release age appears alongside the verdict"
            );
            check(
                doc.OfType<EvidenceCheck>().Any(c => c.Label == "Catalog" && c.Value.Contains("Team OZE (GitHub)"))
                    && !doc.OfType<EvidenceCheck>().Any(c => c.Label == "Scan")
                    && !doc.OfType<EvidenceField>().Any(f => f.Label == "Next step"),
                "A verified release credits its publisher and needs no scan"
            );
            game.DiagnosticMonitoringView(aliases.Highlighted(IdentityFixture.OfficialSha1));
            check(game.Controls.Find("AnalysisOffer", true).Length == 0, "A verified release needs no further action");
        }
        using (var localCatalog = new Catalog(Path.Combine(aliasesState, "catalog.sqlite")))
            localCatalog.Import(
                new(
                    1,
                    [
                        new(IdentityFixture.OfficialSha256, "Fixture release", "1", "Owner review", "personal_trust"),
                        new(
                            IdentityFixture.OtherSha256,
                            "Flagged earlier fixture",
                            "1",
                            "Fixture catalog",
                            "known_cheat"
                        ),
                    ]
                )
            );
        using (var mixed = new MainForm(true, aliasesState, false))
        {
            PreviewHandles(mixed);
            var grid = (DataGridView)mixed.Controls.Find("RecentLobbies", true).Single();
            grid.CurrentCell = grid.Rows[0].Cells[0];
            var doc = ((WardEvidence)mixed.Controls.Find("SelectionEvidence", true).Single()).Document;
            check(
                doc.OfType<EvidenceCheck>()
                    .Where(c => c.Label == "Catalog")
                    .Select(c => c.Value)
                    .SequenceEqual([
                        "Team OZE (GitHub) · Legion TD 11.5-beta2",
                        "Personal catalog · Personally trusted · Owner review",
                    ])
                    && doc.OfType<EvidenceBadge>()
                        .Any(b => b.Flag == MapFlags.SameNameDifferentFile && b.Argb == AppTheme.Info.ToArgb())
                    && doc.OfType<EvidenceFile>()
                        .Single(f => f.Sha256 == IdentityFixture.OtherSha256)
                        .Standing.StartsWith("Known cheat"),
                "Publisher and personal sources appear together and adverse evidence on an earlier upload restores the namesake notice"
            );
        }
    }

    static void CheckGroupedFileEvidence(MainForm grouped, IdentityFixture groups, Action<bool, string> check)
    {
        PreviewHandles(grouped);
        var groupDetails = (WardEvidence)grouped.Controls.Find("SelectionEvidence", true).Single();
        foreach (
            var view in new[]
            {
                groups.Highlighted(IdentityFixture.OtherSha1),
                groups.Joined(IdentityFixture.OtherSha1),
            }
        )
        {
            grouped.DiagnosticMonitoringView(view);
            foreach (var doc in new[] { groupDetails.Document, grouped.CurrentEvidencePage() })
            {
                var files = doc.OfType<EvidenceFile>().ToArray();
                check(
                    files
                        .Select(f => f.Path)
                        .SequenceEqual([
                            groups.SavedPath,
                            Path.Combine(groups.Maps, "Z-lobby", "Renamed copy.w3x"),
                            groups.OfficialPath,
                            Path.Combine(groups.Maps, "Z-official", IdentityFixture.File),
                            Path.Combine(groups.Maps, "A-unknown", IdentityFixture.File),
                        ])
                        && files
                            .Take(2)
                            .All(f =>
                                f.Sha256 == IdentityFixture.OtherSha256
                                && f.Sha1 == IdentityFixture.OtherSha1
                                && f.Standing.StartsWith("Known cheat")
                                && f.StandingIcon == WardIcon.Warning
                            )
                        && files
                            .Skip(2)
                            .Take(2)
                            .All(f =>
                                f.Sha256 == IdentityFixture.OfficialSha256
                                && f.Sha1 == IdentityFixture.OfficialSha1
                                && f.Standing == "Older release (Verified)"
                                && f.StandingArgb == Color.FromArgb(112, 202, 150).ToArgb()
                                && f.StandingIcon == WardIcon.Shield
                            )
                        && doc.OfType<EvidenceField>()
                            .Any(f =>
                                f.Label == "Separate official copy"
                                && f.Value == IdentityFixture.File
                                && f.ReferencePath == groups.OfficialPath
                            )
                        && doc.OfType<EvidenceHeading>()
                            .Any(h => h is { Text: "Files with the same name on this computer", NamesakeSection: true })
                        && files.Skip(2).Take(2).All(f => f.RelationNote == "Verified publisher copy for this release.")
                        && files[3].FolderHint == "Z-official"
                        && files[4].FolderHint == "A-unknown"
                        && files[4].Standing == CompactMapStatus.SuspiciousCaption
                        && files[4].StandingIcon == WardIcon.Warning
                        && files[4].StandingArgb == AppTheme.FakeMap.ToArgb()
                        && files[2].Relation == "Doesn’t match the lobby map (different SHA-1)",
                    "The lobby map and its renamed duplicate come first, then verified official alternatives together, then unknown namesakes, with every path and hash attributed"
                );
            }
        }
        using (
            var compact = new WardEvidence(_ => throw new Exception("The fixture must never open Explorer"))
            {
                Compact = true,
            }
        )
        {
            var document = grouped.CurrentEvidencePage();
            var first = document.OfType<EvidenceFile>().First();
            compact.SetDocument(document);
            foreach (int width in new[] { 250, 310, 480, 660 })
            {
                compact.Width = WardChip.Px(width, compact.DeviceDpi);
                var expand = compact
                    .Controls.Find("ToggleFileEvidence", false)
                    .OfType<WardButton>()
                    .Single(b => Equals(b.Tag, first.Path));
                var folder = compact.Controls.Find("RevealEvidenceFile", false).Single(b => Equals(b.Tag, first.Path));
                int height = compact.Height;
                bool Fits()
                {
                    var buttons = compact.Controls.OfType<WardButton>().Where(b => b.Visible).ToArray();
                    return buttons.All(b =>
                        compact.ClientRectangle.Contains(b.Bounds)
                        && (b.Text.Length == 0 || b.CanShowText(b.Text, b.Width))
                        && buttons.All(other => b == other || !b.Bounds.IntersectsWith(other.Bounds))
                    );
                }
                check(
                    Fits() && folder.Top == expand.Top && expand.Symbol == WardIcon.ChevronRight,
                    $"Compact file actions fit at width {width} before expanding"
                );
                expand.PerformClick();
                var copies = compact.Controls.Find("CopyEvidenceValue", false);
                check(
                    Fits()
                        && compact.Height > height
                        && new[] { first.Path, first.Sha1, first.Sha256 }.All(v => copies.Any(b => Equals(b.Tag, v))),
                    $"Expanded file has the complete path and hashes at width {width}"
                );
                expand.PerformClick();
                check(
                    compact.Height == height && compact.PlainText() == WardEvidence.PlainText(document),
                    $"Collapsing keeps the report intact at width {width}"
                );
            }
        }
        using (
            var namesakes = new WardEvidence(_ => throw new Exception("The fixture must never open Explorer"))
            {
                Width = 560,
            }
        )
        {
            var document = grouped.CurrentEvidencePage();
            namesakes.SetDocument(document);
            string plain = namesakes.PlainText();
            int openHeight = namesakes.Height;
            Button[] Reveals() =>
                namesakes
                    .Controls.Find("RevealEvidenceFile", false)
                    .OfType<Button>()
                    .OrderBy(b => b.TabIndex)
                    .ToArray();
            string[] RevealPaths() => Reveals().Select(b => b.AccessibleDescription!).ToArray();
            string[] allPaths = RevealPaths();
            var rows = namesakes
                .Controls.Find("ToggleNamesakeDetails", false)
                .OfType<WardButton>()
                .OrderBy(b => b.TabIndex)
                .ToArray();
            check(
                rows.Length == 3
                    && rows.Select(b => b.Tag).SequenceEqual(allPaths.Skip(2))
                    && rows.All(b =>
                        b.TabStop && b.Symbol == WardIcon.ChevronRight && namesakes.ClientRectangle.Contains(b.Bounds)
                    ),
                "only same-name alternatives get table rows, with each keyboard control bound to its own file"
            );
            int copies = namesakes.Controls.Find("CopyEvidenceValue", false).Length;
            rows[1].PerformClick();
            var selectedFile = document.OfType<EvidenceFile>().Single(f => f.Path == allPaths[3]);
            var actions = namesakes.Controls.Find("CopyEvidenceValue", false);
            check(
                namesakes.Height > openHeight
                    && rows[1].Symbol == WardIcon.ChevronDown
                    && actions.Length == copies + 3
                    && new[] { selectedFile.Path, selectedFile.Sha1, selectedFile.Sha256 }.All(v =>
                        actions.Any(b => Equals(b.Tag, v))
                    )
                    && RevealPaths().SequenceEqual(allPaths)
                    && namesakes.PlainText() == plain,
                "expanding one table row exposes its exact path and both hashes without duplicating its folder action"
            );
            rows[1].PerformClick();
            check(
                namesakes.Height == openHeight && namesakes.Controls.Find("CopyEvidenceValue", false).Length == copies,
                "closing a row restores the compact comparison and removes only its copy actions"
            );
            var toggle = namesakes.Controls.Find("ToggleSameNameFiles", false).OfType<WardButton>().SingleOrDefault();
            check(
                toggle
                    is {
                        TabStop: true,
                        Symbol: WardIcon.ChevronDown,
                        Text: "Files with the same name on this computer",
                        AccessibleName: "Collapse files with the same name on this computer"
                    }
                    && allPaths.Length == 5
                    && toggle.TabIndex > Reveals()[1].TabIndex
                    && toggle.TabIndex < Reveals()[2].TabIndex,
                "Namesakes start expanded, and the keyboard-reachable toggle precedes their Explorer actions"
            );
            toggle!.PerformClick();
            int closedHeight = namesakes.Height;
            check(
                closedHeight < openHeight
                    && toggle
                        is {
                            Symbol: WardIcon.ChevronRight,
                            AccessibleName: "Expand files with the same name on this computer"
                        }
                    && RevealPaths().SequenceEqual(allPaths.Take(2))
                    && namesakes.PlainText() == plain
                    && namesakes.AccessibleDescription == plain
                    && allPaths.All(path => plain.Contains(path))
                    && plain.Contains("Verified publisher copy for this release.")
                    && plain.Contains("Verdict:")
                    && document
                        .TakeWhile(b => b is not EvidenceHeading { NamesakeSection: true })
                        .OfType<EvidenceFile>()
                        .Any(f => f.Finding?.Text == "Differs from the official release" && f.Path == groups.SavedPath),
                "Collapsing namesakes removes only their cards and Explorer actions while copyable text and accessibility retain the evidence"
            );
            namesakes.SetDocument(document.ToArray());
            namesakes.SetDocument(
                document
                    .Append(new EvidenceHeading("Fixture refreshed section"))
                    .Append(new EvidenceText("Fixture refreshed evidence"))
            );
            check(
                namesakes.Controls.Find("ToggleSameNameFiles", false).Single() == toggle
                    && !toggle.IsDisposed
                    && toggle.AccessibleName == "Expand files with the same name on this computer"
                    && RevealPaths().SequenceEqual(allPaths.Take(2))
                    && namesakes.Height > closedHeight
                    && namesakes.Height < openHeight
                    && namesakes.PlainText().Contains("Fixture refreshed evidence"),
                "Equal and refreshed evidence preserves the collapsed section and the same toggle while later sections still lay out"
            );
            namesakes.Width = Math.Min(
                WardChip.Px(260, namesakes.DeviceDpi),
                toggle.GetPreferredSize(Size.Empty).Width - 20
            );
            check(
                toggle.Bounds.Right <= namesakes.ClientRectangle.Right
                    && toggle.CanShowText(toggle.Text, toggle.Width)
                    && toggle
                        is {
                            Symbol: WardIcon.ChevronRight,
                            Text: "Files with the same name",
                            AccessibleName: "Expand files with the same name on this computer"
                        }
                    && RevealPaths().SequenceEqual(allPaths.Take(2)),
                "The same collapsed toggle and its label fit in a narrowed Details pane"
            );
            toggle.PerformClick();
            check(
                toggle.AccessibleName == "Collapse files with the same name on this computer"
                    && RevealPaths().SequenceEqual(allPaths),
                "The toggle restores all namesake Explorer actions with their exact paths"
            );
        }
        grouped.DiagnosticMonitoringView(groups.Highlighted(""));
        var unknownHash = grouped.CurrentEvidencePage();
        check(
            unknownHash.OfType<EvidenceFile>().Any(f => f.Relation == "Lobby hash unknown")
                && !unknownHash
                    .OfType<EvidenceField>()
                    .Any(f => f.Label == "Separate official copy" || f.Value == "Differs from the official release")
                && !unknownHash
                    .OfType<EvidenceFile>()
                    .Any(f => f.Relation == "Doesn’t match the lobby map (different SHA-1)"),
            "without the lobby hash, a local file sharing its name cannot be called a different map"
        );
        grouped.DiagnosticSaveScan(
            new string('7', 64),
            new string('7', 40),
            "review_markers",
            "all_enumerated_live_members",
            "Fixture review"
        );
        grouped.DiagnosticMonitoringView(groups.Joined(IdentityFixture.OtherSha1));
        check(
            grouped.CurrentEvidencePage().OfType<EvidenceFile>().Single(f => f.Sha256 == new string('7', 64))
                is {
                    Standing: MapFlagText.Fraudulent,
                    StandingIcon: WardIcon.Warning,
                    Relation: "Doesn’t match the lobby map (different SHA-1)"
                },
            "A namesake that impersonates a publisher release keeps its fraud verdict and its separate relationship to the lobby"
        );
        grouped.DiagnosticShowLocalFiles();
        grouped.DiagnosticClearRows();
        grouped.DiagnosticReviewRows();
        string historyAlias = grouped.DiagnosticReviewAlias();
        string indexedCopy = Path.Combine(groups.Maps, "Indexed only.w3x");
        File.WriteAllText(indexedCopy, "Harmless index fixture");
        string indexedHash = grouped.DiagnosticHash(historyAlias)!;
        grouped.DiagnosticIndexFile(FixtureFingerprint(indexedCopy, new string('d', 40), indexedHash));
        grouped.DiagnosticRefreshRows();
        check(
            groupDetails.Document.OfType<EvidenceFile>().Count(f => f.Path == indexedCopy && f.Sha256 == indexedHash)
                == 1
                && groupDetails.Document.OfType<EvidenceFile>().Any(f => f.Path == historyAlias)
                && grouped.DiagnosticRawEvidence.Contains(indexedCopy),
            "a grouped local history entry also lists an exact copy known only to the folder index"
        );
        bool expectedScan = false;
        check(
            grouped.DiagnosticRawEvidence.Contains("Cheat scan: Not run.") == expectedScan
                && !grouped.DiagnosticRawEvidence.Contains("Use Analyze")
                && !groupDetails.Document.OfType<EvidenceField>().Any(f => f.Label == "Next step"),
            "the local file's structured and raw evidence omit scan prompts for a trusted release"
        );
        check(grouped.Controls.Find("CompareMap", true).Length == 0, "History exposes no comparison action");
    }

    static void CheckIndexedTitleMatches(string state, Action<bool, string> check)
    {
        string titleState = Path.Combine(state, "title-matches");
        WriteTitleMatchFixture(titleState);
        using (var titleForm = new MainForm(true, titleState, false))
        {
            PreviewHandles(titleForm);
            var rows = (DataGridView)titleForm.Controls.Find("RecentLobbies", true).Single();
            rows.CurrentCell = rows.Rows[0].Cells[0];
            var evidence = (WardEvidence)titleForm.Controls.Find("SelectionEvidence", true).Single();
            var cards = evidence.Document.OfType<EvidenceFile>().ToArray();
            check(
                cards.Count(f => f.Relation == "Contents not verified") == 2
                    && cards.Any(f =>
                        f.WhyListed.Contains("In-game title matches.") && f.Path.EndsWith("Tournament backup.w3x")
                    )
                    && cards.Any(f => f.WhyListed.Contains("In-game title and file name match."))
                    && evidence.PlainText().Contains("File name matches."),
                "Indexed titles and filenames have independent match reasons, even before hashing"
            );
        }
    }

    static void CheckHashlessReplayKeepsVisit(string state, Action<bool, string> check)
    {
        string dir = Path.Combine(state, "hashless-replay");
        var fixture = WriteIdentityFixture(dir);
        var ended = DateTimeOffset.UtcNow.AddMinutes(-10);
        BattleTag.TryParse(IdentityFixture.Host, out var host);
        BattleTag.TryParse("FixtureGuest#4401", out var guest);
        var highlighted = new SelectedListingEvidence(
            IdentityFixture.Lobby,
            IdentityFixture.Listed,
            IdentityFixture.OfficialSha1,
            ended.AddMinutes(-16)
        );
        var session = new PostGameSession(
            Guid.NewGuid().ToString("N"),
            IdentityFixture.Listed,
            ended.AddMinutes(-15),
            ended,
            [
                new(0, 1, 0, host!.Display, host, false, false, "", ""),
                new(1, 2, 1, guest!.Display, guest, true, false, "", ""),
            ]
        )
        {
            LobbyName = IdentityFixture.Lobby,
            MapName = IdentityFixture.MapName,
            Host = IdentityFixture.Host,
        };
        var match = new RecordedMatch(
            new string('c', 64),
            new string('d', 64),
            "Fixture game.w3g",
            ended,
            ended,
            IdentityFixture.MapName,
            "",
            "Fixture",
            "",
            900000,
            true,
            "Fixture teams",
            session
                .Players.Select(p => new MatchPlayer(p.Name, p.PlayerId, p.Team, p.Slot, null, null, null, null, false))
                .ToArray(),
            0,
            "Fixture outcome"
        )
        {
            LobbyName = session.LobbyName,
            Host = session.Host,
            MapFile = session.MapFile,
            ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
        };
        var store = new MatchHistoryStore(Path.Combine(dir, "match-history.json"));
        store.RecordSession(session);
        store.Import([match]);
        var prior = new LobbyVisit(
            "fixture-linked-lobby",
            session.LobbyName,
            session.Host,
            session.MapName,
            fixture.SavedPath,
            IdentityFixture.OfficialSha1,
            "Played",
            ended
        )
        {
            SessionId = session.Id,
            WrongFileInUse = fixture.Saved,
            BeforeJoin = highlighted,
        };
        using (var catalog = new Catalog(Path.Combine(dir, "catalog.sqlite")))
            catalog.SaveLobby(prior);
        using var form = new MainForm(true, dir, false);
        PreviewHandles(form);
        form.RefreshQuickPlayers(MenuPhase.Menus, PlayerRosterSnapshot.Empty, null, null, prior);
        form.DiagnosticMonitoringView(new(new(MenuPhase.Menus), new(null, null, "fixture", false), true, 1, 1));
        var grid = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
        var merged = grid.Rows.Cast<DataGridViewRow>().Select(r => r.DataBoundItem).OfType<LobbyVisit>().Single();
        check(
            merged.Id == prior.Id
                && merged.ReplayId == match.Id
                && merged.Sha1 == prior.Sha1
                && merged.WrongFileInUse == fixture.Saved,
            "The matched replay and session can link to a played visit without overwriting its already known hash or wrong-file evidence"
        );
        check(
            merged.BeforeJoin == highlighted,
            "A replay that supplied no listing information preserves the visit’s recorded selection"
        );
    }

    static void CheckRenamedPublisherCopy(string state, Action<bool, string> check)
    {
        string fixtureState = Path.Combine(state, "renamed-publisher");
        var fixture = WriteIdentityFixture(fixtureState);
        string alias = Path.Combine(fixture.Maps, "Fixture publisher backup.w3x");
        File.Move(fixture.OfficialPath, alias);
        string namesake = Path.Combine(
            Directory.CreateDirectory(Path.Combine(fixture.Maps, "Sibling")).FullName,
            IdentityFixture.File
        );
        File.WriteAllText(namesake, "Unrelated same-name fixture");
        string otherAlias = Path.Combine(fixture.Maps, "Fixture other publisher backup.w3x");
        File.WriteAllText(otherAlias, "Second publisher fixture");
        string otherHash = new('5', 64);
        var priorUpload = LobbyWatch.Replays.LegionReplayMaps.Supported.Single(p => p.Version == "11.5-beta2");
        string twin = Path.Combine(fixture.Maps, "Legion_TD_11.5-beta2_Team_OZE~2.w3x");
        File.Copy(fixture.SavedPath, twin);
        using (var catalog = new Catalog(Path.Combine(fixtureState, "catalog.sqlite")))
        {
            catalog.RecordFingerprint(
                FixtureFingerprint(alias, IdentityFixture.OfficialSha1, IdentityFixture.OfficialSha256)
            );
            catalog.RecordFingerprint(FixtureFingerprint(namesake, priorUpload.Sha1, priorUpload.Sha256));
            catalog.RecordFingerprint(FixtureFingerprint(twin, IdentityFixture.OtherSha1, IdentityFixture.OtherSha256));
            catalog.RecordFingerprint(FixtureFingerprint(otherAlias, new string('5', 40), otherHash));
            catalog.SaveLobby(
                new LobbyVisit(
                    "hashless-namesakes",
                    "Fixture recorded game",
                    IdentityFixture.Host,
                    IdentityFixture.MapName,
                    IdentityFixture.Listed,
                    "",
                    "Played",
                    DateTimeOffset.UtcNow
                )
                {
                    CheckedFileInUse = fixture.Saved,
                }
            );
        }
        string publisherFile = Path.Combine(fixtureState, "official-sources.json");
        var publisher = Json.Read<OfficialSnapshot>(File.ReadAllText(publisherFile));
        publisher.Releases.Add(
            publisher.Releases[0] with
            {
                Sha256 = priorUpload.Sha256,
                AssetId = 3,
                Superseded = true,
            }
        );
        publisher.Releases.Add(
            publisher.Releases[0] with
            {
                Name = "Legion_TD_11.6_Team_OZE.w3x",
                Version = "v11.6",
                Sha256 = otherHash,
                AssetId = 2,
            }
        );
        File.WriteAllText(publisherFile, Json.Write(publisher));
        using var form = new MainForm(true, fixtureState, false);
        form.DiagnosticUseFixturePublisher();
        PreviewHandles(form);
        var joined = fixture.Joined(IdentityFixture.OtherSha1);
        form.DiagnosticMonitoringView(joined);
        var doc = form.CurrentEvidencePage();
        check(
            doc.OfType<EvidenceFile>().Single(f => f.Path == namesake) is { StandingIcon: WardIcon.Shield } older
                && older.RelationNote.StartsWith("Official file for ")
                && older.RelationNote != "Verified publisher copy for this release."
                && doc.OfType<EvidenceField>().Single(f => f.Label == "Separate official copy").ReferencePath == alias,
            "A recorded official upload sharing the claimed version and name cannot replace the publisher-listed SHA-256"
        );
        int aliases = doc.FindIndex(b =>
            b is EvidenceHeading { Text: "Verified publisher copy under a different name" }
        );
        int namesakes = doc.FindIndex(b => b is EvidenceHeading { NamesakeSection: true });
        check(
            aliases >= 0
                && namesakes > aliases
                && doc[aliases + 1] is EvidenceFile copy
                && copy.Path == alias
                && copy.Relation == "Verified publisher copy"
                && copy.Sha256 == IdentityFixture.OfficialSha256
                && doc.Skip(namesakes + 1).OfType<EvidenceFile>().Select(f => f.Path).SequenceEqual([namesake])
                && doc.OfType<EvidenceField>()
                    .Any(f => f.Label == "Separate official copy" && f.ReferencePath == alias),
            "A renamed path with the publisher's exact digest has its own card outside same-name results, and an absent indexed path is skipped"
        );
        form.DiagnosticMonitoringView(joined with { Menu = joined.Menu with { MapName = "Legion TD 11.6 Team OZE" } });
        doc = form.CurrentEvidencePage();
        check(
            doc.OfType<EvidenceField>().Any(f => f.Label == "Lists" && f.Value.StartsWith("Legion_TD_11.6"))
                && !doc.OfType<EvidenceField>().Any(f => f.Label == "Separate official copy")
                && !doc.OfType<EvidenceFile>().Any(f => f.Path == alias || f.Path == otherAlias),
            "Competing file-name and map-name releases do not attribute either differently named publisher copy to this lobby"
        );
        File.Delete(alias);
        form.DiagnosticMonitoringView(joined);
        check(
            !form.CurrentEvidencePage().OfType<EvidenceField>().Any(f => f.Label == "Separate official copy"),
            "An indexed publisher alias that no longer exists does not supply a local-copy claim"
        );
        var grid = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
        grid.CurrentCell = grid
            .Rows.Cast<DataGridViewRow>()
            .Single(r => r.DataBoundItem is LobbyVisit { Id: "hashless-namesakes" })
            .Cells[0];
        var history = ((WardEvidence)form.Controls.Find("SelectionEvidence", true).Single()).Document;
        check(
            history.OfType<EvidenceFile>().Single(f => f.Path == twin).Relation == "Identical to the observed file"
                && history.OfType<EvidenceFile>().Single(f => f.Path == namesake).Relation
                    == "Different from the observed file"
                && !history.OfType<EvidenceField>().Any(f => f.Note.Contains("its map cannot be identified")),
            "Without a recorded lobby hash, namesakes compare only with the file observed during the played visit"
        );
    }

    static void CheckDownloadedFileVerdict(string state, Action<bool, string> check)
    {
        var dir = Path.Combine(state, "downloaded-official");
        var (fixture, file) = WriteDownloadedOfficialFixture(dir);
        const string expected = "Older release (Verified)";
        using (var form = new MainForm(true, dir, false))
        {
            PreviewHandles(form);
            var highlighted = fixture.Highlighted(file.Sha1);
            check(
                form.DiagnosticMonitoringView(highlighted).Badge == expected,
                "The selected listing verifies the official bytes before the download"
            );
            var beforeJoin = new SelectedListingEvidence(
                IdentityFixture.Lobby,
                IdentityFixture.Listed,
                file.Sha1,
                highlighted.Highlight.Selection!.ObservedUtc
            );
            var unbound = fixture.Joined("");
            unbound = unbound with
            {
                Menu = unbound.Menu with { Host = "", JoinedListing = null, BeforeJoin = beforeJoin },
            };
            check(
                form.DiagnosticMonitoringView(unbound).Badge == "Lobby map unconfirmed"
                    && form.CurrentEvidencePage()
                        .OfType<EvidenceField>()
                        .Any(f => f.Label == "Selected listing SHA-1" && f.Value == file.Sha1)
                    && form.CurrentEvidencePage()
                        .OfType<EvidenceField>()
                        .Any(f => f.Label == "File comparison" && f.Value == "Awaiting a checked file"),
                "An unbound join shows the preceding selected digest while waiting for a checked file"
            );
            SettleObservedLobbyFileFixture(form, unbound, file);
            var playing = unbound with { Menu = unbound.Menu with { Phase = MenuPhase.Playing } };
            check(
                form.DiagnosticMonitoringView(unbound).Badge == expected
                    && form.DiagnosticMonitoringView(playing).Badge == expected,
                "The current lobby and game use the verified downloaded file when the host hash was lost"
            );
            check(
                form.CurrentEvidencePage()
                    .OfType<EvidenceField>()
                    .Any(f => f.Label == "File comparison" && f.Value == "Matches the selected listing’s SHA-1"),
                "The checked file can match the selected digest while the joined listing remains unconfirmed"
            );
            var grid = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
            var visit = grid
                .Rows.Cast<DataGridViewRow>()
                .Select(r => r.DataBoundItem)
                .OfType<LobbyVisit>()
                .Single(v => v.Stage == "Played");
            check(
                visit.Sha1 == ""
                    && visit.BeforeJoin == beforeJoin
                    && visit.CheckedFileInUse == file
                    && form.StateFor(visit).Verdict == expected,
                "History identifies the played file and retains the preceding selection without inventing a joined-lobby digest"
            );
            using var catalog = new Catalog(Path.Combine(dir, "catalog.sqlite"));
            catalog.SaveLobby(visit);
        }
        using var opened = new MainForm(true, dir, false);
        PreviewHandles(opened);
        var history = (DataGridView)opened.Controls.Find("RecentLobbies", true).Single();
        history.CurrentCell = history
            .Rows.Cast<DataGridViewRow>()
            .Single(r => r.DataBoundItem is LobbyVisit { Stage: "Played" })
            .Cells[0];
        var details = (WardEvidence)opened.Controls.Find("SelectionEvidence", true).Single();
        check(
            details.Document.OfType<EvidenceBadge>().First().Text == expected
                && details.Document.OfType<EvidenceFile>().First().Path == file.Path
                && details
                    .Document.OfType<EvidenceCheck>()
                    .Any(c => c.State == WardIcon.Check && c.Label == "Catalog" && c.Value.Contains("Team OZE"))
                && details
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "Lobby SHA-1" && f.Value == "Unconfirmed")
                && new[] { details.PlainText(), opened.DiagnosticRawEvidence }.All(text =>
                    text.Contains("Selected listing SHA-1: " + file.Sha1)
                    && text.Contains("Matches the selected listing’s SHA-1")
                    && text.Contains(expected)
                ),
            "Reopened Played Details, clipboard and raw evidence distinguish the selected listing from the checked file"
        );
        opened.DiagnosticSaveScan(
            file.Sha256,
            file.Sha1,
            ScanVerdict.PartialNoKnownSignatureMatch,
            "partial_unreadable_members",
            "Checked file report"
        );
        bool expectedCoverage = !details.Document.OfType<EvidenceField>().Any(f => f.Label == "Coverage");
        check(
            expectedCoverage
                && details
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "Lobby SHA-1" && f.Value == "Unconfirmed"),
            "saved file evidence stays separate from an unconfirmed lobby hash"
        );
        var saved = (LobbyVisit)history.CurrentRow!.DataBoundItem!;
        void ShowVisit(LobbyVisit value)
        {
            opened.DiagnosticLobbyArrives(value);
            history.CurrentCell = history
                .Rows.Cast<DataGridViewRow>()
                .Single(r => r.DataBoundItem is LobbyVisit v && v.Id == value.Id)
                .Cells[0];
        }
        ShowVisit(
            saved with
            {
                Id = "different-selection",
                BeforeJoin = saved.BeforeJoin! with { Sha1 = IdentityFixture.OtherSha1 },
            }
        );
        check(
            details.Document.OfType<EvidenceBadge>().First().Text == expected
                && details
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "File comparison" && f.Value == "Differs from the selected listing’s SHA-1")
                && !details.Document.OfType<EvidenceBadge>().Any(b => b.Flag == MapFlags.NotTheAdvertisedFile),
            "A different selected digest changes only the comparison, leaving the checked file’s official verdict intact"
        );
        foreach (var prior in new[] { null, saved.BeforeJoin! with { Sha1 = "invalid" } })
        {
            ShowVisit(saved with { Id = prior == null ? "older-visit" : "unreadable-selection", BeforeJoin = prior });
            check(
                details.Document.OfType<EvidenceField>().Any(f => f.Label == "Lobby SHA-1" && f.Value == "Unconfirmed")
                    && !details.Document.OfType<EvidenceField>().Any(f => f.Label == "Selected listing SHA-1")
                    && details.Document.OfType<EvidenceFile>().First().Sha256 == file.Sha256,
                "An older or malformed record can show the checked file without inventing a selected digest"
            );
        }
    }

    static void CheckObservedLobbyFile(string state, Action<bool, string> check)
    {
        string fixtureState = Path.Combine(state, "observed-map-file");
        var (fixture, observed, copy) = WriteObservedLobbyFileFixture(fixtureState);
        using (var catalog = new Catalog(Path.Combine(fixtureState, "catalog.sqlite")))
        {
            foreach (bool renamed in new[] { false, true })
            {
                var visits = new LobbyVisits();
                string oldSha = renamed ? observed.Sha1 : "";
                var joined = fixture.Joined(oldSha);
                var past = DateTimeOffset.UtcNow.AddSeconds(-4);
                visits.Observe(joined, true, past);
                visits.RecordCheckedFile(
                    joined,
                    MapIdentityReport.Resolve(catalog, fixture.Maps, IdentityFixture.Listed, oldSha, inUse: observed)
                );
                if (renamed)
                    visits.Observe(
                        joined with
                        {
                            Menu = joined.Menu with { Phase = MenuPhase.Playing },
                        },
                        true,
                        past.AddSeconds(1)
                    );
                var prior = visits.All.Single();
                var highlight = fixture.Highlighted(observed.Sha1, renamed ? "Fixture renamed lobby" : null);
                var returned = DateTimeOffset.UtcNow;
                visits.Observe(highlight, true, returned);
                var finished = renamed ? prior with { ObservedEndUtc = returned } : prior;
                var selected = visits.All.Single(v => v.Stage == "Selected");
                check(
                    prior.Stage == (renamed ? "Played" : "Joined")
                        && prior.CheckedFileInUse == observed
                        && visits.All.Count == 2
                        && visits.All.Single(v => v.Id == prior.Id) == finished
                        && selected.Id != prior.Id
                        && selected.Sha1 == observed.Sha1
                        && selected.CheckedFileInUse == null
                        && selected.WrongFileInUse == null,
                    renamed
                        ? "A changed listing name starts new selection evidence without replacing the Played visit"
                        : "A newly available advertised hash starts new selection evidence without replacing the unbound Joined visit"
                );
                visits.Observe(
                    joined with
                    {
                        Menu = joined.Menu with
                        {
                            LobbyStay = joined.Menu.LobbyStay + 1,
                            LobbyName = selected.LobbyName,
                            LobbySha1 = selected.Sha1,
                            JoinedListing = highlight.Highlight.Selection!.Listing,
                        },
                    },
                    true,
                    DateTimeOffset.UtcNow
                );
                check(
                    visits.All.Count == 2
                        && visits.All.Single(v => v.Id == prior.Id) == finished
                        && visits.All.Single(v => v.Id == selected.Id)
                            is { Stage: "Joined", CheckedFileInUse: null, WrongFileInUse: null },
                    "The next actual stay promotes the fresh selection under its own ID with no prior file evidence"
                );
            }
        }
        var activity = new MapActivity(
            MapActivityKind.Lobby,
            "fixture-stay",
            observed.Path,
            "Fixture",
            "",
            "",
            true,
            false
        );
        using (var aliasForm = new MainForm(true, fixtureState, false))
        {
            PreviewHandles(aliasForm);
            var view = fixture.Joined(observed.Sha1);
            view = view with { Menu = view.Menu with { MapFile = copy.Path } };
            aliasForm.DiagnosticMonitoringView(view);
            aliasForm.DiagnosticDiscoveryHandle(new(observed.Path, 1, observed.Identity));
            var limit = Environment.TickCount64 + 6000;
            while (aliasForm.DiagnosticWork.Hashing && Environment.TickCount64 < limit)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            aliasForm.DiagnosticMonitoringView(view);
            var aliasGrid = (DataGridView)aliasForm.Controls.Find("RecentLobbies", true).Single();
            var visit = aliasGrid
                .Rows.Cast<DataGridViewRow>()
                .Select(r => r.DataBoundItem)
                .OfType<LobbyVisit>()
                .Single();
            check(
                visit.CheckedFileInUse == observed,
                "a complete verified handle selects the exact saved copy even when the lobby reports its identical alias"
            );
        }
        var third = observed with { Path = Path.Combine(fixture.Maps, "Third fixture path.w3x") };
        OpenMap Held(FileFingerprint file) => new(file.Path, 1, file.Identity);
        OpenMap[] bothHeld = [Held(copy), Held(observed)];
        var thirdSelected = activity with { MapFile = third.Path };
        check(
            MainForm.ObservedLobbyFile(activity, fixture.Maps, [copy, observed], bothHeld) == observed
                && MainForm.ObservedLobbyFile(
                    activity with
                    {
                        HostNamed = true,
                    },
                    fixture.Maps,
                    [copy, observed],
                    bothHeld
                ) == null
                && MainForm.ObservedLobbyFile(thirdSelected, fixture.Maps, [copy, observed, third], bothHeld) == null
                && MainForm.ObservedLobbyFile(thirdSelected, fixture.Maps, [third], []) == third,
            "A settled path disambiguates multiple checked handles only when it matches one of them, and can stand alone without a handle"
        );
        var hostNamed = activity with { HostNamed = true, AdvertisedSha1 = observed.Sha1 };
        check(
            MainForm.ObservedLobbyFile(hostNamed, fixture.Maps, [observed], bothHeld) == null
                && MainForm.ObservedLobbyFile(hostNamed, fixture.Maps, [observed], [Held(observed)]) == observed
                && MainForm.ObservedLobbyFile(
                    hostNamed,
                    fixture.Maps,
                    [observed],
                    [Held(observed) with { Identity = "replacement" }]
                ) == null
                && MainForm.ObservedLobbyFile(
                    hostNamed with
                    {
                        AdvertisedSha1 = "",
                    },
                    fixture.Maps,
                    [observed],
                    [Held(observed)]
                ) == null,
            "A host-named file needs a sole handle with the checked identity and the advertised hash; an unchecked second handle prevents selection"
        );
        using (var form = new MainForm(true, fixtureState, false))
        {
            PreviewHandles(form);
            var joined = fixture.Joined(observed.Sha1);
            form.DiagnosticMonitoringView(joined);
            var before = form.CurrentEvidencePage().OfType<EvidenceFile>().ToArray();
            check(
                before[0].Relation == "Matches the lobby, differs from the official release"
                    && before.All(f => f.Relation != "Observed in use by Warcraft III"),
                "An indexed match and a game-nominated path do not prove use before the same-stay check"
            );
            SettleObservedLobbyFileFixture(form, joined, observed);
            var after = form.CurrentEvidencePage().OfType<EvidenceFile>().ToArray();
            check(
                after[0]
                    is {
                        Relation: "Observed in use by Warcraft III",
                        RelationNote: "Matches the lobby, differs from the official release."
                    }
                    && after[0].Path == observed.Path
                    && after[0].Sha1 == observed.Sha1
                    && after[0].Sha256 == observed.Sha256
                    && after.Count(f =>
                        f.Path == copy.Path && f.Relation == "Matches the lobby, differs from the official release"
                    ) == 1
                    && after.Count(f => f.Path == observed.Path) == 1,
                "The first card identifies exactly the observed settled file, leaving the identical copy as a match only"
            );
            form.DiagnosticMonitoringView(fixture.Joined(observed.Sha1, MenuPhase.Playing));
            check(
                form.CurrentEvidencePage().OfType<EvidenceHeading>().Any(h => h.Text == "This game's map file"),
                "Current evidence uses the game heading while playing"
            );
            var playedGrid = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
            var played = playedGrid
                .Rows.Cast<DataGridViewRow>()
                .Select(r => r.DataBoundItem)
                .OfType<LobbyVisit>()
                .Single(v => v.Stage == "Played");
            check(
                played.CheckedFileInUse == observed,
                "The played visit retains the settled file checked during its stay"
            );
            var leaving = DateTimeOffset.UtcNow;
            form.DiagnosticMonitoringView(fixture.Highlighted(""));
            var finished = playedGrid
                .Rows.Cast<DataGridViewRow>()
                .Select(r => r.DataBoundItem)
                .OfType<LobbyVisit>()
                .Single(v => v.Id == played.Id);
            check(
                finished.ObservedEndUtc is { } ended
                    && ended >= leaving
                    && ended <= DateTimeOffset.UtcNow
                    && finished == played with { ObservedEndUtc = ended }
                    && !form.CurrentEvidencePage()
                        .OfType<EvidenceFile>()
                        .Any(f => f.Relation == "Observed in use by Warcraft III"),
                "An unbound highlight retains the prior visit as history without claiming its file for the selection"
            );
            // Preview forms do not write visits to disk. Save the actual row for the reload check.
            using var catalog = new Catalog(Path.Combine(fixtureState, "catalog.sqlite"));
            catalog.SaveLobby(finished);
        }
        File.Delete(observed.Path);
        File.Delete(copy.Path);
        using (var catalog = new Catalog(Path.Combine(fixtureState, "catalog.sqlite")))
        {
            MapIdentityReport Report(string sha, FileFingerprint used) =>
                MapIdentityReport.Resolve(catalog, fixture.Maps, IdentityFixture.Listed, sha, inUse: used);
            var moved = Report(observed.Sha1, observed);
            check(
                moved is { Match: null, SameHash.Count: 0 }
                    && moved.AdvertisedFingerprint == observed
                    && moved.AdvertisedSha256Text == observed.Sha256 + " (from the recorded file in use)"
                    && Report("", observed).AdvertisedFingerprint == null
                    && Report(new string('e', 40), observed).AdvertisedFingerprint == null
                    && Report(observed.Sha1, observed with { Sha256 = new string('e', 64) })
                        is { Ambiguous: true, AdvertisedFingerprint: null },
                "A removed checked file can supply the recorded digest only for a bound and unambiguous match"
            );
        }
        using var reopened = new MainForm(true, fixtureState, false);
        PreviewHandles(reopened);
        var grid = (DataGridView)reopened.Controls.Find("RecentLobbies", true).Single();
        grid.CurrentCell = grid
            .Rows.Cast<DataGridViewRow>()
            .Single(r => r.DataBoundItem is LobbyVisit { Stage: "Played" })
            .Cells[0];
        var evidence = (WardEvidence)reopened.Controls.Find("SelectionEvidence", true).Single();
        check(
            evidence.Document.OfType<EvidenceHeading>().Any(h => h.Text == "This game's map file")
                && evidence.Document.OfType<EvidenceFile>().First()
                    is { Relation: "Observed in use by Warcraft III", Path: var path }
                && path == observed.Path
                && evidence
                    .Document.OfType<EvidenceField>()
                    .Any(f =>
                        f.Label == "SHA-256" && f.Value == observed.Sha256 && f.Note == "From the recorded file in use."
                    )
                && evidence.PlainText().Contains(observed.Path)
                && evidence.PlainText().Contains("SHA-256: " + observed.Sha256)
                && reopened.DiagnosticRawEvidence.Contains("File observed in use during this visit")
                && reopened.DiagnosticRawEvidence.Contains(
                    "SHA-256: " + observed.Sha256 + " (from the recorded file in use)"
                ),
            "Reopened Played Details, copy text and Raw text preserve the checked path and digest after its local copies disappear"
        );
    }
}
