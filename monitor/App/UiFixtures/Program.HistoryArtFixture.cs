using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    const string ArtOwner = "SampleWillow#8941";

    static void AddHistoryNamesake(Catalog catalog, IdentityFixture fixture)
    {
        var archive = Directory.CreateDirectory(Path.Combine(fixture.Maps, "Archive"));
        string path = Path.Combine(archive.FullName, IdentityFixture.File);
        File.Copy(fixture.SavedPath, path);
        catalog.RecordFingerprint(FixtureFingerprint(path, IdentityFixture.OtherSha1, IdentityFixture.OtherSha256));
    }

    static void WriteHistoryArtFixture(string state)
    {
        var fixture = WriteIdentityFixture(state);
        var settings = new SettingsStore(Path.Combine(state, "settings.json"));
        var options = settings.Load().Value;
        options.Presentation.OnlyLatestSelected = false;
        settings.Save(options);
        var end = DateTimeOffset.Now.Date.AddHours(18);
        var history = new MatchHistoryStore(Path.Combine(state, "match-history.json"));
        history.SavePreferences(new() { OwnBattleTag = ArtOwner });
        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        AddHistoryNamesake(catalog, fixture);
        RecordedMatch Game(char key, string name, int minutes, int winner)
        {
            string id = new(key, 64);
            DateTimeOffset saved = end.AddMinutes(minutes);
            var match = new RecordedMatch(
                id,
                id,
                name + ".w3g",
                saved,
                saved,
                IdentityFixture.MapName,
                IdentityFixture.OfficialSha1,
                "Sample pool",
                "",
                24 * 60_000,
                true,
                "Sample teams",
                [
                    new(ArtOwner, 1, 0, 0, null, null, null, null, false),
                    new(IdentityFixture.Host, 2, 1, 1, null, null, null, null, false),
                ],
                winner,
                "Sample replay ending"
            )
            {
                ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
                MapFile = IdentityFixture.Listed,
                Host = IdentityFixture.Host,
                LobbyName = name,
            };
            catalog.SaveLobby(
                new(id, name, match.Host, match.MapName, match.MapFile, match.MapSha1, "Played", saved)
                {
                    ReplayId = id,
                    ReplaySavedUtc = saved,
                    ObservedStartUtc = saved.AddMinutes(-24),
                    ObservedEndUtc = saved,
                }
            );
            return match;
        }
        history.Import([Game('a', "West gate • 4v4", 0, 0), Game('b', "Evening rematch", -35, 1)]);
        history.ReviewMap(IdentityFixture.OfficialSha1, false);
        catalog.SaveLobby(
            new LobbyVisit(
                "wrong-file",
                "File mismatch",
                IdentityFixture.Host,
                IdentityFixture.MapName,
                IdentityFixture.Listed,
                IdentityFixture.OfficialSha1,
                "Played",
                end.AddMinutes(-50)
            )
            {
                WrongFileInUse = fixture.Saved,
            }
        );
        void Visit(string id, string name, string map, string file, string sha, string stage, int minutes) =>
            catalog.SaveLobby(new(id, name, IdentityFixture.Host, map, file, sha, stage, end.AddMinutes(minutes)));
        string tower = Path.Combine(fixture.Maps, "TowerSurvivorsv1.95.w3x");
        File.WriteAllText(tower, "Synthetic tower release fixture");
        const string towerSha = "29813c6e43bdc0613982320528262ec930794d5f";
        catalog.RecordFingerprint(
            FixtureFingerprint(tower, towerSha, "65ad73fb1d6b6d44d00a0dadb526691af7ecda8e6e387051b1753ed8c0a87925")
        );
        Visit("tower", "Survive the night", "Tower Survivors 1.95", tower, towerSha, "Joined", -60);
        Visit(
            "fork",
            "Endless waves",
            "Endless Ascension 3.4",
            "TowerSurvivors-EndlessAscension-v3.4.w3x",
            "97c1ae9e90c0c0ca82e8eba8e8e708876d1d10ac",
            "Selected",
            -90
        );
        Visit(
            "rift",
            "One more round",
            IdentityFixture.MapName,
            IdentityFixture.File,
            IdentityFixture.OtherSha1,
            "Joined",
            -120
        );
        Visit(
            "seal",
            "Survival • open slots",
            "Tower Survivors 2.0",
            "TowerSurvivorsv2.0.w3x",
            "b365186f858e016f5af72a40846c52ca0ae15bad",
            "Selected",
            -150
        );
        Visit("chart", "River crossing", "Highland Pass", "HighlandPass.w3x", "", "Selected", -180);
    }

    static void CheckHistoryArtFixture(MainForm form, Action<bool, string> check)
    {
        var grid = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
        var playedRow = grid
            .Rows.Cast<DataGridViewRow>()
            .First(r => r.DataBoundItem is LobbyVisit { ReplayId.Length: > 0 });
        grid.CurrentCell = playedRow.Cells[0];
        var played = (LobbyVisit)playedRow.DataBoundItem!;
        form.RefreshQuickPlayers(MenuPhase.Menus, PlayerRosterSnapshot.Empty, null, null, played);
        form.DiagnosticMonitoringView(new(new(MenuPhase.Menus), new(null, null, "fixture", false), true, 1, 1));
        var cards = grid
            .Rows.Cast<DataGridViewRow>()
            .ToDictionary(
                r => ((LobbyVisit)r.DataBoundItem!).Id,
                r => form.DiagnosticLobbyCard((LobbyVisit)r.DataBoundItem!)
            );
        var win = cards[new string('a', 64)];
        var loss = cards[new string('b', 64)];
        var details = (WardEvidence)form.Controls.Find("SelectionEvidence", true).Single();
        check(
            win.State.Flags == (MapFlags.SameNameDifferentFile | MapFlags.OlderRelease)
                && win.Warning == MapFlags.OlderRelease
                && details.Document.OfType<EvidenceBadge>().Count(b => b.Text == "Older release (Verified)") == 1
                && !details.Document.OfType<EvidenceBadge>().Any(b => b.Flag == MapFlags.OlderRelease)
                && details.Document.OfType<EvidenceBadge>().Any(b => b.Flag == MapFlags.SameNameDifferentFile)
                && details.Document.OfType<EvidenceFile>().Any(f => f.Sha256 == IdentityFixture.OtherSha256)
                && cards["wrong-file"].Warning == MapFlags.NotTheAdvertisedFile,
            "saved official games show release age, keep local namesakes in Details and show a confirmed wrong file on its own card"
        );
        check(
            win.Result == PlayerMatchResult.Win
                && loss.Result == PlayerMatchResult.Loss
                && win.HelpText.Contains("Your result: Win")
                && loss.HelpText.Contains("Your result: Loss")
                && LobbyCardArt.For(win.State) == new LobbyCardArt(HistoryPlate.Fortress, "LEGION TD")
                && LobbyCardArt.For(loss.State) == LobbyCardArt.For(win.State),
            "played results use the owner's linked match and preserve the verified map art"
        );
        foreach (
            var (id, plate) in new[]
            {
                ("tower", HistoryPlate.Tower),
                ("fork", HistoryPlate.Variant),
                ("rift", HistoryPlate.Review),
                ("seal", HistoryPlate.BrokenSeal),
                ("chart", HistoryPlate.Unidentified),
            }
        )
            check(
                cards[id].Result == null && LobbyCardArt.For(cards[id].State).Plate == plate,
                "history engraving for " + id
            );
        check(
            LobbyCardArt.For(win.State with { LocalBytes = false }).Plate == HistoryPlate.Unidentified
                && LobbyCardArt.For(win.State with { Flags = MapFlags.NotTheAdvertisedFile }).Plate
                    == HistoryPlate.Mismatch
                && LobbyCardArt.For(win.State with { PublisherFamily = "" }).Plate == HistoryPlate.Unidentified,
            "official lettering requires a checked publisher release and yields to wrong-file evidence"
        );
        CheckBadgePaint(win, cards["seal"], details, check);
        CheckMonitorResize(form, check);
        CheckSharedPainters(check);
    }

    static void CheckSharedPainters(Action<bool, string> check)
    {
        // Cells share a Graphics. Painting only the next cell must be equivalent
        // to painting it after a rounded badge or player avatar.
        using var row = new Bitmap(200, 40);
        using var g = Graphics.FromImage(row);
        var smoothing = g.SmoothingMode;
        WardChip.Draw(g, new(Point.Empty, row.Size), "Trusted release", WardIcon.Check, AppTheme.Good, 96);
        check(g.SmoothingMode == smoothing, "A badge preserves the next cell's drawing mode");
        WardRosterPaint.Avatar(g, "SampleBirch", new(0, 0, 32, 32));
        check(g.SmoothingMode == smoothing, "An avatar preserves the next cell's drawing mode");

        using var icon = new WardSymbol { Size = new(40, 40) };
        PreviewHandles(icon);
        bool redrawn = false;
        icon.Invalidated += (_, e) => redrawn |= e.InvalidRect.Contains(icon.ClientRectangle);
        icon.Size = new(44, 42);
        check(redrawn, "Growing a centered emblem clears the whole previous drawing");
    }

    static void CheckBadgePaint(LobbyCard card, LobbyCard cheat, WardEvidence details, Action<bool, string> check)
    {
        // Sample the straight border and the empty padding beside it. Checking
        // only the ink would also accept a solid badge or a missing outline.
        var chips = new List<Rectangle>();
        var paints = new List<string>();
        var previous = WardChip.ObservePaint;
        using var row = new Bitmap(620, 62);
        using var warning = new Bitmap(row.Width, row.Height);
        using var page = new Bitmap(details.Width, details.Height);
        using var filePage = new Bitmap(details.Width, details.Height);
        var fileImage = page;
        try
        {
            string area = "History";
            WardChip.ObservePaint = (flag, _, box, _) =>
            {
                if (flag != MapFlags.None)
                    return;
                chips.Add(box);
                paints.Add($"{area} at {box}");
            };
            using (var g = Graphics.FromImage(row))
                card.Draw(g, new(Point.Empty, row.Size), 96, true);
            area = "Details";
            details.DrawToBitmap(page, new(Point.Empty, page.Size));
            // The evidence control paints only the visible portion of its document,
            // even for DrawToBitmap. Bring the copy into view to sample its outline.
            if (chips.Count == 2 && details.Parent is WardScrollPanel scroll)
            {
                var initial = scroll.AutoScrollPosition;
                try
                {
                    var file = details.Controls.Find("ToggleFileEvidence", false).First();
                    scroll.AutoScrollPosition = new(0, Math.Max(0, file.Top - WardChip.Px(40, details.DeviceDpi)));
                    area = "File";
                    fileImage = filePage;
                    details.DrawToBitmap(filePage, new(Point.Empty, filePage.Size));
                }
                finally
                {
                    scroll.AutoScrollPosition = new(-initial.X, -initial.Y);
                }
            }
            area = "Known cheat";
            using (var g = Graphics.FromImage(warning))
                cheat.Draw(g, new(Point.Empty, warning.Size), 96, false);
        }
        finally
        {
            WardChip.ObservePaint = previous;
        }
        bool Outlined(Bitmap image, Rectangle box, Color accent)
        {
            int y = box.Top + box.Height / 2;
            var edge = image.GetPixel(box.Left, y);
            var inside = image.GetPixel(box.Left + 3, y);
            paints.Add($"edge {edge.Name}, inside {inside.Name}, expected {accent.Name}");
            return edge.ToArgb() == accent.ToArgb() && inside.GetBrightness() < .3f;
        }
        Color older = Color.FromArgb(112, 202, 150);
        check(
            chips.Count == 4
                && Outlined(row, chips[0], older)
                && Outlined(page, chips[1], older)
                && Outlined(fileImage, chips[2], older),
            "History and both Details badges have the same muted green outline and dark center. "
                + $"Details {details.Bounds} inside {details.Parent?.ClientSize}. "
                + string.Join(" | ", paints)
        );
        check(
            chips.Count == 4 && Outlined(warning, chips[3], AppTheme.Danger),
            "Known cheat uses the red History outline"
        );
        check(
            details.DiagnosticHeaderRepaint(),
            "Details repaints the same header edge when only one pixel column is exposed"
        );
    }

    static void CheckMonitorResize(MainForm form, Action<bool, string> check)
    {
        // A fresh PrintWindow can hide stale corners. Check the damage requested
        // during each resize, before the walkthrough asks for a full repaint.
        var split = (WardSplit)form.Controls.Find("MonitorSplit", true).Single();
        var frames = split
            .Controls.Cast<Control>()
            .Append(Descendants(form).OfType<WardSearchFrame>().First())
            .ToArray();
        var redrawn = new HashSet<Control>();
        void Invalidated(object? sender, InvalidateEventArgs e)
        {
            if (sender is Control c && e.InvalidRect.Contains(c.ClientRectangle))
                redrawn.Add(c);
        }
        foreach (var frame in frames)
            frame.Invalidated += Invalidated;
        var size = form.Size;
        try
        {
            foreach (int offset in new[] { -8, -4, 0 })
            {
                redrawn.Clear();
                var before = frames.ToDictionary(c => c, c => c.Size);
                form.Size = size + new Size(offset, offset);
                foreach (var frame in frames)
                    check(
                        frame.Size != before[frame] && redrawn.Contains(frame),
                        $"Resizing redraws the entire {frame.GetType().Name} {frame.Name} at {frame.Size}"
                    );
            }
        }
        finally
        {
            foreach (var frame in frames)
                frame.Invalidated -= Invalidated;
        }
    }
}

internal sealed partial class WardEvidence
{
    internal bool DiagnosticHeaderRepaint()
    {
        var header = items[0].Bounds;
        using var image = new Bitmap(Width, Height);
        using var g = Graphics.FromImage(image);
        var smoothing = g.SmoothingMode;
        using var full = new PaintEventArgs(g, ClientRectangle);
        OnPaint(full);
        if (g.SmoothingMode != smoothing)
            return false;
        int y = header.Top + header.Height / 2;
        // Test both sides of the exclusive right edge. An outline that extends
        // past its item's bounds can vanish when Windows exposes just that column.
        foreach (int x in new[] { header.Right - 1, header.Right })
        {
            var expected = image.GetPixel(x, y);
            using var strip = new PaintEventArgs(g, new(x, 0, 1, Height));
            g.SetClip(strip.ClipRectangle);
            OnPaint(strip);
            if (image.GetPixel(x, y) != expected)
                return false;
        }
        return true;
    }
}
