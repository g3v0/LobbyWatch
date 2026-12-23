using System.IO.Compression;
using System.Text.RegularExpressions;

namespace LobbyWatch;

/// <summary>Only the reviewed map thread and its own bundle are eligible for local trust.</summary>
public sealed record HiveMapPage
{
    public const string Xnd = "Xnd Hero Siege";
    public const string XndPage = "https://www.hiveworkshop.com/threads/xnd-hero-siege-1-55.316255/";
    public string Family { get; }
    public string Source { get; }
    public string BundlePath { get; }

    HiveMapPage(string family, string source)
    {
        Family = family;
        Source = source;
        BundlePath = new Uri(source).AbsolutePath.Replace("/threads/", "/bundles/").TrimEnd('/') + "/download";
    }

    static readonly HiveMapPage[] Pages =
    [
        new("Direct Strike", MapCatalogs.StrikePage),
        new("Tower Survivors", OfficialSources.TowerPage),
    ];

    public static HiveMapPage? Find(Uri page)
    {
        if (!HiveNavigation.Page(page))
            return null;
        string address = page.GetLeftPart(UriPartial.Path).TrimEnd('/');
        // The version in the slug changes when the maintainer renames the thread.
        if (
            Regex.IsMatch(
                address,
                @"\Ahttps://www\.hiveworkshop\.com/threads/xnd-hero-siege-[0-9]{1,3}-[0-9]{1,3}[a-z]?\.316255\z"
            )
        )
            return new(Xnd, address + "/");
        return Pages.FirstOrDefault(p => p.Source.TrimEnd('/') == address);
    }

    internal static bool Conflicts(OfficialSnapshot snapshot, CatalogEntry receipt)
    {
        var version = PublisherVersionClaim.Order(receipt.Version);
        return version == null
            || snapshot.Definitions?.Entries.Any(e =>
                e.Classification == "trusted_release"
                && e.Family == receipt.Family
                && PublisherVersionClaim.Order(e.Version) == version
                && e.Sha256 != receipt.Sha256
            ) == true;
    }

    internal bool IsBundle(Uri uri) =>
        HiveNavigation.Page(uri)
        && uri.IdnHost == new Uri(Source).IdnHost
        && uri.AbsolutePath.TrimEnd('/') == BundlePath
        && uri.Query.TrimStart('?')
            .Split('&')
            .Any(pair => pair.StartsWith("token=", StringComparison.Ordinal) && pair.Length > 6);

    internal bool Accepts(string name) =>
        Family == Xnd
            ? Regex.IsMatch(name, @"\AXnd Hero Siege [0-9]{1,3}\.[0-9]{1,3}[a-z]?\.(w3x|zip)\z")
                && (
                    !name.EndsWith(".zip", StringComparison.Ordinal)
                    || Advertises(Path.GetFileNameWithoutExtension(name)[(Xnd.Length + 1)..])
                )
            : PathPolicy.IsMap(name);

    internal bool Advertises(string version) =>
        Source.EndsWith("/xnd-hero-siege-" + version.Replace('.', '-') + ".316255/", StringComparison.Ordinal);
}

/// <summary>Evidence from one native browser download. The signed URL never enters the catalog.</summary>
public sealed class HiveDownload
{
    public HiveMapPage Page { get; }
    public string Name { get; }
    public bool IsArchive => Page.Family == HiveMapPage.Xnd && Name.EndsWith(".zip", StringComparison.Ordinal);

    internal HiveDownload(HiveMapPage page, string name) => (Page, Name) = (page, name);

    internal CatalogEntry Entry(string hash, string version) =>
        new(
            hash,
            Name,
            version,
            Page.Source,
            "personal_trust",
            $"Downloaded from the {Page.Family} page on Hive Workshop. This PC trusts the exact file by SHA-256.",
            Page.Family
        )
        {
            FromHive = true,
        };

