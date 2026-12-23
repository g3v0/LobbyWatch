using System.Text;

namespace LobbyWatch;

/// <summary>A historical advertisement, pinned before selecting a local file.</summary>
public sealed record AdvertisedMapReference(
    string ConnectionId,
    int ListingId,
    long Generation,
    string MapFile,
    string Host,
    string Sha1,
    DateTimeOffset ObservedUtc,
    bool NativeBindingVerified,
    string[]? KnownSha256 = null,
    string? NativeProfile = null
)
{
    readonly string[]? knownSha256 = KnownSha256?.ToArray();

    // Neither the constructor's array nor an array returned to a caller can
    // mutate the expectations of an in-flight or already-pinned verification.
    public string[]? KnownSha256
    {
        get => knownSha256?.ToArray();
        init => knownSha256 = value?.ToArray();
    }

    internal bool MatchesAdvertisedSha1(FileFingerprint file) =>
        string.Equals(Sha1, file.Sha1, StringComparison.OrdinalIgnoreCase);

    internal bool? MatchesPinnedSha256(FileFingerprint file) =>
        knownSha256 is { Length: > 0 } ? knownSha256.Contains(file.Sha256, StringComparer.OrdinalIgnoreCase) : null;

    internal int DistinctPinnedIdentityCount => knownSha256?.Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 0;
}

public enum ListingFileVerificationStatus
{
    Matched,
    Mismatch,
    KnownIdentityMismatch,
}

/// <summary>Evidence about one user-selected file and one immutable advertisement.</summary>
public sealed record ListingFileVerification(
    AdvertisedMapReference Advertisement,
    FileFingerprint Fingerprint,
    ListingFileVerificationStatus Status,
    DateTimeOffset StartedUtc,
    DateTimeOffset CompletedUtc,
    string Scope
)
{
    public bool Matched => Status == ListingFileVerificationStatus.Matched;
    public bool ListingBindingVerified => Advertisement.NativeBindingVerified;
    public bool Sha1Matched => Advertisement.MatchesAdvertisedSha1(Fingerprint);
    public int KnownIdentityCandidates => Advertisement.DistinctPinnedIdentityCount;
    public bool? KnownIdentityMatched => Advertisement.MatchesPinnedSha256(Fingerprint);
}

