using System.Diagnostics;
using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    static void PerformanceBenchmarkSmoke(string destination)
    {
        string output = Path.GetFullPath(destination);
        string root = Path.Combine(Path.GetDirectoryName(output)!, "perf-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok)
                throw new InvalidOperationException(message);
            checks++;
        }
        try
        {
            // 1. WardText.LineWidth & DrawColors cache benchmarks
            string[] samples = Enumerable
                .Range(0, 64)
                .Select(i => $"Legion TD 11.{i % 9} Team OZE · SamplePlayer{i}#{(1000 + i * 37) % 9999}")
                .ToArray();
            WardText.ClearCache();
            var sw = Stopwatch.StartNew();
            int[] coldWidths = new int[samples.Length];
            for (int i = 0; i < samples.Length; i++)
                coldWidths[i] = WardText.LineWidth(samples[i], AppTheme.Body);
            double lineWidthColdMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            long widthAllocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int round = 0; round < 32; round++)
                for (int i = 0; i < samples.Length; i++)
                    if (WardText.LineWidth(samples[i], AppTheme.Body) != coldWidths[i])
                        throw new InvalidOperationException("Cached WardText.LineWidth returned a mismatched width.");
            long widthAllocBytes = GC.GetAllocatedBytesForCurrentThread() - widthAllocBefore;
            double lineWidthCachedMs = sw.Elapsed.TotalMilliseconds;
            Check(
                widthAllocBytes == 0 && coldWidths.All(w => w > 0),
                $"Cached WardText.LineWidth allocated {widthAllocBytes} bytes across {samples.Length * 32} calls"
            );

            // Verify DrawColors contrast cache on multi-color WC3 runs
            const string coloredRaw = "|cffFFcc00Legion TD|r |cff33669911.5|r |cff88ff88Team OZE|r";
            var colorRuns = WarcraftText.Colors(coloredRaw, GameText.Plain(coloredRaw));
            double drawColorsMs;
            using (var canvas = new Bitmap(400, 32))
            using (var g = Graphics.FromImage(canvas))
            {
                WardText.ClearCache();
                var rect = new Rectangle(0, 0, 400, 32);
                g.Clear(AppTheme.Surface);
                WardText.DrawColors(g, rect, colorRuns, AppTheme.Strong, AppTheme.Ink, AppTheme.Surface);
                using var cold = new Bitmap(canvas);
                sw.Restart();
                for (int i = 0; i < 400; i++)
                    WardText.DrawColors(g, rect, colorRuns, AppTheme.Strong, AppTheme.Ink, AppTheme.Surface);
                drawColorsMs = sw.Elapsed.TotalMilliseconds;
                g.Clear(AppTheme.Surface);
                WardText.DrawColors(g, rect, colorRuns, AppTheme.Strong, AppTheme.Ink, AppTheme.Surface);
                bool visible = false;
                for (int y = 0; y < canvas.Height; y++)
                for (int x = 0; x < canvas.Width; x++)
                {
                    var pixel = canvas.GetPixel(x, y).ToArgb();
                    visible |= pixel != AppTheme.Surface.ToArgb();
                    if (pixel != cold.GetPixel(x, y).ToArgb())
                        throw new InvalidOperationException("Cached text colors changed the rendered pixels.");
                }
                Check(visible, "The color benchmark must draw visible text");
            }

            // 2. RefreshQuickPlayers steady-state allocation benchmark (QuickRevisionKey)
            string state = Path.Combine(root, "state");
            Directory.CreateDirectory(state);
            // Keep all synthetic highlights for the 250-card history measurement.
            var settings = new Settings { MapsFolder = Path.Combine(root, "Maps") };
            settings.Presentation.OnlyLatestSelected = false;
            new SettingsStore(Path.Combine(state, "settings.json")).Save(settings);
            using var form = new MainForm(true, state, false) { ShowInTaskbar = false };
            PreviewHandles(form);
            var players = Enumerable
                .Range(0, 8)
                .Select(i =>
                {
                    BattleTag.TryParse($"BenchUser{i}#{2100 + i}", out var tag);
                    return new LobbyPlayer(i, i + 1, i / 4, tag!.Display, tag, i == 0, false, "EU", "25")
                    {
                        ColorIndex = i,
                    };
                })
                .ToArray();
            var roster = new PlayerRosterSnapshot(1, 1, 1, "Sample.w3x", DateTimeOffset.UtcNow, false, players);
            form.RefreshQuickPlayers(MenuPhase.Lobby, roster, null, null);
            // Warm up once more before measuring steady-state idle ticks
            form.RefreshQuickPlayers(MenuPhase.Lobby, roster, null, null);
            long quickAllocBefore = GC.GetAllocatedBytesForCurrentThread();
            sw.Restart();
            const int quickTicks = 1000;
            for (int i = 0; i < quickTicks; i++)
                form.RefreshQuickPlayers(MenuPhase.Lobby, roster, null, null);
            double quickIdleMs = sw.Elapsed.TotalMilliseconds;
            long quickAllocBytes = GC.GetAllocatedBytesForCurrentThread() - quickAllocBefore;
            double quickBytesPerTick = (double)quickAllocBytes / quickTicks;
            Check(
                quickBytesPerTick < 64,
                $"RefreshQuickPlayers steady-state allocated {quickBytesPerTick:F1} B/tick (expected < 64 B/tick)"
            );

            // 3. RenderLobbyGrid incremental lobbyCardCache benchmark (250 visits, 1 updated)
            var now = DateTimeOffset.UtcNow;
            var seed = Enumerable
                .Range(0, 250)
                .Select(i => new LobbyVisit(
                    $"bench-visit-{i}",
                    $"Legion TD Mega #{i}",
                    $"Host{i}#{3000 + i}",
                    $"Legion TD 11.{i % 5}",
                    $"Legion_TD_11.{i % 5}.w3x",
                    new string((char)('a' + (i % 6)), 40),
                    i % 3 == 0 ? LobbyVisitStage.Played : LobbyVisitStage.Selected,
                    now.AddMinutes(-i)
                ))
                .ToArray();
            sw.Restart();
            form.DiagnosticSeedVisits(seed);
            double lobbyColdMs = sw.Elapsed.TotalMilliseconds;
            var priorCards = new Dictionary<string, LobbyCard>(form.DiagnosticLobbyCards);
            Check(priorCards.Count == 250, $"Seeded lobby cards ({priorCards.Count})");

            var updated = new LobbyVisit(
                "bench-visit-new",
                "Legion TD Mega #250",
                "Host250#3250",
                "Legion TD 11.5",
                "Legion_TD_11.5.w3x",
                new string('f', 40),
                LobbyVisitStage.Joined,
                now.AddSeconds(5)
            );
            sw.Restart();
            form.DiagnosticLobbyArrives(updated);
            double lobbyIncrementalMs = sw.Elapsed.TotalMilliseconds;
            var nextCards = form.DiagnosticLobbyCards;
            int reused = priorCards.Count(pair =>
                nextCards.TryGetValue(pair.Key, out var current) && ReferenceEquals(pair.Value, current)
            );
            Check(
                reused == priorCards.Count && nextCards.ContainsKey(updated.Id),
                $"Incremental RenderLobbyGrid reused {reused}/{priorCards.Count} unchanged LobbyCard instances"
            );

            // 4. MapReviewForm.ResultRows Entry cache benchmark (500 synthetic items)
            string mapsRoot = Path.Combine(root, "Maps");
            var items = Enumerable
                .Range(0, 500)
                .Select(i =>
                {
                    string file = Path.Combine(mapsRoot, $"Sub{i % 5}", $"Sample_Map_{i:D4}.w3x");
                    string sha256 = new string((char)('a' + (i % 6)), 64);
                    string sha1 = new string((char)('a' + (i % 6)), 40);
                    var fp = new FileFingerprint(file, sha256, 1024 + i, DateTime.UtcNow.Ticks, $"id-{i}", sha1);
                    var stamp = new FileStamp($"id-{i}", 1024 + i, fp.LastWriteTicks);
                    var meta = new LocalMapMetadata(file, stamp, $"Sample Map {i}", "header", 1, "enUS");
                    var rep = new KnownMapReputation(
                        sha256,
                        MapReputationKind.KnownLocalFile,
                        "Unknown map",
                        "",
                        null,
                        null,
                        null,
                        null,
                        []
                    );
                    var finding = (i % 4) switch
                    {
                        0 => MapReviewFinding.KnownCheat,
                        1 => MapReviewFinding.Duplicate,
                        2 => MapReviewFinding.Official,
                        _ => MapReviewFinding.Other,
                    };
                    return new MapReviewItem(new ReviewedFile(file, meta, fp), finding, rep);
                })
                .ToArray();
            var review = new MapReviewResult(mapsRoot, items, []);
            var progress = new MapReviewProgress();

            sw.Restart();
            var coldEntries = MapReviewForm.ResultRows(review, progress, MapReviewForm.Category.All, 0, false, "");
            double reviewColdMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            MapReviewForm.Entry[]? warmEntries = null;
            for (int i = 0; i < 20; i++)
                warmEntries = MapReviewForm.ResultRows(review, progress, MapReviewForm.Category.All, 0, false, "");
            double reviewWarmMs = sw.Elapsed.TotalMilliseconds / 20.0;
            int reusedEntries = coldEntries.Zip(warmEntries!).Count(pair => ReferenceEquals(pair.First, pair.Second));
            Check(
                coldEntries.Length == 500 && reusedEntries == 500,
                $"MapReviewForm.ResultRows cached {reusedEntries}/{coldEntries.Length} Entry objects across repeated queries"
            );

            File.WriteAllText(
                output,
                Json.Write(
                    new
                    {
                        passed = true,
                        checks,
                        game_access = false,
                        metrics = new
                        {
                            ward_text_cold_ms = Math.Round(lineWidthColdMs, 3),
                            ward_text_cached_2048_ms = Math.Round(lineWidthCachedMs, 3),
                            ward_text_cached_alloc_bytes = widthAllocBytes,
                            ward_text_cached_400_draws_ms = Math.Round(drawColorsMs, 3),
                            quick_roster_1000_idle_ms = Math.Round(quickIdleMs, 3),
                            quick_roster_bytes_per_tick = Math.Round(quickBytesPerTick, 2),
                            lobby_grid_250_cold_ms = Math.Round(lobbyColdMs, 3),
                            lobby_grid_incremental_1_ms = Math.Round(lobbyIncrementalMs, 3),
                            lobby_cards_reused = reused,
                            lobby_cards_total = priorCards.Count,
                            map_review_500_cold_ms = Math.Round(reviewColdMs, 3),
                            map_review_500_warm_avg_ms = Math.Round(reviewWarmMs, 3),
                            map_review_entries_reused = reusedEntries,
                        },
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
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
