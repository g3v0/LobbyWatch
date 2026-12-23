using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LobbyWatch;

public static class Fingerprints
{
    const int BufferSize = 1024 * 1024;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct Info
    {
        public uint Attributes;
        public long Created,
            Accessed,
            Modified;
        public uint Volume,
            SizeHigh,
            SizeLow,
            Links,
            IndexHigh,
            IndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BasicInfo
    {
        public long Created,
            Accessed,
            Modified,
            Changed;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out Info info);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file,
        int informationClass,
        out BasicInfo info,
        uint size
    );

    [DllImport(
        "kernel32.dll",
        EntryPoint = "GetFinalPathNameByHandleW",
        CharSet = CharSet.Unicode,
        SetLastError = true
    )]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint size, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle OpenDirectory(
        string path,
        uint access,
        uint share,
        nint security,
        uint disposition,
        uint flags,
        nint template
    );

    public static string Identity(nint handle)
    {
        using var borrowed = new SafeFileHandle(handle, false);
        if (!GetFileInformationByHandle(borrowed, out var info))
            throw new IOException("Could not identify open map");
        return $"{info.Volume:x8}:{info.IndexHigh:x8}{info.IndexLow:x8}";
    }

    internal static FileStamp Stamp(FileStream stream)
    {
        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var info))
            throw new IOException("Could not identify file");
        long change = 0;
        if (GetFileInformationByHandleEx(stream.SafeFileHandle, 0, out var basic, (uint)Marshal.SizeOf<BasicInfo>()))
        {
            if (basic.Modified != info.Modified)
                throw new IOException("File metadata changed while reading its stamp");
            change = basic.Changed;
        }
        else
        {
            int error = Marshal.GetLastWin32Error();
            // Some file systems do not expose FileBasicInfo. Hashing still works,
            // but Matches deliberately declines reuse without a change time.
            if (error is not (1 or 50 or 87))
                throw new IOException("Could not read file change time", new Win32Exception(error));
        }
        return new(
            $"{info.Volume:x8}:{info.IndexHigh:x8}{info.IndexLow:x8}",
            ((long)info.SizeHigh << 32) | info.SizeLow,
            info.Modified,
            change
        );
    }

    /// <summary>Read metadata only, with the same writer/deleter exclusion as hashing.</summary>
    public static FileStamp ReadStamp(string path) => ReadStamp(path, out _);

    public static FileStamp ReadStamp(string path, out string canonicalPath, string? requiredRoot = null) =>
        ReadStamp(path, out canonicalPath, requiredRoot, false);

    public static FileStamp ReadStamp(
        string path,
        out string canonicalPath,
        string? requiredRoot,
        bool requireExactPath
    )
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.None);
        var before = Stamp(file);
        canonicalPath = FinalPath(file.SafeFileHandle, path);
        CheckPath(canonicalPath, requiredRoot, path, requireExactPath);
        using var again = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.None);
        if (requireExactPath)
            CheckPath(FinalPath(again.SafeFileHandle, path), requiredRoot, path, true);
        if (before != Stamp(again) || before != Stamp(file))
            throw new IOException("File changed while reading its stamp");
        return before;
    }

    static void CheckPath(string canonicalPath, string? root, string requestedPath, bool requireExactPath)
    {
        if (
            requireExactPath
            && !string.Equals(canonicalPath, Path.GetFullPath(requestedPath), StringComparison.OrdinalIgnoreCase)
        )
            throw new IOException("The selected path now resolves to another file");
        if (root != null && !LocalMapPaths.IsCandidate(canonicalPath, root))
            throw new IOException("Resolved map file is outside the configured map folder");
    }

    internal static FileStamp StampMapStream(FileStream stream, string root)
    {
        CheckPath(FinalPath(stream.SafeFileHandle, stream.Name), root, stream.Name, true);
        return Stamp(stream);
    }

    internal static void CheckExactPath(FileStream stream) =>
        CheckPath(FinalPath(stream.SafeFileHandle, stream.Name), null, stream.Name, true);

    static string? HandlePath(SafeFileHandle handle, uint format)
    {
        var buffer = new StringBuilder(512);
        uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, format);
        if (length >= buffer.Capacity && length < 32768)
        {
            buffer = new StringBuilder((int)length + 1);
            length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, format);
        }
        return length > 0 && length < buffer.Capacity ? buffer.ToString() : null;
    }

    static string FinalPath(SafeFileHandle handle, string requestedPath)
    {
        var resolved = HandlePath(handle, 0);
        if (resolved != null)
        {
            if (resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                return @"\\" + resolved[8..];
            return resolved.StartsWith(@"\\?\", StringComparison.Ordinal) ? resolved[4..] : resolved;
        }
        // Some Windows sessions cannot query the DOS volume-name mapping. Use
        // normalized kernel paths for both handles to establish the same boundary.
        string? drive = Path.GetPathRoot(Path.GetFullPath(requestedPath));
        if (drive is { Length: 3 } && drive[1] == ':')
        {
            using var root = OpenDirectory(drive, 0, 7, 0, 3, 0x02000000, 0);
            string? volume = root.IsInvalid ? null : HandlePath(root, 2)?.TrimEnd('\\') + "\\";
            string? target = HandlePath(handle, 2);
            if (
                volume is { Length: > 1 }
                && target != null
                && target.StartsWith(volume, StringComparison.OrdinalIgnoreCase)
            )
                return drive + target[volume.Length..];
        }
        throw new IOException("Could not resolve the open map path", new Win32Exception(Marshal.GetLastWin32Error()));
    }

    /// <summary>
    /// Allows reuse of a previously computed in-memory hash after an unrelated
    /// observation. A direct file event must force hashing even when this matches.
    /// Metadata equality is not a cryptographic proof of current file contents.
    /// </summary>
    public static bool Matches(FileFingerprint fingerprint, FileStamp stamp) =>
        fingerprint.Sha256.Length == 64
        && fingerprint.Sha256.All(char.IsAsciiHexDigit)
        && fingerprint.Identity.Length > 0
        && string.Equals(fingerprint.Identity, stamp.Identity, StringComparison.OrdinalIgnoreCase)
        && fingerprint.Length == stamp.Length
        && fingerprint.LastWriteTicks == stamp.LastWriteTicks
        && fingerprint.ChangeTicks > 0
        && fingerprint.ChangeTicks == stamp.ChangeTicks;

    public static bool IsCurrent(FileFingerprint file, string root)
    {
        try
        {
            return Matches(file, ReadStamp(file.Path, out _, root.Length == 0 ? null : root, requireExactPath: true));
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    // Accept other readers, but never fingerprint bytes while a writer/deleter
    // owns the file or allow one to open during acquisition. Active downloads
    // fail with a sharing violation and the caller can retry once they finish.
    static FileStream Open(string path) =>
        new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );

    public static Task<FileFingerprint> Hash(
        string path,
        CancellationToken token = default,
        string? requiredRoot = null
    ) => Hash(path, token, requiredRoot, false);

    public static Task<FileFingerprint> Hash(
        string path,
        CancellationToken token,
        string? requiredRoot,
        bool requireExactPath
    ) => ReadFingerprint(path, token, requiredRoot, requireExactPath, copyTo: null);

    static async Task<FileFingerprint> ReadFingerprint(
        string path,
        CancellationToken token,
        string? requiredRoot,
        bool requireExactPath,
        string? copyTo
    )
    {
        token.ThrowIfCancellationRequested();
        await using var stream = Open(path);
        if (requiredRoot != null || requireExactPath)
            CheckPath(FinalPath(stream.SafeFileHandle, path), requiredRoot, path, requireExactPath);
        var before = Stamp(stream);
        if (before.Length > 2_000_000_000)
            throw new IOException("Map exceeds 2 GB input limit");
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        await using var copy = copyTo is null
            ? null
            : new FileStream(copyTo, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
        byte[] buffer = new byte[BufferSize];
        long remaining = before.Length;
        while (remaining > 0)
        {
            int count = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), token);
            if (count == 0)
                throw new IOException("Map was truncated during hashing");
            digest.AppendData(buffer, 0, count);
            sha1.AppendData(buffer, 0, count);
            if (copy != null)
                await copy.WriteAsync(buffer.AsMemory(0, count), token);
            remaining -= count;
        }
        token.ThrowIfCancellationRequested();
        string hash = Convert.ToHexStringLower(digest.GetHashAndReset());
        if (before != Stamp(stream))
            throw new IOException("File changed while hashing; waiting for download to finish");
        await using var again = Open(path);
        if (requiredRoot != null || requireExactPath)
            CheckPath(FinalPath(again.SafeFileHandle, path), requiredRoot, path, requireExactPath);
        if (before != Stamp(again))
            throw new IOException("File was replaced while hashing");
        token.ThrowIfCancellationRequested();
        return new(
            Path.GetFullPath(path),
            hash,
            before.Length,
            before.LastWriteTicks,
            before.Identity,
            Convert.ToHexStringLower(sha1.GetHashAndReset()),
            before.ChangeTicks
        );
    }

    public static async Task<FileFingerprint> Snapshot(
        string source,
        string destination,
        CancellationToken token = default,
        string? requiredRoot = null
    )
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(destination);
        var original = await ReadFingerprint(
            source,
            token,
            requiredRoot,
            requireExactPath: requiredRoot != null,
            copyTo: destination
        );
        // Verify the bytes on disk after the output stream has closed.
        await using var copy = File.OpenRead(destination);
        if (Convert.ToHexStringLower(await SHA256.HashDataAsync(copy, token)) != original.Sha256)
            throw new IOException("Map changed while acquiring the scan copy");
        return original;
    }
}