    public bool MatchesNumberedCopy(string leaf)
    {
        if (!Path.GetExtension(leaf).Equals(Path.GetExtension(Name), StringComparison.OrdinalIgnoreCase))
            return false;
        string prefix = Path.GetFileNameWithoutExtension(Name) + " (";
        string stem = Path.GetFileNameWithoutExtension(leaf);
        return stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && stem.EndsWith(')')
            && stem.Length > prefix.Length + 1
            && stem[prefix.Length..^1].All(char.IsAsciiDigit);
    }

    // Keep the original ZIP open without writers while the user chooses a map.
    // Only a matching download chain can create the receipt for this bundle.
    public HiveMapBundle OpenBundle(string path) => new(this, path);
}

public sealed class HiveMapBundle : IDisposable
{
    const long MapLimit = 512L * 1024 * 1024;
    public const long ArchiveLimit = 2 * MapLimit,
        StandaloneLimit = 2_000_000_000;

    public static bool WithinBudget(long limit, long received, ulong? total, long available) =>
        received >= 0
        && received <= limit
        && (total == null || total <= (ulong)limit)
        && available >= 128L * 1024 * 1024 + Math.Max(0, (long)(total ?? 0) - received);

    readonly HiveDownload archive;
    readonly FileStream file;
    readonly ZipArchive zip;
    readonly Dictionary<string, ZipArchiveEntry> maps = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<string> Names => maps.Keys;

    internal HiveMapBundle(HiveDownload archive, string path)
    {
        if (!archive.IsArchive || Path.GetFileName(path) != archive.Name || !Path.IsPathFullyQualified(path))
            throw new IOException("Choose the original Xnd Hero Siege download.");
        this.archive = archive;
        MapFolderReview.ValidateRoot(Path.GetDirectoryName(path)!);
        file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            Fingerprints.CheckExactPath(file);
            if (file.Length > ArchiveLimit)
                throw new IOException("Hive ZIP exceeds the download limit.");
            zip = new ZipArchive(file, ZipArchiveMode.Read);
            string folder = Path.GetFileNameWithoutExtension(archive.Name) + "/";
            if (zip.Entries.Count > 16)
                throw new IOException("Too many files in this Hive ZIP.");
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName == folder || entry.FullName == folder + "readme.html")
                    continue;
                if (
                    !archive.Page.Accepts(entry.Name)
                    || !PathPolicy.IsMap(entry.Name)
                    || entry.FullName != folder + entry.Name
                    || entry.Length is < 512 or > MapLimit
                    || !maps.TryAdd(entry.Name, entry)
                )
                    throw new IOException("Unexpected or duplicate file in this Hive ZIP.");
            }
            if (!maps.ContainsKey(Path.ChangeExtension(archive.Name, ".w3x")))
                throw new IOException("The ZIP lacks its advertised version.");
        }
        catch
        {
            zip?.Dispose();
            file.Dispose();
            throw;
        }
    }

    public async Task<(string Path, HiveDownload Receipt)> ExtractAsync(string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!maps.TryGetValue(name, out var entry) || name != entry.Name)
            throw new IOException("Select a listed map.");
        string folder = Path.GetDirectoryName(file.Name)!;
        MapFolderReview.ValidateRoot(folder);
        // Never extract by archive path or invoke the bundled HTML. Stage just one
        // plain file under a fresh folder, then apply the normal map checks.
        if (new DriveInfo(folder).AvailableFreeSpace < entry.Length + 128L * 1024 * 1024)
            throw new IOException("Not enough free space to extract this map.");
        string target = Path.Combine(folder, name);
        using var input = entry.Open();
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        try
        {
            Fingerprints.CheckExactPath(output);
            byte[] buffer = new byte[128 * 1024];
            long remaining = entry.Length;
            while (remaining > 0)
            {
                int count = await input
                    .ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token)
                    .ConfigureAwait(false);
                if (count == 0)
                    throw new IOException("Incomplete map in this Hive ZIP.");
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                remaining -= count;
            }
            if (input.ReadByte() != -1)
                throw new IOException("Unexpected map size in this Hive ZIP.");
            await output.FlushAsync(token).ConfigureAwait(false);
            return (target, new HiveDownload(archive.Page, name));
        }
        catch
        {
            output.Dispose();
            File.Delete(target);
            throw;
        }
    }

    public void Dispose() => zip.Dispose();
}

