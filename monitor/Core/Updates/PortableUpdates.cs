using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace LobbyWatch;

// The original EXE remains the entry point. One atomic file selects a verified,
// side-by-side package. A failed extraction never overwrites a running install.
public sealed class PortableUpdates
{
    const string Area = "LobbyWatch.updates",
        Manifest = "package-manifest.json";
    const int MaxFiles = 2048;
    const long MaxExpanded = 1536L * 1024 * 1024;

    sealed record Deployment(Guid Id, string Version, byte[] Signed);

    sealed record Activation(
        Deployment? Current = null,
        Deployment? Previous = null,
        bool Trial = false,
        bool Started = false
    );

    readonly string root,
        area,
        pointer;
    readonly Guid? running;
    readonly byte[]? testKey;

    internal AppReleases VerifyFeed(byte[] bytes) => AppReleases.Verify(bytes, testKey);

    // The apphost is one level above the managed entry point in Windows ZIPs.
    // In a normal development build everything still shares one directory.
    static DirectoryInfo PackageDirectory(string directory)
    {
        var here = new DirectoryInfo(directory);
        return
            here.Name.Equals("runtime", StringComparison.OrdinalIgnoreCase)
            && here.Parent is { } parent
            && File.Exists(Path.Combine(parent.FullName, Manifest))
            && File.Exists(Path.Combine(parent.FullName, "LobbyWatch.exe"))
            ? parent
            : here;
    }

    public static string PackageFolder => PackageDirectory(AppContext.BaseDirectory).FullName;
    internal static string ConfigurationFolder
    {
        get
        {
            var here = PackageDirectory(AppContext.BaseDirectory);
            return here.Parent?.Name == Area && Guid.TryParseExact(here.Name, "N", out _)
                ? here.Parent.Parent!.FullName
                : here.FullName;
        }
    }
    public string Launcher => Path.Combine(root, "LobbyWatch.exe");
    public bool Packaged => File.Exists(Path.Combine(root, Manifest)) && File.Exists(Launcher);
    public bool IsLauncher => running == null;
    public string? PreviousVersion { get; private set; }
    public string? Warning { get; private set; }

    public PortableUpdates(string directory)
        : this(directory, null) { }

    internal PortableUpdates(string directory, byte[]? testKey)
    {
        this.testKey = testKey;
        var here = PackageDirectory(directory);
        if (here.Parent?.Name == Area && Guid.TryParseExact(here.Name, "N", out var id))
        {
            running = id;
            here = here.Parent.Parent!;
        }
        root = here.FullName;
        area = Path.Combine(root, Area);
        pointer = Path.Combine(area, "activation.json");
        try
        {
            var active = Read();
            if (running != null && running == active.Current?.Id)
                PreviousVersion = active.Previous?.Version ?? "original installation";
        }
        catch (Exception e)
        {
            Warning = "Could not read the app activation record. " + e.Message;
        }
    }

    static void Plain(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Linked files and directories cannot be used for app updates.");
    }

    Activation Read()
    {
        if (!File.Exists(pointer))
            return new();
        Plain(area);
        Plain(pointer);
        return JsonSerializer.Deserialize<Activation>(
            AppReleases.ReadFile(pointer, 3 * AppReleases.Limit),
            AppReleases.Strict
        ) ?? throw new InvalidDataException("Unreadable app activation record.");
    }

    void Commit(Activation active)
    {
        Plain(area);
        StoredFile.WriteWithBackup(pointer, JsonSerializer.SerializeToUtf8Bytes(active, AppReleases.Strict));
    }

    string Folder(Guid id) => Path.Combine(area, id.ToString("N"));

    static void Relative(string name)
    {
        if (
            name.Length is 0 or > 240
            || name.Contains('\\')
            || name.Contains(':')
            || name.Split('/')
                .Any(s =>
                    s is "" or "." or ".."
                    || s.EndsWith(' ')
                    || s.EndsWith('.')
                    || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                )
        )
            throw new InvalidDataException("Invalid package path.");
    }

