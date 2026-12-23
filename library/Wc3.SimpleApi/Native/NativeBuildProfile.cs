using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Wc3.SimpleApi;

internal sealed class GameProcessChangedException() : IOException("Game process identity changed");

internal sealed class NativeBuildMismatchException() : IOException("Native module does not match the supported build");

internal sealed record NativeProfileResolution(
    NativeBuildProfile? Profile,
    ObservationFailureReason FailureReason,
    string Detail
)
{
    public bool IsTerminal =>
        FailureReason
            is ObservationFailureReason.UnsupportedPlatform
                or ObservationFailureReason.UnsupportedBuild
                or ObservationFailureReason.BuildMismatch
                or ObservationFailureReason.ProcessChanged;

    public static NativeProfileResolution Ready(
        NativeBuildProfile profile,
        string detail = "Exact Warcraft build verified for bounded native reads"
    ) => new(profile, ObservationFailureReason.None, detail);

    public static bool IsExpectedFailure(Exception error) =>
        error
            is IOException
                or InvalidDataException
                or UnauthorizedAccessException
                or Win32Exception
                or InvalidOperationException
                or ArgumentException;

    public static NativeProfileResolution Failure(Exception error, bool validatingProcess = false)
    {
        ObservationFailureReason reason = error switch
        {
            NativeBuildMismatchException => ObservationFailureReason.BuildMismatch,
            GameProcessChangedException => ObservationFailureReason.ProcessChanged,
            IOException or InvalidOperationException or ArgumentException when validatingProcess =>
                ObservationFailureReason.ProcessChanged,
            UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 } =>
                ObservationFailureReason.AccessDenied,
            InvalidDataException => ObservationFailureReason.NativeStateUnavailable,
            IOException => ObservationFailureReason.IoUnavailable,
            _ => ObservationFailureReason.ProcessUnavailable,
        };
        string detail = reason switch
        {
            ObservationFailureReason.BuildMismatch =>
                "Warcraft module does not match the supported build; native observation unavailable",
            ObservationFailureReason.ProcessChanged =>
                "Warcraft process identity changed; restart observation with the current process",
            ObservationFailureReason.AccessDenied =>
                "Process or executable read access denied; retrying after cooldown without elevation",
            ObservationFailureReason.IoUnavailable =>
                "Executable or native read temporarily unavailable; retrying after cooldown",
            ObservationFailureReason.NativeStateUnavailable =>
                "Verified native state is unavailable or changed; retrying after cooldown (no memory scan fallback)",
            _ => "Cannot currently verify the Warcraft process; retrying after cooldown",
        };
        return new(null, reason, detail);
    }
}

// Monotonic and shared by both discovery paths. A caller polling more frequently
// cannot trigger another failed setup or memory attempt during the cooldown.
internal sealed class NativeRetryGate(Func<long>? milliseconds = null)
{
    internal const int DelayMilliseconds = 3000;
    readonly Func<long> clock = milliseconds ?? (() => Environment.TickCount64);
    long retryAt;
    bool deferred;
    public bool Ready => !deferred || clock() >= retryAt;

    public void Defer()
    {
        retryAt = checked(clock() + DelayMilliseconds);
        deferred = true;
    }
}

// Offsets are accepted only with this exact executable identity. A version label
// alone is never enough to opt a process into native reads.
internal sealed record NativeBuildProfile(string Id, ulong ModuleBase, WarcraftReaderLayouts Layouts)
{
    public const string SupportedVersion = "3.0.1.24371";
    public const string SupportedSha256 = "eb39ab298ae1d84d307aba4d400f2a7dbda2900a46964bb28aeba592f45fa97a";
    public const long SupportedFileSize = 53515472;
    public const uint SupportedImageSize = 0xe1ee000;

    static readonly SemaphoreSlim VerificationGate = new(1, 1);
    static readonly Dictionary<CacheKey, string> Hashes = [];
    static readonly Queue<CacheKey> HashOrder = [];
    const int MaximumCachedProcesses = 4;

    readonly record struct FileFingerprint(uint Volume, ulong FileIndex, ulong Length, ulong Created, ulong Written);

