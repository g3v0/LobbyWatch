using System.Security.Cryptography;
using System.Text;
using LobbyWatch;

internal static class HashSchedulingTests
{
    public static async Task Run()
    {
        int checks = 0;
        void Check(bool condition, string detail)
        {
            if (!condition)
                throw new Exception(detail);
            checks++;
            Console.WriteLine("PASS " + detail);
        }
        static MapHashWork Start(MapHashScheduler scheduler, DateTimeOffset now)
        {
            if (!scheduler.TryStart(now, out var work) || work is null)
                throw new Exception("Expected scheduled hash work");
            return work;
        }
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        const string a = @"C:\maps\one.w3x",
            b = @"C:\maps\two.w3x";

        var burst = new MapHashScheduler();
        for (int i = 0; i < 100; i++)
            burst.Request(a, "handle observation");
        Check(
            burst.Snapshot.PendingPaths == 1 && burst.Snapshot.Requested == 100 && burst.Snapshot.Coalesced == 99,
            "repeated queued observations coalesce into one path with recorded request counts"
        );
        var first = Start(burst, now);
        for (int i = 0; i < 100; i++)
            burst.Request(a.ToUpperInvariant(), "reselection");
        Check(
            !burst.TryStart(now, out _) && burst.HasPending(a) && burst.Snapshot.PendingPaths == 0,
            "case aliases and active non-forced observations neither overlap work nor create a follow-up"
        );
        Check(
            burst.Complete(first, MapHashOutcome.Success, now).AcceptResult
                && !burst.HasPending(a)
                && !burst.TryStart(now, out _),
            "non-forced repetitions preserve the active generation and allow one result"
        );

        var dirty = new MapHashScheduler();
        dirty.Request(a, "initial selection");
        first = Start(dirty, now);
        for (int i = 0; i < 40; i++)
            dirty.Request(a, "map file changed", true);
        dirty.Request(a, "ordinary polling");
        var stale = dirty.Complete(first, MapHashOutcome.Success, now);
        Check(
            !stale.AcceptResult && stale.FollowUpQueued && dirty.Snapshot.PendingPaths == 1,
            "a change burst during hashing rejects old bytes and retains exactly one follow-up"
        );
        var followUp = Start(dirty, now);
        Check(
            followUp.Generation > first.Generation && followUp.ForceHash && followUp.Reason == "map file changed",
            "forced change reason and full-hash requirement survive later ordinary observations"
        );
        Check(
            dirty.Complete(followUp, MapHashOutcome.Success, now).AcceptResult && !dirty.TryStart(now, out _),
            "one successful follow-up drains the complete change burst"
        );
        Check(
            dirty.Snapshot.Started == 2 && dirty.Snapshot.Accepted == 1 && dirty.Snapshot.Rejected == 1,
            "scheduler diagnostics distinguish starts, accepted results and stale results"
        );

        var invalidated = new MapHashScheduler();
        invalidated.Request(a, "selection");
        first = Start(invalidated, now);
        invalidated.Invalidate(a, "file identity replaced");
        invalidated.Request(a, "poll");
        Check(
            !invalidated.Complete(first, MapHashOutcome.Success, now).AcceptResult
                && invalidated.Snapshot.Invalidated == 1,
            "explicit invalidation prevents publishing a late successful hash"
        );
        followUp = Start(invalidated, now);
        Check(
            followUp.ForceHash && followUp.Reason == "file identity replaced",
            "invalidation retains a sticky forced follow-up"
        );
        invalidated.Complete(followUp, MapHashOutcome.Success, now);

        var failed = new MapHashScheduler(TimeSpan.FromSeconds(5));
        failed.Request(a, "download still open", true);
        first = Start(failed, now);
        var failure = failed.Complete(first, MapHashOutcome.Failure, now);
        for (int i = 0; i < 10; i++)
            failed.Request(a, "poll");
        Check(
            !failure.AcceptResult && failure.FollowUpQueued && !failed.TryStart(now.AddSeconds(4), out _),
            "transient failure retains dirty work and ordinary polling cannot bypass its cooldown"
        );
        failed.Request(a, "download write event", true);
        Check(
            !failed.TryStart(now.AddSeconds(4), out _),
            "a direct event during retry cooldown does not start a hot retry loop"
        );
        followUp = Start(failed, now.AddSeconds(5));
        Check(
            followUp.ForceHash
                && failed.Complete(followUp, MapHashOutcome.Success, now.AddSeconds(5)).AcceptResult
                && failed.Snapshot.Failed == 1,
            "retry begins at the original deadline and retains its full-hash requirement"
        );

        var cancelled = new MapHashScheduler();
        cancelled.Request(a, "direct map event", true);
        first = Start(cancelled, now);
        var cancellation = cancelled.Complete(first, MapHashOutcome.Cancelled, now);
        Check(
            !cancellation.AcceptResult && cancellation.FollowUpQueued && cancelled.Snapshot.Cancelled == 1,
            "cancelled hashing preserves dirty work without accepting partial bytes"
        );
        followUp = Start(cancelled, now);
        Check(
            followUp.Generation != first.Generation
                && !cancelled.Complete(first, MapHashOutcome.Success, now).AcceptResult
                && !cancelled.TryStart(now, out _),
            "a late duplicate from a cancelled attempt cannot complete its active retry"
        );
        Check(
            followUp.ForceHash && cancelled.Complete(followUp, MapHashOutcome.Success, now).AcceptResult,
            "cancellation retry preserves forced work"
        );

        var pause = new MapHashScheduler();
        pause.Request(a, "selection");
        first = Start(pause, now);
        pause.SetPaused(true);
        pause.Request(b, "file changed during gameplay", true);
        Check(
            !pause.TryStart(now, out _) && pause.Snapshot.PendingPaths == 2,
            "pause retains both active and newly queued dirty paths without starting work"
        );
        pause.SetPaused(false);
        Check(
            !pause.Complete(first, MapHashOutcome.Success, now).AcceptResult,
            "pause invalidates an active result even if it finishes after resume"
        );
        followUp = Start(pause, now);
        Check(
            followUp.Path == a && followUp.Generation > first.Generation,
            "resumption restarts the interrupted generation"
        );
        pause.Complete(followUp, MapHashOutcome.Success, now);
        var second = Start(pause, now);
        Check(
            second.Path == b && second.ForceHash && pause.Snapshot.Pauses == 1,
            "distinct paths remain separate and queued forced work survives pause"
        );
        pause.Complete(second, MapHashOutcome.Success, now);

        var pausedCompletion = new MapHashScheduler();
        pausedCompletion.Request(a, "selection");
        first = Start(pausedCompletion, now);
        pausedCompletion.SetPaused(true);
        Check(
            !pausedCompletion.Complete(first, MapHashOutcome.Success, now).AcceptResult
                && pausedCompletion.HasPending(a),
            "a successful result while paused is withheld and retained for later work"
        );
        Check(!pausedCompletion.TryStart(now.AddHours(1), out _), "elapsed time does not bypass an explicit pause");

        var scope = new MapHashScheduler();
        scope.Request(a, "old folder");
        first = Start(scope, now);
        scope.Clear("map folder changed");
        scope.Request(a, "new scope");
        Check(
            !scope.Complete(first, MapHashOutcome.Success, now).AcceptResult,
            "clearing and readding the same path cannot resurrect the old scope result"
        );
        followUp = Start(scope, now);
        Check(followUp.Generation > first.Generation, "generation values are never reused after clearing");
        Check(
            !scope.Complete(first, MapHashOutcome.Success, now).AcceptResult && !scope.TryStart(now, out _),
            "duplicate old completion cannot release the current active work"
        );
        scope.Complete(followUp, MapHashOutcome.Success, now);
        scope.Request(a, "selection");
        first = Start(scope, now);
        scope.Clear("scope removed");
        var removed = scope.Complete(first, MapHashOutcome.Cancelled, now);
        Check(
            !removed.AcceptResult && !removed.FollowUpQueued && !scope.HasPending(a),
            "cancellation after scope removal does not requeue forgotten paths"
        );

        var forgotten = new MapHashScheduler();
        forgotten.Request(a, "held map", true);
        first = Start(forgotten, now);
        forgotten.Forget(a, "deleted historical map");
        Check(
            forgotten.Snapshot.PendingPaths == 0 && forgotten.Snapshot.HasActiveWork && !forgotten.TryStart(now, out _),
            "forgetting an active path retains its work slot until cleanup completes"
        );
        var forgottenResult = forgotten.Complete(first, MapHashOutcome.Success, now);
        Check(
            !forgottenResult.AcceptResult
                && !forgottenResult.FollowUpQueued
                && !forgotten.HasPending(a)
                && !forgotten.TryStart(now.AddHours(1), out _),
            "forgotten path rejects late success and never starts a background retry"
        );
        forgotten.Request(a, "observed again");
        followUp = Start(forgotten, now);
        Check(
            followUp.Generation > first.Generation
                && forgotten.Complete(followUp, MapHashOutcome.Success, now).AcceptResult,
            "an explicit observation after forgetting starts and accepts a fresh path lifetime"
        );
        forgotten.Request(a, "queued map");
        forgotten.Request(b, "other queued map");
        forgotten.Forget(a, "queued map disappeared");
        Check(
            !forgotten.HasPending(a) && Start(forgotten, now).Path == b,
            "forgetting queued work removes only that path and preserves distinct work"
        );

        // The old read can fail after a new lobby has already requested the same path.
        foreach (bool clearAll in new[] { false, true })
        {
            var reopened = new MapHashScheduler();
            reopened.Request(a, "previous lobby");
            var oldRead = Start(reopened, now);
            Check(reopened.IsTracking(oldRead), "a running read belongs to the observation that started it");
            if (clearAll)
                reopened.Clear("changed folder");
            else
                reopened.Forget(a, "left lobby");
            Check(
                !reopened.HasPending(a) && !reopened.IsTracking(oldRead),
                "a retired worker frees the path for rediscovery while it still occupies the read slot"
            );
            reopened.Request(a, "new lobby", true);
            Check(
                !reopened.IsTracking(oldRead),
                "reopening a path does not restore the old worker's right to update it"
            );
            var oldFailure = reopened.Complete(oldRead, MapHashOutcome.Failure, now);
            Check(
                !oldFailure.AcceptResult
                    && oldFailure.FollowUpQueued
                    && reopened.TryStart(now, out var newRead)
                    && newRead is { Reason: "new lobby", ForceHash: true },
                $"a failed read from the old scope cannot delay the reopened path (clear all: {clearAll})"
            );
        }

        var changedDuringRead = new MapHashScheduler();
        changedDuringRead.Request(a, "same lobby");
        first = Start(changedDuringRead, now);
        changedDuringRead.Invalidate(a, "file changed");
        changedDuringRead.Complete(first, MapHashOutcome.Failure, now);
        Check(
            !changedDuringRead.TryStart(now, out _)
                && Start(changedDuringRead, now + changedDuringRead.RetryDelay).ForceHash,
            "a failed read still delays a forced retry in the same observation"
        );

        var fairness = new MapHashScheduler();
        fairness.Request(a, "selection");
        first = Start(fairness, now);
        fairness.Request(b, "second map");
        fairness.Request(a, "first map changed", true);
        fairness.Complete(first, MapHashOutcome.Success, now);
        second = Start(fairness, now);
        Check(second.Path == b, "a changing active map cannot jump ahead of an already queued distinct path");
        fairness.Complete(second, MapHashOutcome.Success, now);
        Check(Start(fairness, now).Path == a, "dirty first map still follows the distinct queued path");

        var fingerprint = new FileFingerprint(a, new string('a', 64), 12, 100, "volume:file", new string('b', 40), 200);
        var stamp = new FileStamp("volume:file", 12, 100, 200);
        Check(Fingerprints.Matches(fingerprint, stamp), "equal complete metadata permits in-memory fingerprint reuse");
        Check(
            !Fingerprints.Matches(fingerprint, stamp with { ChangeTicks = 201 }),
            "changed ChangeTime rejects reuse even when identity, length and last-write time are equal"
        );
        Check(
            !Fingerprints.Matches(fingerprint, stamp with { Identity = "volume:replacement" })
                && !Fingerprints.Matches(fingerprint, stamp with { Length = 13 })
                && !Fingerprints.Matches(fingerprint, stamp with { LastWriteTicks = 101 }),
            "identity, size and last-write changes independently reject reuse"
        );
        Check(
            !Fingerprints.Matches(fingerprint with { ChangeTicks = 0 }, stamp)
                && !Fingerprints.Matches(fingerprint, stamp with { ChangeTicks = 0 }),
            "missing change-time evidence always declines cache reuse"
        );
        var legacy = LobbyWatch.Json.Read<FileFingerprint>(
            "{\"path\":\"map.w3x\",\"sha256\":\""
                + new string('a', 64)
                + "\",\"length\":12,\"last_write_ticks\":100,\"identity\":\"volume:file\"}"
        );
        Check(
            legacy.ChangeTicks == 0 && legacy.Sha1 == "" && !Fingerprints.Matches(legacy, stamp),
            "older serialized fingerprints remain readable but cannot become reusable stamps"
        );
        Check(
            LobbyWatch.Json.Read<FileFingerprint>(LobbyWatch.Json.Write(fingerprint)) == fingerprint,
            "new fingerprint serialization retains ChangeTime"
        );

        string temporary = Path.Combine(Path.GetTempPath(), "WC3HashScheduling-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            string path = Path.Combine(temporary, "fixture.w3x");
            byte[] bytes = Encoding.UTF8.GetBytes("Harmless map stamp fixture bytes.");
            File.WriteAllBytes(path, bytes);
            var hashed = await Fingerprints.Hash(path);
            var observed = Fingerprints.ReadStamp(path, out string canonical);
            Check(
                hashed.Identity == observed.Identity
                    && hashed.Length == observed.Length
                    && hashed.LastWriteTicks == observed.LastWriteTicks
                    && hashed.ChangeTicks == observed.ChangeTicks,
                "cheap file stamp agrees with a stable whole-file fingerprint"
            );
            Check(
                string.Equals(canonical, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase),
                "stamp returns the canonical final path from its opened file handle"
            );
            Check(
                observed.ChangeTicks > 0
                    ? Fingerprints.Matches(hashed, observed)
                    : !Fingerprints.Matches(hashed, observed),
                "live metadata reuse is enabled only when the filesystem exposes ChangeTime"
            );
            using (
                var writer = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete
                )
            )
            {
                try
                {
                    Fingerprints.ReadStamp(path);
                    throw new Exception("Metadata stamp accepted an active writer");
                }
                catch (IOException)
                {
                    Check(true, "cheap stamp refuses an existing writable handle even if it shares reads");
                }
            }
            DateTime write = File.GetLastWriteTimeUtc(path);
            bytes[0] ^= 1;
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, write);
            var changedStamp = Fingerprints.ReadStamp(path);
            Check(
                changedStamp.Identity == observed.Identity
                    && changedStamp.Length == observed.Length
                    && changedStamp.LastWriteTicks == observed.LastWriteTicks,
                "file fixture preserves identity, size and last-write time while changing actual bytes"
            );
            Check(
                !Fingerprints.Matches(hashed, changedStamp),
                "ChangeTime or its absence prevents stale reuse after equal-size content change with restored timestamp"
            );
            var changed = await Fingerprints.Hash(path);
            Check(
                changed.Sha256 == Convert.ToHexStringLower(SHA256.HashData(bytes)) && changed.Sha256 != hashed.Sha256,
                "full hashing still verifies actual changed bytes"
            );
            File.Move(path, Path.Combine(temporary, "old.w3x"));
            File.WriteAllBytes(path, bytes);
            var replacement = Fingerprints.ReadStamp(path);
            Check(
                replacement.Identity != changed.Identity && !Fingerprints.Matches(changed, replacement),
                "same-path replacement cannot reuse a different file's fingerprint"
            );
        }
        finally
        {
            Directory.Delete(temporary, true);
        }
        Console.WriteLine($"{checks} hash scheduling checks passed.");
    }
}
