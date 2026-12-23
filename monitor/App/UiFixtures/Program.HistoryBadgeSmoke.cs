using LobbyWatch;

internal static partial class Program
{
    static void CheckHistoryVerdictBadges(string state, Action<bool, string> assert)
    {
        string scratch = Path.Combine(state, "history-verdict-badges");
        var fixture = WriteIdentityFixture(scratch, cheat: true);
        string advertisedSha1 = new('4', 40),
            advertisedSha256 = new('4', 64);
        using (var catalog = new Catalog(Path.Combine(scratch, "catalog.sqlite")))
        {
            AddHistoryNamesake(catalog, fixture);
            catalog.Import(new(1, [new(advertisedSha256, "Fixture advertised cheat", "1", "fixture", "known_cheat")]));
            catalog.RecordFingerprint(
                new(
                    Path.Combine(fixture.Maps, "Missing fixture.w3x"),
                    advertisedSha256,
                    30,
                    100,
                    "fixture-advertised",
                    advertisedSha1,
                    200
                )
            );
        }
        using var form = new MainForm(true, scratch, false);
        // Exercise the full-width official badges at every DPI. The bundled
        // catalog would replace them with the shorter older-release badges.
        form.DiagnosticUseFixturePublisher();
        LobbyCard Card(string hash, FileFingerprint? wrong = null)
        {
            var visit = new LobbyVisit(
                "history-badge-fixture",
                "Fixture badge lobby",
                IdentityFixture.Host,
                IdentityFixture.MapName,
                IdentityFixture.Listed,
                hash,
                "Played",
                DateTimeOffset.UtcNow
            )
            {
                WrongFileInUse = wrong,
            };
            return LobbyCard.From(visit, form.StateFor(visit), null, false, DateTime.Today);
        }

        void HasChip(LobbyCard card, string text, WardIcon icon, MapFlags paintedFlag)
        {
            const int dpi = 96;
            var cell = new Rectangle(0, 0, 560, 68);
            var chip = card.Measure(cell, dpi).Warning;
            var paints = new List<MapFlags>();
            using var bitmap = new Bitmap(cell.Width, cell.Height);
            using var graphics = Graphics.FromImage(bitmap);
            var previous = WardChip.ObservePaint;
            WardChip.ObservePaint = (flag, _, _, _) => paints.Add(flag);
            try
            {
                card.Draw(graphics, cell, dpi, false);
            }
            finally
            {
                WardChip.ObservePaint = previous;
            }
            assert(
                chip.Width == WardChip.Width(text, icon, dpi, paintedFlag, compact: true)
                    && chip.Width < WardChip.Width(text, icon, dpi, paintedFlag)
                    && WardChip.Height(dpi, true) < WardChip.Height(dpi)
                    && paints.SequenceEqual([paintedFlag]),
                $"history paints the compact {text} chip (width {chip.Width}, painted flags {string.Join(", ", paints)})"
            );
        }

        foreach (var (hash, scope) in new[] { (IdentityFixture.OtherSha1, "Verified"), (advertisedSha1, "Advertised") })
        {
            var cheat = Card(hash);
            assert(
                cheat.State.Flags.HasFlag(MapFlags.OfficialNameDifferentHash)
                    && cheat.State.Ink == AppTheme.Danger
                    && cheat.HelpText.Contains("Known cheat (" + scope + ")")
                    && cheat.HelpText.Contains(MapFlagText.OfficialName),
                "known-cheat history help retains its " + scope.ToLowerInvariant() + " scope and the publisher warning"
            );
            HasChip(cheat, "Known cheat", WardIcon.Warning, MapFlags.None);
        }
        var suspicious = Card(new string('7', 40));
        assert(
            suspicious.State.Flags.HasFlag(MapFlags.OfficialNameDifferentHash)
                && suspicious.State.Ink == AppTheme.FakeMap
                && suspicious.HelpText.Contains(MapFlagText.OfficialName),
            "unknown map retains its publisher warning in history help"
        );
        HasChip(suspicious, MapFlagText.Fraudulent, WardIcon.Warning, MapFlags.None);
        var crowded = suspicious with
        {
            Title = new string('T', 60),
            Map = new string('M', 60),
            Host = LobbyCard.Player(new string('H', 48) + "#12345", null, false, false, false),
            When = "Played @ Dec 8 · 23:35 -08:00 – Dec 9 · 00:20 -08:00",
            Result = PlayerMatchResult.Loss,
        };
        var narrow = crowded.Measure(new(0, 0, 480, 62), 96);
        assert(
            narrow.Title.Width >= 112
                && narrow.Map.Width >= 88
                && narrow.Warning.Width == WardChip.Width(MapFlagText.Fraudulent, WardIcon.Warning, 96, compact: true)
                && narrow.Map.Right < narrow.Warning.Left
                && narrow.Warning.Right < narrow.Stage.Left
                && narrow.Title.Right < narrow.Result.Left
                && narrow.Result.Right < narrow.Host.Left,
            "a long host and overnight timestamp leave the names, verdict and result their own space at minimum width"
        );
        var classified = suspicious with
        {
            State = suspicious.State with { Suspicious = false, Verdict = "Partly scanned" },
        };
        HasChip(classified, MapFlagText.Fraudulent, WardIcon.Warning, MapFlags.None);
        var wrongFile = new FileFingerprint(
            fixture.OfficialPath,
            IdentityFixture.OfficialSha256,
            38,
            100,
            "fixture-wrong-file",
            IdentityFixture.OfficialSha1,
            200
        );
        var wrong = Card(IdentityFixture.OtherSha1, wrongFile);
        HasChip(
            wrong,
            MapFlagText.Headline(MapFlags.NotTheAdvertisedFile),
            WardFlagIcons.For(MapFlags.NotTheAdvertisedFile),
            MapFlags.NotTheAdvertisedFile
        );
        assert(
            wrong.HelpText.Contains("Wrong file in use\r\nLobby hash: Known cheat (Verified)")
                && wrong.HelpText.Contains(MapFlagText.NotAdvertised),
            "the wrong-file chip takes priority while help retains the lobby verdict"
        );
        var official = Card(IdentityFixture.OfficialSha1);
        assert(
            official.State.Flags == MapFlags.SameNameDifferentFile
                && official.Warning == MapFlags.None
                && !official.HelpText.Contains(MapFlagText.SameName)
                && official.HelpText.Contains("Official release (Verified)"),
            "the history card shows the verified verdict while the same-name evidence remains available to Details"
        );
        HasChip(official, "Official release (Verified)", WardIcon.Shield, MapFlags.None);
        var wrongOfficial = Card(IdentityFixture.OfficialSha1, fixture.Saved);
        HasChip(
            wrongOfficial,
            MapFlagText.Headline(MapFlags.NotTheAdvertisedFile),
            WardIcon.Warning,
            MapFlags.NotTheAdvertisedFile
        );
        var timed = wrongOfficial with { When = "Joined @ 18:56", Map = new string('M', 80) };
        var box = timed.Measure(new(0, 0, 340, 62), 96);
        assert(
            box.Stage.Width
                >= TextRenderer
                    .MeasureText(
                        timed.When,
                        AppTheme.Small,
                        Size.Empty,
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine
                    )
                    .Width
                && box.Warning.Right <= box.Stage.Left,
            "A long map leaves room for the full join time next to the warning"
        );
        var advertisedOfficial = Card(
            LobbyWatch.Replays.LegionReplayMaps.Supported.Single(p => p.Version == "11.5-beta2").Sha1
        );
        HasChip(advertisedOfficial, "Official release (Advertised)", WardIcon.Shield, MapFlags.None);
        var longMap = advertisedOfficial with
        {
            Map = "Legion_TD_11.5-beta2_Team_OZE_with_a_long_filename.w3x",
            When = "Joined @ 21:27",
        };
        foreach (int scale in new[] { 96, 120, 144, 192 })
        {
            var pane = longMap.Measure(
                new(0, 0, WardChip.Px(304, scale), LobbyCard.RowHeight(WardChip.Px(304, scale), scale)),
                scale
            );
            assert(
                pane.Map.Width >= WardChip.Px(135, scale)
                    && pane.Map.Right < pane.Stage.Left
                    && pane.Warning.Width
                        >= WardChip.Width("Official release (Advertised)", WardIcon.Shield, scale, compact: true)
                    && pane.Warning.Top >= pane.Stage.Bottom
                    && pane.Warning.Bottom <= pane.Card.Bottom,
                $"a narrow History card keeps map, time and full verdict on separate lines at {scale} DPI"
            );
        }
        var highlighted = longMap with { When = "Highlighted @ 21:27" };
        var atLimit = highlighted.Measure(new(0, 0, LobbyCard.MinimumPaneWidth(96) - 47, 82), 96);
        assert(
            atLimit.Map.Width >= 135
                && atLimit.Stage.Width
                    >= TextRenderer
                        .MeasureText(
                            highlighted.When,
                            AppTheme.Small,
                            Size.Empty,
                            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine
                        )
                        .Width,
            "The longest same-day activity stamp fits alongside the minimum map name"
        );
        CheckHistoryBackground(suspicious, assert);
        // The engraving should be strongest in the open middle of a short row.
        var sample = official with
        {
            Title = "Lobby",
            Map = "Map",
            Host = LobbyCard.Player("", null, false, false, false),
            When = "",
        };
        using var plate = new Bitmap(600, 62);
        using (var g = Graphics.FromImage(plate))
            sample.Draw(g, new(0, 0, 600, 62), 96, false);
        int detail = 0;
        for (int y = 6; y < 56; y++)
        for (int x = 220; x < 490; x++)
            if (Math.Abs(plate.GetPixel(x, y).R - sample.Background.R) > 18)
                detail++;
        assert(
            detail > 100,
            $"history paints a visible illustration or wordmark in the open card area ({detail} ink pixels)"
        );
        assert(
            official.State.Ink == AppTheme.Good && official.State.Icon == WardIcon.Shield,
            "the official history verdict keeps its green shield"
        );
        string artState = Path.Combine(state, "history-engraving-check");
        WriteHistoryArtFixture(artState);
        using var artForm = new MainForm(true, artState, false);
        artForm.DiagnosticAdvanced(true);
        PreviewHandles(artForm);
        CheckHistoryArtFixture(artForm, assert);
        var history = new MatchHistoryStore(Path.Combine(artState, "match-history.json"));
        var games = history.Snapshot.Matches.ToDictionary(g => g.Match.Id);
        var game = games[new string('a', 64)];
        var visit = new LobbyVisit(
            "played",
            game.Match.LobbyName,
            IdentityFixture.Host,
            IdentityFixture.MapName,
            IdentityFixture.File,
            IdentityFixture.OfficialSha1,
            "Played",
            game.Match.SavedUtc
        )
        {
            ReplayId = game.Match.Id,
        };
        string? Result(LobbyVisit row, string owner) =>
            LobbyCard.PersonalResult(row, games, new Dictionary<string, PostGameSession>(), owner);
        assert(
            Result(visit, "FixtureOther#1093") == null
                && Result(visit with { ReplayId = "" }, ArtOwner) == null
                && Result(visit with { Stage = LobbyVisitStage.Joined }, ArtOwner) == null,
            "a matching lobby name, host or map never supplies a missing personal result"
        );
        games[game.Match.Id] = game with { Map = new(MapStanding.Unreviewed, "Fixture pending review") };
        assert(Result(visit, ArtOwner) == null, "a held match has no personal record pennant");
        games[game.Match.Id] = game with { Result = MatchResultKind.Draw, WinnerTeam = null };
        assert(Result(visit, ArtOwner) == null, "a draw has neither win nor loss ink");
    }

