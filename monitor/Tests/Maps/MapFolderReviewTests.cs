using System.IO.Compression;
using LobbyWatch;
using static LobbyWatch.MapReviewFinding;

internal static class MapFolderReviewTests
{
    internal static async Task Run(Action<bool, string> check)
    {
        const long limit = HiveMapBundle.ArchiveLimit;
        check(
            HiveMapBundle.WithinBudget(limit, limit, null, long.MaxValue)
                && !HiveMapBundle.WithinBudget(limit, limit + 1, null, long.MaxValue)
                && !HiveMapBundle.WithinBudget(limit, 0, (ulong)limit + 1, long.MaxValue)
                && !HiveMapBundle.WithinBudget(limit, 0, null, 1),
            "Hive limits cover declared and streamed sizes and free space"
        );
        string scratch = Directory.CreateTempSubdirectory("review-").FullName;
        try
        {
            string root = Directory.CreateDirectory(Path.Combine(scratch, "Download")).FullName;
            string nested = Directory.CreateDirectory(Path.Combine(root, "Nested")).FullName;
            string name = "Legion_TD_11.4_Team_OZE.w3x",
                page = OfficialSources.LegionPage;
            string path = Path.Combine(root, "Legion_TD_11.4_Team_OZE~2.w3x"),
                target = Path.Combine(root, name);
            string duplicate = Path.Combine(nested, "copy.w3m"),
                cheat = Path.Combine(root, "harmless-looking.w3x");
            byte[] map = new byte[512];
            "HM3W"u8.CopyTo(map);
            "|cff00ff00Example map|r"u8.CopyTo(map.AsSpan(8));
            File.WriteAllBytes(path, map);
            File.Copy(path, duplicate);
            File.WriteAllText(cheat, "known cheat");
            File.WriteAllText(Path.Combine(root, "ignore.txt"), "not a map");
            var release = await Fingerprints.Hash(path);
            var adverse = await Fingerprints.Hash(cheat);
            OfficialRelease Upload(string version, string hash) =>
                new(
                    $"Legion_TD_{version}_Team_OZE.w3x",
                    version,
                    hash,
                    page + "/tag/" + version,
                    page + "/download/" + version + "/map.w3x",
                    1,
                    DateTime.UtcNow,
                    false
                );
            var newHash = ReviewedDefinitions
                .Bundled.Value.Releases.Single(r => r.Family == "Legion TD" && r.Version == "11.5")
                .Sha256;
            var snapshot = new OfficialSnapshot(
                DateTime.UtcNow,
                [Upload("11.4", release.Sha256), Upload("11.5", newHash)]
            );
            // Keep the 11.5 beta-to-final snapshot below frozen. The folder
            // service also sees the bundled catalog, so its simulated fresh
            // publisher check must include the current stable asset.
            var latest = ReviewedDefinitions
                .Bundled.Value.Releases.Where(r =>
                    r.Family == "Legion TD" && PublisherVersionClaim.Order(r.Version) is { Stage: >= 0 }
                )
                .MaxBy(r => PublisherVersionClaim.Order(r.Version))!;
            var current = snapshot with { Releases = [.. snapshot.Releases, Upload(latest.Version, latest.Sha256)] };
            File.WriteAllText(Path.Combine(scratch, "official-sources.json"), Json.Write(current));
            using var sources = new OfficialSources(scratch, null, null, ReviewedDefinitions.Bundled.Value, null);
            using var catalog = new Catalog(Path.Combine(scratch, "test.sqlite"));
            catalog.Import(new(1, [new(adverse.Sha256, "Test", "1", "fixture", "known_cheat")]));
            var service = new MapFolderReview(catalog, sources, ScanService.DefinitionsOnly);
            var flat = MapFolderReview.ListFiles(root, false, default);
            var recursive = MapFolderReview.ListFiles(root, true, default);
            check(
                flat.Bytes == release.Length + adverse.Length
                    && flat.Paths.Count == 2
                    && recursive.Bytes == flat.Bytes + release.Length
                    && recursive.Paths.Count == 3,
                "the folder size check includes only in-scope map files, including .w3m files in subfolders when requested"
            );
            var first = await service.ScanAsync(root, false, default);
            check(
                first.Files.Count == 2
                    && first.Files.Single(f => f.Finding == KnownCheat).Map.Path == cheat
                    && first.Files.Single(f => f.Finding == Rename)
                        is { Destination: var dest, Map.Title: "Example map" }
                    && dest == target,
                "folder review reads titles, matches renamed cheats by hash and restores only a numbered official name"
            );
            check(
                first.Offers.Count(o => o.Update) == 1
                    && first.Offers.Single(o => o.Update) is { Installed: "11.4", Release: var update, Direct: true }
                    && update.Version == latest.Version
                    && update.Sha256 == latest.Sha256,
                "an older exact publisher match offers its missing current release"
            );
            check(
                !MapReleaseOffer.Missing(snapshot, first.Files, DateTime.UtcNow.AddHours(1)).Any(o => o.Update)
                    && !MapReleaseOffer.Missing(snapshot, [], DateTime.UtcNow).Any(o => o.Update),
                "stale publisher evidence and a completely missing family do not trigger update prompts"
            );
            var held = first.Files[0] with { Map = new("alias.w3x", null, release with { Sha256 = newHash }) };
            check(
                !MapReleaseOffer
                    .Missing(snapshot, [.. first.Files, held], DateTime.UtcNow)
                    .Any(o => o.Release.Sha256 == newHash),
                "a release under any filename suppresses the matching download"
            );
            var beta = snapshot with
            {
                Releases = [snapshot.Releases[0], snapshot.Releases[1] with { Prerelease = true }],
            };
            check(
                !MapReleaseOffer.Missing(beta, first.Files, DateTime.UtcNow).Any(o => o.Update),
                "a stable installation does not opt into prereleases"
            );
            var uncertain = first.Files[0] with { Finding = Unreadable, Map = new("locked.w3x", null, null, "locked") };
            check(
                !MapReleaseOffer.Missing(snapshot, [.. first.Files, uncertain], DateTime.UtcNow).Any(o => o.Update),
                "an incomplete inventory suppresses startup prompts"
            );
            var final = snapshot.Releases[1] with { Version = "v11.5" };
            var preview = Upload("11.5-beta5", release.Sha256) with { Version = "v11.5-beta5" };
            // Team OZE publishes betas as regular GitHub releases. The signed
            // version omits the leading v and may arrive before the direct list.
            var published = snapshot with { Releases = [preview, final] };
            var manual = MapReleaseOffer.Missing(published, [.. first.Files, uncertain], DateTime.UtcNow);
            check(
                manual.Single() is { ForInstalledMap: true, Update: false, Release.Version: "v11.5", Direct: true }
                    && MapReleaseOffer.Missing(published, first.Files, DateTime.UtcNow).Single().Update
                    && MapReleaseOffer.Missing(published, [held], DateTime.UtcNow).Count == 0,
                "beta5 upgrades to final 11.5 despite an unreadable file and never returns as an update to final"
            );
            var stale = MapReleaseOffer.Missing(published, first.Files, DateTime.UtcNow.AddHours(1));
            check(
                stale.Single() is { ForInstalledMap: true, Update: false }
                    && service.RefreshOffers(first with { Offers = [] }).Offers.Any(o => o.ForInstalledMap),
                "folder review shows recorded upgrades after a refresh without relaxing the startup freshness limit"
            );
            var tower = sources.Snapshot.AllReleases.Where(r => r.Family == "Tower Survivors").ToArray();
            var oldTower = tower.Single(r => r.Version == "1.29");
            var latestTower = tower.Single(r => r.Version == "1.95");
            var towerClaim = first.Files[0] with
            {
                Finding = KnownCheat,
                Replacement = new(oldTower.Source, false, oldTower, ""),
            };
            var towerCopy = held with { Map = held.Map with { File = release with { Sha256 = latestTower.Sha256 } } };
            var towerPass = new MapReviewProgress();
            towerPass.Refresh(first with { Files = [towerClaim] }, service);
            check(
                towerPass.Missing.Single().Release.Sha256 == latestTower.Sha256,
                "an old Tower Survivors claim suggests 1.95 rather than restoring 1.29"
            );
            towerPass.Refresh(first with { Files = [towerClaim, towerCopy] }, service);
            check(towerPass.Missing.Count == 0, "an installed 1.95 under any name satisfies the old Tower claim");
            File.WriteAllText(target, "different bytes");
            var occupied = await service.ScanAsync(root, false, default);
            check(
                occupied.Files.Single(f => f.Map.Path == target) is { Finding: Review, Mismatch: not null }
                    && occupied.Files.Single(f => f.Map.Path == path).Finding == NameTaken,
                "a publisher mismatch stays a separate finding and prevents overwriting an occupied name"
            );
            int calls = 0;
            void Recycle(string _) => calls++;
            async Task<bool> Rejected(MapReviewResult result, MapReviewFinding finding)
            {
                try
                {
                    await service.ApplyAsync(result, result.Files.Single(f => f.Finding == finding), Recycle, default);
                }
                catch (IOException)
                {
                    return true;
                }
                return false;
            }
            check(
                await Rejected(first, Rename) && File.ReadAllText(target) == "different bytes",
                "a late name collision never overwrites"
            );
            var flagged = occupied.Files.Single(f => f.Map.Path == target);
            check(
                flagged.CanRecycle
                    && flagged.Replacement is { Direct: true } replacement
                    && replacement.LocalPath == path
                    && replacement.Release?.Sha256 == release.Sha256
                    && replacement.Url == snapshot.Releases[0].AssetUrl,
                "the selected fake links to the exact version, even with a newer update and an official local copy"
            );
            var unrecognized = service.Classify(
                root,
                [
                    new(
                        Path.Combine(root, "Unknown.w3x"),
                        null,
                        flagged.Map.File! with
                        {
                            Path = Path.Combine(root, "Unknown.w3x"),
                        }
                    ),
                ],
                default
            );
            check(
                unrecognized.Files.Single() is { CanRecycle: false, Replacement: null },
                "unknown maps receive no cleanup suggestion"
            );
            foreach (
                var (family, bad, wanted) in new[]
                {
                    ("Legion TD", "11.0a-HF2", latest.Version),
                    ("Tower Survivors", "2.0", "1.95"),
                }
            )
            {
                var warning = ReviewedDefinitions.Bundled.Value.Entries.Single(m =>
                    m.Family == family && m.Version == bad && m.Classification == "known_cheat"
                );
                var renamed = release with
                {
                    Path = Path.Combine(root, "renamed.w3x"),
                    Sha256 = warning.Sha256,
                    Sha1 = warning.Sha1,
                };
                var review = service.Classify(root, [new(renamed.Path, null, renamed)], default);
                var guide = new MapReviewProgress();
                guide.Refresh(review, service);
                check(
                    review.Files.Single() is { Finding: KnownCheat, Replacement.Release: { } suggested }
                        && suggested.Family == family
                        && suggested.Version == wanted
                        && guide.Missing.Single().Release.Sha256 == suggested.Sha256,
                    $"a renamed {family} warning uses the signed series to offer {wanted} in both cleanup views"
                );
            }
            string patchName = Path.Combine(root, "Direct Strike 6.5.14.w3x");
            var patch = service.Classify(
                root,
                [new(patchName, null, flagged.Map.File! with { Path = patchName })],
                default
            );
            check(
                patch.Files.Single()
                    is {
                        PendingVersion: "6.5.14",
                        CanRecycle: false,
                        Flagged: false,
                        Replacement: { Direct: false, Release: null, Url: MapCatalogs.StrikePage }
                    },
                "a publisher page and a version cannot establish the identity of a download"
            );
            var pass = new MapReviewProgress();
            pass.Skip(flagged);
            pass.Refresh(occupied, service);
            check(pass.Skipped == 1 && pass.WasSkipped(flagged), "unchanged warning stays skipped in this review");
            check(
                pass.Missing.Count == 0,
                "a numbered publisher copy supplies the release even when a fake holds its filename"
            );
            var changed = flagged with
            {
                Map = flagged.Map with { File = flagged.Map.File! with { Sha256 = new string('a', 64) } },
            };
            pass.Refresh(occupied with { Files = [changed] }, service);
            check(
                pass.Skipped == 0 && !pass.WasSkipped(changed),
                "replacement bytes at the same path get a new review"
            );
            pass.Skip(flagged);
            pass.ReviewAgain();
            check(pass.Skipped == 0, "review again includes skipped warnings");
            var installRoot = Directory.CreateDirectory(Path.Combine(scratch, "Install")).FullName;
            var empty = await service.ScanAsync(installRoot, false, default);
            await BatchDownloads(scratch, empty, map, snapshot.Releases[0], check);
            var download = await service.CheckDownloadAsync(empty, path, release.Sha256, default);
            check(
                download.Destination == Path.Combine(installRoot, name) && !File.Exists(download.Destination),
                "checking a download previews the publisher filename and writes nothing"
            );
            await service.CopyDownloadAsync(empty, download, default);
            check(
                File.ReadAllBytes(download.Destination).SequenceEqual(map) && File.Exists(path),
                "verified copy keeps the original download intact"
            );
            try
            {
                await service.CopyDownloadAsync(empty, download, default);
                check(false, "cannot overwrite a map");
            }
            catch (IOException)
            {
                check(File.ReadAllBytes(download.Destination).SequenceEqual(map), "destination survives collision");
            }
            try
            {
                await service.CheckDownloadAsync(empty, path, adverse.Sha256, default);
                check(false, "wrong download");
            }
            catch (IOException)
            {
                check(true, "a different release cannot satisfy a selected hash");
            }
            try
            {
                await service.CheckDownloadAsync(empty, cheat, null, default);
                check(false, "known cheat download");
            }
            catch (IOException)
            {
                check(true, "known cheats are never offered for import");
            }
            var conflict = service.Classify(
                root,
                [flagged.Map with { Metadata = flagged.Map.Metadata! with { Title = "Legion TD 11.5" } }],
                default
            );
            check(
                conflict.Files.Single().Replacement is { Direct: false, Release: null, LocalPath: "" } general
                    && general.Url == page,
                "conflicting claims for the same publisher may show its release index but cannot choose an asset"
            );
            pass.Refresh(conflict, service);
            check(pass.Missing.Count == 0, "a version conflict never guesses which publisher file to download");
            await GuidedCleanup(scratch, service, sources, name, path, release.Sha256, latest, check);
            var late = Path.Combine(root, "Legion_TD_11.5_Team_OZE.w3x");
            File.WriteAllText(late, "not official");
            var pending = await service.ScanAsync(root, false, default);
            var missing = pending.Files.Single(f => f.Map.Path == late);
            check(
                missing.Replacement is { LocalPath: "", Direct: true, Release: { } offered }
                    && offered.Sha256 == latest.Sha256,
                "a flagged 11.5 file offers the current stable asset by hash"
            );
            sources.Configure(false, false, "");
            try
            {
                await service.ApplyAsync(pending, missing, Recycle, default);
                check(false, "a withdrawn warning must block recycling");
            }
            catch (IOException)
            {
                check(calls == 0 && File.Exists(late), "a withdrawn warning leaves the file alone");
            }
            sources.Configure(true, true, "");
            File.WriteAllText(late, "different file");
            try
            {
                await service.ApplyAsync(pending, missing, Recycle, default);
                check(false, "a changed fake map must block recycling");
            }
            catch (IOException)
            {
                check(calls == 0 && File.Exists(late), "changed fake map bytes never reach the shell");
            }
            File.Move(late, Path.Combine(scratch, "changed.w3x"));
            var temporary = Path.Combine(scratch, "occupied.w3x");
            await service.ApplyAsync(occupied, flagged, file => File.Move(file, temporary), default);
            check(
                !File.Exists(target)
                    && File.ReadAllText(temporary) == "different bytes"
                    && File.Exists(path)
                    && catalog.Location(target) == null,
                "a confirmed fake map recycles only the selected file and preserves the official copy"
            );
            await service.ApplyAsync(first, first.Files.Single(f => f.Finding == Rename), Recycle, default);
            check(
                !File.Exists(path)
                    && (await Fingerprints.Hash(target)).Sha256 == release.Sha256
                    && catalog.Location(path) == null,
                "a confirmed rename preserves bytes and retires only the old inventory location"
            );
            var tree = await service.ScanAsync(root, true, default);
            var extra = tree.Files.Single(f => f.Finding == Duplicate);
            check(
                tree.Files.Count == 3 && extra.Keep?.Path == target && extra.Map.Path == duplicate,
                "recursive duplicate review prefers the publisher name over aliases"
            );
            var alias = extra.Map.File! with { Identity = extra.Keep!.Identity };
            var links = service.Classify(root, [new(target, null, extra.Keep), new(duplicate, null, alias)], default);
            check(
                links.Files.All(f => f.Finding != Duplicate && f.Keep == null),
                "two directory entries for the same file cannot be suggested for recycling"
            );
            File.WriteAllText(target, "changed keeper");
            File.WriteAllText(cheat, "changed file");
            check(
                await Rejected(tree, Duplicate) && await Rejected(tree, KnownCheat) && calls == 0,
                "a changed keeper or changed cheat blocks the recycle callback"
            );
            File.WriteAllBytes(target, map);
            tree = await service.ScanAsync(root, true, default);
            string moved = Path.Combine(scratch, "recovered.w3m");
            await service.ApplyAsync(
                tree,
                tree.Files.Single(f => f.Finding == Duplicate),
                file => File.Move(file, moved),
                default
            );
            check(
                !File.Exists(duplicate) && File.Exists(target) && File.Exists(moved),
                "the test recycle adapter receives only the confirmed extra copy"
            );
            string old = Path.Combine(nested, "Archived candidate.w3x"),
                recent = Path.Combine(root, "Third newest.w3x");
            File.WriteAllText(old, "early version");
            File.WriteAllText(recent, "third newest");
            var oldFile = await Fingerprints.Hash(old);
            var recentFile = await Fingerprints.Hash(recent);
            var archiveCatalog = new OfficialSnapshot(
                DateTime.UtcNow,
                [
                    Upload("100.7", oldFile.Sha256),
                    Upload("100.8", recentFile.Sha256),
                    Upload("100.9", new string('1', 64)),
                    Upload("100.9", new string('2', 64)) with
                    {
                        Version = "v100.9",
                    },
                    Upload("100.10", new string('3', 64)),
                    Upload("100.11", ""),
                    Upload("special", new string('4', 64)),
                    Upload("100.9a-hf1", new string('7', 64)),
                    Upload("100.9a-hf2", new string('8', 64)),
                    Upload("100.11-beta1", new string('5', 64)),
                    Upload("100.12", new string('6', 64)) with
                    {
                        Prerelease = true,
                    },
                ]
            );
            File.WriteAllText(Path.Combine(scratch, "official-sources.json"), Json.Write(archiveCatalog));
            using var archiveSources = new OfficialSources(
                scratch,
                null,
                null,
                ReviewedDefinitions.Bundled.Value,
                null
            );
            var archive = new MapFolderReview(catalog, archiveSources, ScanService.DefinitionsOnly);
            var candidates = await archive.ScanAsync(root, true, default);
            check(
                candidates.Files.Single(f => f.Map.Path == recent).Older == null,
                "neither prereleases nor multiple hotfixes may displace the third newest stable version number"
            );
            var suggestion = candidates.Files.Single(f => f.Older != null);
            string folder = Path.Combine(root, "older");
            string destination = Path.Combine(folder, "Nested", Path.GetFileName(old));
            check(
                suggestion.Map.Path == old
                    && suggestion.Older is { Version: "100.7", NewestThree: "100.10, 100.9a-hf2, 100.8" }
                    && suggestion.Older.Destination == destination
                    && !Directory.Exists(folder),
                "older suggestions require three newer distinct comparable publisher versions and do not change the folder"
            );
            async Task<bool> MoveRejected()
            {
                try
                {
                    await archive.ApplyAsync(candidates, suggestion, Recycle, default, moveToOlder: true);
                }
                catch (IOException)
                {
                    return true;
                }
                return false;
            }
            archiveSources.Configure(false, true, "");
            check(
                await MoveRejected() && !Directory.Exists(folder),
                "disabling the publisher blocks an earlier archive suggestion"
            );
            archiveSources.Configure(true, true, "");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(destination, "already here");
            check(
                await MoveRejected()
                    && File.ReadAllText(destination) == "already here"
                    && File.Exists(old)
                    && (await archive.ScanAsync(root, true, default)).Files.All(f => f.Older == null),
                "archive skips occupied destinations and rechecks for late collisions"
            );
            File.Move(destination, Path.Combine(scratch, "reserved.w3x"));
            File.WriteAllText(old, "changed");
            check(await MoveRejected() && !File.Exists(destination), "archive refuses changed files");
            File.WriteAllText(old, "early version");
            candidates = await archive.ScanAsync(root, true, default);
            suggestion = candidates.Files.Single(f => f.Older != null);
            await archive.ApplyAsync(candidates, suggestion, Recycle, default, moveToOlder: true);
            check(
                !File.Exists(old)
                    && (await Fingerprints.Hash(destination)).Sha256 == oldFile.Sha256
                    && catalog.Location(old) == null
                    && catalog.InventoryAt(old) == null
                    && calls == 0
                    && (await archive.ScanAsync(root, true, default)).Files.All(f => f.Older == null),
                "a confirmed move preserves bytes and subfolders, retires the original path and never nests older folders"
            );
            string absent = Path.Combine(root, "Legion_TD_11.4_Team_OZE~3.w3x");
            File.WriteAllText(absent, "another different file");
            var beforeMove = await service.ScanAsync(root, false, default);
            File.Move(target, Path.Combine(scratch, "saved.w3x"));
            check(
                await Rejected(beforeMove, Review) && calls == 0 && File.Exists(absent),
                "a missing official copy promised under Keep blocks the move"
            );
            using var stopped = new CancellationTokenSource();
            stopped.Cancel();
            try
            {
                await service.ScanAsync(root, true, stopped.Token);
                check(false, "cancelled review returned a partial inventory");
            }
            catch (OperationCanceledException)
            {
                check(true, "cancellation publishes no partial recommendations");
            }
            await HiveDownloads(scratch, sources, check);
        }
        finally
        {
            Directory.Delete(scratch, true);
        }
    }

