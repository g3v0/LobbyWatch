namespace Wc3.SimpleApi;

public sealed record IdentityReadSnapshot(
    IReadOnlyList<MapEvidence> Evidence,
    long BytesRead,
    int ReadFailures,
    string Detail,
    long AttemptedBytes = 0
)
{
    /// <summary>Structured setup/process failure, when present. Missing row evidence alone is not a failure.</summary>
    public ObservationFailureReason FailureReason { get; init; }
    public bool Retryable { get; init; }
}

/// <summary>
/// Resolves exact active listing IDs only for a pinned native build. Unsupported builds fail closed.
/// </summary>
public sealed partial class MapIdentityReader : IDisposable
{
    readonly GameProcess game;
    readonly Func<CancellationToken, NativeProfileResolution> resolve;
    readonly Func<GameProcess, INativeSessionMemory> open;
    readonly Action<GameProcess> validate;
    readonly NativeRetryGate retry;
    readonly ILegacyMapIdentityReader? legacyReader;
    INativeSessionMemory? nativeMemory;
    NativeListingReader? native;
    NativeBuildProfile? profile;
    NativeProfileResolution? nativeFailure;
    bool terminal,
        disposed;
    string nativeDetail = "No active listing IDs supplied; no native memory reads performed";
    public long BytesRead => legacyReader?.BytesRead ?? native?.BytesRead ?? 0;
    public long AttemptedBytes => legacyReader?.AttemptedBytes ?? native?.AttemptedBytes ?? 0;

    public MapIdentityReader(GameProcess game)
        : this(
            game,
            token => NativeBuildProfile.Resolve(game, token),
            process => new NativeProcessMemory(process),
            NativeBuildProfile.ValidateProcess
        ) { }

    /// <summary>Compatibility constructor. Heuristic research mode is disabled in public builds.</summary>
    public MapIdentityReader(GameProcess game, bool enableHeuristicResearch = false)
        : this(game)
    {
        if (!enableHeuristicResearch)
            return;

        ILegacyMapIdentityReader? reader = null;
        CreateLegacyReader(game, ref reader);
        legacyReader = reader
            ?? throw new NotSupportedException("Legacy map identity research is unavailable in this build.");
    }

    partial void CreateLegacyReader(GameProcess game, ref ILegacyMapIdentityReader? reader);

    internal MapIdentityReader(
        GameProcess game,
        Func<CancellationToken, NativeProfileResolution> resolve,
        Func<GameProcess, INativeSessionMemory> open,
        Action<GameProcess> validate,
        Func<long>? milliseconds = null
    )
    {
        ArgumentNullException.ThrowIfNull(game);
        this.game = game;
        this.resolve = resolve;
        this.open = open;
        this.validate = validate;
        retry = new(milliseconds);
    }

    /// <summary>Compatibility entry point. Pass active listing rows to request identity evidence.</summary>
    public IdentityReadSnapshot Step(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        token.ThrowIfCancellationRequested();
        return legacyReader?.Step(token)
            ?? new(
                [],
                BytesRead,
                0,
                "No active listing IDs supplied; automatic map-memory searching is disabled",
                AttemptedBytes
            );
    }

    public IdentityReadSnapshot Step(IReadOnlyList<GameListing> listings, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(listings);
        token.ThrowIfCancellationRequested();
        if (legacyReader != null)
            return legacyReader.Step(token);
        if (terminal || !retry.Ready)
            return Unavailable();
        if (native is not null)
            return ReadNative(listings, token);
        // Do not open a process, hash a binary, or resolve a profile when there
        // is no fresh row that could receive a proof.
        var now = DateTimeOffset.UtcNow;
        if (listings.Count > 4096 || !listings.Any(row => NativeListingReader.ValidRow(row, now)))
            return new([], BytesRead, 0, "No fresh active listings to resolve", AttemptedBytes);
        bool validatingProcess = true;
        try
        {
            validate(game);
            validatingProcess = false;
            if (profile is null)
            {
                var result = resolve(token);
                token.ThrowIfCancellationRequested();
                profile = result.Profile;
                nativeDetail = result.Detail;
                if (profile is null)
                {
                    Fail(result);
                    return Unavailable();
                }
            }
            // A synthetic or future profile must also be range-valid before access.
            if (
                !profile.ContainsRva(profile.Layouts.Menu.RootRva, 8)
                || !profile.ContainsRva(profile.Layouts.Menu.VTableRva, 8)
            )
                throw new NativeBuildMismatchException();
            token.ThrowIfCancellationRequested();
            nativeMemory = open(game);
            native = new(profile, ReadNativeMemory, ValidateNative);
            nativeFailure = null;
        }
        catch (Exception error) when (NativeProfileResolution.IsExpectedFailure(error))
        {
            nativeMemory?.Dispose();
            nativeMemory = null;
            token.ThrowIfCancellationRequested();
            Fail(NativeProfileResolution.Failure(error, validatingProcess));
            return Unavailable();
        }
        return ReadNative(listings, token);
    }

    void ValidateNative()
    {
        try
        {
            validate(game);
        }
        catch (Exception error) when (NativeProfileResolution.IsExpectedFailure(error))
        {
            var failure = NativeProfileResolution.Failure(error, validatingProcess: true);
            Fail(failure);
            // NativeListingReader handles I/O failures by clearing evidence. Keep
            // the structured cause here without letting raw exception text escape.
            throw new IOException(failure.Detail);
        }
    }

    byte[] ReadNativeMemory(ulong address, int length)
    {
        // Preserve the profile and evidence cache between steps, not a process
        // handle. Cached/empty steps never reach this lazy open.
        if (nativeMemory is null)
        {
            try
            {
                nativeMemory = open(game);
            }
            catch (Exception error) when (NativeProfileResolution.IsExpectedFailure(error))
            {
                var failure = NativeProfileResolution.Failure(error);
                Fail(failure);
                throw new IOException(failure.Detail);
            }
        }
        return nativeMemory.Read(address, length);
    }

    IdentityReadSnapshot ReadNative(IReadOnlyList<GameListing> listings, CancellationToken token)
    {
        nativeFailure = null;
        try
        {
            var result = native!.Step(listings, token);
            token.ThrowIfCancellationRequested();
            return nativeFailure is { } failure
                ? result with
                {
                    Detail = failure.Detail,
                    FailureReason = failure.FailureReason,
                    Retryable = !failure.IsTerminal,
                }
                : result;
        }
        finally
        {
            var previous = nativeMemory;
            nativeMemory = null;
            previous?.Dispose();
        }
    }

    void Fail(NativeProfileResolution failure)
    {
        nativeFailure = failure;
        nativeDetail = failure.Detail;
        terminal = failure.IsTerminal;
        if (!terminal)
            retry.Defer();
    }

    IdentityReadSnapshot Unavailable() =>
        new([], BytesRead, native?.ReadFailures ?? 0, nativeDetail, AttemptedBytes)
        {
            FailureReason = nativeFailure?.FailureReason ?? ObservationFailureReason.None,
            Retryable = nativeFailure is { IsTerminal: false },
        };

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        legacyReader?.Dispose();
        nativeMemory?.Dispose();
    }
}

internal interface ILegacyMapIdentityReader : IDisposable
{
    long BytesRead { get; }
    long AttemptedBytes { get; }
    IdentityReadSnapshot Step(CancellationToken token);
}
