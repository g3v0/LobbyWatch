using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Wc3.Mpq;

namespace LobbyWatch;

public sealed record LocalMapMetadata(
    string Path,
    FileStamp Stamp,
    string Title,
    string Source,
    int ReaderVersion,
    string Locale
)
{
    // The catalog compares the previous serialized document when replacing a cached row.
    // Preserve the exact serialization of older documents without this optional field.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeaderTitle { get; init; }
}

public sealed record LocalNamesake(
    string Path,
    string Title,
    LocalMapMetadata? Metadata,
    FileFingerprint? Fingerprint,
    bool SameFileName,
    bool SameMapTitle
);

public sealed record LocalMapPreview(int Width, int Height, byte[] Bgra);

public sealed record LocalMapDetails(MpqMapInfo? Info, LocalMapPreview? Image)
{
    public MapReaderStats Reader { get; init; }
}

internal sealed record LocalMapChange(LocalMapMetadata? Before, LocalMapMetadata After, FileFingerprint? Obsolete);

/// <summary>One folder reader's pending writes. Flush before publishing rows; no database lock covers filesystem I/O.</summary>
public sealed class LocalMapBatch(Catalog catalog, bool rereadTitles = false) : IDisposable
{
    readonly Dictionary<string, LocalMapChange> pending = new(StringComparer.OrdinalIgnoreCase);
    readonly MapReaderSession reader = new();
    internal int ReaderStarts => reader.Starts;
    public MapReaderStats Stats => reader.Stats;

    public void Dispose() => reader.Dispose();

    public LocalMapMetadata Read(string path, string root, CancellationToken token = default) =>
        LocalMapInventory.Read(
            catalog,
            path,
            root,
            token,
            reader,
            change =>
            {
                pending[change.After.Path] = change;
                if (pending.Count >= 64)
                    Flush();
            },
            rereadTitles
        );

    public void Flush()
    {
        if (pending.Count == 0)
            return;
        catalog.RecordInventory(pending.Values);
        pending.Clear();
    }
}

public static class LocalMapInventory
{
    internal const int ReaderVersion = 6;
    static ushort Language => (ushort)(CultureInfo.CurrentUICulture.LCID & 0xffff);
    static string Locale => CultureInfo.CurrentUICulture.Name;

    public static bool MatchesReader(LocalMapMetadata metadata) =>
        metadata.ReaderVersion == ReaderVersion && metadata.Locale == Locale;