    readonly record struct CacheKey(
        int Pid,
        long StartedTicks,
        string Executable,
        ulong ModuleBase,
        FileFingerprint File
    );

    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation
    {
        public uint Attributes,
            CreationLow,
            CreationHigh,
            AccessLow,
            AccessHigh,
            WriteLow,
            WriteHigh;
        public uint Volume,
            SizeHigh,
            SizeLow,
            Links,
            IndexHigh,
            IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

    public static bool IsUserPointer(ulong address, int length = 1) =>
        length > 0
        && address >= 0x10000
        && address <= 0x00007fffffffffff
        && (ulong)(length - 1) <= 0x00007fffffffffff - address;

    public bool ContainsRva(ulong rva, int length) =>
        length > 0
        && rva < SupportedImageSize
        && (ulong)length <= SupportedImageSize - rva
        && IsUserPointer(ModuleBase, checked((int)SupportedImageSize));

    internal static bool MatchesBuildIdentity(
        string version,
        long length,
        string sha256,
        ulong moduleBase,
        int imageSize
    ) =>
        version == SupportedVersion
        && length == SupportedFileSize
        && string.Equals(sha256, SupportedSha256, StringComparison.OrdinalIgnoreCase)
        && imageSize == SupportedImageSize
        && (moduleBase & 0xffff) == 0
        && IsUserPointer(moduleBase, imageSize);

    public static NativeProfileResolution Resolve(GameProcess game, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(game);
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            return new(
                null,
                ObservationFailureReason.UnsupportedPlatform,
                "Native Warcraft observation requires Windows x64"
            );
        if (game.Version != SupportedVersion)
            return new(
                null,
                ObservationFailureReason.UnsupportedBuild,
                "Unsupported Warcraft build; native observation requires a verified build profile (no memory scan fallback)"
            );
        VerificationGate.Wait(token);
        try
        {
            ulong moduleBase = ReadModuleBase(game);
            // Sharing only for reads keeps the file stable while fingerprinting/hashing.
            using var file = new FileStream(
                game.Executable,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                256 * 1024,
                FileOptions.SequentialScan
            );
            if (file.Length != SupportedFileSize)
                return new(
                    null,
                    ObservationFailureReason.BuildMismatch,
                    "Warcraft executable size does not match the supported build; native observation unavailable"
                );
            var fingerprint = Fingerprint(file.SafeFileHandle);
            var key = new CacheKey(
                game.Pid,
                game.StartedTicks,
                Path.GetFullPath(game.Executable).ToUpperInvariant(),
                moduleBase,
                fingerprint
            );
            if (!Hashes.TryGetValue(key, out string? hash))
            {
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[256 * 1024];
                long total = 0;
                int count;
                while ((count = file.Read(buffer)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    total += count;
                    if (total > SupportedFileSize)
                        throw new IOException("Executable changed during verification");
                    sha.AppendData(buffer, 0, count);
                }
                if (total != SupportedFileSize || fingerprint != Fingerprint(file.SafeFileHandle))
                    throw new IOException("Executable changed during verification");
                hash = Convert.ToHexString(sha.GetHashAndReset());
                while (Hashes.Count >= MaximumCachedProcesses)
                    Hashes.Remove(HashOrder.Dequeue());
                Hashes.Add(key, hash);
                HashOrder.Enqueue(key);
            }
            token.ThrowIfCancellationRequested();
            if (moduleBase != ReadModuleBase(game))
                throw new GameProcessChangedException();
            if (fingerprint != Fingerprint(file.SafeFileHandle))
                throw new IOException("Executable changed during verification");
            if (!MatchesBuildIdentity(game.Version, file.Length, hash, moduleBase, checked((int)SupportedImageSize)))
                return new(
                    null,
                    ObservationFailureReason.BuildMismatch,
                    "Warcraft executable SHA-256 does not match the supported build; native observation unavailable"
                );
            return NativeProfileResolution.Ready(
                new(
                    "warcraft-iii-" + SupportedVersion + "-" + SupportedSha256[..12],
                    moduleBase,
                    Warcraft24371Layouts.Instance
                )
            );
        }
        catch (Exception error) when (NativeProfileResolution.IsExpectedFailure(error))
        {
            return NativeProfileResolution.Failure(error);
        }
        finally
        {
            VerificationGate.Release();
        }
    }

    internal static void ValidateProcess(GameProcess game)
    {
        try
        {
            game.Validate();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException)
        {
            throw new GameProcessChangedException();
        }
    }

    static ulong ReadModuleBase(GameProcess game)
    {
        ValidateProcess(game);
        using var process = Process.GetProcessById(game.Pid);
        var module = process.MainModule ?? throw new IOException("Cannot identify Warcraft module");
        ulong address = unchecked((ulong)module.BaseAddress.ToInt64());
        if (
            process.HasExited
            || process.StartTime.ToUniversalTime().Ticks != game.StartedTicks
            || !module.FileName.Equals(game.Executable, StringComparison.OrdinalIgnoreCase)
        )
            throw new GameProcessChangedException();
        if (
            module.ModuleMemorySize != SupportedImageSize
            || (address & 0xffff) != 0
            || !IsUserPointer(address, module.ModuleMemorySize)
        )
            throw new NativeBuildMismatchException();
        ValidateProcess(game);
        return address;
    }

    static FileFingerprint Fingerprint(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        static ulong Pair(uint high, uint low) => ((ulong)high << 32) | low;
        return new(
            info.Volume,
            Pair(info.IndexHigh, info.IndexLow),
            Pair(info.SizeHigh, info.SizeLow),
            Pair(info.CreationHigh, info.CreationLow),
            Pair(info.WriteHigh, info.WriteLow)
        );
    }
}
