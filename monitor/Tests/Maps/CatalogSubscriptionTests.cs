using System.Net;
using LobbyWatch;

internal static class CatalogSubscriptionTests
{
    sealed class Server : HttpMessageHandler
    {
        public string Body = "";
        public List<string> Requests = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri.Host);
            if (uri.Host == "redirect.invalid")
                return Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.Redirect)
                    {
                        Headers = { Location = new Uri("https://elsewhere.invalid/") },
                    }
                );
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body) });
        }
    }

    public static async Task Run(string root, Action<bool, string> check)
    {
        Directory.CreateDirectory(root);
        var server = new Server();
        using var http = new HttpClient(server);
        OfficialSources Publisher() =>
            new(root, http, OfficialSources.DefinitionsEndpoint(root, null), ReviewedDefinitions.Bundled.Value, null);
        using var official = Publisher();
        using var catalog = new Catalog(Path.Combine(root, "maps.sqlite"));
        string file = Path.Combine(root, "Renamed~2.w3x");
        File.WriteAllText(file, "fixture contents");
        var fp = await Fingerprints.Hash(file);
        catalog.RecordFingerprint(fp);
        var local = new CatalogEntry(fp.Sha256, "Local", "1", "", "personal_trust", Family: "Local series");
        var warning = new CatalogEntry(new string('c', 64), "Old bundled entry", "", "", "known_cheat");
        catalog.Import(new(1, [local, warning]));
        var manager = new MapCatalogs(root, catalog, official, new(1, [warning]));
        var signed = manager.Sources().Single(s => s.Id == MapCatalogs.Signed);
        check(
            signed.CanCheck && signed.Address == OfficialSources.DefaultDefinitionsUrl && manager.SignedOverride == "",
            "fresh profiles can check the built-in signed address without a saved override"
        );
        var lookup = new MapReputationLookup(catalog, "test", "test", official);
        check(
            catalog.Entries().SequenceEqual([local]) && lookup.LookupSha256(fp.Sha256).Trusted,
            "legacy seed is separate from a personal export"
        );
        manager.Enable(MapCatalogs.Personal, false);
        check(
            !lookup.LookupSha256(fp.Sha256).Trusted
                && lookup.LookupSha256(warning.Sha256).Kind == MapReputationKind.KnownCheat,
            "disabling personal decisions invalidates cached verdicts and retains built-in warnings"
        );
        var reviewed = manager.Maps(MapCatalogs.Signed).First(m => m.Classification == "trusted_release");
        var browser = manager.Browse().ToArray();
        var listed = manager.Browse(MapCatalogs.Signed).Select(item => item.Map).ToArray();
        var verified = listed.Where(m => m.Classification == "trusted_release").ToArray();
        var beta3 = listed.Single(m => m.SeriesKey == "legion-td" && m.Version == "11.5-beta3" && m.ObservedName);
        var authentic = verified.Single(m => m.SeriesKey == "legion-td" && m.Version == beta3.Version);
        check(
            beta3.Name == authentic.Name
                && beta3.Sha256 != authentic.Sha256
                && listed.All(m => m.Name == MapFileNames.Released(m.Name))
                && beta3.PublishedUtc == null
                && authentic.Edition == "Battle.net"
                && authentic.PublishedUtc == new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc)
                && official.Match("renamed.w3x", beta3.Sha256).Kind == SourceKind.ReviewedCheat
                && official.Match("Legion_TD_11.5-beta3_Team_OZE~2.w3x", beta3.Sha256).Kind == SourceKind.ReviewedCheat
                && official.Match(beta3.Name, authentic.Sha256).Kind == SourceKind.Exact
                && official.Match(beta3.Name, fp.Sha256).Kind != SourceKind.ReviewedCheat,
            "the beta3 warning follows the hash across renames and never condemns the filename"
        );
        check(
            verified.All(m => m.Metadata?.Sources?.Count(link => link.Role == "primary") == 1)
                && verified
                    .Where(m => m.SeriesKey == "youtd")
                    .All(m => m.Tileset != null && m.Edition is "Reforged" or "Classic"),
            "each release series has one primary source and YouTD records keep their edition and tileset"
        );
        check(
            listed.All(m => m.Metadata?.Family == m.Family) && verified.All(m => MapCatalogs.CanOpen(m.PublicSource)),
            "all signed families have metadata and all trusted files have a public contact or source"
        );
        var tank = verified.Single(m => m.Family == "Battle Tanks" && m.Version == "9.23c");
        var hollow = verified.Single(m => m.Series == "DBZ Tribute Hollow" && m.Version == "3.9.1");
        check(
            hollow.Metadata is { UpdateLabel: "Manual approval", Discord: not null }
                && hollow.PublicSource == hollow.Metadata.Discord
                && hollow.PublicSource.StartsWith("https://discord.gg/")
                && hollow.Download.Length == 0
                && tank.Metadata?.UpdateLabel == "Auto-eligible",
            "Hollow has a series Discord and maintainer approval, independent of automatic Battle Tanks releases"
        );
        check(
            tank.Source == ""
                && tank.Metadata is { UpdateMode: "automatic", Channel: "Discord" }
                && tank.PublicSource == tank.Metadata.Discord
                && tank.Download == ""
                && verified.Single(m => m.Family == "Battle Tanks" && m.Version == "9.22c").Download.Length > 0,
            "a series invitation does not become a direct download or replace the older website file"
        );
        var you = verified.Where(m => m.Family == "YouTD").ToArray();
        string newest = MapCatalogs.NewestListed(you);
        check(
            you.All(m => m.Metadata?.UpdateMode == "automatic")
                && newest.Contains("Classic 1.2d")
                && newest.Contains("Reforged 1.2 R2"),
            "signed YouTD policy and newest versions keep both editions"
        );
        check(
            MapCatalogs.NewestListed(listed.Where(m => m.Series == "Tower Survivors")) == "1.95"
                && listed
                    .Where(m => m.Series.EndsWith("Endless Ascension"))
                    .All(m => m.Metadata is { UpdateMode: "review_only" } && m.PublicSource == ""),
            "warnings and discontinuous release numbering cannot invent a new publisher release or inherit a parent link"
        );
        check(
            verified
                .Single(m => m.Series == "DBZ Tribute Reforged" && m.Version == "2.1e")
                .Download.EndsWith("/version-2.1e/Tribute_Reforged_2.1e.w3x"),
            "the reviewed Reforged asset has a direct link"
        );
        var legion = browser.Where(r => r.Map.Series == "Legion TD").ToArray();
        CatalogMap Release(string version) =>
            new(MapCatalogs.Signed, "Fixture", version, "trusted_release", "", Family: "Legion TD");
        var parallel = new[]
        {
            Release("11.5-beta5"),
            Release("11.4c-hf8"),
            Release("11.4c-hf9"),
            Release("11.5-beta4"),
        };
        check(
            MapCatalogs.NewestListed(parallel) == "Stable 11.4c-hf9 / Beta 11.5-beta5"
                && MapCatalogs.NewestListed(parallel.Reverse()) == MapCatalogs.NewestListed(parallel)
                && MapCatalogs.NewestListed(parallel.Append(Release("11.5"))) == "11.5",
            "a preview and stable release can both lead a series until the corresponding final release arrives"
        );
        check(
            legion
                .Select(r => r.Map.Version)
                .Where(v => v is "11.5-hf1" or "11.5" or "11.5-beta5")
                .Distinct()
                .SequenceEqual(["11.5-hf1", "11.5", "11.5-beta5"])
                && legion.Any(r => r.Sources.Contains("LobbyWatch") && r.Sources.Contains("Built-in"))
                && legion.GroupBy(r => (r.Map.Sha256, r.Map.Decision)).All(g => g.Count() == 1)
                && legion.Count(r => r.Map.Version == "11.5-beta3") >= 2,
            "newest version first, matching authorities merged, different bytes at one version retained"
        );
        check(
            browser
                .Where(r => r.Map.Series == "Tower Survivors")
                .Take(2)
                .Select(r => r.Map.Version)
                .SequenceEqual(["2.0", "1.95"]),
            "numeric version order is independent of feed insertion order"
        );
        string[] versions = ["1.9", "1.10-beta2", "1.10-beta10", "1.10", "1.10a-hf9", "v1.10a-hf10", "1.11"];
        var samples = versions
            .Select(
                (v, i) => new CatalogEntry(i.ToString("x64"), "Map", v, "", "personal_trust", Family: "Local series")
            )
            .ToList();
        catalog.Import(new(1, samples));
        check(
            manager
                .Browse(MapCatalogs.Personal)
                .Take(versions.Length)
                .Select(r => r.Map.Version)
                .SequenceEqual(versions.Reverse()),
            "version components, hotfixes and beta numbers sort numerically, with stable ahead of beta"
        );
        foreach (var sample in samples)
            catalog.RemoveEntry(sample.Sha256, sample.Classification);
        check(
            lookup.LookupSha1(reviewed.Sha1).Matches.Single().VerifiedPublisher,
            "signed catalog contributes advertised identities"
        );
        manager.Enable(MapCatalogs.Signed, false);
        manager.Enable(MapCatalogs.Legion, false);
        manager.Enable(MapCatalogs.Reforged, false);
        manager.Enable(MapCatalogs.DirectStrike, false);
        await manager.Refresh(true, default);
        check(server.Requests.Count == 0, "disabled publisher catalogs suppress even a forced refresh");
        check(
            !manager.NeedsRefresh
                && lookup.LookupSha1(reviewed.Sha1).Matches.Count == 0
                && manager.Maps(MapCatalogs.Signed).Contains(reviewed),
            "disabled publisher catalogs stay browsable without providing trust or network work"
        );
        var credentials = new UriBuilder("https://example.invalid/list") { UserName = "fixture", Password = "fixture" };
        foreach (string invalid in new[] { "file:///tmp/list", "http://invalid.test", credentials.Uri.AbsoluteUri })
        {
            try
            {
                manager.Subscribe("Bad address", invalid);
                throw new Exception("Accepted " + invalid);
            }
            catch (InvalidDataException) { }
        }
        string broken = manager.Subscribe("Redirect", "https://redirect.invalid/index");
        string id = manager.Subscribe("League", "https://league.invalid/index");
        string Feed(int rev, string hash) =>
            Json.Write(
                new
                {
                    schema_version = 1,
                    revision = rev,
                    entries = new[]
                    {
                        new
                        {
                            name = "Original.w3x",
                            version = "4",
                            sha1 = reviewed.Sha1,
                            sha256 = hash,
                            classification = "trusted_release",
                            source = "https://discord.com/channels/100/200",
                        },
                    },
                }
            );
        server.Body = Feed(3, fp.Sha256);
        await manager.Refresh(false, default);
        CatalogSource Status() => manager.Sources().Single(s => s.Id == id);
        check(
            server.Requests.SequenceEqual(["redirect.invalid", "league.invalid"])
                && manager.Sources().Single(s => s.Id == broken).Error.Length > 0
                && Status() is { Count: 1, Revision: 3 },
            "independent updates refuse community redirects and skip disabled providers"
        );
        await manager.Refresh(false, default);
        check(
            server.Requests.Count == 2 && !manager.NeedsRefresh,
            "unchanged feeds and failures respect their individual retry times"
        );
        check(
            manager.CommunityMatches(fp.Sha256).Single().Catalog == "League"
                && !lookup.LookupSha256(fp.Sha256).Trusted
                && lookup.LookupSha1(reviewed.Sha1).Matches.Count == 0,
            "a community claim cannot supply publisher trust or a forged advertised identity"
        );
        check(
            manager.LocalCopies(root, [fp.Sha256], default)[fp.Sha256].Single() == fp,
            "a renamed file is present by current indexed hash"
        );
        File.AppendAllText(file, "changed");
        check(
            manager.LocalCopies(root, [fp.Sha256], default).Count == 0,
            "a stale fingerprint cannot show a local copy"
        );
        foreach (
            var rejected in new[]
            {
                Feed(2, fp.Sha256),
                Feed(3, warning.Sha256),
                "{}",
                Feed(4, "bad"),
                new string('x', 4_000_001),
            }
        )
        {
            server.Body = rejected;
            await manager.Refresh(true, default, id);
            check(
                Status().Error != "" && manager.Maps(id).Single().Sha256 == fp.Sha256,
                "bad community update preserves last accepted revision"
            );
        }
        manager.Enable(id, false);
        using var reopened = Publisher();
        using var storage = new Catalog(Path.Combine(root, "maps.sqlite"));
        var again = new MapCatalogs(root, storage, reopened, new(1, [warning]));
        check(
            again.SettingsError == ""
                && again.Maps(id).Single().Sha256 == fp.Sha256
                && !again.CommunityMatches(fp.Sha256).Any()
                && storage.Lookup(fp.Sha256).Count == 0
                && reopened.Snapshot.Definitions == null,
            "offline restart restores switches and last good cache"
        );
        again.Enable(MapCatalogs.Personal, true);
        again.Enable(MapCatalogs.Signed, true);
        again.Enable(id, true);
        server.Body = Feed(4, warning.Sha256);
        await again.Refresh(true, default, id);
        check(
            again.CommunityMatches(warning.Sha256).Any()
                && !again.CommunityMatches(fp.Sha256).Any()
                && storage.Lookup(fp.Sha256).Single() == local
                && reopened.Snapshot.Definitions != null,
            "new subscription replaces only its own claims"
        );
        server.Body = Json.Write(
            new
            {
                schema_version = 2,
                revision = 5,
                series = new[] { tank.Metadata },
                entries = new[]
                {
                    new
                    {
                        family = tank.Family,
                        name = "Other.w3x",
                        version = "9.25",
                        classification = "trusted_release",
                        sha256 = fp.Sha256,
                    },
                },
            }
        );
        await again.Refresh(true, default, id);
        check(
            again.Maps(id).Single() is { Metadata: null, PublicSource: "", Name: "Other.w3x" },
            "unsigned series metadata cannot create an update rule or a trusted series link"
        );
        again.Unsubscribe(id);
        check(
            !again.CommunityMatches(warning.Sha256).Any() && storage.Lookup(warning.Sha256).Single() == warning,
            "unsubscribe leaves unrelated claims intact"
        );
        string shared = again.Subscribe("Practice", "https://league.invalid/export");
        server.Body = Json.Write(new CatalogDocument(1, [local]));
        await again.Refresh(true, default, shared);
        check(
            again.Maps(shared).Single().Classification == "personal_trust" && storage.Entries().SequenceEqual([local]),
            "a shared personal export remains in its own subscription"
        );
        server.Body = Json.Write(new CatalogDocument(1, []));
        await again.Refresh(true, default, shared);
        check(
            !again.Maps(shared).Any() && storage.Lookup(fp.Sha256).Single() == local,
            "an unversioned community export can withdraw a claim without erasing a personal decision"
        );
        server.Requests.Clear();
        again.SetSignedUrl("https://signed.invalid/bundled.json");
        await again.Refresh(true, default, MapCatalogs.Signed);
        check(
            server.Requests.SequenceEqual(["signed.invalid"])
                && again.Sources().Single(s => s.Id == MapCatalogs.Signed).Error != ""
                && reopened.Match("", reviewed.Sha256).Kind == SourceKind.Exact,
            "the selected feed alone is checked and the editor cannot supply unsigned publisher trust"
        );
        again.Enable(MapCatalogs.DirectStrike, true);
        await again.Refresh(false, default, MapCatalogs.DirectStrike);
        check(server.Requests.Count == 1, "patch-note requests remain manual until explicitly scheduled");
        string Patch(string version) =>
            System.Text.Json.JsonSerializer.Serialize(
                new { Patches = new[] { new { PatchVersion = version, Date = "2026-11-20T22:45:20.76864" } } }
            );
        again.SchedulePatchChecks(true);
        server.Body = "{}";
        await again.Refresh(false, default, MapCatalogs.DirectStrike);
        await again.Refresh(false, default, MapCatalogs.DirectStrike);
        check(
            server.Requests.Count == 2 && again.Sources().Single(s => s.Id == MapCatalogs.DirectStrike).Error != "",
            "scheduled patch failures wait six hours instead of retrying on every monitor tick"
        );
        server.Body = Json.Write(Patch("6.5.14"));
        await again.Refresh(true, default, MapCatalogs.DirectStrike);
        check(
            server.Requests.Last() == "www.ds-report.com"
                && again.Maps(MapCatalogs.DirectStrike).Single()
                    is {
                        Decision: "Version only",
                        Version: "6.5.14",
                        Sha256.Length: 0,
                        Sha1.Length: 0,
                        PublishedUtc.Day: 20
                    }
                && !reopened.Snapshot.AllReleases.Any(m => m.Name == "Direct Strike"),
            "patch notes give a version without granting file trust"
        );
        foreach (string invalid in new[] { Patch("6.5.13"), "{}", Patch("bogus"), "[]" })
        {
            server.Body = invalid;
            await again.Refresh(true, default, MapCatalogs.DirectStrike);
            check(
                again.Sources().Single(s => s.Id == MapCatalogs.DirectStrike).Error != ""
                    && again.Maps(MapCatalogs.DirectStrike).Single().Version == "6.5.14",
                "patch errors preserve last valid version"
            );
        }
        var beta = again.Maps(MapCatalogs.Signed).Single(m => m.Family == "Legion TD" && m.Version == "11.5-beta5");
        server.Body = Json.Write(
            new[]
            {
                new
                {
                    draft = false,
                    prerelease = true,
                    tag_name = "v11.5-beta5",
                    html_url = OfficialSources.LegionPage + "/tag/v11.5-beta5",
                    published_at = "2026-12-11T22:07:58Z",
                    assets = new[]
                    {
                        new
                        {
                            name = beta.Name,
                            digest = "sha256:" + beta.Sha256,
                            id = 123,
                            updated_at = "2026-12-12T00:00:00Z",
                            browser_download_url = OfficialSources.LegionPage + "/download/v11.5-beta5/" + beta.Name,
                        },
                    },
                },
            }
        );
        server.Requests.Clear();
        again.Enable(MapCatalogs.Legion, true);
        await again.Refresh(true, default, MapCatalogs.Legion);
        check(
            server.Requests.SequenceEqual(["api.github.com"]) && reopened.Snapshot.CheckedUtc != default,
            "direct GitHub check is independent of a broken signed feed"
        );
        var merged = again.Browse().Single(r => r.Map.Sha256 == beta.Sha256);
        check(
            merged.Map.PublishedUtc == new DateTime(2026, 12, 11, 22, 7, 58, DateTimeKind.Utc)
                && merged.Map.Sha1 == beta.Sha1
                && merged.Sources.Contains("LobbyWatch · Team OZE")
                && again.Browse(MapCatalogs.Legion).Single().Map.CatalogId == MapCatalogs.Legion,
            "merged rows retain signed identity and release date, while individual catalogs remain available"
        );
        again.Enable(MapCatalogs.Legion, false);
        check(
            !again.Browse().Single(r => r.Map.Sha256 == beta.Sha256).Sources.Contains("Team OZE"),
            "a disabled source cannot contribute to the combined list"
        );
        check(
            reopened.Snapshot.CheckedUtc == default
                && again.Sources().Single(s => s.Id == MapCatalogs.Legion).CheckedUtc != default,
            "turning off Team OZE removes its freshness evidence without clearing the saved check"
        );
        again.Enable(MapCatalogs.Legion, true);
        check(
            reopened.Snapshot.CheckedUtc != default && server.Requests.Count == 1,
            "re-enabling a direct feed restores cached evidence offline"
        );
        using var restored = Publisher();
        var configured = new MapCatalogs(root, storage, restored);
        check(
            configured.Maps(MapCatalogs.DirectStrike).Single().Version == "6.5.14"
                && configured.Sources().Single(s => s.Id == MapCatalogs.DirectStrike).ScheduledPatchChecks,
            "last patch and opt-in survive restart"
        );
        server.Requests.Clear();
        await configured.Refresh(false, default, MapCatalogs.DirectStrike);
        check(server.Requests.Count == 0, "recently saved patch data prevents a startup request");
        configured.SchedulePatchChecks(false);
        check(
            restored.DefinitionsUrl == "https://signed.invalid/bundled.json",
            "a saved signed address overrides the default after restart"
        );
        configured.SetSignedUrl(" ");
        check(
            restored.DefinitionsUrl == signed.Address && restored.NeedsRefresh,
            "clearing a saved override restores the default and schedules a check"
        );
        CatalogSource Source(string key) => configured.Sources().Single(s => s.Id == key);
        check(
            Source(MapCatalogs.Reforged).Schedule == CheckSchedule.GitHub
                && configured.TowerSource.Schedule.Manual
                && Source(shared).Schedule.Minutes == 360,
            "each direct source and community link has a shipped schedule"
        );
        foreach (
            var (key, invalid) in new[]
            {
                (MapCatalogs.Legion, 1),
                (MapCatalogs.Signed, 5),
                (MapCatalogs.Tower, 60),
                (MapCatalogs.DirectStrike, 30),
                (shared, 2880),
                ("../invalid", 60),
            }
        )
        {
            try
            {
                configured.SetSchedule(key, invalid);
                throw new Exception("Invalid interval accepted");
            }
            catch (ArgumentException)
            {
                check(true, "reject unregistered source or interval outside policy bounds");
            }
        }
        configured.SetSchedule(MapCatalogs.Signed, 0);
        configured.SetSchedule(MapCatalogs.Legion, 5);
        configured.SetSchedule(MapCatalogs.Reforged, 0);
        configured.SetSchedule(shared, 120);
        check(
            Source(MapCatalogs.Legion).NextCheck == Source(MapCatalogs.Legion).CheckedUtc.AddMinutes(5)
                && Source(shared).NextCheck == Source(shared).CheckedUtc.AddHours(2)
                && Source(MapCatalogs.Signed).NextCheck == null
                && Source(MapCatalogs.Reforged).NextCheck == null
                && restored.Snapshot.Definitions != null,
            "scheduling changes only the selected source and manual keeps trusted evidence"
        );
        server.Requests.Clear();
        await configured.Refresh(false, default, MapCatalogs.Signed);
        await configured.Refresh(false, default, MapCatalogs.Reforged);
        await configured.Refresh(false, default, MapCatalogs.Tower);
        check(server.Requests.Count == 0, "manual sources stay offline on a tick");
        await configured.Refresh(true, default, MapCatalogs.Signed);
        check(server.Requests.Count == 1, "manual checks work when automatic checks are off");
        configured.SetSchedule(MapCatalogs.Tower, 720);
        server.Body =
            $"<link rel='canonical' href='{OfficialSources.TowerPage}' /><dt>Filename:</dt><dd>TowerSurvivorsv1.95.w3x</dd>";
        await configured.Refresh(false, default);
        await configured.Refresh(false, default, MapCatalogs.Tower);
        check(
            server.Requests.Count(h => h == "www.hiveworkshop.com") == 1
                && configured.TowerSource.NextCheck == configured.TowerSource.CheckedUtc.AddHours(12)
                && !PublisherVersionClaim.Recent(
                    configured.TowerSource.CheckedUtc,
                    configured.TowerSource.CheckedUtc.AddMinutes(31)
                ),
            "opt-in Hive checks respect their interval without extending version evidence"
        );
        using var savedPublisher = Publisher();
        var saved = new MapCatalogs(root, storage, savedPublisher);
        check(
            saved.TowerSource.Schedule.Minutes == 720
                && saved.Sources().Single(s => s.Id == shared).Schedule.Minutes == 120
                && saved.Sources().Single(s => s.Id == MapCatalogs.Reforged).Schedule.Manual
                && SettingsComparison
                    .Differences(new(), saved)
                    .Any(row => row.Setting == "Tower Survivors" && row.Default == "Manual"),
            "per-source intervals survive restart and appear in the settings comparison"
        );
        saved.SetSchedule(MapCatalogs.Signed, 30);
        check(
            saved.Sources().Single(s => s.Id == MapCatalogs.Signed).Schedule.IsDefault,
            "restore the default independently"
        );
        File.WriteAllText(Path.Combine(root, "catalogs", "direct-strike.minutes"), "1");
        using var damagedPublisher = Publisher();
        var damaged = new MapCatalogs(root, storage, damagedPublisher);
        check(
            damaged.ScheduleError != ""
                && !damaged.Sources().Single(s => s.Id == MapCatalogs.DirectStrike).ScheduledPatchChecks,
            "a damaged schedule cannot opt into a network request"
        );
        server.Requests.Clear();
        server.Body = "[]";
        await damaged.Refresh(true, default, MapCatalogs.PublisherLists);
        check(
            server.Requests.Count > 0 && server.Requests.All(host => host == "api.github.com"),
            "publisher button does not contact community, patch or signed endpoints"
        );
        string corrupt = Path.Combine(root, "catalogs", "subscriptions.json");
        File.WriteAllText(corrupt, "{");
        using var blockedPublisher = Publisher();
        var blocked = new MapCatalogs(root, storage, blockedPublisher);
        server.Requests.Clear();
        await blocked.Refresh(false, default);
        await blocked.Refresh(true, default);
        check(
            !blocked.NeedsRefresh
                && blocked.SettingsError.Length > 0
                && server.Requests.Count == 0
                && !blocked.Sources().Single(s => s.Id == MapCatalogs.Personal).Enabled
                && File.ReadAllText(corrupt) == "{",
            "unreadable subscriptions preserve the file and suppress personal trust and network checks"
        );
    }
}
