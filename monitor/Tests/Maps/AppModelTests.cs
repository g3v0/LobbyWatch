using LobbyWatch;
using Wc3.SimpleApi;

internal static class AppModelTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value)
                throw new Exception(message);
            checks++;
            Console.WriteLine("PASS " + message);
        }
        var now = new DateTimeOffset(2026, 11, 15, 3, 23, 33, TimeSpan.Zero);
        string a = new('a', 64),
            b = new('b', 64);
        const string trusted = "Trusted source · Official release match";
        MapRow Verified()
        {
            var r = new MapRow
            {
                Path = "fixture.w3x",
                Identity = "file-a",
                Hash = a,
                Status = trusted,
                Observation = "Held open by Warcraft III",
            };
            r.AcceptVerification(now);
            return r;
        }

        var active = Verified();
        active.ActivityKey = "lobby:one";
        var discovered = Verified();
        discovered.ActivityKey = "lobby:one";
        discovered.LocalDiscovery = true;
        discovered.VerifiedActivityKey = discovered.ActivityKey;
        discovered.Observation = "Local map file";
        Check(
            discovered.Observe("file-a", "tick") == null && discovered.Hash == a && !discovered.VerificationPending,
            "game handle confirmation of the same verified local file does not restart verification"
        );
        discovered.PauseObservation();
        Check(
            discovered.Observe("file-a", "countdown ended") == null
                && discovered.Hash == a
                && !discovered.VerificationPending,
            "same-lobby countdown pause and resume keeps the map verified before loading"
        );
        discovered.PauseObservation();
        discovered.InterruptVerification(false);
        Check(
            discovered.Hash == a && !discovered.VerificationPending && !discovered.HistoricalEvidence,
            "cancelling an unchanged metadata probe cannot manufacture a pending recheck"
        );
        discovered.Observation = "Observation uncertain";
        Check(
            discovered.Observe("file-a", "poll recovered") == null && discovered.Hash == a,
            "a transient handle-poll failure does not erase same-file same-lobby verification"
        );
        discovered.Observation = "Local map file";
        Check(
            discovered.Observe("file-b", "replacement") is { ForceHash: true } && discovered.Hash == "",
            "a different handle identity still invalidates locally discovered verification"
        );
        discovered = Verified();
        discovered.LocalDiscovery = true;
        discovered.ActivityKey = "new";
        discovered.VerifiedActivityKey = "old";
        discovered.Observation = "Local map file";
        Check(
            discovered.Observe("file-a", "new context") != null && discovered.Hash == "",
            "a local result from another activity cannot bypass fresh verification"
        );
        discovered = Verified();
        discovered.LocalDiscovery = true;
        discovered.ActivityKey = "same";
        discovered.VerifiedActivityKey = "same";
        discovered.Observation = "Local map file";
        discovered.BeginVerification("download_changed", true);
        Check(
            discovered.Observe("file-a", "dirty") != null && discovered.Hash == "" && discovered.RequiresFullHash,
            "handle confirmation cannot clear a real file-change invalidation"
        );
        var handleOnly = new MapRow
        {
            Path = "fixture.w3x",
            ActivityKey = "same",
            Identity = "file-a",
            Hash = a,
            Status = trusted,
            Observation = "Held open by Warcraft III",
        };
        handleOnly.AcceptVerification(now);
        handleOnly.PauseObservation();
        Check(
            handleOnly.Observe("file-a", "countdown ended") == null && handleOnly.VerifiedForActivity("same"),
            "handle-only verification also survives the same lobby countdown"
        );
        handleOnly.ActivityKey = "another-lobby";
        Check(
            handleOnly.Observe("file-a", "different lobby") != null
                && handleOnly.Hash == ""
                && handleOnly.VerificationReason == "map_activity_changed",
            "a different lobby cannot inherit verification through a still-open handle"
        );
        Check(ManualScanPolicy.CanPresent(active, a), "a scan can enrich already verified identical lobby bytes");
        Check(!ManualScanPolicy.CanPresent(active, b), "a scan cannot replace another live digest");
        active.BeginVerification("changed");
        Check(!ManualScanPolicy.CanPresent(active, a), "manual scan cannot finish pending automatic verification");
        active.Hash = a;
        active.AcceptVerification(now);
        active.LocalDiscovery = true;
        active.VerifiedActivityKey = "lobby:previous";
        Check(!ManualScanPolicy.CanPresent(active, a), "manual scan cannot inherit a previous lobby binding");
        active.EndActivity();
        Check(
            ManualScanPolicy.CanPresent(active, b),
            "manual file history accepts a completed scan outside a live activity"
        );
        Check(MapHistoryFilter.Matches(active, " FIXTURE "), "history search trims whitespace and ignores case");
        Check(MapHistoryFilter.Matches(active, a[..12]), "history search finds a verified digest prefix");
        Check(!MapHistoryFilter.Matches(active, "missing-map"), "unmatched searches exclude the file");

        foreach (
            string corrupt in new[] { "null", "{bad", "{\"path\":null}", "{\"path\":\"fixture.w3x\",\"hash\":null}" }
        )
            Check(
                MapRow.RestoreHistory(corrupt) == null,
                "corrupt saved history cannot crash startup or create evidence"
            );
        var restoredHistory = MapRow.RestoreHistory(Json.Write(Verified()));
        Check(
            restoredHistory?.DetailsHash == a
                && restoredHistory.Observation == "Previously observed"
                && restoredHistory.ActivityKey.Length == 0,
            "restored history retains evidence without restoring a live lobby binding"
        );

        var row = Verified();
        var last = row.LastVerified;
        row.PauseObservation();
        Check(
            row.Hash == a && row.LastVerified == last && row.Status == trusted,
            "ordinary gameplay pause retains the completed result unchanged"
        );
        Check(
            row.DetailsHeader().Contains(a)
                && row.DetailsHeader().Contains("Last verified SHA-256")
                && row.DetailsHeader().Contains("verified before observation paused"),
            "paused details explain that entering gameplay does not invalidate verification"
        );
        var uncheckedRow = new MapRow { Path = "unchecked.w3x" };
        uncheckedRow.PauseObservation();
        Check(
            uncheckedRow.DetailsHeader().Contains("No local verification has completed")
                && !uncheckedRow.DetailsHeader().Contains("was verified before"),
            "paused unverified files never claim a completed check"
        );
        row.LoseObservation(true);
        var recheck = row.Observe("file-a", "later")!;
        var scheduler = new MapHashScheduler();
        scheduler.Request(row.Path, recheck.Reason, recheck.ForceHash);
        Check(
            row.Hash == "" && row.LastVerified == last && !recheck.ForceHash,
            "same-file re-observation retains prior evidence separately from pending current verification"
        );
        // The production loop has not claimed work yet: loading wins during its debounce.
        row.PauseObservation();
        scheduler.SetPaused(true);
        Check(
            !scheduler.TryStart(now, out _) && scheduler.Snapshot.Started == 0 && scheduler.HasPending(row.Path),
            "loading before the debounce completes starts no work and keeps the queued recheck"
        );
        Check(
            row.VerificationState == MapVerificationState.Paused
                && row.Status.Contains(trusted)
                && row.Status.Contains("Previously verified")
                && row.Status.Contains("Verification paused"),
            "re-observation followed immediately by loading preserves the visible trusted result with a paused qualifier"
        );
        Check(
            row.DetailsHash == a
                && row.DetailsHeader().Contains("previously verified bytes")
                && !row.DetailsHeader().Contains("Waiting for a stable")
                && !row.DetailsHeader().Contains("Checking…"),
            "historical source and scan lookups retain their digest without a false running/readability message"
        );
        Check(
            PresentationPolicy.ForLocal(null, row.Hash, new()).Category == MapDisplayCategory.Unknown,
            "historical digest is not supplied as currently verified trust"
        );
        scheduler.SetPaused(false);
        recheck = row.Observe("file-a", "resumed")!;
        scheduler.Request(row.Path, recheck.Reason, recheck.ForceHash);
        Check(
            scheduler.TryStart(now, out var work) && row.VerificationState == MapVerificationState.Queued,
            "return to observation makes the retained recheck runnable"
        );
        row.StartVerification();
        Check(
            row.Status.Contains(trusted) && row.Status.Contains("in progress"),
            "the last result also remains visible during the resumed check"
        );
        Check(
            scheduler.Complete(work!, MapHashOutcome.Success, now).AcceptResult,
            "resumed work accepts a fresh complete result"
        );
        row.Hash = a;
        row.Status = trusted;
        row.AcceptVerification(now.AddMinutes(1));
        Check(
            !row.VerificationPending && !row.HistoricalEvidence && row.LastVerified!.VerifiedUtc == now.AddMinutes(1),
            "successful revalidation replaces pending state and advances the verification timestamp"
        );

        row = Verified();
        row.BeginVerification("observation_resumed");
        scheduler = new();
        scheduler.Request(row.Path, "observation_resumed");
        scheduler.TryStart(now, out work);
        row.StartVerification();
        row.PauseObservation();
        scheduler.SetPaused(true);
        Check(
            !scheduler.Complete(work!, MapHashOutcome.Success, now).AcceptResult,
            "a completion after gameplay pause cannot publish its result"
        );
        row.InterruptVerification(false);
        Check(
            row.Hash == "" && row.LastVerified!.Sha256 == a && row.VerificationState == MapVerificationState.Paused,
            "active-check cancellation retains old evidence without accepting partial or late bytes"
        );

        row = Verified();
        row.PauseObservation();
        row.BeginVerification("watcher_map_change", true);
        row.SetVerificationAvailability(false);
        Check(
            row.Hash == ""
                && row.RequiresFullHash
                && row.Status.Contains("File change reported")
                && row.LastVerified!.Sha256 == a,
            "a direct file change during gameplay keeps history but invalidates current trust"
        );
        Check(
            row.DetailsHeader().Contains("A change was reported for this map file"),
            "a real pending recheck explains which evidence caused it"
        );
        row.LoseObservation(true);
        recheck = row.Observe("file-a", "returned")!;
        Check(recheck.ForceHash && row.RequiresFullHash, "forced invalidation survives release and re-observation");
        Check(
            !row.Observe("file-a", "repeat")!.ForceHash,
            "repeated polling cannot invalidate an in-flight forced hash generation"
        );
        row.FailVerification("Sharing violation", true);
        Check(
            row.LastVerified!.Sha256 == a
                && row.Hash == ""
                && row.VerificationState == MapVerificationState.RetryPending
                && row.DetailsHeader().Contains("Sharing violation"),
            "read failure keeps the historical result and records why retry is pending"
        );
        row.SetVerificationAvailability(false);
        Check(
            row.Status.Contains("Verification paused") && row.VerificationError == "Sharing violation",
            "gameplay pause retains the last error without claiming an active retry"
        );
        row.LoseObservation(true);
        row.InterruptVerification(true);
        Check(
            row.VerificationState == MapVerificationState.AwaitingObservation,
            "late cancellation cannot restart an unobserved path"
        );

        row = Verified();
        recheck = row.Observe("file-b", "replacement")!;
        Check(
            recheck.ForceHash && row.Hash == "" && row.Identity == "file-b" && row.LastVerified!.Identity == "file-a",
            "replacement identity retains the previous file identity only as history"
        );
        row.Hash = b;
        row.Status = "Known cheat";
        row.AcceptVerification(now.AddSeconds(1));
        Check(
            row.LastVerified!.Sha256 == b && row.LastVerified.Status == "Known cheat" && !row.RequiresFullHash,
            "new verification replaces the old official match, including a newly detected cheat result"
        );
        row.PauseObservation();
        Check(
            row.Status == "Known cheat" && row.DetailsHash == b,
            "pause preserves a warning just as it preserves an official match"
        );

        row = new() { Path = "new.w3x" };
        row.Observe("new-file", "now");
        row.PauseObservation();
        Check(
            row.LastVerified == null
                && row.DetailsHash == ""
                && row.Status.Contains("Verification paused")
                && row.DetailsHeader().Contains("No verification completed"),
            "unverified maps never acquire a fabricated previous result"
        );
        row.LastVerified = new("invalid", trusted, "file-a", now);
        Check(
            !row.HistoricalEvidence && row.DetailsHash == "",
            "malformed historical digests cannot drive evidence lookup"
        );

        row = Json.Read<MapRow>(
            Json.Write(
                new
                {
                    path = "legacy.w3x",
                    hash = a,
                    status = trusted,
                    identity = "file-a",
                }
            )
        );
        row.RememberVerifiedResult();
        row.Observe("file-a", "now");
        row.PauseObservation();
        Check(
            row.LastVerified!.Sha256 == a && row.LastVerified.VerifiedUtc == null,
            "legacy saved results survive re-observation without inventing a verification time"
        );
        var restored = Json.Read<MapRow>(Json.Write(row));
        Check(
            restored.LastVerified == row.LastVerified
                && restored.VerificationState == MapVerificationState.Paused
                && restored.DetailsHash == a
                && restored.Hash == "",
            "history and pending/current evidence remain separate after serialization"
        );

        // This path is intentionally never opened. Listing display accepts a
        // remote advertisement, not a file-presence predicate or a disk reader.
        var listing = new GameListing(
            7,
            "Undownloaded lobby",
            "Unknown map",
            "Maps/Download/not-local.w3x",
            "host",
            1,
            8,
            10,
            now,
            now,
            "session",
            1
        );
        var digest = new string('c', 40);
        var candidate = new MapCandidate(listing.MapFile, listing.Host, digest, "");
        var proof = new NativeListingProof(7, "session", 1, "fixture", 0x1000, 0x2000, candidate, now);
        var association = new ListingAssociation(
            listing,
            AssociationStatus.ListingIdBound,
            digest,
            "synthetic ID-bound advertisement",
            now
        )
        {
            NativeBinding = proof,
        };
        var displayed = ListingDisplayRow.CreateIfMatches(association, "")!;
        Check(
            displayed.Sha1 == digest && displayed.Association == "ID verified" && displayed.Id == 7,
            "an undownloaded and previously unknown map displays its ID-bound advertised hash"
        );
        Check(
            ListingDisplayRow.CreateIfMatches(association, "UNKNOWN MAP") != null,
            "undownloaded rows remain searchable by map name"
        );
        Check(
            ListingDisplayRow.CreateIfMatches(association, "absent text") == null,
            "only the explicit text filter excludes this advertisement"
        );
        var missing = ListingDisplayRow.CreateIfMatches(
            association with
            {
                Sha1 = null,
                Status = AssociationStatus.Missing,
                NativeBinding = null,
            },
            ""
        )!;
        Check(
            missing.Sha1 == "" && missing.Association == "Unavailable",
            "missing advertised evidence keeps an unknown row instead of hiding it"
        );
        var other = ListingDisplayRow.CreateIfMatches(
            association with
            {
                Listing = listing with { Id = 8 },
                NativeBinding = null,
            },
            ""
        )!;
        Check(
            other.Key != displayed.Key && other.Association != "ID verified",
            "same-named listings stay distinct and cannot inherit another ID proof"
        );
        var advertised = PresentationPolicy.ForAdvertised(new(digest, []), new());
        Check(
            advertised.IsAdvertised
                && advertised.AdvertisedSha1 == digest
                && advertised.Sha256 == null
                && advertised.Category == MapDisplayCategory.Unknown,
            "unknown advertised hashes do not become verified local SHA-256 results"
        );
        Console.WriteLine($"{checks} app-model checks passed.");
    }
}