/// <summary>A file redirect is permission for one download, never a new browsing origin.</summary>
public sealed class HiveNavigation
{
    ulong? downloadId;
    string? delivery;
    string? bundle;
    HiveMapPage? origin;
    long expires;

    static bool Https(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    public static bool Page(Uri uri) => Https(uri) && uri.IdnHost is "www.hiveworkshop.com" or "hiveworkshop.com";

    static bool MapLink(Uri uri)
    {
        string path = uri.AbsolutePath.TrimEnd('/');
        return path.EndsWith("/download", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/downloads/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/attachments/", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/download/", StringComparison.OrdinalIgnoreCase)
            || PathPolicy.IsMap(path);
    }

    static bool FileHost(Uri uri) => Https(uri) && uri.IdnHost.EndsWith(".hiveworkshop.com", StringComparison.Ordinal);

    static bool HiveBlob(Uri uri) =>
        uri.Scheme == "blob" && Uri.TryCreate(uri.AbsoluteUri[5..], UriKind.Absolute, out var parent) && Page(parent);

    public static bool CanOpen(Uri uri) => Page(uri) || HiveBlob(uri) || (FileHost(uri) && MapLink(uri));

    public void Reset()
    {
        downloadId = null;
        delivery = null;
        bundle = null;
        origin = null;
    }

    public bool Start(Uri uri, ulong id, bool redirected, Uri? userPage = null)
    {
        bool continuing = redirected && downloadId == id && Environment.TickCount64 <= expires;
        var previous = origin;
        string? started = bundle;
        Reset();
        if (HiveBlob(uri))
            return true;
        if (!Https(uri) || uri.IsLoopback || uri.HostNameType != UriHostNameType.Dns || !uri.IdnHost.Contains('.'))
            return false;
        if (!continuing && !MapLink(uri))
            return Page(uri);
        if (!continuing && !FileHost(uri) && !Page(uri))
            return false;

        // A signed attachment may redirect to a different file host. Only the same
        // navigation can continue the chain. A later click gets a new navigation ID.
        downloadId = id;
        if (!continuing)
        {
            expires = Environment.TickCount64 + 60_000;
            if (!redirected && userPage != null && HiveMapPage.Find(userPage) is { } page && page.IsBundle(uri))
            {
                origin = page;
                bundle = uri.AbsoluteUri;
            }
        }
        else if (uri.IdnHost == "upload.hiveworkshop.com" || previous?.IsBundle(uri) == true)
        {
            origin = previous;
            bundle = started;
        }
        if (!Page(uri))
            delivery = uri.AbsoluteUri;
        return true;
    }

    public string? TakeDownload(string url) => TakeDownload(url, out _);

    public string? TakeDownload(string url, out HiveDownload? download)
    {
        download = null;
        var page = origin;
        // WebView can identify the operation by its starting URL. In both cases
        // require the actual same-navigation delivery hop observed above.
        bool exact = delivery != null && (delivery == url || bundle == url) && Environment.TickCount64 <= expires;
        string endpoint = exact ? delivery! : url;
        Reset();
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
            return null;
        if (HiveBlob(uri))
            return "Hive Workshop";
        if (!Page(uri) && !FileHost(uri) && !exact)
            return null;
        if (
            exact
            && page != null
            && uri.IdnHost == "upload.hiveworkshop.com"
            && uri.AbsolutePath.StartsWith("/data/local/ratory-downloadables/", StringComparison.Ordinal)
        )
        {
            // Hive's delivery URL may include a trailing encoded NUL after the original filename.
            string leaf = Uri.UnescapeDataString(uri.Segments[^1]).TrimEnd('\0');
            if (
                leaf.Length is > 0 and <= 180
                && page.Accepts(leaf)
                && leaf.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                && !leaf.Any(char.IsControl)
            )
                download = new(page, leaf);
        }
        return uri.IdnHost;
    }
}
