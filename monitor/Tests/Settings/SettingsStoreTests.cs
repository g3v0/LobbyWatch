using System.Security.Cryptography;
using System.Text;
using LobbyWatch;

internal static class SettingsStoreTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok)
                throw new Exception(message);
            checks++;
            Console.WriteLine("PASS " + message);
        }
        string root = Path.Combine(Path.GetTempPath(), "WC3Settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string profiles = Directory.CreateDirectory(Path.Combine(root, "profiles")).FullName;
            string oldProfile = Path.Combine(profiles, ProfilePaths.PreviousFolderName);
            string currentProfile = Path.Combine(profiles, "LobbyWatch");
            string writer = "LobbyWatchFixture-" + Guid.NewGuid().ToString("N");
            void Migrate() => ProfilePaths.MigrateIfNeeded(profiles, writer);
            Migrate();
            Check(!Directory.Exists(currentProfile), "first install leaves profile creation to setup");
            Directory.CreateDirectory(Path.Combine(oldProfile, "cache"));
            File.WriteAllText(Path.Combine(oldProfile, "match-history.json"), "history");
            File.WriteAllText(Path.Combine(oldProfile, "catalog.sqlite-wal"), "pending");
            File.WriteAllText(Path.Combine(oldProfile, "cache", "notes"), "local");
            using (var running = new Mutex(false, writer))
            {
                bool blocked = false;
                try
                {
                    Migrate();
                }
                catch (IOException)
                {
                    blocked = true;
                }
                Check(
                    blocked && Directory.Exists(oldProfile) && !Directory.Exists(currentProfile),
                    "an open earlier build blocks migration without creating a competing profile"
                );
            }
            Migrate();
            Migrate();
            Check(
                !Directory.Exists(oldProfile)
                    && File.ReadAllText(Path.Combine(currentProfile, "match-history.json")) == "history"
                    && File.ReadAllText(Path.Combine(currentProfile, "catalog.sqlite-wal")) == "pending"
                    && File.ReadAllText(Path.Combine(currentProfile, "cache", "notes")) == "local",
                "migration preserves nested files, history and pending database writes exactly once"
            );
            Directory.CreateDirectory(oldProfile);
            File.WriteAllText(Path.Combine(oldProfile, "match-history.json"), "another");
            Migrate();
            Check(
                File.ReadAllText(Path.Combine(currentProfile, "match-history.json")) == "history"
                    && File.ReadAllText(Path.Combine(oldProfile, "match-history.json")) == "another",
                "an existing profile wins without merging or overwriting either history"
            );

            string path = Path.Combine(root, "settings.json");
            var store = new SettingsStore(path);
            Check(SettingsComparison.Differences(new()).Count == 0, "fresh settings have no differences");
            var edits = new Settings { AppCheckMinutes = 720, GameExecutable = "private-path" };
            edits.Observation.HighlightPollMilliseconds = 1000;
            edits.Presentation.AdvancedMode = true;
            edits.Presentation.WorkspaceSplits["Fixture"] = 0.45;
            store.Save(edits);
            var changes = SettingsComparison.Differences(store.Load().Value);
            Check(
                changes.Count == 5
                    && changes.Any(c => c.Current == "1000 ms" && c.Default == "500 ms")
                    && changes.Any(c => c.Current == "Every 12 hours" && c.Default == "Daily")
                    && changes.All(c => !c.Current.Contains("private-path")),
                "comparison includes nested settings and layout without private paths"
            );
            Check(
                new Settings { AppCheckMinutes = 1 }
                    .Normalize()
                    .AppSchedule == CheckSchedule.Application,
                "invalid persisted app cadence falls back to daily"
            );
            edits.Presentation.HostWarnings = new()
            {
                Enabled = true,
                MinimumSessions = 8,
                OverallPercent = 70,
                RecentFake = 4,
            };
            store.Save(edits);
            var savedWarnings = store.Load().Value.DeepClone();
            Check(
                savedWarnings.Presentation.HostWarnings == edits.Presentation.HostWarnings
                    && SettingsComparison.Differences(savedWarnings).Count(c => c.Section == "In game") == 4,
                "Host overlay preferences survive saving, cloning and comparison"
            );
            Check(
                new HostWarningSettings
                {
                    MinimumSessions = 0,
                    OverallPercent = 120,
                    RecentFake = -1,
                }.Normalize()
                    is { MinimumSessions: 1, OverallPercent: 100, RecentFake: 0 },
                "Invalid host warning thresholds are bounded"
            );
            // Settings JSON uses snake_case, including nested properties.
            File.WriteAllText(path, "{\"presentation\":{\"close_to_tray\":true}}");
            var legacy = store.Load();
            var legacyWindow = legacy.Value.Presentation;
            Check(
                legacyWindow.HostWarnings is { Enabled: false, MinimumSessions: 3, OverallPercent: 50, RecentFake: 3 },
                "Older profiles retain personal host markers without automatic warnings"
            );
            Check(
                legacy.Value.Observation
                    is {
                        ListIconPollMilliseconds: 120,
                        ListingHashPollMilliseconds: 250,
                        HighlightPollMilliseconds: 500,
                        ScoreboardPollMilliseconds: 2000
                    },
                "Missing intervals use the current defaults for lobby and scoreboard checks"
            );
            File.WriteAllText(
                path,
                """{"observation":{"list_icon_poll_milliseconds":0,"listing_hash_poll_milliseconds":9999,"highlight_poll_milliseconds":-200,"scoreboard_poll_milliseconds":9000}}"""
            );
            Check(
                store.Load().Value.Observation
                    is {
                        ListIconPollMilliseconds: 60,
                        ListingHashPollMilliseconds: 1000,
                        HighlightPollMilliseconds: 250,
                        ScoreboardPollMilliseconds: 5000
                    },
                "Out-of-range stored polling intervals use their respective bounds"
            );
            File.WriteAllText(
                path,
                """{"observation":{"list_icon_poll_milliseconds":9999,"listing_hash_poll_milliseconds":0,"highlight_poll_milliseconds":5000,"scoreboard_poll_milliseconds":0}}"""
            );
            Check(
                store.Load().Value.Observation
                    is {
                        ListIconPollMilliseconds: 300,
                        ListingHashPollMilliseconds: 125,
                        HighlightPollMilliseconds: 1500,
                        ScoreboardPollMilliseconds: 250
                    },
                "The highlight interval stays below selection expiry and zero cannot cause continuous scoreboard reads"
            );
            Check(
                legacy.Error == null && !legacyWindow.HudShowsCard && legacyWindow.HudOffset.IsEmpty,
                "Existing profiles open a centered Players window with a separate badge"
            );
            Check(
                legacyWindow.SplitLocalMapSearch && !legacyWindow.OfferMapUpdates,
                "old profiles default to word search without startup folder checks"
            );
            Check(
                legacyWindow.MapArtwork == MapArtworkMode.VerifiedOnly,
                "old profiles only load verified release images automatically"
            );
            foreach (var mode in Enum.GetValues<MapArtworkMode>())
            {
                var choices = legacy.Value.DeepClone();
                choices.Presentation.MapArtwork = mode;
                store.Save(choices);
                Check(
                    store.Load().Value.DeepClone().Presentation.MapArtwork == mode,
                    $"Local map image setting survives save and cloning ({mode})"
                );
            }
            Check(!legacyWindow.ShowMapLocationCount, "Existing profiles default to hidden map location counts");
            Check(
                legacyWindow.CloseToTray && !legacyWindow.MinimizeToTray,
                "Existing close-to-tray choice survives; missing minimize preference defaults to taskbar"
            );
            File.WriteAllText(
                path,
                """{"monitoring_enabled":true,"presentation":{"close_to_tray":true}}""",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
            );
            byte[] originalWithPreamble = File.ReadAllBytes(path);
            var withPreamble = store.Load();
            Check(
                withPreamble is { Error: null, Value.MonitoringEnabled: true, Value.Presentation.CloseToTray: true },
                "A UTF-8 byte-order mark preserves saved settings on load"
            );
            Check(
                File.ReadAllBytes(path).SequenceEqual(originalWithPreamble),
                "Loading marked settings preserves their original bytes"
            );
            store.Save(withPreamble.Value);
            Check(
                File.ReadAllBytes(path + ".bak").SequenceEqual(originalWithPreamble),
                "Saving marked settings backs up their original bytes"
            );
            foreach (bool enabled in new[] { false, true })
            {
                File.WriteAllText(
                    path,
                    "{\"presentation\":{\"overlay_enabled\":" + (enabled ? "true" : "false") + "}}"
                );
                var loaded = store.Load();
                var expected = enabled ? BadgeMode.Brief : BadgeMode.Never;
                Check(
                    loaded.Error == null
                        && loaded.Value.Presentation.BadgeMode == expected
                        && loaded.Value.Presentation.OnlyLatestSelected,
                    "Legacy badge toggle and missing history preference migrate: " + enabled
                );
                loaded.Value.Presentation.OnlyLatestSelected = false;
                loaded.Value.Presentation.SplitLocalMapSearch = false;
                loaded.Value.Presentation.OfferMapUpdates = true;
                store.Save(loaded.Value);
                Check(
                    store.Load().Value.Presentation
                        is { OnlyLatestSelected: false, SplitLocalMapSearch: false, OfferMapUpdates: true } roundtrip
                        && roundtrip.BadgeMode == expected
                        && !File.ReadAllText(path).Contains("overlay_enabled"),
                    "migrated badge mode and history option survive reopening"
                );
            }
            CheckLegacyMenuTransport(store, path, Check);
            File.Delete(path);
            Check(
                store.Load() is { Missing: true, Error: null, Value.MonitoringEnabled: true },
                "first run retains the default settings"
            );
            Check(
                new SettingsStore(Path.Combine(root, "absent", "settings.json")).Load()
                    is { Missing: true, Error: null, Value.MonitoringEnabled: true },
                "a first run without a state folder retains defaults"
            );
            Directory.CreateDirectory(path);
            Check(
                store.Load()
                    is {
                        Error: not null,
                        Value.MonitoringEnabled: false,
                        Value.Observation.MenuTransport: MenuTransportKind.Disabled
                    }
                    && Directory.Exists(path),
                "a directory at the settings path pauses monitoring and preserves the directory"
            );
            foreach (
                Func<object> open in new Func<object>[]
                {
                    () => new PlayerNotesStore(path),
                    () => new PlayerRatingHistoryStore(path),
                    () => new MatchHistoryStore(path),
                }
            )
            {
                try
                {
                    _ = open();
                    throw new Exception("An unreadable player or match store appeared empty");
                }
                catch (UnauthorizedAccessException)
                {
                    Check(true, "an unreadable player or match store reports the read failure");
                }
            }
            Directory.Delete(path);
            foreach (
                string broken in new[]
                {
                    "null",
                    "[]",
                    "{broken",
                    "{\"monitoring_enabled\":\"yes\"}",
                    new string(' ', 256 * 1024 + 1),
                }
            )
            {
                File.WriteAllText(path, broken);
                var loaded = store.Load();
                Check(
                    !loaded.Missing
                        && loaded.Error != null
                        && !loaded.Value.MonitoringEnabled
                        && loaded.Value.Observation.MenuTransport == MenuTransportKind.Disabled,
                    "invalid settings recover with monitoring paused"
                );
                Check(File.ReadAllText(path) == broken, "failed loading preserves the original settings bytes");
            }
            File.WriteAllText(path, "{\"maps_folder\":null,\"observation\":null,\"presentation\":null}");
            Check(
                store.Load() is { Error: null, Value.Observation: not null, Value.Presentation: not null },
                "legacy null sections are normalized"
            );
            string previous = File.ReadAllText(path);
            var settings = new Settings { MapsFolder = root, MonitoringEnabled = false };
            settings.Observation.RequireMenuConfirmation = true;
            settings.Observation.ListIconPollMilliseconds = 80;
            settings.Observation.ListingHashPollMilliseconds = 175;
            settings.Observation.HighlightPollMilliseconds = 450;
            settings.Observation.ScoreboardPollMilliseconds = 3250;
            store.Save(settings);
            Check(!store.Load().Missing, "A saved profile skips first-time setup");
            var saved = store.Load();
            Check(
                saved.Error == null
                    && !saved.Value.MonitoringEnabled
                    && saved.Value.Observation.RequireMenuConfirmation,
                "saved settings retain user choices"
            );
            Check(File.ReadAllText(path + ".bak") == previous, "atomic save backs up the prior file");
            Check(
                !saved.Value.Presentation.AdvancedMode && !saved.Value.Presentation.CloseToTray,
                "older settings default to normal mode and quit on close"
            );
            string observationBefore = Json.Write(settings.Observation);
            settings.Presentation.AdvancedMode = true;
            settings.Presentation.CloseToTray = true;
            settings.Presentation.MinimizeToTray = true;
            settings.Presentation.ShowMapLocationCount = true;
            settings.Presentation.HudShowsCard = true;
            settings.Presentation.HudOffset = new(-137, 83);
            settings.Presentation.WorkspaceSplits = new()
            {
                ["PlayersSplit"] = 0.58,
                ["CatalogSeriesSplit"] = 0.23,
                ["Invalid"] = 1.2,
            };
            store.Save(settings);
            var redesigned = store.Load().Value;
            var hud = redesigned.DeepClone().Presentation;
            Check(
                hud.WorkspaceSplits.Count == 2
                    && hud.WorkspaceSplits["PlayersSplit"] == 0.58
                    && hud.WorkspaceSplits["CatalogSeriesSplit"] == 0.23,
                "Valid workspace divider choices survive save, load and cloning"
            );
            hud.WorkspaceSplits.Remove("PlayersSplit");
            Check(
                redesigned.Presentation.WorkspaceSplits.ContainsKey("PlayersSplit"),
                "A settings draft owns its divider choices"
            );
            Check(
                redesigned.DeepClone().Observation
                    is {
                        ListIconPollMilliseconds: 80,
                        ListingHashPollMilliseconds: 175,
                        HighlightPollMilliseconds: 450,
                        ScoreboardPollMilliseconds: 3250
                    },
                "Observation intervals survive save, load and normalizing a cloned settings draft"
            );
            Check(
                hud.HudShowsCard && hud.HudOffset == settings.Presentation.HudOffset,
                "HUD card choice and signed center offset survive save, load and cloning"
            );
            Check(
                redesigned.DeepClone().Presentation.ShowMapLocationCount,
                "Map location count preference survives save, load and cloning"
            );
            Check(
                redesigned.Presentation.AdvancedMode
                    && redesigned.Presentation.CloseToTray
                    && redesigned.Presentation.MinimizeToTray,
                "advanced mode and independent tray choices survive durable save and clone"
            );
            foreach (bool minimize in new[] { false, true })
            foreach (bool close in new[] { false, true })
            {
                settings.Presentation.MinimizeToTray = minimize;
                settings.Presentation.CloseToTray = close;
                store.Save(settings);
                var behavior = store.Load().Value.DeepClone().Presentation;
                Check(
                    behavior.MinimizeToTray == minimize && behavior.CloseToTray == close,
                    "Minimize and close choices persist independently"
                );
            }
            Check(
                Json.Write(redesigned.Observation) == observationBefore && !redesigned.MonitoringEnabled,
                "presentation preferences do not change observation permissions or monitoring"
            );
            settings.MonitoringEnabled = true;
            store.Save(settings);
            Check(
                !Json.Read<Settings>(File.ReadAllText(path + ".bak")).MonitoringEnabled,
                "backup advances only after a completed save"
            );
            Check(!Directory.EnumerateFiles(root, "*.tmp").Any(), "settings save leaves no temporary file");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var blocked = settings.DeepClone();
                blocked.MonitoringEnabled = false;
                try
                {
                    store.Save(blocked);
                    throw new Exception("Replacing locked settings succeeded.");
                }
                catch (IOException) { }
            }
            Check(
                store.Load().Value.MonitoringEnabled && !Directory.EnumerateFiles(root, "*.tmp").Any(),
                "a failed replacement preserves the saved settings and removes the temporary file"
            );
            foreach (
                string broken in new[]
                {
                    "null",
                    "{\"checked_utc\":\"2026-01-01T00:00:00Z\",\"releases\":null}",
                    "{\"checked_utc\":\"2026-01-01T00:00:00Z\",\"releases\":[null]}",
                    "{bad",
                }
            )
            {
                string cache = Path.Combine(root, "official-sources.json");
                File.WriteAllText(cache, broken);
                using var sources = new OfficialSources(root);
                Check(
                    sources.Snapshot.Releases.Count == 0
                        && sources.LastError.Length > 0
                        && File.ReadAllText(cache) == broken,
                    "invalid publisher cache cannot crash startup or create trust"
                );
            }
            var release = new OfficialRelease(
                "Map.w3x",
                "1",
                new string('a', 64),
                "https://example.test/tag/1",
                OfficialSources.LegionPage + "/download/1/Map.w3x",
                1,
                DateTime.UtcNow,
                false
            );
            File.WriteAllText(
                Path.Combine(root, "official-sources.json"),
                Json.Write(new OfficialSnapshot(DateTime.UtcNow, [release]))
            );
            using (var sources = new OfficialSources(root))
                Check(
                    sources.Snapshot.Releases.Count == 0,
                    "a cached release outside the configured publisher is rejected"
                );
            var scanner = new ScanService(root, root);
            {
                Check(scanner.RulesVersion == "definitions-only", "verification uses signed definitions");
                Check(
                    typeof(ScanService).GetMethod("Scan") == null
                        && typeof(ScanService).GetMethod("ScanWithFingerprint") == null
                        && !Directory.Exists(Path.Combine(root, "jobs")),
                    "verification has no file execution entry points or jobs"
                );
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
        Console.WriteLine($"{checks} settings and cache checks passed.");
    }

    static void CheckLegacyMenuTransport(SettingsStore store, string path, Action<bool, string> check)
    {
        foreach (object legacyCapture in new object[] { "PacketCapture", "packetcapture", 1, "1" })
        {
            File.WriteAllText(
                path,
                Json.Write(
                    new
                    {
                        monitoring_enabled = false,
                        observation = new { menu_transport = legacyCapture, require_menu_confirmation = true },
                    }
                )
            );
            var migrated = store.Load();
            check(
                migrated.Error == null
                    && migrated.Value.Observation.MenuTransport == MenuTransportKind.DirectSocket
                    && migrated.Value.Observation.RequireMenuConfirmation
                    && !migrated.Value.MonitoringEnabled,
                $"Legacy menu transport {legacyCapture} loads as direct socket and preserves other settings"
            );
            store.Save(migrated.Value);
            check(
                File.ReadAllText(path).Contains("\"DirectSocket\""),
                "Saving migrated settings writes the current transport name"
            );
        }
        File.WriteAllText(path, """{"observation":{"menu_transport":2}}""");
        check(
            store.Load() is { Error: null, Value.Observation.MenuTransport: MenuTransportKind.Disabled },
            "Previously saved numeric Disabled stays off"
        );
    }
}