public static class ListingFileVerifier
{
    /// <summary>
    /// Hashes only the caller's explicitly chosen local map. Advertisement.MapFile
    /// is retained as evidence and is never resolved or opened by this method.
    /// The caller decides whether to record the resulting fingerprint in a catalog.
    /// </summary>
    public static async Task<ListingFileVerification> VerifyAsync(
        AdvertisedMapReference reference,
        string userSelectedPath,
        CancellationToken token = default
    )
    {
        token.ThrowIfCancellationRequested();
        DateTimeOffset started = DateTimeOffset.UtcNow;
        ValidateReference(reference, started);
        // All values are immutable; the candidate array is already encapsulated
        // behind defensive copies. Keep a distinct snapshot before awaiting I/O.
        reference = reference with { };
        ArgumentException.ThrowIfNullOrWhiteSpace(userSelectedPath);
        string path = Path.GetFullPath(userSelectedPath);
        if (!PathPolicy.IsMap(path))
            throw new ArgumentException("Choose a .w3x or .w3m map file", nameof(userSelectedPath));

        // File open/metadata work and the hash loop must not run on the WinForms
        // synchronization context. Fingerprints performs the existing stability checks.
        var fingerprint = await Task.Run(() => Fingerprints.Hash(path, token), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var status = StatusFor(reference, fingerprint);
        return new(reference, fingerprint, status, started, DateTimeOffset.UtcNow, ScopeFor(reference, status));
    }

    /// <summary>
    /// Explicit evidence export. Uses a new, generated filename and same-directory
    /// atomic rename; existing evidence is never replaced. Does not upload anything.
    /// </summary>
    public static string SaveEvidence(ListingFileVerification result, string directory)
    {
        ValidateResult(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string outputDirectory = Path.GetFullPath(directory);
        Directory.CreateDirectory(outputDirectory);
        string identifier = Guid.NewGuid().ToString("N");
        string filename =
            $"listing-verification-{result.CompletedUtc.UtcDateTime:yyyyMMddTHHmmssfffZ}-{identifier}.json";
        string output = Path.Combine(outputDirectory, filename);
        string temporary = Path.Combine(outputDirectory, ".listing-verification-" + identifier + ".partial");
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(
                Json.Write(
                    new
                    {
                        schemaVersion = 1,
                        kind = "wc3_listing_file_verification",
                        verification = result,
                    }
                ) + "\n"
            );
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporary, output, false);
            return output;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    static bool IsDigest(string? value, int length) =>
        value is { } text
        && text.Length == length
        && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

    static bool IsText(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);

    static void ValidateReference(AdvertisedMapReference reference, DateTimeOffset verificationStarted)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (
            !IsText(reference.ConnectionId, 256)
            || reference.ListingId < 0
            || reference.Generation < 0
            || !IsText(reference.MapFile, 2048)
            || !PathPolicy.IsMap(reference.MapFile)
            || !IsText(reference.Host, 512)
            || !IsDigest(reference.Sha1, 40)
            || reference.ObservedUtc == default
            || reference.ObservedUtc > verificationStarted
        )
            throw new ArgumentException(
                "A complete, already-observed listing advertisement and valid SHA-1 are required",
                nameof(reference)
            );
        var expected = reference.KnownSha256;
        if (expected is { Length: > 128 } || expected?.Any(hash => !IsDigest(hash, 64)) == true)
            throw new ArgumentException(
                "Pinned identities must contain at most 128 valid SHA-256 digests",
                nameof(reference)
            );
        if (
            reference.NativeProfile != null
            && (!reference.NativeBindingVerified || !IsText(reference.NativeProfile, 256))
        )
            throw new ArgumentException("A native profile must describe a bound listing snapshot", nameof(reference));
    }

    static ListingFileVerificationStatus StatusFor(AdvertisedMapReference reference, FileFingerprint fingerprint)
    {
        if (!reference.MatchesAdvertisedSha1(fingerprint))
            return ListingFileVerificationStatus.Mismatch;
        if (reference.MatchesPinnedSha256(fingerprint) == false)
            return ListingFileVerificationStatus.KnownIdentityMismatch;
        return ListingFileVerificationStatus.Matched;
    }

    static string ScopeFor(AdvertisedMapReference reference, ListingFileVerificationStatus status)
    {
        int knownCount = reference.DistinctPinnedIdentityCount;
        string bytes = status switch
        {
            ListingFileVerificationStatus.Mismatch =>
                "The selected file's whole-file SHA-1 differs from the captured advertisement; these file bytes do not match that advertised digest.",
            ListingFileVerificationStatus.KnownIdentityMismatch =>
                "The selected file's SHA-1 matches the advertisement, but its SHA-256 matches none of the pinned known identities. Prior scan or trust classifications must not be reused for this file.",
            _ when knownCount == 0 =>
                "The selected file's whole-file SHA-1 matches the captured advertisement. No known SHA-256 identity was pinned; this is a digest comparison, not a verified-known-file match.",
            _ =>
                $"The selected file matches the advertised SHA-1 and one of the {knownCount} pinned SHA-256 identities. Its SHA-256 resolves the inspected local bytes within that saved candidate set.",
        };
        string binding = reference.NativeBindingVerified
            ? "The captured advertisement was tied to this connection, listing ID and generation; it does not describe a later replacement listing."
            : "The advertisement is heuristic: this file comparison does not verify its association with the listing ID.";
        return bytes
            + " "
            + binding
            + " SHA-256 identifies the inspected local file. SHA-1 equality is not collision-resistant proof of identical files, publisher provenance, trust, or a clean-map verdict.";
    }

    static void ValidateResult(ListingFileVerification result)
    {
        ArgumentNullException.ThrowIfNull(result);
        ValidateReference(result.Advertisement, result.StartedUtc);
        ArgumentNullException.ThrowIfNull(result.Fingerprint);
        var fingerprint = result.Fingerprint;
        if (
            !IsDigest(fingerprint.Sha1, 40)
            || !IsDigest(fingerprint.Sha256, 64)
            || !IsText(fingerprint.Path, 32767)
            || !PathPolicy.IsMap(fingerprint.Path)
            || fingerprint.Length < 0
            || result.StartedUtc == default
            || result.CompletedUtc < result.StartedUtc
        )
            throw new ArgumentException("Invalid file verification evidence", nameof(result));
        var expected = StatusFor(result.Advertisement, fingerprint);
        if (result.Status != expected || result.Scope != ScopeFor(result.Advertisement, expected))
            throw new ArgumentException(
                "Verification status or scope disagrees with the retained evidence",
                nameof(result)
            );
    }
}
