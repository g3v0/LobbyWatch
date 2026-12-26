using System.Net;
using System.Net.Http;
using System.Text.Json;
using LobbyWatch;

internal static class SourceTests
{
    public static async Task Run()
    {
        int checks = 0;
        void Verify(bool ok, string message)
        {
            if (!ok)
                throw new Exception(message);
            checks++;
            Console.WriteLine("PASS " + message);
        }
        var release = new
        {
            draft = false,
            html_url = OfficialSources.LegionPage + "/tag/v1",
            tag_name = "v1",
            prerelease = false,
            assets = new[]
            {
                new
                {
                    name = "Legion.w3x",
                    browser_download_url = OfficialSources.LegionPage + "/download/v1/Legion.w3x",
                    digest = "sha256:" + new string('a', 64),
                    id = 1,
                    updated_at = "2026-11-11T00:00:00Z",
                },
            },
        };
        string json = Json.Write(new[] { release });
        var parsed = OfficialSources.ParseLegion(json);
        var current = new OfficialSnapshot(DateTime.UtcNow, parsed);
        Verify(parsed.Count == 1 && parsed[0].Sha256 == new string('a', 64), "publisher digest parsed");
        Verify(
            OfficialSources.Match(current, "renamed.w3x", new string('a', 64), DateTime.UtcNow).Status
                == "Official release match",
            "exact bytes recognized despite rename"
        );
        Verify(
            OfficialSources.Match(current, "Legion.w3x", new string('b', 64), DateTime.UtcNow)
                is { Kind: SourceKind.NameDifferentHash, Status: "Fake map" },
            "same name with different bytes is a different file"
        );
        Verify(
            OfficialSources.Match(current, "different.w3x", new string('b', 64), DateTime.UtcNow).Status
                == "No official hash match",
            "unknown name is not a proven mismatch"
        );
        Verify(
            OfficialSources.Match(current, "Legion.w3x", new string('a', 64), DateTime.UtcNow.AddDays(2))
                is { Kind: SourceKind.Exact, Status: "Official release match" }
                && OfficialSources.Match(current, "Legion.w3x", new string('b', 64), DateTime.UtcNow.AddDays(2)).Kind
                    == SourceKind.NameDifferentHash,
            "a list more than a day old still says what the publisher listed"
        );
        var noHash = new OfficialSnapshot(
            DateTime.UtcNow,
            OfficialSources.ParseLegion(json.Replace("sha256:" + new string('a', 64), ""))
        );
        Verify(
            OfficialSources.Match(noHash, "Legion.w3x", new string('b', 64), DateTime.UtcNow).Status
                == "Official hash unavailable",
            "missing digest cannot confer trust"
        );
        Verify(
            OfficialSources
                .Match(current, "TowerSurvivorsv2.w3x", new string('b', 64), DateTime.UtcNow)
                .Status.Contains("verification needed"),
            "Hive reference alone cannot confer trust"
        );
        try
        {
            OfficialSources.ParseLegion(json.Replace("team-oze/Legion-TD", "imposter/Legion-TD"));
            throw new Exception("Spoofed source accepted");
        }
        catch (InvalidDataException)
        {
            checks++;
        }
        string state = Path.Combine(Path.GetTempPath(), "WC3Sources-" + Guid.NewGuid().ToString("N"));
        try
        {
            var handler = new FixtureHandler(json) { UnavailableOnce = true };
            // No Reforged releases in this fixture. Its own publisher checks run below.
            using var client = new HttpClient(handler);
            using var service = new OfficialSources(state, client, null, ReviewedDefinitions.Bundled.Value, null);
            await service.Refresh(true, CancellationToken.None);
            Verify(
                handler.Requests.Count(url => url == GitHubPublisher.Legion.Api(1)) == 2,
                "A publisher 503 retries the same release page once"
            );
            Verify(
                service.Snapshot.Releases.Count == 1 && File.Exists(Path.Combine(state, "official-sources.json")),
                "source refresh saved atomically"
            );
            using var catalog = new Catalog(Path.Combine(state, "claims.sqlite"));
            using (var hostCatalog = new Catalog(Path.Combine(state, "corrections.sqlite")))
            {
                var digest = new string('b', 40);
                hostCatalog.RecordFingerprint(
                    new(Path.Combine(state, "Legion.w3x"), new string('a', 64), 1, 1, "fixture", digest)
                );
                var evidence = new HostHistory.Evidence(
                    digest,
                    "Legion.w3x",
                    "Legion",
                    MapReputationKind.FraudulentClaim
                );
                const string host = "FixtureHost#3301";
                Wc3.SimpleApi.BattleTag.TryParse(host, out var tag);
                hostCatalog.UpdateHostRecords(
                    Enumerable
                        .Range(1, 3)
                        .Select(i => new HostHistory.Vote(
                            new("fixture", i, 1),
                            tag!.Key,
                            host,
                            TimeSpan.FromMinutes(i * 11).Ticks,
                            true,
                            new(1, 3, 1),
                            Json.Write(evidence)
                        ))
                        .ToList()
                );
                var history = new HostHistory(hostCatalog);
                Verify(history.For(tag!).Cheater, "three old fake votes can raise a warning");
                history.Reassess(
                    service.Snapshot,
                    new(hostCatalog, ScanService.EngineVersion, ScanService.DefinitionsOnly, service)
                );
                Verify(
                    history.For(tag!) is { Cheater: false, Legit: 3, Fake: 0 },
                    "a publisher correction revisits saved host votes"
                );
            }
            var hash = new string('9', 64);
            OfficialNameCheck Claim(
                OfficialSnapshot snapshot,
                DateTime time,
                string title,
                string name = "renamed.w3x"
            ) => MapIdentityReport.OfficialName(catalog, snapshot, time, name, "", [hash], "This file", title);
            Verify(
                Claim(service.Snapshot, DateTime.UtcNow, "Tower Survivors v2.0")
                    is {
                        Result: OfficialNameResult.UnrecognizedFile,
                        DefinitionsRevision: > 0,
                        Flag: MapFlags.NewerUnconfirmed
                    },
                "bundled Tower releases identify an unrecognized file without borrowing a Legion check time"
            );
            foreach (
                var (family, file) in new[]
                {
                    ("Battle Tanks", "Battle Tanks 9.53d Protected.w3x"),
                    ("DBZ Tribute Elite", "DBZ_Tribute_Elite_v2.5zz.w3x"),
                    ("DBZ Tribute Reforged", "Tribute_Reforged_3.1.w3x"),
                    ("DBZ Tribute Hollow", "DBZ_Tribute_Hollow_7.8.1.w3x"),
                    ("YouTD", "YouTD_v1.5_R3_ruins.w3x"),
                }
            )
            {
                Verify(
                    Claim(service.Snapshot, DateTime.UtcNow, "", file)
                        is { Result: OfficialNameResult.UnrecognizedFile } unlisted
                        && unlisted.Name == family
                        && unlisted.Flag == MapFlags.NewerUnconfirmed
                        && !unlisted.Source.Contains("/tag/")
                        && OfficialSources.Match(service.Snapshot, file, hash, DateTime.UtcNow)
                            is { Kind: SourceKind.ManualOnly, Status: "Newer, unconfirmed" },
                    "a higher unconfirmed release does not inherit another series' check for " + family
                );
            }
            const string unfamiliar = "DBZ_Tribute_Elite_v2.5zz_something.w3x";
            var parallel = new OfficialSnapshot(
                DateTime.UtcNow,
                [
                    new("stable", "11.4c-hf9", new string('1', 64), "", "", 1, default, false),
                    new("preview", "11.5-beta5", new string('2', 64), "", "", 2, default, true),
                    new("earlier preview", "11.5-beta4", new string('3', 64), "", "", 3, default, false),
                    new("earlier stable", "11.4c-hf8", new string('4', 64), "", "", 4, default, false),
                ]
            );
            Verify(
                parallel.CurrentRelease(new string('1', 64)) == "Latest stable"
                    && parallel.CurrentRelease(new string('2', 64)) == "Latest beta"
                    && parallel.OlderRelease(new string('1', 64)) == null
                    && parallel.OlderRelease(new string('2', 64)) == null
                    && parallel.OlderRelease(new string('3', 64))?.Latest == "11.5-beta5"
                    && parallel.OlderRelease(new string('4', 64))?.Latest == "11.4c-hf9",
                "an active beta never displaces stable or changes which stable hotfix is current"
            );
            Verify(
                Claim(service.Snapshot, DateTime.UtcNow, "", unfamiliar)
                    is { Name: "DBZ Tribute Elite", Flag: MapFlags.OfficialNameDifferentHash }
                    && OfficialSources.Match(service.Snapshot, unfamiliar, hash, DateTime.UtcNow).Status == "Fake map",
                "an unfamiliar edition suffix cannot establish a comparable new version"
            );
            Verify(
                Claim(service.Snapshot, DateTime.UtcNow, "", "Battle_Tanks_9.22_Protected~2.w3x")
                    is { Flag: MapFlags.OlderUnsupported, Status.Latest: "9.23c", Files.Count: 0 }
                    && Claim(service.Snapshot, DateTime.UtcNow, "Battle Tanks 9.22b").Result
                        == OfficialNameResult.DifferentHash,
                "a Battle Tanks gap is different from an old release with conflicting bytes"
            );
            var oldTank = MapIdentityReport.Resolve(
                catalog,
                state,
                "renamed.w3x",
                "9d48809e503078af3593fa310ade931344a2760e",
                service.Snapshot
            );
            Verify(
                oldTank is { Flags: MapFlags.OlderRelease, Match: null, Official.Status.Version: "9.22c" }
                    && !MapFlagText.Fraud(oldTank.Flags)
                    && oldTank.Describe().Contains("9.23c"),
                "an older signed advertisement retains its identity across renames without local verification"
            );
            var tankAd = new MapReputationLookup(catalog, "fixture", "fixture", service).LookupSha1(
                oldTank.AdvertisedSha1
            );
            var tankFile = tankAd.Matches.Single();
            var listing = PresentationPolicy.ForAdvertised(tankAd, null);
            var checkedFile = PresentationPolicy.ForLocal(tankFile, tankFile.Sha256, null);
            Verify(
                CompactMapStatus.From(listing, flags: oldTank.Flags)
                    is { Caption: "Older release (Advertised)", Strong: false }
                    && CompactMapStatus.From(checkedFile, flags: oldTank.Flags)
                        is { Caption: "Older release (Verified)", Strong: true }
                    && CompactMapStatus.From(
                        PresentationPolicy.ForLocal(null, hash, null),
                        flags: MapFlags.OlderUnsupported
                    )
                        is { Caption: "Older version (Unverified)", Strong: false },
                "one version caption preserves the distinction between an advertisement, checked file and unsupported claim"
            );
            const string newestTank = "8389835f17b3c277f5627d5f77c282d4a94cad971993311e43a0910cab9ef95c";
            Verify(
                service.Snapshot.Identities([], "e996076d1e8224960ca765f58e187ad85bc65deb").SequenceEqual([newestTank])
                    && service.Snapshot.OlderRelease(newestTank) == null
                    && OfficialSources.Match(service.Snapshot, "", newestTank, DateTime.UtcNow).Kind
                        == SourceKind.Exact,
                "Battle Tanks 9.23c resolves by its publisher attachment hash before a local download"
            );
            Verify(
                service.Snapshot.OlderRelease("af38823149602701cd67092079d65d5aa9bd652777af561c744c7599974a3875")
                    is { Version: "1.2 R1", Latest: "1.2 R2" }
                    && service.Snapshot.OlderRelease("51c90acf09f56d0f394c95ff443cefbf3a7d474b14e8d36cf6e8c4900d9ab27b")
                        == null
                    && Claim(service.Snapshot, DateTime.UtcNow, "", "YouTD_v1.2c_ruins_f.w3x").Status?.Latest == "1.2d",
                "YouTD release age never compares Classic with Reforged"
            );
            handler.Body = "<p>Tower Survivors v1.95</p>";
            await service.CheckTower(default);
            Verify(
                service.Snapshot.TowerCheck == null,
                "a reachable page without publisher file metadata supplies no version evidence"
            );
            handler.Body =
                $"<link rel='canonical' href='{OfficialSources.TowerPage}' /><dt>Filename:</dt><dd>TowerSurvivorsv1.95.w3x</dd>";
            await service.CheckTower(default);
            var tower = service.Snapshot;
            DateTime checkedAt = tower.TowerCheck!.CheckedUtc;
            const string speedFile = "TowerSurvivorsv1.262x~1.w3x";
            const string speedTitle = "Tower Survivors 1.26 2x";
            foreach (
                var (title, file, version) in new[]
                {
                    (speedTitle, "renamed.w3x", "1.26"),
                    ("To wer Sur vivors v1.26 2 x", "renamed.w3x", "1.26"),
                    ("", speedFile, "1.26"),
                    ("Tower Survivors v1.26 2X", "TowerSurvivorsv1.26_2x.w3x", "1.26"),
                    ("|cffff0000Tower Survivors|r v1.31\u00a02\u200bх", "renamed.w3x", "1.31"),
                    ("Tower Survivors 1.25.9.2 (2×)", "renamed.w3x", "1.25.9.2"),
                    ("", "Tower_Survivors_v1.90-x2.w3x", "1.90"),
                }
            )
            {
                foreach (var time in new[] { checkedAt, checkedAt.AddHours(1) })
                {
                    var variant = Claim(tower, time, title, file);
                    Verify(
                        variant
                            is {
                                Result: OfficialNameResult.UnrecognizedFile,
                                Flag: MapFlags.OfficialNameDifferentHash,
                                Status: null,
                                Files.Count: 0,
                            }
                            && variant.Conclusion.Contains($"2x variant of Tower Survivors {version}."),
                        $"Tower multiplier stays separate from the release number in {title} / {file} at {time:u}"
                    );
                }
            }
            var tower126 = tower.AllReleases.Single(r => r.Family == "Tower Survivors" && r.Version == "1.26");
            Verify(
                PublisherVersionClaim.TowerFileVersion("TowerSurvivorsv1.26 2x.w3x") == null
                    && PublisherVersionClaim.TowerFileVersion(tower126.Name) == "1.26"
                    && OfficialSources.Match(tower, speedFile, hash, checkedAt)
                        is { Kind: SourceKind.NameDifferentHash, Status: "Fake map" }
                    && OfficialSources.Match(tower, speedFile, tower126.Sha256, checkedAt).Kind == SourceKind.Exact
                    && MapIdentityReport
                        .OfficialName(
                            catalog,
                            tower,
                            checkedAt,
                            speedFile,
                            "",
                            [tower126.Sha256],
                            "This file",
                            speedTitle
                        )
                        .Flag == MapFlags.OlderRelease,
                "a multiplier cannot update Hive's latest version or override verified Tower bytes"
            );
            Verify(
                Claim(tower, checkedAt, speedTitle, tower126.Name).Result == OfficialNameResult.DifferentHash
                    && Claim(tower, checkedAt, "Tower Survivors v1.26", speedFile).Result
                        == OfficialNameResult.DifferentHash
                    && Claim(tower, checkedAt, "Tower Survivors v1.262").Flag == MapFlags.UnpublishedVersion
                    && Claim(tower, checkedAt, "Tower Survivors Endless Ascension v1.26 2x").Flag == MapFlags.None,
                "a variant label cannot cancel a separate original claim or change another edition"
            );
            string speedPath = Path.Combine(state, speedFile);
            var speedReview = new MapFolderReview(catalog, service, ScanService.DefinitionsOnly).Classify(
                state,
                [new(speedPath, null, new(speedPath, hash, 1, 1, "sample"))],
                default
            );
            Verify(
                speedReview.Files.Single() is { Flagged: true, CanQuarantine: false, CanRecycle: false },
                "an unlisted Tower variant is flagged without making missing history a removal reason"
            );
            using (var reopened = new OfficialSources(state))
                Verify(
                    reopened.Snapshot.TowerCheck == tower.TowerCheck
                        && Claim(reopened.Snapshot, checkedAt, "Tower Survivors v2.0").Flag
                            == MapFlags.UnpublishedVersion,
                    "reopening the app preserves the publisher check and its original time"
                );
            foreach (
                var claim in new[]
                {
                    Claim(tower, checkedAt, "Tower Survivors v2.0"),
                    Claim(tower, checkedAt.AddMinutes(30), "", "TowerSurvivorsv2.0~2.w3x"),
                }
            )
                Verify(
                    claim is { Flag: MapFlags.UnpublishedVersion, Source: OfficialSources.TowerPage }
                        && claim.ListReadUtc == checkedAt
                        && claim.Conclusion.Contains("1.95"),
                    "fresh version rejection names its publisher, checked version and time"
                );
            Verify(
                Claim(tower, checkedAt.AddMinutes(30).AddTicks(1), "Tower Survivors v2.0").Flag
                    == MapFlags.NewerUnconfirmed
                    && Claim(tower, checkedAt.AddTicks(-1), "Tower Survivors v2.0").Flag == MapFlags.NewerUnconfirmed
                    && Claim(tower, checkedAt, "Tower Survivors v1-95").Result == OfficialNameResult.UnrecognizedFile,
                "expired and future publisher reads cannot disprove a version claim"
            );
            Verify(
                Claim(tower, checkedAt, "Tower Survivors Endless Ascension v3.4").Flag == MapFlags.None
                    && Claim(tower, checkedAt, "", "TowerSurvivors-EndlessAscension-v3.4.w3x").Flag == MapFlags.None
                    && Claim(tower, checkedAt, "Direct Strike 7.0").Result == OfficialNameResult.UnrecognizedFile
                    && Claim(tower with { Definitions = null }, checkedAt, "Tower Survivors v1.90").Flag
                        == MapFlags.None,
                "an unrelated Tower check cannot make a new Direct Strike version an unpublished claim"
            );
            const string strikeHash = "c0508527b1e1d9af728eeeb835ed054ccb318e7d02f7ee451603677cfc1a8863";
            const string strikeLobby = "507bd1d2fe2817e76190e8ee2dc22d44ecdec678";
            Verify(
                tower.Identities([], strikeLobby).SequenceEqual([strikeHash])
                    && OfficialSources.Match(tower, "", strikeHash, checkedAt).Kind == SourceKind.Exact
                    && Claim(tower, checkedAt, "Direct Strike 6.5.13f").Result == OfficialNameResult.DifferentHash,
                "the signed Direct Strike upload binds both digests and rejects a different file at the same version"
            );
            const string tower190 = "84c085f370517e184ba57c8fa85102a066d3d1b78d2e9f62396eb695ec4664e8";
            Verify(
                Claim(tower, checkedAt, "Tower Survivors v1.90")
                    is { Flag: MapFlags.OfficialNameDifferentHash, Source: OfficialSources.TowerPage },
                "a known older release with different bytes fails the signed hash check"
            );
            Verify(
                MapIdentityReport
                    .OfficialName(
                        catalog,
                        tower,
                        checkedAt.AddDays(1),
                        "renamed.w3x",
                        "",
                        [tower190],
                        "This file",
                        "Tower Survivors v1.90"
                    )
                    .Result == OfficialNameResult.Match,
                "the historical Tower release matches after the latest-version check expires"
            );
            handler.Body = handler.Body.Replace("1.95", "2.0");
            await service.CheckTower(default);
            Verify(
                Claim(service.Snapshot, DateTime.UtcNow, "Tower Survivors v2.0")
                    is {
                        Result: OfficialNameResult.UnrecognizedFile,
                        Flag: MapFlags.AnnouncedVersion,
                        Source: OfficialSources.TowerPage
                    },
                "a new version listing withdraws the unpublished claim without authenticating an unknown file"
            );
            handler.Body = "{invalid";
            try
            {
                await service.Refresh(true, CancellationToken.None);
                throw new Exception("Invalid feed accepted");
            }
            catch (JsonException) { }
            Verify(
                service.Snapshot.Releases.Count == 1 && service.LastError.Length > 0,
                "failed refresh preserves previous snapshot with explicit error"
            );
            handler.Timeout = true;
            try
            {
                await service.Refresh(true, CancellationToken.None);
                throw new Exception("Timeout accepted");
            }
            catch (TimeoutException) { }
            Verify(service.LastError.Contains("timed out"), "HTTP timeout is an explicit unavailable result");
            await PublisherChecks(Path.Combine(state, "publishers"), json, Verify);
            await ReviewedDefinitionTests.Run(Path.Combine(state, "reviewed"), Verify);
            await CatalogSubscriptionTests.Run(Path.Combine(state, "subscriptions"), Verify);
        }
        finally
        {
            if (Directory.Exists(state))
                Directory.Delete(state, true);
        }
        Console.WriteLine($"{checks} source checks passed.");
    }

