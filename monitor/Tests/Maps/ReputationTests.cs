using System.Net;
using System.Text;
using LobbyWatch;

internal static class ReputationTests
{
    public static async Task Run()
    {
        int checks = 0;
        void Check(bool condition, string description)
        {
            if (!condition)
                throw new Exception(description);
            checks++;
            Console.WriteLine("PASS " + description);
        }
        string root = Path.Combine(Path.GetTempPath(), "WC3ReputationTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        DateTime now = new(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
        string sha1 = new('a', 40),
            hash = new('a', 64);
        ScanRecord Scan(string sha256, string verdict, string alias = "", string rules = "rules") =>
            new(sha256, "engine", rules, verdict, "all_enumerated_live_members", "{}", "fixture report", now, alias);
        FileFingerprint Fingerprint(string alias, string sha256) => new("fixture.w3x", sha256, 0, 0, "fixture", alias);
        try
        {
            using var catalog = new Catalog(Path.Combine(root, "catalog.sqlite"));
            var lookup = new MapReputationLookup(catalog, "engine", "rules");
            var missing = lookup.LookupSha1(sha1);
            Check(missing.Matches.Count == 0, "unknown advertised digest has no local identity");
            Check(
                ReferenceEquals(missing, lookup.LookupSha1(sha1.ToUpperInvariant())),
                "unchanged normalized lookup reuses cached result"
            );
            catalog.RecordFingerprint(Fingerprint(sha1, hash));
            var known = lookup.LookupSha1(sha1);
            Check(
                !ReferenceEquals(missing, known) && known.Matches.Single().Kind == MapReputationKind.KnownLocalFile,
                "new local hash invalidates negative cache"
            );
            Check(
                known.Scope.Contains("does not verify") && known.Summary.Contains("advertised match only"),
                "advertised lookup retains explicit verification limits"
            );
            long revision = catalog.Revision;
            for (int i = 0; i < 100; i++)
                catalog.RecordFingerprint(Fingerprint(sha1, hash));
            Check(
                catalog.Revision == revision && ReferenceEquals(known, lookup.LookupSha1(sha1)),
                "repeated stable-file probes preserve the reputation cache"
            );
            catalog.Decide(hash, "prompted");
            catalog.SaveHistory("fixture.w3x", "{}");
            Check(
                catalog.Revision == revision && ReferenceEquals(known, lookup.LookupSha1(sha1)),
                "prompt and history writes preserve reputation cache"
            );

            catalog.SaveScan(Scan(hash, "known_pack_match", sha1));
            Check(
                lookup.LookupSha1(sha1).Matches.Single().Kind == MapReputationKind.KnownCheat,
                "known cheatpack scan is shown without a catalog classification"
            );
            catalog.Import(new(1, [new(hash, "Fixture", "1", "https://example.test/releases/1", "trusted_release")]));
            Check(
                lookup.LookupSha1(sha1).Matches.Single().Kind == MapReputationKind.KnownCheat,
                "cheatpack evidence wins over trusted release"
            );
            catalog.SaveScan(Scan(hash, "review_markers", sha1));
            Check(
                lookup.LookupSha1(sha1).Matches.Single().Kind == MapReputationKind.ReviewRequired,
                "review findings win over trust classification"
            );
            var review = lookup.LookupSha1(sha1);
            Check(
                review.Matches.Single().Label == "Possible cheat pack"
                    && CompactMapStatus.From(PresentationPolicy.ForAdvertised(review, null)).Caption
                        == "Possible cheat pack",
                "marker evidence reaches the verdict chip"
            );
            catalog.SaveScan(Scan(hash, "scan_error", sha1));
            Check(
                lookup.LookupSha1(sha1).Matches.Single().Kind == MapReputationKind.ScanIncomplete,
                "incomplete scan remains visible despite trusted source"
            );
            catalog.SaveScan(Scan(hash, "no_known_signature_match", sha1));
            Check(
                lookup.LookupSha1(sha1).Matches.Single().Kind == MapReputationKind.TrustedRelease,
                "source identity and no-known-match are represented separately"
            );
            catalog.Import(new(1, [new(hash, "Fixture", "1", "local-evidence:test", "known_cheat")]));
            var negative = lookup.LookupSha1(sha1).Matches.Single();
            Check(
                negative.Kind == MapReputationKind.KnownCheat && negative.ScanVerdict == "no_known_signature_match",
                "known-cheat catalog classification wins while scan detail remains available"
            );
            string otherHash = new('b', 64);
            catalog.RecordFingerprint(Fingerprint(sha1, otherHash));
            var collision = lookup.LookupSha1(sha1);
            Check(
                collision.IsAmbiguous
                    && collision.Matches.Select(match => match.Sha256).Order().SequenceEqual([hash, otherHash])
                    && collision.Summary.Contains("no file selected"),
                "SHA-1 collisions retain both verified identities and select no winner"
            );
            Check(
                collision.Matches.Any(m => m.Kind == MapReputationKind.KnownCheat),
                "collision does not discard known negative evidence"
            );

            string oldAlias = new('c', 40),
                oldHash = new('c', 64);
            catalog.SaveScan(Scan(oldHash, "known_pack_match", oldAlias, "old-rules"));
            Check(
                lookup.LookupSha1(oldAlias).Matches.Single().Kind == MapReputationKind.KnownLocalFile,
                "outdated rules do not create a current scan verdict"
            );
            catalog.SaveScan(Scan(oldHash, "no_known_signature_match", oldAlias));
            Check(
                lookup.LookupSha1(oldAlias).Matches.Single().Kind == MapReputationKind.NoKnownSignatureMatch,
                "current no-known-match scan remains unverified"
            );
            catalog.SaveScan(Scan(oldHash, "partial_no_known_signature_match", oldAlias));
            var partial = lookup.LookupSha1(oldAlias).Matches.Single();
            Check(
                partial.Kind == MapReputationKind.PartlyScanned
                    && partial.Label == "Partly scanned"
                    && partial.Detail.Contains("Nothing known was found in the rest."),
                "a scan that could not read every member is never shown as a plain no-match"
            );
            catalog.SaveScan(Scan(oldHash, "future_unrecognized_verdict", oldAlias));
            Check(
                lookup.LookupSha1(oldAlias).Matches.Single().Kind == MapReputationKind.ReviewRequired,
                "unrecognized scan verdict is not silently called clean"
            );

            string officialHash = new('d', 64),
                officialAlias = new('d', 40);
            catalog.RecordFingerprint(Fingerprint(officialAlias, officialHash));
            var releases = new List<OfficialRelease>
            {
                new(
                    "UnrelatedFilename.w3x",
                    "1",
                    officialHash,
                    OfficialSources.LegionPage + "/tag/1",
                    OfficialSources.LegionPage + "/download/1/UnrelatedFilename.w3x",
                    1,
                    now,
                    false
                ),
            };
            File.WriteAllText(
                Path.Combine(root, "official-sources.json"),
                Json.Write(new OfficialSnapshot(now, releases))
            );
            using var client = new HttpClient(new EmptyReleasesHandler());
            var official = new OfficialSources(root, client);
            var sourced = new MapReputationLookup(catalog, "engine", "rules", official, () => now);
            var publisherMatch = sourced.LookupSha1(officialAlias);
            Check(
                publisherMatch.Matches.Single().Kind == MapReputationKind.OfficialRelease,
                "official match uses exact SHA-256 without requiring a filename"
            );
            Check(
                publisherMatch.Matches.Single().OfficialSource?.Source == releases[0].Source,
                "publisher source is retained as separate detail"
            );
            now = now.AddHours(25);
            var expired = sourced.LookupSha1(officialAlias);
            Check(
                expired.Matches.Single().Kind == MapReputationKind.OfficialRelease,
                "a hash the publisher listed is still its release when the list is more than a day old"
            );
            await official.RefreshSelected(true, CancellationToken.None, MapCatalogs.Legion);
            Check(
                sourced.LookupSha1(officialAlias).Matches.Single().Kind == MapReputationKind.KnownLocalFile,
                "publisher snapshot replacement invalidates cached source match"
            );

            string failedAlias = new('e', 40),
                failedHash = new('e', 64);
            catalog.Execute(
                "CREATE TEMP TRIGGER fail_scan BEFORE INSERT ON scans BEGIN SELECT RAISE(ABORT, 'fixture write failure'); END"
            );
            try
            {
                catalog.SaveScan(Scan(failedHash, "review_markers", failedAlias));
                throw new Exception("Expected write failure");
            }
            catch (IOException)
            {
                Check(
                    catalog.LookupSha1(failedAlias).Count == 0
                        && catalog.FindScan(failedHash, "engine", "rules") == null,
                    "failed scan transaction rolls back its new hash alias"
                );
            }
            catalog.Execute("DROP TRIGGER fail_scan");
            catalog.Execute("BEGIN");
            catalog.SaveScan(Scan(failedHash, "review_markers", failedAlias));
            catalog.Execute("ROLLBACK");
            Check(catalog.LookupSha1(failedAlias).Count == 0, "scan savepoint respects an outer transaction rollback");
            string olderDb = Path.Combine(root, "older-catalog.sqlite");
            var large = Scan(hash, ScanVerdict.KnownPackMatch) with
            {
                ReportJson = new string('j', 250_000),
                ReportText = new string('t', 250_000),
            };
            using (var prior = new Catalog(olderDb))
            {
                prior.Execute("DROP INDEX IF EXISTS scans_by_summary");
                prior.Execute(
                    "INSERT INTO scans VALUES(?,?,?,?)",
                    hash,
                    large.EngineVersion,
                    large.RulesVersion,
                    Json.Write(large)
                );
            }
            using (var reopened = new Catalog(olderDb))
            {
                var summary = reopened.FindScanSummary(hash, "engine", "rules");
                Check(
                    summary == new ScanSummary(hash, "engine", "rules", large.Verdict, large.Coverage, now),
                    "an existing four-column scan catalog opens with the same compact verdict, coverage and date"
                );
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 12; i++)
                    reopened.FindScanSummary(hash, "engine", "rules");
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(
                    allocated < 250_000 && reopened.FindScan(hash, "engine", "rules") == large,
                    $"12 badge lookups allocate {allocated:N0} managed bytes and the complete 500 KB report is still available on demand"
                );
                var other = Scan(hash, ScanVerdict.NoKnownSignatureMatch, rules: "next");
                reopened.Execute("BEGIN");
                reopened.Execute(
                    "INSERT OR REPLACE INTO scans VALUES(?,?,?,?)",
                    hash,
                    "engine",
                    "next",
                    Json.Write(other)
                );
                Check(
                    reopened.LastScanSummary(hash)?.RulesVersion == "next",
                    "an older writer's new rules are visible to the latest-summary query"
                );
                reopened.Execute("ROLLBACK");
                Check(
                    reopened.LastScanSummary(hash) == summary
                        && reopened.FindScanSummary(hash, "engine", "next") == null,
                    "rolling back a report also rolls back its summary"
                );
                reopened.Execute(
                    "UPDATE scans SET document=? WHERE hash=?",
                    Json.Write(large with { Verdict = ScanVerdict.ScanError }),
                    hash
                );
                Check(
                    reopened.LastScanSummary(hash)?.Verdict == ScanVerdict.ScanError,
                    "an in-place report correction immediately updates the badge"
                );
                reopened.Execute("DELETE FROM scans WHERE hash=?", hash);
                Check(reopened.LastScanSummary(hash) == null, "deleting a report removes its summary");
            }
            try
            {
                catalog.RecordFingerprint(Fingerprint(failedAlias + "\n", failedHash));
                throw new Exception("Invalid digest accepted");
            }
            catch (InvalidDataException)
            {
                Check(true, "digest validation rejects trailing newline");
            }
            try
            {
                lookup.LookupSha1("not-a-digest");
                throw new Exception("Invalid query accepted");
            }
            catch (ArgumentException)
            {
                Check(true, "malformed advertised digest is rejected before querying catalog");
            }

            var disposed = new Catalog(Path.Combine(root, "disposed.sqlite"));
            var cachedDisposed = new MapReputationLookup(disposed, "engine", "rules");
            cachedDisposed.LookupSha1(sha1);
            disposed.Dispose();
            disposed.Dispose();
            try
            {
                cachedDisposed.LookupSha1(sha1);
                throw new Exception("Disposed catalog reused");
            }
            catch (ObjectDisposedException)
            {
                Check(true, "cached lookup does not outlive its disposed catalog");
            }
            Console.WriteLine($"{checks} reputation checks passed.");
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException) { }
        }
    }

    sealed class EmptyReleasesHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("[]", Encoding.UTF8, "application/json"),
                }
            );
    }
}
