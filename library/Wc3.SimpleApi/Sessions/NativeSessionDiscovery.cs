using System.Buffers.Binary;
using System.Globalization;

namespace Wc3.SimpleApi;

internal interface INativeSessionMemory : IDisposable
{
    long BytesRead { get; }
    long AttemptedBytes { get; }
    byte[] Read(ulong address, int length);
}

// Only exact reads at a verified profile's pointer chain. No region enumeration,
// heap scan, browser fallback, game commands, or application-memory writes.
internal sealed class NativeSessionDiscovery : ISessionSource
{
    internal const int MaximumBytesPerAdvance = 96;
    readonly GameProcess game;
    readonly Func<CancellationToken, NativeProfileResolution> resolve;
    readonly Func<GameProcess, INativeSessionMemory> open;
    readonly Action<GameProcess> validate;
    readonly NativeRetryGate retry;
    NativeBuildProfile? profile;
    INativeSessionMemory? memory;
    long bytesRead,
        attemptedBytes;
    string[] cached = [];
    bool terminal,
        disposed;
    public string Detail { get; private set; } = "Waiting to verify the Warcraft build for native socket discovery";
    public ObservationFailureReason FailureReason { get; private set; }
    public bool IsTerminal => terminal;
    public long BytesRead => bytesRead + (memory?.BytesRead ?? 0);
    public long AttemptedBytes => attemptedBytes + (memory?.AttemptedBytes ?? 0);

    // An unavailable pointer waits at the normal reconnect interval, never a scan loop.
    public bool IsExhausted => cached.Length == 0;
    public IReadOnlyList<string> Cached
    {
        get
        {
            if (cached.Length > 0)
                try
                {
                    validate(game);
                }
                catch (Exception error) when (NativeProfileResolution.IsExpectedFailure(error))
                {
                    Fail(NativeProfileResolution.Failure(error, validatingProcess: true));
                }
            return cached;
        }
    }

    public NativeSessionDiscovery(GameProcess game)
        : this(
            game,
            token => NativeBuildProfile.Resolve(game, token),
            process => new NativeProcessMemory(process),
            NativeBuildProfile.ValidateProcess
        ) { }

    internal NativeSessionDiscovery(
        GameProcess game,
        Func<CancellationToken, NativeProfileResolution> resolve,
        Func<GameProcess, INativeSessionMemory> open,
        Action<GameProcess> validate,
        Func<long>? milliseconds = null
    )
    {
        this.game = game;
        this.resolve = resolve;
        this.open = open;
        this.validate = validate;
        retry = new(milliseconds);
    }

    void Fail(NativeProfileResolution failure)
    {
        cached = [];
        Detail = failure.Detail;
        FailureReason = failure.FailureReason;
        terminal = failure.IsTerminal;
        if (!terminal)
            retry.Defer();
    }

    public string[] Advance(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        token.ThrowIfCancellationRequested();
        if (terminal || !retry.Ready)
            return [];
        if (cached.Length > 0)
            return Cached.ToArray();
        cached = [];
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
                Detail = result.Detail;
                FailureReason = result.FailureReason;
                if (profile is null)
                {
                    Fail(result);
                    return [];
                }
            }
            var selected = profile!;
            var menu = selected.Layouts.Menu;
            if (
                !selected.ContainsRva(menu.RootRva, 8)
                || !selected.ContainsRva(menu.VTableRva, 8)
                || !selected.ContainsRva(menu.SecondVTableRva, 8)
                || !selected.ContainsRva(menu.ThirdVTableRva, 8)
            )
                throw new NativeBuildMismatchException();
            memory ??= open(game);
            int requested = 0;
            byte[] Exact(ulong address, int length)
            {
                token.ThrowIfCancellationRequested();
                if (!NativeBuildProfile.IsUserPointer(address, length) || length > MaximumBytesPerAdvance - requested)
                    throw new InvalidDataException("Native pointer or read budget is invalid");
                requested += length;
                byte[] result = memory.Read(address, length);
                if (result.Length != length)
                    throw new IOException("Incomplete native read");
                return result;
            }
            ulong ReadUInt64(ulong address) => BinaryPrimitives.ReadUInt64LittleEndian(Exact(address, 8));
            (ulong Root, ulong Token) Snapshot()
            {
                ulong root = ReadUInt64(selected.ModuleBase + menu.RootRva);
                if (
                    (root & 7) != 0
                    || !NativeBuildProfile.IsUserPointer(
                        root,
                        checked((int)menu.ManagerOffset + menu.ManagerHeaderSize)
                    )
                )
                    throw new InvalidDataException("Native menu root unavailable");
                byte[] manager = Exact(root + menu.ManagerOffset, menu.ManagerHeaderSize);
                if (
                    BinaryPrimitives.ReadUInt64LittleEndian(manager) != selected.ModuleBase + menu.VTableRva
                    || BinaryPrimitives.ReadUInt64LittleEndian(manager.AsSpan(menu.SecondVTable))
                        != selected.ModuleBase + menu.SecondVTableRva
                    || BinaryPrimitives.ReadUInt64LittleEndian(manager.AsSpan(menu.ThirdVTable))
                        != selected.ModuleBase + menu.ThirdVTableRva
                    || BinaryPrimitives.ReadUInt64LittleEndian(manager.AsSpan(menu.Owner)) != root
                )
                    throw new InvalidDataException("Native menu ownership invariants changed");
                ulong session = ReadUInt64(root + menu.TokenOffset);
                if (session < 10_000_000_000 || session == ulong.MaxValue)
                    throw new InvalidDataException("Native session unavailable");
                return (root, session);
            }
            var first = Snapshot();
            var second = Snapshot();
            validatingProcess = true;
            validate(game);
            token.ThrowIfCancellationRequested();
            validatingProcess = false;
            if (first != second)
                throw new InvalidDataException("Native menu changed during discovery");
            cached = [first.Token.ToString(CultureInfo.InvariantCulture)];
            FailureReason = ObservationFailureReason.None;
            Detail = "Menu session found through the verified native pointer chain (no memory scan)";
            return cached.ToArray();
        }
        catch (Exception error) when (NativeProfileResolution.IsExpectedFailure(error))
        {
            token.ThrowIfCancellationRequested();
            var failure =
                error is InvalidDataException && !validatingProcess
                    ? new NativeProfileResolution(
                        null,
                        ObservationFailureReason.NativeStateUnavailable,
                        "Verified native menu state is unavailable or changed; retrying after cooldown (no memory scan fallback)"
                    )
                    : NativeProfileResolution.Failure(error, validatingProcess);
            Fail(failure);
            return [];
        }
        finally
        {
            CloseMemory();
        }
    }

    public void Reject(string value)
    {
        if (cached.Contains(value, StringComparer.Ordinal))
            Fail(
                new(
                    null,
                    ObservationFailureReason.SessionRejected,
                    "Native menu session was rejected; waiting to recheck after cooldown"
                )
            );
    }

    void CloseMemory()
    {
        var previous = memory;
        memory = null;
        if (previous is null)
            return;
        try
        {
            bytesRead += previous.BytesRead;
            attemptedBytes += previous.AttemptedBytes;
        }
        finally
        {
            previous.Dispose();
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        cached = [];
        CloseMemory();
    }
}

internal sealed class NativeProcessMemory(GameProcess process) : INativeSessionMemory
{
    readonly ReadOnlyMemory reader = new(process);
    public long BytesRead => reader.BytesRead;
    public long AttemptedBytes => reader.AttemptedBytes;

    public byte[] Read(ulong address, int length) => reader.Read(address, length);

    public void Dispose() => reader.Dispose();
}