    static async Task PublisherChecks(string state, string legion, Action<bool, string> check)
    {
        Directory.CreateDirectory(state);
        var repo = GitHubPublisher.Reforged;
        var handler = new FixtureHandler(legion.Replace("Legion.w3x", "Legion_TD_1_Team_OZE.w3x"));
        using var client = new HttpClient(handler);
        using var service = new OfficialSources(state, client, null, ReviewedDefinitions.Bundled.Value, null);
        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        var manager = new MapCatalogs(state, catalog, service);
        CatalogSource Status(string id) => manager.Sources().Single(s => s.Id == id);
        var first = manager.Maps(MapCatalogs.Signed).Single(m => m.Family == repo.Family && m.Version == "2.1e");
        var digest = new string('c', 64);
        object Asset(string tag, string version, string? hash, bool prerelease = false)
        {
            string name = $"Tribute_Reforged_{version}.w3x";
            return new
            {
                draft = false,
                prerelease,
                tag_name = tag,
                html_url = repo.Page + "/tag/" + tag,
                assets = new[]
                {
                    new
                    {
                        name,
                        digest = hash == null ? null : "sha256:" + hash,
                        id = 17,
                        updated_at = "2026-11-01T00:00:00Z",
                        browser_download_url = repo.Page + "/download/" + tag + "/" + name,
                    },
                },
            };
        }
        string good = Json.Write(
            new[]
            {
                Asset("version-2.1e", "2.1e", null),
                Asset("v2.1f", "2.1f", digest),
                Asset("version-2.1f", "2.1f", digest),
                Asset("version-2.1g", "2.1g", null),
                Asset("version-0.84", "0.84_beta", null, prerelease: true),
                Asset("version-0.64a-release", "0.64a_beta", digest, prerelease: true),
                Asset("2021-02-21-396f401", "dont_download", digest, prerelease: true),
            }
        );
        var extra = new OfficialSnapshot(DateTime.UtcNow, OfficialSources.ParseLegion(legion));
        check(
            !extra.VersionChecks.Any()
                && extra.CurrentRelease(new string('a', 64)) == null
                && OfficialSources.Match(extra, "Legion.w3x", new string('a', 64), DateTime.UtcNow).Kind
                    == SourceKind.Exact,
            "auxiliary maps in the repository keep their exact match without setting the series version"
        );
        handler.Reforged = good;
        await manager.Refresh(true, default, repo.Id);
        var read = service.Snapshot.CheckedFor(repo.Family);
        check(
            handler.Requests.SequenceEqual([repo.Api(1)])
                && read != default
                && service.Snapshot.CheckedUtc == default
                && Status(repo.Id) is { Enabled: true, Count: 4, Error: "", Metadata.Family: "DBZ Tribute Reforged" },
            "Reforged reads both production tag formats and skips legacy development archives"
        );
        check(
            manager.Browse().Single(row => row.Map.Sha256 == digest).Sources == repo.Publisher,
            "two tags publishing the same bytes credit their publisher once"
        );
        check(
            manager.Sources().Count(s => s.Subscription) == 2
                && !manager.Browse().Any(m => m.Map.CatalogId == MapCatalogs.DirectStrike)
                && manager.Browse(MapCatalogs.Signed, combine: true).Single(m => m.Map.Name == first.Name).Map.Sha256
                    == first.Sha256
                && service.Match(first.Name, new string('b', 64)).Kind == SourceKind.NameDifferentHash,
            "a digestless GitHub listing for an existing signed asset leaves its hash and mismatch evidence intact"
        );
        check(
            OfficialSources.PublisherLabel(repo.Page + "/tag/v2.1f", repo.Publisher) == "DBZ Tribute Reforged (GitHub)",
            "the release evidence shows the publisher and GitHub source together"
        );
        check(
            service.Match("renamed.w3x", digest) is { Kind: SourceKind.Exact, ReleaseFamily: "DBZ Tribute Reforged" }
                && service.Snapshot.OlderRelease(first.Sha256)?.Latest == "2.1f"
                && service.Snapshot.CurrentRelease(digest) == "Latest release"
                && service.Match("Tribute_Reforged_2.1g.w3x", digest).Kind == SourceKind.NameNoDigest
                && MapIdentityReport
                    .OfficialName(
                        catalog,
                        service.Snapshot,
                        read,
                        "unknown.w3x",
                        "",
                        [digest],
                        "File",
                        "DBZ Tribute Reforged v2.1g"
                    )
                    .Result == OfficialNameResult.CannotCompare,
            "direct Reforged hashes advance only this family while new announcements cannot verify a file"
        );
        check(
            PublisherVersionClaim.Missing(service.Snapshot, read, "Tribute_Reforged_2.1h.w3x", "")?.Source == repo.Page
                && PublisherVersionClaim.Missing(service.Snapshot, read.AddMinutes(31), "", "DBZ Tribute Reforged 2.1h")
                    == null
                && PublisherVersionClaim.Missing(service.Snapshot, read, "", "DBZ Tribute Elite 2.1h") == null,
            "short and full names respect the publisher window and other DBZ editions"
        );
        await manager.Refresh(false, default);
        await manager.Refresh(false, default);
        check(
            handler.Requests.SequenceEqual([repo.Api(1), GitHubPublisher.Legion.Api(1)])
                && service.Snapshot.CheckedFor(repo.Family) == read
                && service.Snapshot.VersionChecks.Any(c => c.Family == "Legion TD" && c.Latest == "v1"),
            "automatic checks refresh only due publishers and keep their latest versions independent"
        );
        foreach (
            string invalid in new[] { legion, good.Replace("/download/", "/other/"), good.Replace("v2.1f", "v2.1d") }
        )
        {
            handler.Reforged = invalid;
            await manager.Refresh(true, default, repo.Id);
            check(
                Status(repo.Id).Error != ""
                    && service.Snapshot.CheckedFor(repo.Family) == read
                    && service.Match("", digest).Kind == SourceKind.Exact
                    && Status(MapCatalogs.Legion).Error == "",
                "wrong publisher, path or tag retains the previous per-repository cache"
            );
        }
        manager.Enable(repo.Id, false);
        int before = handler.Requests.Count;
        await manager.Refresh(true, default, repo.Id);
        check(
            handler.Requests.Count == before
                && service.Snapshot.CheckedFor(repo.Family) == default
                && service.Match("", digest).Kind != SourceKind.Exact
                && service.Match("", first.Sha256).Kind == SourceKind.Exact,
            "disabling direct checks leaves signed files active and suppresses forced requests"
        );
        using var reopened = new OfficialSources(state, client, null, ReviewedDefinitions.Bundled.Value, null);
        var after = new MapCatalogs(state, catalog, reopened);
        check(
            reopened.Snapshot.CheckedFor(repo.Family) == default && reopened.Snapshot.CheckedUtc != default,
            "per-series settings survive restart without erasing either cache"
        );
        after.Enable(repo.Id, true);
        after.Enable(MapCatalogs.Signed, false);
        check(
            reopened.Snapshot.CheckedFor(repo.Family) == read
                && reopened.Match("DBZ_Tribute_Reforged_2.1f.w3x", digest).Kind == SourceKind.Exact
                && reopened.Match("Tribute_Reforged_2.1f.w3x", new string('0', 64)).Kind
                    == SourceKind.NameDifferentHash,
            "the cached GitHub hash still identifies the right series without the signed list"
        );
    }

    sealed class FixtureHandler(string body) : HttpMessageHandler
    {
        public string Body = body;
        public bool Timeout;
        public bool UnavailableOnce;
        public string Reforged = "[]";
        public readonly List<string> Requests = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            if (UnavailableOnce && url == GitHubPublisher.Legion.Api(1))
            {
                UnavailableOnce = false;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
            return Timeout
                ? Task.FromException<HttpResponseMessage>(new TaskCanceledException())
                : Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(url == GitHubPublisher.Reforged.Api(1) ? Reforged : Body),
                    }
                );
        }
    }
}
