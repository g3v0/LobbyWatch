using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using LobbyWatch;

internal static class ReviewedDefinitionTests
{
    internal static async Task Run(string state, Action<bool, string> check)
    {
        Delegation(check);
        Directory.CreateDirectory(state);
        using (var offlineSources = new OfficialSources(state))
        using (var emptyCatalog = new Catalog(Path.Combine(state, "bundled.sqlite")))
        {
            var local = new MapReputationLookup(emptyCatalog, "engine", "rules", offlineSources);
            check(
                ReviewedDefinitions.Bundled.Value.Entries.All(m => m.Notes == ""),
                "public definitions omit private review notes"
            );
            foreach (
                var (sha1, sha256) in new[]
                {
                    (
                        "e44ad92638a215e7aa5b1dd77e002718965c847a",
                        "9107d38264946f8091c96728f1262d0015821ca3185d18d65876c94dec3c947e"
                    ),
                    (
                        "93182226690aa54ffefe7693bbb8eed1c4b03cde",
                        "087ba33f54475bdb1ad527760a90c822dc16d14e33582f9b2e211df38773b8a3"
                    ),
                    (
                        "84dbdc44b3d21d6c54decca959862fd5dece4aa3",
                        "6003f067df45004596e1243e95e87df834bbcb94508fae9473115ddba8a1fdae"
                    ),
                }
            )
                check(
                    local.LookupSha1(sha1)
                        is { Held: null, Matches: [{ Kind: MapReputationKind.OfficialRelease } match] }
                        && match.Sha256 == sha256,
                    "bundled DBZ publisher digest pair is available before download"
                );
            foreach (
                var (sha1, sha256) in new[]
                {
                    (
                        "b34450dcfad00db14a220601b52333c3e3679603",
                        "05facbcc0fd4b74648d0bd24aba8d3433b517a3e0066ba161bd8cba2c494f702"
                    ),
                    (
                        "786316f69b39883a9d750752447a74ef504d09e0",
                        "e3f7594978dd347c13a40ad00a555ca83349296eeb7768ae57255d3ba97bc062"
                    ),
                    (
                        "972653a5b052fcc7e5341d9e18cce82c3544cf85",
                        "40b5341c8c035557dfa0bd4969995784e62a3cbe7d95b948091a38875f3ee815"
                    ),
                }
            )
                check(
                    local
                        .LookupSha1(sha1)
                        .Matches.Any(match =>
                            match.Kind == MapReputationKind.OfficialRelease && match.Sha256 == sha256
                        ),
                    "the signed GitHub map identity resolves offline by advertised SHA-1"
                );
            var localOnly = ReviewedDefinitions.Bundled.Value.Entries.Where(m => m.Sha1 == "").ToArray();
            check(
                localOnly.Length == 3
                    && localOnly.All(m =>
                        m.Classification == "known_cheat"
                        && local.LookupSha256(m.Sha256).Kind == MapReputationKind.KnownCheat
                    )
                    && !ReviewedDefinitions.Bundled.Value.Hashes("").Any(),
                "the three file-only warnings work offline and never invent a lobby hash"
            );
            var paired = ReviewedDefinitions
                .Bundled.Value.Entries.Where(m => m.Version == "11.5-beta2" && m.Classification == "known_cheat")
                .ToArray();
            check(
                paired.Length == 2
                    && paired.All(m =>
                        local.LookupSha256(m.Sha256).Kind == MapReputationKind.KnownCheat
                        && local
                            .LookupSha1(m.Sha1)
                            .Matches.Any(v => v.Sha256 == m.Sha256 && v.Kind == MapReputationKind.KnownCheat)
                    ),
                "both legacy beta2 warnings resolve by file and advertised hash"
            );
            const string hf2 = "e0165bbb26831dcd529ee99791b608b6befc45ed0a9f08a6f5180043c5b92633";
            check(
                local.LookupSha256(hf2).Kind == MapReputationKind.KnownCheat
                    && local
                        .LookupSha1("c5d23fb6075166b6686cc392e2c18049e1665cdd")
                        .Matches.Any(m => m.Sha256 == hf2 && m.Kind == MapReputationKind.KnownCheat)
                    && local.LookupSha256("7434af37d4d9b52fd04ebb3243df2a9453d575fc06429d327cc04f6a370fa2a7").Kind
                        == MapReputationKind.OfficialRelease,
                "both reviewed HF2 hashes warn offline while the final Team OZE 11.5 remains official"
            );
            var old = paired[0];
            var original = new CatalogEntry(
                old.Sha256,
                "Legion TD " + old.Version.Replace('-', ' '),
                old.Version,
                "LobbyWatch",
                "known_cheat",
                Family: old.Family
            );
            emptyCatalog.Import(new(1, [original]));
            var subscriptions = new MapCatalogs(state, emptyCatalog, offlineSources);
            check(
                emptyCatalog.Entries().Count == 0
                    && emptyCatalog.Lookup(old.Sha256).Count == 0
                    && subscriptions.Maps(MapCatalogs.Signed).Count(m => m.Sha256 == old.Sha256) == 1,
                "old automatic imports stay out of personal exports and only the signed record supplies the verdict"
            );
            subscriptions = new MapCatalogs(state, emptyCatalog, offlineSources);
            try
            {
                emptyCatalog.LoadWarnings(new(1, [original, original]));
                check(false, "duplicate fallback warning accepted");
            }
            catch (InvalidDataException)
            {
                check(true, "invalid warning reload cannot replace the current set");
            }
            subscriptions.Enable(MapCatalogs.Signed, false);
            check(
                localOnly.Concat(paired).All(m => local.LookupSha256(m.Sha256).Kind == MapReputationKind.KnownCheat),
                "disabling online definitions preserves shipped local warnings"
            );
            subscriptions.Enable(MapCatalogs.Signed, true);
            emptyCatalog.Import(new(1, [original with { Notes = "Personal note" }]));
            check(emptyCatalog.Entries().Single().Notes == "Personal note", "a personal edit survives migration");
            var modifiedLegion = local.LookupSha1("54bbd215eb44b1e5849539c0a9ab5aab68d61d1b");
            check(
                modifiedLegion.Matches is [{ Kind: MapReputationKind.KnownCheat } legion]
                    && legion.Sha256 == "e491c001ebda66cae4c3d54f69e1032e79b939cfe9957c50f04f71b2adfafaa9"
                    && legion.Detail.Contains("reviewed this exact file"),
                "the reviewed Legion variant is identified by digest offline"
            );
            var gold = local.LookupSha1("b8e8b1973b4f97474d06522ac926ea96c55f814d");
            var variant = local.LookupSha1("97c1ae9e90c0c0ca82e8eba8e8e708876d1d10ac");
            check(
                gold is { Held: null, Matches: [{ Kind: MapReputationKind.KnownCheat } cheat32] }
                    && cheat32.Sha256 == "8e68975cb9a4f200d937bed06dac539b7328f474d911d7666c31898d9a0a7c9c"
                    && cheat32.Detail.Contains("reviewed this exact file"),
                "the bundled 3.2 advertisement identifies the reviewed multiplayer gold cheat without a local copy"
            );
            var display = PresentationPolicy.ForAdvertised(variant, null);
            check(
                variant is { Held: null, Matches: [{ Kind: MapReputationKind.UnofficialVariant, Trusted: false } v34] }
                    && v34.Sha256 == "92a03aca48a37f827a577ae936551ae5268a782a7b824cf8848b9b749db3d59f"
                    && display.Sha256 == null
                    && display.EvidenceDetail.Contains("reviewed unofficial variant")
                    && CompactMapStatus.From(display) is { Caption: "Unofficial variant (Advertised)", Strong: false }
                    && OfficialSources.Named(offlineSources.Snapshot, "TowerSurvivors-EndlessAscension-v3.4.w3x").Length
                        == 0
                    && CompactMapStatus.From(PresentationPolicy.ForLocal(v34, v34.Sha256, null))
                        is { Caption: "Unofficial variant (Verified)", Strong: true },
                "the reviewed variant identifies the advertised and verified scopes without granting publisher trust"
            );
        }
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] publicKey = signer.ExportSubjectPublicKeyInfo();
        const string url = "https://example.invalid/definitions.json";
        ReviewedMap Entry(string family, string name, char a, char b, string kind = "trusted_release") =>
            new(family, "Fixture publisher", name, "1", new(a, 40), new(b, 64), kind, url);
        var tower = Entry("Fixture Tower", "FixtureTowerv1.w3x", '1', 'a');
        var tanks = Entry("Fixture Tanks", "FixtureTanksv1.w3x", '2', 'b');
        var cheat = Entry("Fixture Tower", "FixtureOther.w3x", '3', 'c', "known_cheat");
        byte[] Signed(int revision, params ReviewedMap[] entries) =>
            SignPayload(
                Encoding.UTF8.GetBytes(
                    Json.Write(
                        new
                        {
                            schema_version = 1,
                            revision,
                            entries,
                        }
                    )
                )
            );
        byte[] SignPayload(byte[] payload)
        {
            byte[] signature = signer.SignData(
                payload,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation
            );
            return Encoding.UTF8.GetBytes(
                Json.Write(
                    new
                    {
                        schema_version = 1,
                        payload,
                        signature,
                    }
                )
            );
        }
        var withoutSource = System.Text.Json.Nodes.JsonNode.Parse(Json.Write(tower))!.AsObject();
        withoutSource.Remove("source");
        var privateEntries = new[]
        {
            withoutSource,
            System.Text.Json.Nodes.JsonNode.Parse(Json.Write(cheat with { Source = "" }))!.AsObject(),
        };
        var privateSeed = ReviewedDefinitions.Read(
            SignPayload(
                Encoding.UTF8.GetBytes(
                    Json.Write(
                        new
                        {
                            schema_version = 1,
                            revision = 1,
                            entries = privateEntries,
                        }
                    )
                )
            ),
            publicKey
        );
        var privateList = new OfficialSnapshot(default, []) { Definitions = privateSeed };
        check(
            OfficialSources.Named(privateList, tower.Name).Single().Source == tower.Publisher
                && OfficialSources.Match(privateList, "", tower.Sha256, DateTime.UtcNow).Source == tower.Publisher
                && OfficialSources.Match(privateList, "", cheat.Sha256, DateTime.UtcNow).Source == cheat.Publisher,
            "omitted or empty public sources retain the signed publisher's attribution"
        );
        var seed = ReviewedDefinitions.Read(Signed(1, tower, tanks), publicKey);
        var meta = new CatalogSeries(
            tower.Family,
            "Website",
            "manual",
            ["Original"],
            "A reviewer checks new uploads.",
            "Signed files only.",
            tower.Publisher,
            Homepage: url
        );
        byte[] WithSeries(params CatalogSeries[] series) =>
            SignPayload(
                Encoding.UTF8.GetBytes(
                    Json.Write(
                        new
                        {
                            schema_version = 2,
                            revision = 3,
                            series,
                            entries = new[] { tower },
                        }
                    )
                )
            );
        var metadata = ReviewedDefinitions.Read(WithSeries(meta), publicKey);
        check(
            metadata.SeriesFor(tower.Family)?.Page == url && metadata.Find(tower.Sha256) == tower,
            "root metadata and file identities verify together"
        );
        foreach (
            var bad in new[]
            {
                WithSeries(),
                WithSeries(meta, meta),
                WithSeries(meta with { Family = "Other" }),
                WithSeries(meta with { Homepage = "file:///private" }),
                WithSeries(meta with { UpdateMode = "unknown" }),
                WithSeries(meta with { Discord = "https://discord.com/channels/123/456" }),
            }
        )
        {
            try
            {
                ReviewedDefinitions.Read(bad, publicKey);
                check(false, "accepted invalid metadata");
            }
            catch (InvalidDataException)
            {
                check(true, "invalid series metadata rejected");
            }
        }
        var identified = meta with
        {
            Homepage = null,
            SeriesId = "tower",
            Sources = [new("releases", "primary", url), new("discord", "contact", "https://discord.gg/fixture")],
        };
        var edition = tower with { SeriesId = "tower", Edition = "Original", ReleasedOn = new DateOnly(2026, 5, 6) };
        byte[] Catalog(CatalogSeries row, ReviewedMap file) =>
            SignPayload(
                Encoding.UTF8.GetBytes(
                    Json.Write(
                        new
                        {
                            schema_version = 3,
                            revision = 4,
                            series = new[] { row },
                            entries = new[] { file },
                        }
                    )
                )
            );
        byte[] LocalWarning(ReviewedMap file) =>
            SignPayload(
                Encoding.UTF8.GetBytes(
                    Json.Write(
                        new
                        {
                            schema_version = 4,
                            revision = 5,
                            series = new[] { identified },
                            entries = new[] { edition, file },
                        }
                    )
                )
            );
        var warningOnly = cheat with { SeriesId = "tower", Sha1 = "" };
        var warnings = ReviewedDefinitions.Read(LocalWarning(warningOnly), publicKey);
        check(
            warnings.Find(warningOnly.Sha256) == warningOnly && !warnings.Hashes("").Any(),
            "schema 4 accepts file-only warnings without an advertised alias"
        );
        foreach (
            var bad in new[]
            {
                warningOnly with
                {
                    Classification = "trusted_release",
                    Edition = "Original",
                },
                warningOnly with
                {
                    Classification = "unofficial_variant",
                },
                warningOnly with
                {
                    Sha1 = "bad",
                },
                warningOnly with
                {
                    DownloadUrl = url,
                },
            }
        )
        {
            try
            {
                ReviewedDefinitions.Read(LocalWarning(bad), publicKey);
                check(false, "accepted an invalid local warning");
            }
            catch (InvalidDataException)
            {
                check(true, "invalid local warning rejected");
            }
        }
        var renamed = edition with { Family = "Renamed" };
        var latest = ReviewedDefinitions.Read(Catalog(identified with { Family = renamed.Family }, renamed), publicKey);
        check(
            latest.SeriesFor(renamed) is { SeriesId: "tower", Contact: url, Discord: "https://discord.gg/fixture" }
                && latest.Find(tower.Sha256) == renamed
                && latest.Releases.Single().PublishedUtc == renamed.PublishedUtc,
            "stable ID binds the renamed series to its edition, primary release channel and calendar date"
        );
        foreach (
            var bad in new[]
            {
                Catalog(identified, edition with { SeriesId = "other" }),
                Catalog(identified, edition with { Edition = "Remix" }),
                Catalog(identified, edition with { SeriesId = null }),
                Catalog(identified with { Sources = [] }, edition),
                Catalog(
                    identified with
                    {
                        Sources =
                        [
                            new("releases", "primary", url),
                            new("project", "primary", "https://example.invalid/other"),
                        ],
                    },
                    edition
                ),
                Catalog(
                    identified with
                    {
                        Sources = [new("releases", "primary", "https://discord.com/channels/1/2")],
                    },
                    edition
                ),
            }
        )
        {
            try
            {
                ReviewedDefinitions.Read(bad, publicKey);
                check(false, "accepted invalid source or file binding");
            }
            catch (InvalidDataException)
            {
                check(true, "invalid source or file binding rejected");
            }
        }
        var handler = new DefinitionsHandler { Data = Signed(2, tower, tanks, cheat) };
        using var client = new HttpClient(handler);
        const string feed =
            "https://raw.githubusercontent.com/g3v0/lobbywatch-definitions/main/definitions/bundled.json";
        if (Environment.GetEnvironmentVariable("LOBBYWATCH_TEST_LIVE_FIXTURE") is { Length: > 0 } fixture)
        {
            byte[] Read(string name) => File.ReadAllBytes(Path.Combine(fixture, name));
            var key = Read("public-key.der");
            var original = ReviewedDefinitions.Read(Read("base.json"), key);
            string cache = Path.Combine(state, "publisher");
            Directory.CreateDirectory(cache);
            var remote = new DefinitionsHandler { Data = Read("batch1.json") };
            using var transport = new HttpClient(remote);
            using (var live = new OfficialSources(cache, transport, feed, original, key))
            {
                await live.RefreshSelected(true, CancellationToken.None, MapCatalogs.Signed);
                check(
                    original.Revision == 6 && live.DefinitionsRevision == 10 && live.DefinitionsError == "",
                    "the Linux publisher's four-file batch advances the client by four"
                );
                remote.Data = Read("batch2.json");
                await live.RefreshSelected(true, CancellationToken.None, MapCatalogs.Signed);
                check(
                    live.DefinitionsRevision == 11
                        && live.DefinitionsError == ""
                        && remote.DefinitionsRequests == 2
                        && live.Snapshot.Definitions!.Find(new string('3', 64))?.Version == "1.96"
                        && live.Snapshot.Definitions.SeriesFor("Battle Tanks")?.Publisher == "Battle Tanks Team",
                    "the next batch preserves earlier releases and signed series"
                );
                remote.Data = Read("batch3.json");
                await live.RefreshSelected(true, CancellationToken.None, MapCatalogs.Signed);
                check(
                    live.DefinitionsRevision == 76
                        && live.DefinitionsError == ""
                        && live.Snapshot.Definitions!.Entries.Count() == 76,
                    "a year-old permanent authorization accepts 70 cumulative releases"
                );
            }
            using var cold = new OfficialSources(cache, transport, feed, original, key);
            check(
                cold.DefinitionsRevision == 76
                    && cold.DefinitionsError == ""
                    && cold.Snapshot.Definitions!.Entries.Count() == 76,
                "restart loads the complete delegated catalog offline"
            );
            remote.Data = Read("batch1.json");
            try
            {
                await cold.RefreshSelected(true, CancellationToken.None, MapCatalogs.Signed);
            }
            catch (InvalidDataException) { }
            check(
                cold.DefinitionsRevision == 76
                    && cold.DefinitionsError != ""
                    && File.ReadAllBytes(Path.Combine(cache, "reviewed-definitions.json"))
                        .SequenceEqual(Read("batch3.json")),
                "replaying a previous public commit cannot replace a newer cached batch"
            );
            remote.Data = Read("revoked.json");
            await cold.RefreshSelected(true, CancellationToken.None, MapCatalogs.Signed);
            check(
                cold.DefinitionsRevision == 77
                    && cold.DefinitionsError == ""
                    && cold.Snapshot.Definitions!.Entries.Count() == 6,
                "a new root supersedes the permanent grant"
            );
            using var restarted = new OfficialSources(cache, transport, feed, original, key);
            remote.Data = Read("batch3.json");
            try
            {
                await restarted.RefreshSelected(true, CancellationToken.None, MapCatalogs.Signed);
            }
            catch (InvalidDataException) { }
            check(
                restarted.DefinitionsRevision == 77
                    && restarted.DefinitionsError != ""
                    && File.ReadAllBytes(Path.Combine(cache, "reviewed-definitions.json"))
                        .SequenceEqual(Read("revoked.json")),
                "revocation survives restart and replay of the old signed chain"
            );
        }
        string upgrade = Path.Combine(state, "upgrade");
        Directory.CreateDirectory(upgrade);
        string oldFile = Path.Combine(upgrade, "reviewed-definitions.json");
        var oldBytes = Signed(2, tower);
        File.WriteAllBytes(oldFile, oldBytes);
        var upgradeHandler = new DefinitionsHandler { Data = WithSeries(meta) };
        using (var upgradeClient = new HttpClient(upgradeHandler))
        using (var upgraded = new OfficialSources(upgrade, upgradeClient, feed, metadata, publicKey))
        {
            check(
                upgraded.DefinitionsRevision == 3
                    && upgraded.DefinitionsError == ""
                    && upgraded.DefinitionsCheckedUtc == default
                    && File.ReadAllBytes(oldFile).SequenceEqual(oldBytes),
                "a verified older disk cache leaves the bundled revision active without a false error or check time"
            );
            await upgraded.RefreshSelected(false, CancellationToken.None, MapCatalogs.Signed);
            check(
                upgradeHandler.DefinitionsRequests == 1
                    && upgraded.DefinitionsError == ""
                    && File.ReadAllBytes(oldFile).SequenceEqual(upgradeHandler.Data),
                "the new client can immediately pull the new schema and refresh the older cache"
            );
            upgradeHandler.Data = SignPayload(
                Encoding.UTF8.GetBytes(
                    Json.Write(
                        new
                        {
                            schema_version = 5,
                            revision = 4,
                            future_field = true,
                            entries = new[] { tower },
                        }
                    )
                )
            );
            try
            {
                await upgraded.RefreshSelected(true, CancellationToken.None, MapCatalogs.Signed);
            }
            catch (InvalidDataException) { }
            check(
                upgraded.DefinitionsRevision == 3
                    && upgraded.DefinitionsError.Contains("Update the app")
                    && !upgraded.DefinitionsError.Contains("future_field"),
                "future signed schemas give an actionable upgrade message"
            );
        }
        File.WriteAllBytes(oldFile, Signed(3, tower));
        using (var conflict = new OfficialSources(upgrade, client, feed, metadata, publicKey))
            check(
                conflict.DefinitionsError.Contains("could not be verified")
                    && ReferenceEquals(conflict.Snapshot.Definitions, metadata),
                "an equal-revision cache conflict still reports an error"
            );
        using var sources = new OfficialSources(
            state,
            client,
            OfficialSources.DefinitionsEndpoint(state, null),
            seed,
            publicKey
        );
        using var catalog = new Catalog(Path.Combine(state, "fixture.sqlite"));
        var checkedAt = DateTime.UtcNow.AddMinutes(-2);
        var dated = ReviewedDefinitions.Read(Signed(2, tower with { LatestCheckedUtc = checkedAt }, tanks), publicKey);
        var datedSnapshot = new OfficialSnapshot(DateTime.UtcNow, []) { Definitions = dated };
        OfficialNameCheck DatedClaim(string family, DateTime now) =>
            MapIdentityReport.OfficialName(
                catalog,
                datedSnapshot,
                now,
                "renamed.w3x",
                "",
                [new string('d', 64)],
                "This file",
                family + " v2"
            );
        check(
            DatedClaim(tower.Family, DateTime.UtcNow).Flag == MapFlags.UnpublishedVersion
                && DatedClaim(tanks.Family, DateTime.UtcNow).Result == OfficialNameResult.UnrecognizedFile
                && DatedClaim(tower.Family, checkedAt.AddMinutes(31)).Result == OfficialNameResult.UnrecognizedFile,
            "latest-version evidence expires independently of a supported series hash check"
        );
        var generic = MapIdentityReport.Resolve(
            catalog,
            state,
            "renamed.w3x",
            new string('9', 40),
            datedSnapshot,
            mapName: "Fixture Tower 0.9"
        );
        check(
            generic.Official is { Result: OfficialNameResult.UnrecognizedFile, Status.Version: "0.9", Files.Count: 0 }
                && generic.Flags == MapFlags.OlderUnsupported
                && generic.AdvertisedFingerprint == null
                && MapIdentityReport
                    .Resolve(catalog, state, "renamed.w3x", tower.Sha1, datedSnapshot, mapName: "Fixture Tower")
                    .Flags == MapFlags.None,
            "an unlisted older version stays unsupported without claiming a comparison or local verification"
        );
        var signedBeta = ReviewedDefinitions.Bundled.Value.Releases.First(r =>
            r.Definition!.Family == "Legion TD" && r.Version == "11.5-beta"
        );
        var direct = signedBeta with { Version = "v" + signedBeta.Version, Definition = null };
        var overlapping = new OfficialSnapshot(DateTime.UtcNow, [direct])
        {
            Definitions = ReviewedDefinitions.Bundled.Value,
        };
        var repeated = MapIdentityReport.OfficialName(
            catalog,
            overlapping,
            DateTime.UtcNow,
            direct.Name,
            "",
            [new string('d', 64)],
            "This file",
            "Legion TD 11.5-beta Team OZE"
        );
        check(
            repeated is { Result: OfficialNameResult.DifferentHash, Version: "v11.5-beta", Files.Count: 1 }
                && repeated.Files[0].Sha1 == signedBeta.Definition!.Sha1
                && repeated.Files[0].Sha256 == signedBeta.Sha256,
            "an overlapping signed and GitHub release has one tag and one hash pair"
        );
        var replaced = MapIdentityReport.OfficialName(
            catalog,
            overlapping with
            {
                Releases = [direct, direct with { Sha256 = new string('f', 64), Superseded = true }],
            },
            DateTime.UtcNow,
            direct.Name,
            "",
            [new string('d', 64)],
            "This file"
        );
        check(
            replaced.Version == "v11.5-beta"
                && replaced.Files.Count == 2
                && replaced.Files.Count(f => f.Superseded) == 1,
            "coalescing duplicate release labels preserves different uploads of the same version"
        );
        var lookup = new MapReputationLookup(catalog, "engine", "rules", sources);
        var advertised = MapIdentityReport.Resolve(catalog, state, tower.Name, tower.Sha1, sources.Snapshot);
        check(
            advertised.AdvertisedFingerprint == null
                && advertised.ReviewedSha256 == tower.Sha256
                && advertised.AdvertisedSha256Text.Contains("signed LobbyWatch definitions"),
            "the advertised digest pair identifies its signed source before the file is downloaded"
        );
        check(
            lookup.LookupSha1(tower.Sha1) is { Held: null, Matches: [{ Kind: MapReputationKind.OfficialRelease }] }
                && sources.Match("renamed.w3x", tower.Sha256).Kind == SourceKind.Exact,
            "bundled reviewed hashes identify an advertised release offline without asserting a local copy"
        );
        var comparison = MapIdentityReport.OfficialName(
            catalog,
            sources.Snapshot,
            DateTime.UtcNow,
            tower.Name,
            "",
            [tanks.Sha256],
            "This file"
        );
        check(
            comparison.Result == OfficialNameResult.DifferentHash && comparison.Files.Single().Sha1 == tower.Sha1,
            "a listed map from another family does not verify a claimed publisher filename"
        );
        check(
            OfficialSources.NamedLike(sources.Snapshot, "Fixture Tower v1").Length == 1
                && OfficialSources.NamedLike(sources.Snapshot, "Fixture Tower v1.1").Length == 0,
            "reviewed release titles require the full family and version"
        );
        catalog.Import(new(1, [new(cheat.Sha256, "Decision", "", "", "personal_trust")]));
        await sources.Refresh(false, CancellationToken.None);
        check(
            handler.DefinitionsAddress == feed
                && sources.DefinitionsRevision == 2
                && sources.DefinitionsCheckedUtc != default,
            "a scheduled check without configuration downloads and verifies the default signed feed"
        );
        check(
            lookup.LookupSha256(cheat.Sha256)
                is { Kind: MapReputationKind.KnownCheat, OfficialSource.Kind: SourceKind.ReviewedCheat }
                && catalog.Lookup(cheat.Sha256).Single().Classification == "personal_trust",
            "signed known-cheat updates take precedence without overwriting the user's decision"
        );
        var cached = sources.Snapshot.Definitions;
        await sources.Refresh(false, CancellationToken.None);
        check(
            handler.DefinitionsRequests == 1 && !sources.NeedsRefresh,
            "successful definitions check waits until the next scheduled refresh"
        );
        // A different ECDSA signature over identical bytes is allowed at the same revision.
        handler.Data = Signed(2, tower, tanks, cheat);
        await sources.Refresh(true, CancellationToken.None);
        check(
            ReferenceEquals(cached, sources.Snapshot.Definitions),
            "resigning the same contents preserves the active definitions"
        );