    sealed class MapServer : HttpMessageHandler
    {
        public int Requests;
        public required Func<HttpResponseMessage> Respond;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Requests++;
            return Task.FromResult(Respond());
        }
    }

    static async Task BatchDownloads(
        string scratch,
        MapReviewResult empty,
        byte[] bytes,
        OfficialRelease release,
        Action<bool, string> check
    )
    {
        HttpResponseMessage FileResponse() => new() { Content = new ByteArrayContent(bytes) };
        HttpResponseMessage Redirect(string url) =>
            new(System.Net.HttpStatusCode.Found) { Headers = { Location = new Uri(url) } };
        var server = new MapServer { Respond = FileResponse };
        using var client = new HttpClient(server);
        using var sources = new OfficialSources(scratch, client, null, ReviewedDefinitions.Bundled.Value, null);
        using var catalog = new Catalog(Path.Combine(scratch, "batch.sqlite"));
        var service = new MapFolderReview(catalog, sources, ScanService.DefinitionsOnly);
        var offer = service.MissingCopies(empty, [release.Sha256]).Single();
        string target = Path.Combine(empty.Root, release.Name);
        async Task<bool> Refused(MapReleaseOffer choice)
        {
            try
            {
                await service.DownloadOfficialAsync(empty, choice, default);
            }
            catch (IOException)
            {
                return !Directory.EnumerateFiles(empty.Root, "*.tmp").Any();
            }
            return false;
        }
        check(
            await Refused(offer with { Url = "https://example.invalid/map.w3x" })
                && await Refused(offer with { Direct = false })
                && server.Requests == 0,
            "a modified link or page cannot start a direct transfer"
        );
        server.Respond = () => Redirect("https://example.invalid/map.w3x");
        check(
            await Refused(offer) && server.Requests == 1 && !File.Exists(target),
            "a publisher download cannot redirect to an arbitrary host"
        );
        server.Respond = () => new() { Content = new ByteArrayContent([1, 2, 3]) };
        check(await Refused(offer) && !File.Exists(target), "wrong bytes leave no map or partial download");
        server.Respond = () =>
        {
            sources.Configure(false, true, "");
            return FileResponse();
        };
        check(await Refused(offer) && !File.Exists(target), "turning off the source during a transfer blocks the copy");
        sources.Configure(true, true, "");
        server.Respond = () =>
        {
            File.WriteAllText(target, "occupied");
            return FileResponse();
        };
        check(
            await Refused(offer) && File.ReadAllText(target) == "occupied",
            "a file appearing during a download stays intact"
        );
        int before = server.Requests;
        check(await Refused(offer) && server.Requests == before, "a taken destination blocks network access");
        File.Move(target, Path.Combine(scratch, "occupied-during-download.w3x"));
        using var cancel = new CancellationTokenSource();
        server.Respond = () =>
        {
            cancel.Cancel();
            return FileResponse();
        };
        try
        {
            await service.DownloadOfficialAsync(empty, offer, cancel.Token);
            check(false, "transfer cancellation");
        }
        catch (OperationCanceledException)
        {
            check(!Directory.EnumerateFiles(empty.Root).Any(), "cancelling a transfer leaves no map or partial file");
        }
        server.Respond = () =>
        {
            server.Respond = FileResponse;
            return Redirect("https://release-assets.githubusercontent.com/example");
        };
        await service.DownloadOfficialAsync(empty, offer, default);
        check(
            File.ReadAllBytes(target).SequenceEqual(bytes) && Directory.EnumerateFiles(empty.Root).Count() == 1,
            "a matching approved asset is published once under the official filename"
        );
        File.Move(target, Path.Combine(scratch, "batch-verified.w3x"));
    }

    static async Task GuidedCleanup(
        string scratch,
        MapFolderReview service,
        OfficialSources sources,
        string name,
        string verified,
        string hash,
        OfficialRelease latest,
        Action<bool, string> check
    )
    {
        string root = Directory.CreateDirectory(Path.Combine(scratch, "cleanup")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(root, "Nested")).FullName;
        string fake = Path.Combine(nested, name);
        string numbered = Path.Combine(nested, Path.GetFileNameWithoutExtension(name) + " (2).w3x");
        string saved = Path.Combine(root, "Quarantine", "Nested", name + ".disabled");
        File.WriteAllText(fake, "unofficial copy");
        var onlyFake = await service.ScanAsync(root, true, default);
        var flagged = onlyFake.Files.Single();
        var progress = new MapReviewProgress();
        progress.Refresh(onlyFake, service);
        check(
            flagged.CanQuarantine
                && MapFolderReview.QuarantinePath(onlyFake, flagged) == saved
                && !Directory.Exists(Path.Combine(root, "Quarantine")),
            "a quarantine preview preserves subfolders and writes nothing"
        );
        check(
            flagged.Mismatch?.Files.Any(f => f.Sha256 == hash) == true
                && flagged.Replacement?.Release?.Sha256 == latest.Sha256
                && progress.Missing.Single().Release.Sha256 == latest.Sha256
                && !onlyFake.Offers.Any(o => o.Release.Sha256 == hash),
            "the exact old claim stays in the evidence while both actions suggest the newest stable release"
        );
        var another = flagged with { Map = flagged.Map with { Path = Path.Combine(root, name) } };
        progress.Refresh(onlyFake with { Files = [flagged, another] }, service);
        check(progress.Missing.Count == 1, "two claims for the same missing release need only one download");
        static void NoRecycle(string _) => throw new InvalidOperationException("Quarantine must not call the shell.");
        try
        {
            await service.ApplyAsync(onlyFake, flagged, NoRecycle, default, quarantineTo: saved + ".other");
            check(false, "changed quarantine destination");
        }
        catch (IOException)
        {
            check(File.Exists(fake), "quarantine cannot be redirected after confirmation");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
        File.WriteAllText(saved, "earlier copy");
        try
        {
            await service.ApplyAsync(onlyFake, flagged, NoRecycle, default, quarantineTo: saved);
            check(false, "occupied quarantine destination");
        }
        catch (IOException)
        {
            check(File.ReadAllText(saved) == "earlier copy" && File.Exists(fake), "quarantine never overwrites");
        }
        File.Move(saved, Path.Combine(scratch, "earlier.disabled"));
        await service.ApplyAsync(onlyFake, flagged, NoRecycle, default, quarantineTo: saved);
        progress.FileChanged(flagged, archive: false, quarantine: true);
        var empty = await service.ScanAsync(root, true, default);
        progress.Refresh(empty, service);
        check(
            empty.Files.Count == 0
                && File.ReadAllText(saved) == "unofficial copy"
                && progress.Quarantined == 1
                && progress.Recycled == 0
                && progress.Missing.Single().Release.Sha256 == latest.Sha256,
            "recursive checks ignore a disabled copy and keep the current publisher download after quarantine"
        );
        progress.Skip(progress.Missing.Single());
        progress.Refresh(empty, service);
        check(
            progress.SkippedDownloads == 1 && progress.Skipped == 0,
            "download skips survive a re-check without counting as flagged files"
        );
        sources.Configure(false, false, "");
        progress.Refresh(empty, service);
        check(progress.Missing.Count == 0, "a disabled source cannot supply a retained download link");
        sources.Configure(true, true, "");
        File.Copy(verified, numbered);
        File.WriteAllText(fake, "another fake");
        var blocked = await service.ScanAsync(root, true, default);
        progress.Refresh(blocked, service);
        var taken = blocked.Files.Single(f => f.Finding == NameTaken);
        progress.Skip(taken);
        check(
            progress.Missing.Count == 0 && progress.SkippedNames == 1 && taken.Destination == fake,
            "a verified browser copy blocks downloading even when a fake holds its name"
        );
        var second = blocked.Files.Single(f => f.Flagged);
        await service.ApplyAsync(
            blocked,
            second,
            file => File.Move(file, Path.Combine(scratch, "fake.disabled")),
            default
        );
        progress.FileChanged(second, archive: false);
        var available = await service.ScanAsync(root, true, default);
        progress.Refresh(available, service);
        var rename = available.Files.Single();
        check(
            progress.SkippedNames == 0
                && rename.Finding == Rename
                && rename.Destination == fake
                && !rename.CanQuarantine,
            "freeing a previously skipped name makes the rename available again"
        );
        await service.ApplyAsync(available, rename, NoRecycle, default);
        progress.FileChanged(rename, archive: false);
        progress.Refresh(await service.ScanAsync(root, true, default), service);
        check(
            progress.Changed == 3
                && progress.Missing.Count == 0
                && (await Fingerprints.Hash(fake)).Sha256 == hash
                && File.Exists(saved)
                && !File.Exists(numbered),
            "restore the publisher name without disturbing the disabled file"
        );
        check(
            MapFileNames.IsCopyOf("Map 2 - Copy (3)~1.w3x", "Map 2.w3x")
                && !MapFileNames.IsCopyOf("Map 2.w3x", "Map.w3x")
                && !MapFileNames.IsCopyOf("Map (beta).w3x", "Map.w3x")
                && !MapFileNames.IsCopyOf("Map (1).w3m", "Map.w3x")
                && MapFileNames.Released("Map (1).w3x") == "Map (1).w3x",
            "copy suffixes do not strip version digits or alter unverified map claims"
        );
    }

    static async Task HiveDownloads(string scratch, OfficialSources sources, Action<bool, string> check)
    {
        var page = new Uri(MapCatalogs.StrikePage);
        var bundle = new Uri("https://www.hiveworkshop.com/bundles/direct-strike.328159/download?token=sample");
        var upload = new Uri(
            "https://upload.hiveworkshop.com/data/local/ratory-downloadables/sample/Direct%20Strike%206.5.14.w3x%00"
        );
        HiveDownload? Receipt(Uri? from, Uri link, Uri final, bool unrelated = false)
        {
            var route = new HiveNavigation();
            if (!route.Start(link, 1, false, from) || !route.Start(final, unrelated ? 2UL : 1UL, true))
                return null;
            route.TakeDownload(final.AbsoluteUri, out var receipt);
            route.TakeDownload(final.AbsoluteUri, out var second);
            check(second == null, "a Hive navigation can authorize only one download");
            return receipt;
        }
        var hive = Receipt(page, bundle, upload)
            ?? throw new InvalidOperationException("Expected a direct Hive transfer");
        var xnd = new Uri(HiveMapPage.XndPage);
        var xndLink = new Uri("https://www.hiveworkshop.com/bundles/xnd-hero-siege-1-55.316255/download?token=sample");
        var zip = new Uri(
            "https://upload.hiveworkshop.com/data/local/ratory-downloadables/sample/Xnd%20Hero%20Siege%201.55.zip%00"
        );
        check(
            Receipt(page, xndLink, zip) == null
                && Receipt(xnd, bundle, zip) == null
                && Receipt(xnd, new Uri(xndLink.GetLeftPart(UriPartial.Path)), zip) == null
                && Receipt(xnd, xndLink, zip, true) == null
                && Receipt(page, bundle, zip) == null
                && HiveMapPage.Find(new Uri(HiveMapPage.XndPage.Replace("316255", "316256"))) == null
                && HiveMapPage.Find(new Uri(HiveMapPage.XndPage.Replace("1-55", "1-56")))?.Family == HiveMapPage.Xnd,
            "only the reviewed Xnd thread and its own tokenized download can authorize a ZIP"
        );
        await XndBundle(
            scratch,
            sources,
            Receipt(xnd, xndLink, zip) ?? throw new IOException("Expected Xnd ZIP"),
            check
        );
        Uri Next(Uri link) => new(link.AbsoluteUri.Replace("1-55", "1-56").Replace("1.55", "1.56"));
        var future = Receipt(Next(xnd), Next(xndLink), Next(zip))
            ?? throw new IOException("Expected a new Xnd version from the same thread");
        check(Receipt(xnd, xndLink, Next(zip)) == null, "a different ZIP version needs the new Hive page");
        await NewXndDownload(scratch, sources, future, check);
        check(
            hive.Name == "Direct Strike 6.5.14.w3x"
                && hive.MatchesNumberedCopy("Direct Strike 6.5.14 (1).w3x")
                && !hive.MatchesNumberedCopy("Direct Strike 6.5.14 (beta).w3x")
                && !hive.MatchesNumberedCopy("Direct Strike 6.5.14 (1).exe"),
            "only restore a numbered copy when the attachment identifies the original filename"
        );
        check(
            Receipt(null, bundle, upload) == null
                && Receipt(new(OfficialSources.TowerPage), bundle, upload) == null
                && Receipt(page, new("https://www.hiveworkshop.com/attachments/file.123/"), upload) == null
                && Receipt(page, bundle, upload, true) == null
                && Receipt(page, bundle, new("https://ads.example.org/map.w3x")) == null,
            "unrelated gestures, mismatched threads, attachments and third-party redirects cannot create local trust"
        );

        string root = Directory.CreateDirectory(Path.Combine(scratch, "hive-maps")).FullName;
        string source = Path.Combine(scratch, hive.Name);
        var archive = new MpqFixtureWriter();
        byte[] info = new byte[2048];
        MpqFixtureWriter.Set(info, 0, 25);
        "Direct Strike 6.5.14"u8.CopyTo(info.AsSpan(12));
        archive.Add("war3map.w3i", info);
        File.WriteAllBytes(source, archive.Build());
        string db = Path.Combine(scratch, "hive.sqlite");
        var review = new MapReviewResult(root, [], []);
        CheckedDownload download;
        using (var catalog = new Catalog(db))
        {
            var service = new MapFolderReview(catalog, sources, ScanService.DefinitionsOnly);
            try
            {
                await service.CheckDownloadAsync(review, source, null, default);
                check(false, "manual file earned trust");
            }
            catch (MissingPublisherHashException)
            {
                check(catalog.Entries().Count == 0, "a filename cannot earn local trust");
            }
            try
            {
                await service.CheckDownloadAsync(review, source, new string('9', 64), default, hive);
                check(false, "wrong release");
            }
            catch (IOException)
            {
                check(catalog.Entries().Count == 0, "a publisher target cannot be silently replaced");
            }
            download = await service.CheckDownloadAsync(review, source, null, default, hive);
            check(
                download.TrustedFromHive
                    && !File.Exists(download.Destination)
                    && catalog.Location(source) == null
                    && catalog.Entries().Single()
                        is { FromHive: true, Source: MapCatalogs.StrikePage, Version: "6.5.14" },
                "remember both hashes and the stable Hive page before copy approval, without indexing a staged file"
            );
        }
        using var reopened = new Catalog(db);
        var lookup = new MapReputationLookup(reopened, ScanService.EngineVersion, ScanService.DefinitionsOnly, sources);
        var remembered = lookup.LookupSha1(download.File.Sha1);
        check(
            remembered.Held == null
                && remembered.Matches.Single()
                    is { TrustedFromHive: true, VerifiedPublisher: false, Label: MapReputationLookup.HiveLabel },
            "local Hive trust survives restart without claiming a publisher match or a playable copy"
        );
        var again = new MapFolderReview(reopened, sources, ScanService.DefinitionsOnly);
        await again.CopyDownloadAsync(review, download, default);
        var item = (await again.ScanAsync(root, false, default)).Files.Single();
        check(
            !item.Flagged && item.PendingVersion == null && item.Reputation?.TrustedFromHive == true,
            "the installed file keeps its Hive attribution in Folder check"
        );
        var entry = reopened.Entries().Single();
        reopened.RemoveEntry(download.File.Sha256, "personal_trust");
        check(
            !lookup.LookupSha256(download.File.Sha256).Trusted,
            "removing a receipt revokes trust in a cached result"
        );
        reopened.Import(new(1, [entry]));
        check(
            !lookup.LookupSha256(download.File.Sha256).TrustedFromHive,
            "importing a decision cannot forge a local browser receipt"
        );
        var another = new MapReviewResult(Directory.CreateDirectory(Path.Combine(scratch, "another")).FullName, [], []);
        reopened.Import(new(1, [new(download.File.Sha256, hive.Name, "", "test", "known_cheat")]));
        try
        {
            await again.CheckDownloadAsync(another, source, null, default, hive);
            check(false, "trusted a known cheat");
        }
        catch (IOException)
        {
            check(
                lookup.LookupSha256(download.File.Sha256).Kind == MapReputationKind.KnownCheat,
                "a known-cheat warning takes precedence over Hive"
            );
        }
    }

    static async Task NewXndDownload(
        string scratch,
        OfficialSources sources,
        HiveDownload zip,
        Action<bool, string> check
    )
    {
        using var catalog = new Catalog(Path.Combine(scratch, "xnd-next.sqlite"));
        var service = new MapFolderReview(catalog, sources, ScanService.DefinitionsOnly);
        var review = new MapReviewResult(Directory.CreateDirectory(Path.Combine(scratch, "xnd-next")).FullName, [], []);
        foreach (string title in new[] { "Xnd Hero Siege 1.57", "Xnd Hero Siege 1.56" })
        {
            var map = new MpqFixtureWriter();
            byte[] info = new byte[2048];
            MpqFixtureWriter.Set(info, 0, 25);
            System.Text.Encoding.ASCII.GetBytes(title).CopyTo(info, 12);
            map.Add("war3map.w3i", info);
            string path = Path.Combine(Directory.CreateDirectory(Path.Combine(scratch, title)).FullName, zip.Name);
            using (var file = File.Create(path))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            using (var member = archive.CreateEntry("Xnd Hero Siege 1.56/Xnd Hero Siege 1.56.w3x").Open())
                member.Write(map.Build());
            using var opened = zip.OpenBundle(path);
            var selected = await opened.ExtractAsync(opened.Names.Single(), default);
            try
            {
                var result = await service.CheckDownloadAsync(review, selected.Path, null, default, selected.Receipt);
                check(
                    title.EndsWith("1.56") && result.TrustedFromHive && !File.Exists(result.Destination),
                    "a matching new Xnd map earns local Hive trust pending copy approval"
                );
            }
            catch (IOException) when (title.EndsWith("1.57"))
            {
                check(catalog.Entries().Count == 0, "a mismatched title cannot earn local trust");
            }
        }
    }

    static async Task XndBundle(string scratch, OfficialSources sources, HiveDownload zip, Action<bool, string> check)
    {
        const string old = "Xnd Hero Siege 1.53.w3x",
            latest = "Xnd Hero Siege 1.55.w3x";
        const string folder = "Xnd Hero Siege 1.55/";
        const string first = "ce472b2b1b5db53035c430a1c9d5f0881033831a457aa2cf74eaaa47138e5029";
        const string second = "90f7816181571879c3f70f08ee105c7a6bf348dbb2291de7ec7a2eff8b247fb6";
        check(
            sources.Snapshot.Identities([], "5d74cd1411917ceee11b3aea4a0f8d77c29298aa").SequenceEqual([first])
                && sources.Snapshot.Identities([], "ed22164e8cf673b852843b080d4df9ad8f155503").SequenceEqual([second])
                && sources.Snapshot.OlderRelease(first) is { Version: "1.53", Latest: "1.55" }
                && sources.Snapshot.OlderRelease(second) == null,
            "the two signed Xnd maps have separate identities and release ages"
        );
        string staging = Directory.CreateDirectory(Path.Combine(scratch, "xnd-zip")).FullName;
        string path = Path.Combine(staging, zip.Name);
        void WriteZip(params string[] names)
        {
            using var file = File.Create(path);
            using var archive = new ZipArchive(file, ZipArchiveMode.Create);
            foreach (string name in names)
            {
                using var member = archive.CreateEntry(name).Open();
                member.Write(new byte[1024]);
            }
        }
        foreach (string other in new[] { folder + latest, folder + "../" + old, "extra.exe", folder + "Fake.w3x" })
        {
            WriteZip(folder + latest, other);
            try
            {
                using var invalid = zip.OpenBundle(path);
                check(false, "accepted an unexpected ZIP member");
            }
            catch (IOException) { }
        }
        WriteZip(folder + old, folder + latest, folder + "readme.html");
        using var bundle = zip.OpenBundle(path);
        check(bundle.Names.Count == 2, "offer only the two maps");
        var selected = await bundle.ExtractAsync(old, default);
        check(
            !File.Exists(Path.Combine(staging, latest))
                && !File.Exists(Path.Combine(staging, "readme.html"))
                && File.Exists(selected.Path)
                && selected.Receipt.Name == old
                && !selected.Receipt.IsArchive,
            "only the selected map leaves the archive"
        );
        try
        {
            await bundle.ExtractAsync(old, default);
            check(false, "overwrote a staged file");
        }
        catch (IOException) { }
        using var catalog = new Catalog(Path.Combine(scratch, "xnd.sqlite"));
        var service = new MapFolderReview(catalog, sources, ScanService.DefinitionsOnly);
        var review = new MapReviewResult(Directory.CreateDirectory(Path.Combine(scratch, "xnd-maps")).FullName, [], []);
        try
        {
            await service.CheckDownloadAsync(review, selected.Path, null, default, selected.Receipt);
            check(false, "accepted a replacement");
        }
        catch (IOException)
        {
            check(catalog.Entries().Count == 0, "the ZIP never overrides signed hashes");
        }
    }
}