    static Dictionary<string, string> Contents(byte[] manifest, AppRelease release)
    {
        if (Convert.ToHexStringLower(SHA256.HashData(manifest)) != release.ManifestSha256)
            throw new InvalidDataException("The file list does not match the signed app release.");
        var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(manifest, AppReleases.Strict);
        if (
            entries == null
            || entries.Count > MaxFiles
            || !entries.ContainsKey("LobbyWatch.exe")
            || !entries.ContainsKey("runtime/LobbyWatch.dll")
            || !entries.ContainsKey("runtime/Core.dll")
        )
            throw new InvalidDataException("Incomplete app package.");
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, digest) in entries)
        {
            Relative(name);
            if (!Digests.IsLowerSha256(digest) || !expected.TryAdd(name, digest))
                throw new InvalidDataException("Invalid file hash or duplicate package path.");
        }
        expected.Add(Manifest, release.ManifestSha256);
        return expected;
    }

    string VerifiedTarget(Deployment target, List<string>? files = null, List<string>? directories = null)
    {
        var release = VerifyFeed(target.Signed).Find(target.Version);
        string folder = Folder(target.Id);
        Plain(area);
        Plain(folder);
        string manifest = Path.Combine(folder, Manifest);
        Plain(manifest);
        var expected = Contents(AppReleases.ReadFile(manifest, 512 * 1024), release);
        long total = 0;
        void VerifyDirectory(string parent)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(parent))
            {
                Plain(path);
                string name = Path.GetRelativePath(folder, path).Replace('\\', '/');
                if (Directory.Exists(path))
                {
                    if (!expected.Keys.Any(key => key.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("Unexpected package directory.");
                    VerifyDirectory(path);
                    directories?.Add(path);
                    continue;
                }
                if (!expected.Remove(name, out var digest))
                    throw new InvalidDataException("Unexpected file in app package.");
                using var file = File.OpenRead(path);
                if (file.Length > MaxExpanded - total || Convert.ToHexStringLower(SHA256.HashData(file)) != digest)
                    throw new InvalidDataException("A file in the app package has changed.");
                files?.Add(path);
                total += file.Length;
            }
        }
        VerifyDirectory(folder);
        if (expected.Count > 0)
            throw new InvalidDataException("A file in the app package is missing.");
        return Path.Combine(folder, "LobbyWatch.exe");
    }

    // Receipts live outside verified trees. Unknown directories, including older installations
    // with no signed provenance, are never guessed from their name or contents.
    void Remember(Deployment? target)
    {
        if (target == null)
            return;
        string receipt = Path.Combine(area, target.Id.ToString("N") + ".receipt");
        if (File.Exists(receipt))
            return;
        StoredFile.WriteWithBackup(receipt, JsonSerializer.SerializeToUtf8Bytes(target, AppReleases.Strict));
    }

    internal int CleanUnused(Func<bool> safe, CancellationToken token)
    {
        if (!Directory.Exists(area))
            return 0;
        Plain(area);
        var active = ForChange(safe);
        if (active.Trial)
            throw new InvalidOperationException("Finish starting the new version first.");
        var protectedIds = new HashSet<Guid?> { running, active.Current?.Id, active.Previous?.Id };
        string backup = pointer + ".bak";
        if (File.Exists(backup))
        {
            Plain(backup);
            var previous = JsonSerializer.Deserialize<Activation>(
                AppReleases.ReadFile(backup, 3 * AppReleases.Limit),
                AppReleases.Strict
            ) ?? throw new InvalidDataException("Unreadable backup activation record.");
            protectedIds.Add(previous.Current?.Id);
            protectedIds.Add(previous.Previous?.Id);
        }
        int removed = 0;
        foreach (var receipt in Directory.EnumerateFiles(area, "*.receipt"))
        {
            token.ThrowIfCancellationRequested();
            if (
                !Guid.TryParseExact(Path.GetFileNameWithoutExtension(receipt), "N", out var id)
                || protectedIds.Contains(id)
            )
                continue;
            List<string> files = [],
                directories = [];
            try
            {
                Plain(receipt);
                var target = JsonSerializer.Deserialize<Deployment>(
                    AppReleases.ReadFile(receipt, 2 * AppReleases.Limit),
                    AppReleases.Strict
                );
                if (target?.Id != id || target.Signed == null || !safe())
                    continue;
                VerifiedTarget(target, files, directories);
            }
            catch (Exception e)
                when (e
                        is IOException
                            or InvalidDataException
                            or UnauthorizedAccessException
                            or JsonException
                            or InvalidOperationException
                            or System.Security.Cryptography.CryptographicException
                )
            {
                continue;
            }
            token.ThrowIfCancellationRequested();
            if (!safe())
                throw new InvalidOperationException("Cleanup stopped because Warcraft III may be running.");
            // Delete only the inventory just verified. Never recursively remove a directory.
            Plain(area);
            Plain(Folder(id));
            foreach (string file in files)
            {
                Plain(file);
                File.Delete(file);
            }
            foreach (string directory in directories)
                Directory.Delete(directory);
            Directory.Delete(Folder(id));
            File.Delete(receipt);
            removed++;
        }
        return removed;
    }

    // Only the original shortcut forwards. A trial is acknowledged by the new
    // window when shown. If it never gets that far the next launch falls back.
    public string? Forward(Func<bool>? mayRestart = null)
    {
        if (!IsLauncher || !Packaged)
            return null;
        try
        {
            var active = Read();
            if (active.Current == null)
                return null;
            try
            {
                if (active is { Trial: true, Started: true })
                    throw new InvalidDataException("The new version did not finish starting.");
                string target = VerifiedTarget(active.Current);
                if (mayRestart != null && !mayRestart())
                    return null;
                if (active.Trial)
                    Commit(active with { Started = true });
                return target;
            }
            catch (Exception e)
            {
                Warning = "Reverted the app update. " + e.Message;
                string? fallback = active.Previous == null ? null : VerifiedTarget(active.Previous);
                Commit(new(active.Previous));
                return fallback;
            }
        }
        catch (Exception e)
        {
            Warning = "Using the original installation. " + e.Message;
            return null;
        }
    }

    internal string? RestartTarget(Func<bool> safe)
    {
        if (!safe())
            return null;
        var launcher = new PortableUpdates(root, testKey);
        if (launcher.Read().Current == null)
            return Launcher;
        var target = launcher.Forward(safe);
        if (launcher.Warning != null)
            throw new InvalidDataException(launcher.Warning);
        return target;
    }

    public void Acknowledge()
    {
        if (running == null)
            return;
        try
        {
            var active = Read();
            if (active.Trial && active.Current?.Id == running)
                Commit(active with { Trial = false, Started = false });
        }
        catch (Exception e)
        {
            Warning = "Could not confirm the new app version. " + e.Message;
        }
    }

    Activation ForChange(Func<bool> safe)
    {
        if (!Packaged)
            throw new InvalidOperationException("Run LobbyWatch from an extracted Windows package.");
        if (!safe())
            throw new InvalidOperationException("Close Warcraft III before installing or rolling back.");
        var active = Read();
        if (running != active.Current?.Id)
            throw new InvalidOperationException("Reopen the app from the original LobbyWatch shortcut.");
        return active;
    }

    public void RollBack(Func<bool> safe)
    {
        var active = ForChange(safe);
        if (running == null)
            throw new InvalidOperationException("There is no previous app version.");
        if (active.Previous != null)
            VerifiedTarget(active.Previous);
        if (!safe())
            throw new InvalidOperationException("Rollback cancelled because Warcraft III may be running.");
        Commit(new(active.Previous));
    }

    public void Install(AppReleases releases, string version, string installed, Stream download, Func<bool> safe)
    {
        var active = ForChange(safe);
        var release = VerifyFeed(releases.Signed).Find(version);
        if (release.Number.CompareTo(AppVersion.Parse(installed)) <= 0)
            throw new InvalidDataException("The package is not newer than this installation.");
        download.Position = 0;
        if (download.Length != release.Size || Convert.ToHexStringLower(SHA256.HashData(download)) != release.Sha256)
            throw new InvalidDataException("The staged ZIP failed SHA-256 verification.");
        download.Position = 0;
        using var archive = new ZipArchive(download, ZipArchiveMode.Read, leaveOpen: true);
        string prefix = release.Folder + "/";
        var list = archive.GetEntry(prefix + Manifest);
        if (list == null || list.Length > 512 * 1024 || archive.Entries.Count > MaxFiles + 1)
            throw new InvalidDataException("Missing or oversized package file list.");
        byte[] manifest = new byte[(int)list.Length];
        using (var file = list.Open())
            file.ReadExactly(manifest);
        var expected = Contents(manifest, release);
        var next = new Deployment(Guid.NewGuid(), version, releases.Signed);
        Directory.CreateDirectory(area);
        Plain(area);
        string stage = Folder(next.Id);
        Directory.CreateDirectory(stage);
        Plain(stage);
        try
        {
            long total = 0;
            byte[] buffer = new byte[81920];
            foreach (var entry in archive.Entries)
            {
                if (
                    !entry.FullName.StartsWith(prefix, StringComparison.Ordinal)
                    || !expected.Remove(entry.FullName[prefix.Length..])
                    || entry.Length > MaxExpanded - total
                )
                    throw new InvalidDataException("Unexpected, duplicate or oversized ZIP entry.");
                string path = Path.Combine(stage, entry.FullName[prefix.Length..]);
                if (!PathPolicy.IsWithin(path, stage))
                    throw new InvalidDataException("Invalid ZIP path.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var input = entry.Open();
                long remaining = entry.Length;
                while (remaining > 0)
                {
                    int count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (count == 0)
                        throw new InvalidDataException("Truncated ZIP entry.");
                    output.Write(buffer, 0, count);
                    remaining -= count;
                }
                if (input.ReadByte() != -1)
                    throw new InvalidDataException("Oversized ZIP entry.");
                total += entry.Length;
            }
            if (expected.Count > 0)
                throw new InvalidDataException("Missing files in the ZIP.");
            VerifiedTarget(next);
            Remember(active.Previous);
            Remember(active.Current);
            Remember(next);
            if (!safe())
                throw new InvalidOperationException("Installation cancelled because Warcraft III may be running.");
            Commit(new(next, active.Current, Trial: true));
        }
        catch
        {
            try
            {
                File.Delete(Path.Combine(area, next.Id.ToString("N") + ".receipt"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            try
            {
                Directory.Delete(stage, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}