        async Task Reject(byte[] replacement, string reason)
        {
            handler.Data = replacement;
            try
            {
                await sources.Refresh(true, CancellationToken.None);
                throw new Exception("Unexpectedly accepted " + reason);
            }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { }
            using var offline = new OfficialSources(state, client, null, seed, publicKey);
            check(
                ReferenceEquals(cached, sources.Snapshot.Definitions)
                    && offline.Match("", cheat.Sha256).Kind == SourceKind.ReviewedCheat,
                reason + " preserves the last good definitions on disk and in memory"
            );
        }
        await Reject(Signed(1, tower, tanks), "rollback");
        await Reject(Signed(2, tower), "conflicting contents at one revision");
        await Reject(Signed(3, tower, tower with { Classification = "known_cheat" }), "duplicate SHA-256");
        await Reject(Signed(3, tower with { Source = "file:///fixture" }), "invalid source");
        await Reject(Signed(3, tower with { Classification = "personal_trust" }), "personal trust in a feed");
        var forged = System.Text.Json.Nodes.JsonNode.Parse(Signed(3))!;
        forged["signature"] = Convert.ToBase64String(new byte[64]);
        var invalidSignature = Encoding.UTF8.GetBytes(forged.ToJsonString());
        await Reject(invalidSignature, "invalid signature");
        await FeedDelivery(
            Path.Combine(state, "delivery"),
            seed,
            publicKey,
            Signed(2, tower, tanks, cheat),
            Signed(1, tower, tanks),
            invalidSignature,
            check
        );

