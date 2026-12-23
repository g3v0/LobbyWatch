using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LobbyWatch;

internal static class ListingVerificationTests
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
        async Task Reject(Func<Task> action, string detail)
        {
            try
            {
                await action();
            }
            catch (ArgumentException)
            {
                Check(true, detail);
                return;
            }
            throw new Exception(detail + ": accepted invalid input");
        }
        string temporary = Path.Combine(Path.GetTempPath(), "WC3ListingVerification-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            string first = Path.Combine(temporary, "a", "same-name.w3x");
            string second = Path.Combine(temporary, "b", "same-name.w3x");
            Directory.CreateDirectory(Path.GetDirectoryName(first)!);
            Directory.CreateDirectory(Path.GetDirectoryName(second)!);
            byte[] original = Encoding.UTF8.GetBytes("Harmless first map bytes for exact fingerprint testing.");
            File.WriteAllBytes(first, original);
            File.WriteAllText(second, "Different bytes with the same map filename.");
            string expectedSha1 = Convert.ToHexStringLower(SHA1.HashData(original));
            string expectedSha256 = Convert.ToHexStringLower(SHA256.HashData(original));
            var reference = new AdvertisedMapReference(
                "connection-a",
                123,
                7,
                "Maps/Download/advertised-path-does-not-exist.w3x",
                "FixtureHost",
                expectedSha1.ToUpperInvariant(),
                DateTimeOffset.UtcNow.AddMinutes(-1),
                true
            );
            var matched = await ListingFileVerifier.VerifyAsync(reference, first);
            Check(
                matched.Matched
                    && matched.Fingerprint.Sha256 == expectedSha256
                    && matched.Fingerprint.Sha1 == expectedSha1,
                "verification computes both stable whole-file hashes and matches case-insensitively"
            );
            Check(
                matched.Advertisement == reference && matched.Fingerprint.Path == Path.GetFullPath(first),
                "immutable advertisement is retained and its reported path is never opened"
            );
            Check(
                matched.ListingBindingVerified
                    && matched.StartedUtc >= reference.ObservedUtc
                    && matched.CompletedUtc >= matched.StartedUtc,
                "native listing binding and verification timestamps are retained"
            );
            var profiled = await ListingFileVerifier.VerifyAsync(
                reference with
                {
                    NativeProfile = "fixture-build-profile",
                },
                first
            );
            Check(
                profiled.Advertisement.NativeProfile == "fixture-build-profile",
                "file verification preserves the pinned native build profile"
            );
            Check(
                matched.Scope.Contains("not collision-resistant") && matched.Scope.Contains("clean-map verdict"),
                "matching digest does not confer publisher trust or clean-map status"
            );

            var mismatch = await ListingFileVerifier.VerifyAsync(reference, second);
            Check(
                mismatch.Status == ListingFileVerificationStatus.Mismatch
                    && mismatch.Fingerprint.Sha1 != expectedSha1
                    && mismatch.Advertisement.Sha1 == reference.Sha1,
                "same filename with different bytes retains both conflicting digests as a mismatch"
            );
            string renamed = Path.Combine(temporary, "renamed.w3m");
            File.WriteAllBytes(renamed, original);
            Check(
                (await ListingFileVerifier.VerifyAsync(reference, renamed)).Matched,
                "local filename differences do not override matching content"
            );

            var heuristic = await ListingFileVerifier.VerifyAsync(
                reference with
                {
                    NativeBindingVerified = false,
                },
                first
            );
            Check(
                heuristic.Matched
                    && !heuristic.ListingBindingVerified
                    && heuristic.Scope.Contains("does not verify its association"),
                "file digest equality cannot promote a heuristic listing association"
            );
            var nextGeneration = await ListingFileVerifier.VerifyAsync(reference with { Generation = 8 }, first);
            var nextConnection = await ListingFileVerifier.VerifyAsync(
                reference with
                {
                    ConnectionId = "connection-b",
                },
                first
            );
            Check(
                nextGeneration.Advertisement != matched.Advertisement
                    && nextGeneration.Advertisement.Generation == 8
                    && matched.Advertisement.Generation == 7,
                "reused numeric listing ID preserves distinct generations"
            );
            Check(
                nextConnection.Advertisement != matched.Advertisement
                    && nextConnection.Advertisement.ConnectionId == "connection-b",
                "reused listing ID across reconnects preserves its connection scope"
            );

            string wrongSha256 = (expectedSha256[0] == 'a' ? "b" : "a") + expectedSha256[1..];
            var weakOnly = await ListingFileVerifier.VerifyAsync(reference with { KnownSha256 = [wrongSha256] }, first);
            Check(
                weakOnly.Sha1Matched
                    && !weakOnly.Matched
                    && weakOnly.KnownIdentityMatched == false
                    && weakOnly.Status == ListingFileVerificationStatus.KnownIdentityMismatch,
                "matching advertised SHA-1 cannot promote bytes that differ from every pinned SHA-256 identity"
            );
            Check(
                weakOnly.Scope.Contains("must not be reused"),
                "strong-identity mismatch explicitly rejects reuse of prior scan or trust classifications"
            );
            var candidates = reference with
            {
                KnownSha256 = [wrongSha256, expectedSha256.ToUpperInvariant(), wrongSha256.ToUpperInvariant()],
            };
            var resolved = await ListingFileVerifier.VerifyAsync(candidates, first);
            Check(
                resolved.Matched
                    && resolved.KnownIdentityMatched == true
                    && resolved.KnownIdentityCandidates == 2
                    && resolved.Fingerprint.Sha256 == expectedSha256
                    && resolved.Advertisement.KnownSha256!.Length == 3
                    && resolved.Scope.Contains("one of the 2 pinned SHA-256 identities"),
                "all pins remain recorded while verification counts case variants as one identity"
            );
            var conflicting = await ListingFileVerifier.VerifyAsync(
                candidates with
                {
                    Sha1 = mismatch.Fingerprint.Sha1,
                },
                first
            );
            Check(
                conflicting.Status == ListingFileVerificationStatus.Mismatch
                    && !conflicting.Sha1Matched
                    && conflicting.KnownIdentityMatched == true
                    && conflicting.Scope.Contains("differs from the captured advertisement"),
                "a matching pinned SHA-256 remains evidence even when the advertised SHA-1 mismatch decides the status"
            );
            var unknown = await ListingFileVerifier.VerifyAsync(reference with { KnownSha256 = [] }, first);
            Check(
                unknown.Matched
                    && unknown.KnownIdentityMatched == null
                    && unknown.KnownIdentityCandidates == 0
                    && unknown.Scope.Contains("No known SHA-256 identity was pinned"),
                "unknown map workflow remains an explicit SHA-1-only comparison"
            );
            string[] supplied = [expectedSha256];
            var immutable = new AdvertisedMapReference(
                reference.ConnectionId,
                reference.ListingId,
                reference.Generation,
                reference.MapFile,
                reference.Host,
                reference.Sha1,
                reference.ObservedUtc,
                reference.NativeBindingVerified,
                supplied
            );
            supplied[0] = wrongSha256;
            Check(
                immutable.KnownSha256!.Single() == expectedSha256,
                "advertisement constructor defensively copies the supplied candidate array"
            );
            string[] exposed = immutable.KnownSha256!;
            exposed[0] = wrongSha256;
            Check(
                immutable.KnownSha256!.Single() == expectedSha256,
                "returned candidate arrays cannot mutate a pinned advertisement"
            );
            var inFlight = ListingFileVerifier.VerifyAsync(immutable, first);
            immutable.KnownSha256![0] = wrongSha256;
            var immutableResult = await inFlight;
            Check(
                immutableResult.Matched
                    && immutableResult.KnownIdentityMatched == true
                    && immutableResult.Advertisement.KnownSha256!.Single() == expectedSha256,
                "candidate mutations by a caller cannot alter an in-flight verification"
            );

            foreach (
                var invalid in new[]
                {
                    reference with
                    {
                        Sha1 = new string('a', 39),
                    },
                    reference with
                    {
                        Sha1 = new string('z', 40),
                    },
                    reference with
                    {
                        ConnectionId = "",
                    },
                    reference with
                    {
                        ListingId = -1,
                    },
                    reference with
                    {
                        Generation = -1,
                    },
                    reference with
                    {
                        Host = "Host\nspoof",
                    },
                    reference with
                    {
                        MapFile = "",
                    },
                    reference with
                    {
                        MapFile = "Maps/Download/not-a-map.txt",
                    },
                    reference with
                    {
                        ObservedUtc = DateTimeOffset.UtcNow.AddHours(1),
                    },
                    reference with
                    {
                        KnownSha256 = [new string('a', 63)],
                    },
                    reference with
                    {
                        KnownSha256 = [new string('z', 64)],
                    },
                    reference with
                    {
                        KnownSha256 = [null!],
                    },
                    reference with
                    {
                        NativeProfile = "bad\nprofile",
                    },
                    reference with
                    {
                        NativeProfile = "fixture",
                        NativeBindingVerified = false,
                    },
                    reference with
                    {
                        KnownSha256 = Enumerable.Repeat(expectedSha256, 129).ToArray(),
                    },
                }
            )
                await Reject(
                    () => ListingFileVerifier.VerifyAsync(invalid, first),
                    "invalid advertisement rejected before file hashing"
                );
            await Reject(
                () => ListingFileVerifier.VerifyAsync(reference, Path.Combine(temporary, "not-a-map.txt")),
                "non-map file extension rejected"
            );
            string empty = Path.Combine(temporary, "empty.w3x");
            File.WriteAllBytes(empty, []);
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                try
                {
                    await ListingFileVerifier.VerifyAsync(reference, empty, cancellation.Token);
                    throw new Exception("Cancellation ignored");
                }
                catch (OperationCanceledException)
                {
                    Check(true, "cancelled verification accepts no result even for an empty file");
                }
            }

            string exports = Path.Combine(temporary, "evidence");
            string exportA = ListingFileVerifier.SaveEvidence(matched, exports);
            byte[] before = File.ReadAllBytes(exportA);
            string exportB = ListingFileVerifier.SaveEvidence(matched, exports);
            Check(
                exportA != exportB
                    && File.ReadAllBytes(exportA).SequenceEqual(before)
                    && !Directory.EnumerateFiles(exports, "*.partial").Any(),
                "evidence export uses unique files and leaves no partial output"
            );
            using (var document = JsonDocument.Parse(before))
            {
                var roundtrip = LobbyWatch.Json.Read<ListingFileVerification>(
                    document.RootElement.GetProperty("verification").GetRawText()
                );
                Check(
                    roundtrip == matched && document.RootElement.GetProperty("schema_version").GetInt32() == 1,
                    "evidence JSON preserves advertisement, both hashes, scope and timestamps"
                );
            }
            // Deliberately synthetic collision-model data: this does not claim the
            // fixture files themselves collide. Export must retain both SHA-256s.
            var collision = matched with { Fingerprint = matched.Fingerprint with { Sha256 = new string('b', 64) } };
            string collisionPath = ListingFileVerifier.SaveEvidence(collision, exports);
            using (var originalDocument = JsonDocument.Parse(File.ReadAllText(exportA)))
            using (var collisionDocument = JsonDocument.Parse(File.ReadAllText(collisionPath)))
            {
                var a = originalDocument.RootElement.GetProperty("verification").GetProperty("fingerprint");
                var b = collisionDocument.RootElement.GetProperty("verification").GetProperty("fingerprint");
                Check(
                    a.GetProperty("sha1").GetString() == b.GetProperty("sha1").GetString()
                        && a.GetProperty("sha256").GetString() != b.GetProperty("sha256").GetString(),
                    "same-SHA1 evidence with different SHA256 identities is preserved without deduplication"
                );
            }
            try
            {
                ListingFileVerifier.SaveEvidence(
                    mismatch with
                    {
                        Status = ListingFileVerificationStatus.Matched,
                    },
                    exports
                );
                throw new Exception("Tampered match accepted");
            }
            catch (ArgumentException)
            {
                Check(true, "export rejects match status inconsistent with retained hashes");
            }
            string strongExport = ListingFileVerifier.SaveEvidence(weakOnly, exports);
            using (var document = JsonDocument.Parse(File.ReadAllText(strongExport)))
            {
                var data = document.RootElement.GetProperty("verification");
                Check(
                    data.GetProperty("status").GetInt32() == (int)ListingFileVerificationStatus.KnownIdentityMismatch
                        && data.GetProperty("advertisement").GetProperty("known_sha256")[0].GetString() == wrongSha256
                        && !data.GetProperty("known_identity_matched").GetBoolean(),
                    "evidence retains pinned strong identities and the distinct strong-identity mismatch"
                );
            }
            try
            {
                ListingFileVerifier.SaveEvidence(
                    weakOnly with
                    {
                        Status = ListingFileVerificationStatus.Matched,
                    },
                    exports
                );
                throw new Exception("Weak match promoted during export");
            }
            catch (ArgumentException)
            {
                Check(true, "export rejects a weak SHA-1 match mislabeled as a known identity match");
            }

            // Windows sharing checks are deterministic: no scheduling race or
            // giant fixture is required to keep an existing writer alive.
            string blockedCopy = Path.Combine(temporary, "blocked-copy.w3x");
            using (
                var writer = new FileStream(
                    first,
                    FileMode.Open,
                    FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete
                )
            )
            {
                try
                {
                    await Fingerprints.Hash(first);
                    throw new Exception("Active writer accepted for hashing");
                }
                catch (IOException)
                {
                    Check(true, "hash refuses an existing writable handle even when it shares reads");
                }
                try
                {
                    await Fingerprints.Snapshot(first, blockedCopy);
                    throw new Exception("Active writer accepted for snapshot");
                }
                catch (IOException)
                {
                    Check(!File.Exists(blockedCopy), "snapshot refuses an existing writer before creating its output");
                }
            }
            Check(
                (await Fingerprints.Hash(first)).Sha256 == expectedSha256,
                "hash succeeds after the active writer closes"
            );

            foreach (int length in new[] { 0, 1024 * 1024 + 37 })
            {
                string source = Path.Combine(temporary, $"snapshot-source-{length}.w3x");
                string copy = Path.Combine(temporary, $"snapshot-copy-{length}.w3x");
                byte[] data = new byte[length];
                new Random(42).NextBytes(data);
                File.WriteAllBytes(source, data);
                var fingerprint = await Fingerprints.Snapshot(source, copy);
                Check(
                    fingerprint.Path == source
                        && fingerprint.Identity == Fingerprints.ReadStamp(source).Identity
                        && fingerprint.Length == length
                        && fingerprint.Sha1 == Convert.ToHexStringLower(SHA1.HashData(data))
                        && fingerprint.Sha256 == Convert.ToHexStringLower(SHA256.HashData(data))
                        && File.ReadAllBytes(copy).AsSpan().SequenceEqual(data),
                    $"snapshot of {length} bytes retains source identity, both digests and the full copy"
                );
            }

            string replacedPath = Path.Combine(temporary, "replacement.w3x");
            File.WriteAllBytes(replacedPath, original);
            var beforeReplacement = await Fingerprints.Hash(replacedPath);
            // Keep the old file alive under another name so its file ID cannot
            // be immediately reused by the replacement.
            File.Move(replacedPath, Path.Combine(temporary, "old-replacement.w3x"));
            File.WriteAllBytes(replacedPath, original);
            var replacement = await Fingerprints.Hash(replacedPath);
            Check(
                replacement.Sha256 == beforeReplacement.Sha256 && replacement.Identity != beforeReplacement.Identity,
                "same-name replacement has a new file identity even when its bytes are identical"
            );
            DateTime previousWrite = File.GetLastWriteTimeUtc(replacedPath);
            byte[] modified = original.ToArray();
            modified[0] ^= 1;
            File.WriteAllBytes(replacedPath, modified);
            File.SetLastWriteTimeUtc(replacedPath, previousWrite);
            var changed = await Fingerprints.Hash(replacedPath);
            Check(
                changed.Identity == replacement.Identity
                    && changed.Length == replacement.Length
                    && changed.LastWriteTicks == replacement.LastWriteTicks
                    && changed.Sha256 != replacement.Sha256,
                "changed bytes invalidate content identity even when file ID, size and timestamp are preserved"
            );
            Check(
                !(await ListingFileVerifier.VerifyAsync(reference, replacedPath)).Matched,
                "modified local bytes cannot reuse the earlier advertisement match"
            );
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                try
                {
                    await Fingerprints.Hash(empty, cancellation.Token);
                    throw new Exception("Empty hash ignored cancellation");
                }
                catch (OperationCanceledException)
                {
                    Check(true, "zero-length fingerprint honors an already-cancelled token");
                }
                try
                {
                    await Fingerprints.Hash(Path.Combine(temporary, "does-not-exist.w3x"), cancellation.Token);
                    throw new Exception("Cancelled hash opened a path");
                }
                catch (OperationCanceledException)
                {
                    Check(true, "cancelled fingerprint stops before opening the input path");
                }
                string cancelledCopy = Path.Combine(temporary, "cancelled-copy.w3x");
                try
                {
                    await Fingerprints.Snapshot(empty, cancelledCopy, cancellation.Token);
                    throw new Exception("Cancelled snapshot accepted");
                }
                catch (OperationCanceledException)
                {
                    Check(!File.Exists(cancelledCopy), "cancelled empty snapshot creates no output file");
                }
            }
        }
        finally
        {
            Directory.Delete(temporary, true);
        }
        Console.WriteLine($"{checks} listing verification checks passed.");
    }
}