    // Require the same canonical file under the chosen root before reading bytes. The
    // share mode excludes concurrent writers and deletions until the index has been updated.
    static FileStream Open(string path, string root)
    {
        if (!Path.IsPathFullyQualified(path) || LocalMapPaths.Resolve(path, root) == null)
            throw new IOException("The file is outside the selected map folder.");
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.RandomAccess);
    }

    public static LocalMapMetadata Read(Catalog catalog, string path, string root, CancellationToken token = default)
    {
        using var reader = new MapReaderSession();
        return Read(catalog, path, root, token, reader, change => catalog.RecordInventory([change]));
    }

    /// <summary>Pair both digests with the title read from the same file version.</summary>
    public static async Task<FileFingerprint> VerifyAsync(
        Catalog catalog,
        LocalMapMetadata metadata,
        string root,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        var saved = catalog.Location(metadata.Path);
        if (
            saved?.Sha1 is { Length: 40 } sha1
            && sha1.All(char.IsAsciiHexDigit)
            && Fingerprints.Matches(saved, metadata.Stamp)
        )
            return saved;
        var file = await Fingerprints.Hash(metadata.Path, token, root, requireExactPath: true).ConfigureAwait(false);
        if (metadata.Stamp != new FileStamp(file.Identity, file.Length, file.LastWriteTicks, file.ChangeTicks))
            throw new IOException("The file changed during the check.");
        token.ThrowIfCancellationRequested();
        catalog.RecordFingerprint(file);
        return file;
    }

    internal static LocalMapMetadata Read(
        Catalog catalog,
        string path,
        string root,
        CancellationToken token,
        MapReaderSession reader,
        Action<LocalMapChange> save,
        bool rereadTitle = false
    )
    {
        token.ThrowIfCancellationRequested();
        using var file = Open(path, root);
        FileStamp stamp = Fingerprints.StampMapStream(file, root);
        path = file.Name;
        var cached = catalog.InventoryAt(path);
        if (!rereadTitle && cached != null && MatchesReader(cached) && stamp.ChangeTicks > 0 && cached.Stamp == stamp)
        {
            reader.CacheHit();
            return cached;
        }
        string title,
            source,
            header;
        try
        {
            (title, source, header) = reader.Titles(file, Language, token);
        }
        catch (IOException e)
        {
            // Continue hash verification independently. Don't poison the cache
            // with a transient worker failure or reuse a stale title.
            token.ThrowIfCancellationRequested();
            if (stamp != Fingerprints.ReadStamp(path, out _, root, true))
                throw;
            return new(path, stamp, "", e.Message, 0, Locale);
        }
        token.ThrowIfCancellationRequested();
        if (stamp != Fingerprints.ReadStamp(path, out _, root, true))
            throw new IOException("The selected map changed while reading its title.");
        var metadata = new LocalMapMetadata(path, stamp, title, source, ReaderVersion, Locale)
        {
            // Only Title participates in the title index and publisher checks.
            HeaderTitle = header.Length > 0 && TitleKey(header) != TitleKey(title) ? header : null,
        };
        var oldFile = catalog.Location(path);
        var obsolete = oldFile != null && !Fingerprints.Matches(oldFile, stamp) ? oldFile : null;
        if (metadata != cached || obsolete != null)
            save(new(cached, metadata, obsolete));
        return metadata;
    }

    public static LocalMapPreview? ReadPreview(
        LocalMapMetadata expected,
        string root,
        CancellationToken token = default
    ) => ReadSelection(expected, root, MapRead.Preview, token)?.Image;

    // Descriptions and artwork are transient and never take part in title matching
    // or the persistent inventory. Recheck both the open handle and the path.
    public static LocalMapDetails? ReadDetails(
        LocalMapMetadata expected,
        string root,
        bool loadingScreen,
        CancellationToken token = default,
        bool includeImage = true
    ) =>
        ReadSelection(
            expected,
            root,
            !includeImage ? MapRead.About
                : loadingScreen ? MapRead.Loading
                : MapRead.Details,
            token
        );

    static LocalMapDetails? ReadSelection(LocalMapMetadata expected, string root, MapRead kind, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = Open(expected.Path, root);
        if (Fingerprints.StampMapStream(file, root) != expected.Stamp)
            return null;
        using var reader = new MapReaderSession();
        var details = reader.Details(file, Language, kind, token);
        token.ThrowIfCancellationRequested();
        if (Fingerprints.ReadStamp(expected.Path, out _, root, true) != expected.Stamp)
            return null;
        return details;
    }

    public static bool IsCurrent(LocalMapMetadata metadata, string root)
    {
        try
        {
            return MatchesReader(metadata)
                && metadata.Stamp.ChangeTicks > 0
                && LocalMapPaths.Resolve(metadata.Path, root) != null
                && metadata.Stamp == Fingerprints.ReadStamp(metadata.Path, out _, root, true);
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal static string TitleKey(string? raw)
    {
        if (raw == null || raw.Length > 1024)
            return "";
        try
        {
            // A space on both sides of a color code can leave two spaces in the plain name.
            // Normalize the lookup key only. Keep the original titles for display.
            string plain = GameText.Plain(raw).Trim();
            if (plain.Contains("  "))
                plain = string.Join(' ', plain.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return plain.Normalize(NormalizationForm.FormC).ToUpperInvariant();
        }
        catch (ArgumentException)
        {
            return "";
        }
    }
}