        handler.FailLegion = true;
        var collision = tanks with { Sha1 = tower.Sha1 };
        handler.Data = Signed(3, tower, collision);
        try
        {
            await sources.Refresh(true, CancellationToken.None);
            throw new Exception("Expected failed Legion request");
        }
        catch (HttpRequestException) { }
        check(
            lookup.LookupSha256(cheat.Sha256).Kind == MapReputationKind.PersonalTrust
                && lookup.LookupSha1(tower.Sha1) is { IsAmbiguous: true, Held: null },
            "a new complete snapshot withdraws a reviewed decision and preserves SHA-1 ambiguity despite an unrelated source failure"
        );
        check(
            MapIdentityReport.Resolve(catalog, state, tower.Name, tower.Sha1, sources.Snapshot)
                is {
                    Ambiguous: true,
                    Match: null,
                    ReviewedSha256.Length: 0,
                    Official.Result: OfficialNameResult.CannotCompare
                },
            "advertised identity comparisons never choose an ambiguous reviewed hash"
        );
        check(
            MapIdentityReport.Resolve(catalog, state, "FixtureTower_v99.w3x", tower.Sha1, sources.Snapshot)
                is { Ambiguous: true, Match: null, Flags: MapFlags.None },
            "an ambiguous digest cannot trigger a supported-series verdict"
        );
        string portable = Path.Combine(state, "definitions-url.txt");
        File.WriteAllText(portable, " \n");
        check(OfficialSources.DefinitionsEndpoint(state, " ") == feed, "blank overrides leave the public feed active");
        File.WriteAllText(portable, "http://example.invalid/insecure");
        using (
            var invalid = new OfficialSources(
                state,
                client,
                OfficialSources.DefinitionsEndpoint(state, null),
                seed,
                publicKey
            )
        )
            check(
                invalid.DefinitionsUrl == "" && invalid.DefinitionsError.Contains("HTTPS"),
                "a malformed explicit override reports an error without contacting another host"
            );
        File.WriteAllText(portable, url + "\n");
        check(
            OfficialSources.DefinitionsEndpoint(state, null) == url
                && OfficialSources.DefinitionsEndpoint(state, " https://override.invalid/feed ")
                    == "https://override.invalid/feed",
            "a portable definitions endpoint is overridable with the environment setting"
        );
        File.WriteAllText(Path.Combine(state, "reviewed-definitions.json"), "{}");
        using var recovered = new OfficialSources(state, client, url, seed, publicKey);
        check(
            ReferenceEquals(recovered.Snapshot.Definitions, seed)
                && recovered.LastError.Contains("could not be verified"),
            "a corrupted saved envelope falls back to the signed bundled definitions"
        );
    }

    sealed class DeliveryHandler : HttpMessageHandler
    {
        internal readonly List<long> Starts = [];
        internal readonly List<(string Url, string Accept)> Requests = [];
        internal readonly Queue<HttpResponseMessage> Responses = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Starts.Add(Stopwatch.GetTimestamp());
            Requests.Add((request.RequestUri!.AbsoluteUri, request.Headers.Accept.ToString()));
            return Task.FromResult(Responses.Dequeue());
        }
    }

    static async Task FeedDelivery(
        string folder,
        ReviewedDefinitions seed,
        byte[] key,
        byte[] valid,
        byte[] older,
        byte[] forged,
        Action<bool, string> check
    )
    {
        const string raw = OfficialSources.DefaultDefinitionsUrl;
        const string api =
            "https://api.github.com/repos/g3v0/lobbywatch-definitions/contents/definitions/bundled.json?ref=main";
        var server = new DeliveryHandler();
        using var http = new HttpClient(server);
        using var source = new OfficialSources(folder, http, raw, seed, key);
        Task Refresh() => source.RefreshSelected(true, CancellationToken.None, MapCatalogs.Signed);
        static HttpResponseMessage Unavailable() => new(HttpStatusCode.ServiceUnavailable);
        static HttpResponseMessage BadGateway() => new(HttpStatusCode.BadGateway);
        static HttpResponseMessage Ok(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        var busy = Unavailable();
        busy.Headers.RetryAfter = new(TimeSpan.FromSeconds(2));
        server.Responses.Enqueue(busy);
        server.Responses.Enqueue(Ok(valid));
        await Refresh();
        check(
            Stopwatch.GetElapsedTime(server.Starts[0], server.Starts[1]) >= TimeSpan.FromMilliseconds(1900),
            "A longer Retry-After delays the signed feed fallback"
        );
        var verified = source.Snapshot.Definitions;
        var lastCheck = source.DefinitionsCheckedUtc;
        string cache = Path.Combine(folder, "reviewed-definitions.json");
        check(
            server.Requests is [(raw, ""), (api, "application/vnd.github.raw+json")]
                && source.DefinitionsUrl == raw
                && source.DefinitionsRevision == 2
                && source.DefinitionsError == ""
                && lastCheck != default
                && File.ReadAllBytes(cache).SequenceEqual(valid),
            "a default feed 503 falls back once to the same signed file on main and saves the verified bytes"
        );

        async Task Reject(string reason, params HttpResponseMessage[] responses)
        {
            server.Requests.Clear();
            foreach (var response in responses)
                server.Responses.Enqueue(response);
            var before = source.DefinitionsCheckedUtc;
            try
            {
                await Refresh();
                throw new Exception("Unexpectedly accepted " + reason);
            }
            catch (Exception e) when (e is InvalidDataException or HttpRequestException) { }
            check(
                server.Requests.Count == responses.Length
                    && server.Requests[0] == (source.DefinitionsUrl, "")
                    && source.DefinitionsError != ""
                    && source.DefinitionsCheckedUtc == before
                    && ReferenceEquals(verified, source.Snapshot.Definitions)
                    && File.ReadAllBytes(cache).SequenceEqual(valid),
                reason + " preserves the verified catalog and does not trigger extra downloads"
            );
        }

        await Reject("two unavailable hosts", Unavailable(), Unavailable());
        await Reject("forged API response", BadGateway(), Ok(forged));
        await Reject("API rollback", BadGateway(), Ok(older));
        await Reject("oversized API response", BadGateway(), Ok(new byte[ReviewedDefinitions.MaxBytes + 1]));
        await Reject(
            "API redirect",
            BadGateway(),
            new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(raw) } }
        );
        await Reject("forged raw response", Ok(forged));
        await Reject("missing file", new HttpResponseMessage(HttpStatusCode.NotFound));
        await Reject("rate limit", new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        source.Configure(true, true, "https://mirror.invalid/bundled.json");
        await Reject("custom mirror 503", Unavailable());
    }

    static void Delegation(Action<bool, string> check)
    {
        // Optional operator-supplied public evidence for cross-platform verification.
        if (Environment.GetEnvironmentVariable("LOBBYWATCH_TEST_PERMANENT_PROOF") is { Length: > 0 } proof)
        {
            var verified = ReviewedDefinitions.Read(File.ReadAllBytes(proof));
            var bundled = ReviewedDefinitions.Bundled.Value;
            check(
                ReferenceEquals(bundled, bundled.Accept(verified)),
                "the actual VPS signature authenticates an empty update against the embedded Windows root"
            );
        }
        if (Environment.GetEnvironmentVariable("LOBBYWATCH_TEST_PREVIEW") is { Length: > 0 } path)
        {
            var bytes = File.ReadAllBytes(path);
            check(
                ReviewedDefinitions.VerifyPreview(bytes) is >= 0 and <= 64,
                "Windows grant and VPS signature verified"
            );
            try
            {
                ReviewedDefinitions.Read(bytes);
                check(false, "a preview was treated as a public release");
            }
            catch (InvalidDataException)
            {
                check(true, "the live reader rejects the signed VPS preview");
            }
        }
        using var root = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var delegateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pin = root.ExportSubjectPublicKeyInfo();
        const string live = "lobbywatch.map-additions.live.v2",
            preview = "lobbywatch.map-additions.preview.v1";
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        static byte[] Encode(object o) =>
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                o,
                new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower,
                }
            );
        static object Sign(byte[] data, ECDsa key) =>
            new
            {
                schema_version = 1,
                payload = data,
                signature = key.SignData(
                    data,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation
                ),
            };
        static string Fingerprint(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
        var old = new ReviewedMap(
            "Battle Tanks",
            "BT",
            "Battle_Tanks_9.23c.w3x",
            "9.23c",
            new string('a', 40),
            new string('b', 64),
            "trusted_release"
        );
        var fresh = old with
        {
            Name = "Battle_Tanks_9.24.w3x",
            Version = "9.24",
            Sha1 = new('c', 40),
            Sha256 = new('d', 64),
        };
        var newer = old with
        {
            Name = "Battle_Tanks_9.25.w3x",
            Version = "9.25",
            Sha1 = new('e', 40),
            Sha256 = new('f', 64),
        };
        byte[] Base(int revision) =>
            Encode(
                new
                {
                    schema_version = 2,
                    revision,
                    entries = new[] { old },
                    series = new[]
                    {
                        new CatalogSeries(
                            old.Family,
                            "Discord",
                            "automatic",
                            [],
                            "Approved posts only.",
                            "Only measured files.",
                            old.Publisher
                        ),
                    },
                }
            );
        byte[] FileFor(
            ReviewedMap[] additions,
            string purpose = live,
            int lifetime = 3600,
            bool wrongKey = false,
            int revision = 11,
            int limit = 4,
            string family = "Battle Tanks",
            bool limited = false,
            bool future = false
        )
        {
            byte[] grant =
                purpose == preview || limited
                    ? Encode(
                        new
                        {
                            purpose,
                            base_sha256 = Fingerprint(Base(11)),
                            public_key = delegateKey.ExportSubjectPublicKeyInfo(),
                            not_before = now - 10,
                            expires = now + lifetime,
                            max_additions = limit,
                            families = new[] { family },
                        }
                    )
                    : Encode(
                        new
                        {
                            purpose,
                            base_sha256 = Fingerprint(Base(11)),
                            public_key = delegateKey.ExportSubjectPublicKeyInfo(),
                            not_before = future ? now + 3600 : now - 365 * 86400,
                            families = new[] { family },
                        }
                    );
            byte[] changes = Encode(
                new
                {
                    purpose = "lobbywatch.map-additions.v1",
                    grant_sha256 = Fingerprint(grant),
                    additions,
                }
            );
            return Encode(
                new
                {
                    schema_version = 2,
                    @base = Sign(Base(revision), root),
                    grant = Sign(grant, root),
                    update = Sign(changes, wrongKey ? root : delegateKey),
                }
            );
        }
        var seed = ReviewedDefinitions.Read(Encode(Sign(Base(11), root)), pin);
        var current = seed.Accept(ReviewedDefinitions.Read(FileFor([fresh]), pin));
        var next = current.Accept(ReviewedDefinitions.Read(FileFor([fresh, newer]), pin));
        check(
            next.Revision == 13
                && next.Find(old.Sha256) == old
                && next.Find(newer.Sha256) == newer
                && next.SeriesFor(old.Family)?.UpdateNote == "Approved posts only."
                && ReviewedDefinitions.VerifyPreview(FileFor([fresh], preview), pin) == 1,
            "a scoped key can only add files after its Windows base"
        );
        void Reject(byte[] document, string reason)
        {
            try
            {
                current.Accept(ReviewedDefinitions.Read(document, pin));
            }
            catch (InvalidDataException)
            {
                check(true, reason);
                return;
            }
            check(false, reason);
        }
        Reject(FileFor([fresh], preview), "a private preview can never enter the live catalog");
        Reject(
            FileFor([fresh], "lobbywatch.map-additions.live.v1", limited: true),
            "no promotion of a temporary grant"
        );
        Reject(
            FileFor([fresh], "lobbywatch.map-additions.live.v1"),
            "a missing expiry cannot authorize permanent access"
        );
        Reject(FileFor([fresh], limited: true), "a permanent grant cannot contain legacy limits");
        Reject(FileFor([fresh], future: true), "a future grant cannot be used early");
        Reject(FileFor([fresh], revision: 12), "authorization for a different base");
        Reject(FileFor([fresh], wrongKey: true), "a different signer");
        Reject(FileFor([fresh], family: "YouTD"), "outside authorized families");
        foreach (
            var invalid in new[]
            {
                FileFor([fresh], preview, lifetime: -1),
                FileFor([fresh, newer], preview, limit: 1),
                FileFor([fresh], live),
            }
        )
        {
            try
            {
                ReviewedDefinitions.VerifyPreview(invalid, pin);
                check(false, "invalid preview was accepted");
            }
            catch (InvalidDataException)
            {
                check(true, "preview purpose, expiry and file allowance are still enforced");
            }
        }
        Reject(FileFor([newer]), "replacing an already accepted addition");
        Reject(FileFor([fresh, newer with { Classification = "known_cheat" }]), "a new warning");
        Reject(FileFor([fresh, newer with { DownloadUrl = "https://example.com/file" }]), "a new unapproved link");
        Reject(FileFor([fresh, newer with { Publisher = "Different" }]), "a changed publisher");
        Reject(FileFor([fresh, newer with { LatestCheckedUtc = DateTime.UtcNow }]), "an invented freshness claim");
        Reject(FileFor([fresh, newer with { Sha1 = old.Sha1 }]), "a reused lobby identity");
        Reject(FileFor([fresh, newer with { Version = "9.22", Name = "Battle_Tanks_9.22.w3x" }]), "an older release");
        check(
            next.Accept(ReviewedDefinitions.Read(Encode(Sign(Base(12), root)), pin)).Find(fresh.Sha256) == null,
            "a subsequent Windows root can revoke the delegation"
        );
    }

    sealed class DefinitionsHandler : HttpMessageHandler
    {
        internal byte[] Data = [];
        internal bool FailLegion;
        internal int DefinitionsRequests;
        internal string? DefinitionsAddress;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "api.github.com")
                return Task.FromResult(
                    new HttpResponseMessage(FailLegion ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
                    {
                        Content = new StringContent("[]"),
                    }
                );
            DefinitionsRequests++;
            DefinitionsAddress = request.RequestUri.AbsoluteUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Data) });
        }
    }
}