    static void CheckHistoryBackground(LobbyCard card, Action<bool, string> assert)
    {
        // Spaces reserve the normal map text area without painting glyphs over the
        // pixels being sampled. The adjacent warning is still measured and painted.
        var sample = card with { Map = new string('\u2002', 16), Title = "Lobby" };
        static double Luminance(Color color)
        {
            static double Linear(byte channel)
            {
                double s = channel / 255.0;
                return s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4);
            }
            return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        }
        foreach (
            Color accent in new[]
            {
                Color.Black,
                Color.Indigo,
                Color.FromArgb(32, 118, 69),
                ColorTranslator.FromHtml("#187C5C"),
                AppTheme.Good,
                AppTheme.FakeMap,
            }
        )
        {
            double light = Luminance(AppTheme.Inset),
                ink = Luminance(WardChip.Ink(accent));
            assert(
                (Math.Max(light, ink) + .05) / (Math.Min(light, ink) + .05) >= 4.5,
                $"the outlined verdict in {accent} has readable text and icon contrast"
            );
        }
        foreach (int width in new[] { 480, 690 })
        foreach (bool selected in new[] { false, true })
        {
            var cell = new Rectangle(0, 0, width, 62);
            var layout = sample.Measure(cell, 96);
            var map = Rectangle.Inflate(layout.Map, -3, -3);
            using var bitmap = new Bitmap(width, cell.Height);
            using (var g = Graphics.FromImage(bitmap))
                sample.Draw(g, cell, 96, selected);
            var shades = new HashSet<Color>();
            for (int y = map.Top; y < map.Bottom; y++)
            for (int x = map.Left; x < map.Right; x++)
                shades.Add(bitmap.GetPixel(x, y));
            double contrast = (Luminance(AppTheme.Muted) + .05) / (shades.Max(Luminance) + .05);
            assert(
                shades.Count >= 8 && contrast >= 4.5,
                $"engraving remains visible behind the map name at {width}px (selected {selected}, {shades.Count} shades, contrast {contrast:F2})"
            );
            // Sample the interior strip between the chip's icon and its first letter.
            int centerY = layout.Warning.Top + layout.Warning.Height / 2;
            double lightest = 0;
            for (int y = centerY - 7; y <= centerY + 7; y++)
            for (int x = layout.Warning.Left + 20; x <= layout.Warning.Left + 22; x++)
                lightest = Math.Max(lightest, Luminance(bitmap.GetPixel(x, y)));
            double verdictContrast = (Luminance(AppTheme.FakeMap) + .05) / (lightest + .05);
            assert(
                verdictContrast >= 4.5,
                $"suspicious verdict contrast at {width}px (selected {selected}): {verdictContrast:F2}"
            );
        }
    }
}
