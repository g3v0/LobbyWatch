namespace LobbyWatch;

public sealed partial class Catalog
{
    long inventoryRevision;
    public long InventoryRevision => ReadLocked(() => inventoryRevision);

    void CreateLocalInventory()
    {
        Execute(
            """
            CREATE TABLE IF NOT EXISTS local_map_metadata (
                path         TEXT PRIMARY KEY COLLATE NOCASE,
                directory    TEXT NOT NULL COLLATE NOCASE,
                filename_key TEXT NOT NULL,
                title_key    TEXT NOT NULL,
                document     TEXT NOT NULL
            )
            """
        );
        Execute("CREATE INDEX IF NOT EXISTS metadata_by_folder ON local_map_metadata(directory,path)");
        Execute("CREATE INDEX IF NOT EXISTS metadata_by_filename ON local_map_metadata(filename_key)");
        Execute("CREATE INDEX IF NOT EXISTS metadata_by_title ON local_map_metadata(title_key)");
    }

    internal void RecordInventory(IEnumerable<LocalMapChange> changes)
    {
        lock (gate)
        {
            long priorRevision = revision;
            bool changed = false;
            ExecuteStatement("SAVEPOINT map_folder_batch", [], false);
            try
            {
                foreach (var change in changes)
                    if (ApplyInventoryChange(change))
                        changed = true;
                ExecuteStatement("RELEASE map_folder_batch", [], false);
                if (changed)
                    inventoryRevision++;
            }
            catch
            {
                RollBackSavepoint("map_folder_batch");
                revision = priorRevision;
                throw;
            }
        }
    }

    bool ApplyInventoryChange(LocalMapChange change)
    {
        if (change.Obsolete != null)
            ForgetLocation(change.Obsolete);
        var map = change.After;
        if (map == change.Before)
            return false;

        string[] values =
        [
            map.Path,
            Path.GetDirectoryName(map.Path)!,
            MapFileNames.Released(map.Path).ToUpperInvariant(),
            LocalMapInventory.TitleKey(map.Title),
            Json.Write(map),
        ];
        // A delayed folder scan can only replace the version it originally read.
        if (change.Before == null)
            ExecuteStatement(
                """
                INSERT INTO local_map_metadata (path, directory, filename_key, title_key, document)
                VALUES (?, ?, ?, ?, ?)
                ON CONFLICT(path) DO NOTHING
                """,
                values,
                affectsReputation: false
            );
        else
            ExecuteStatement(
                """
                UPDATE local_map_metadata
                SET path = ?1, directory = ?2, filename_key = ?3, title_key = ?4, document = ?5
                WHERE path = ?1 AND document = ?6
                """,
                [.. values, Json.Write(change.Before)],
                affectsReputation: false
            );
        return sqlite3_changes(db) != 0;
    }

    public void ForgetInventory(LocalMapMetadata expected)
    {
        lock (gate)
        {
            ExecuteStatement(
                "DELETE FROM local_map_metadata WHERE path=? AND document=?",
                [expected.Path, Json.Write(expected)],
                false
            );
            if (sqlite3_changes(db) != 0)
                inventoryRevision++;
        }
    }

    public void ForgetLocation(FileFingerprint expected)
    {
        lock (gate)
        {
            if (Location(expected.Path) == expected)
                ForgetLocation(expected.Path);
        }
    }

    public LocalMapMetadata? InventoryAt(string path) =>
        Query("SELECT document FROM local_map_metadata WHERE path=?", path)
            .Select(Json.Read<LocalMapMetadata>)
            .FirstOrDefault();

    public IReadOnlyList<FileFingerprint> FolderFingerprints(string root, bool includeSubfolders)
    {
        string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        List<string> documents;
        if (includeSubfolders)
        {
            var (first, end) = DescendantPathRange(directory);
            documents = Query("SELECT document FROM map_locations WHERE path >= ? AND path < ?", first, end);
        }
        else
        {
            documents = Query(
                """
                SELECT location.document
                FROM local_map_metadata AS metadata
                JOIN map_locations AS location ON location.path = metadata.path
                WHERE metadata.directory = ?
                """,
                directory
            );
        }
        return documents.Select(Json.Read<FileFingerprint>).ToList();
    }

    static (string First, string End) DescendantPathRange(string directory)
    {
        string prefix = directory.TrimEnd('\\');
        // ']' immediately follows '\' in the path index, so this range covers every descendant.
        return (prefix + "\\", prefix + "]");
    }

    public IReadOnlyList<LocalMapMetadata> InventoryForFolder(string root, bool includeSubfolders = true) =>
        InventoryPages(root, includeSubfolders, default).ToList();

    public IEnumerable<LocalMapMetadata> InventoryPages(string root, bool includeSubfolders, CancellationToken token)
    {
        const int pageSize = 256;
        string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var (after, folderBound) = includeSubfolders ? DescendantPathRange(directory) : ("", directory);
        string selectPage = includeSubfolders
            ? $"""
                SELECT document FROM local_map_metadata
                WHERE path > ? AND path < ?
                ORDER BY path LIMIT {pageSize}
                """
            : $"""
                SELECT document FROM local_map_metadata
                WHERE path > ? AND directory = ?
                ORDER BY path LIMIT {pageSize}
                """;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var page = Query(selectPage, after, folderBound);
            foreach (string document in page)
            {
                token.ThrowIfCancellationRequested();
                var row = Json.Read<LocalMapMetadata>(document);
                after = row.Path;
                yield return row;
            }
            if (page.Count < pageSize)
                yield break;
        }
    }

    public IReadOnlyList<LocalNamesake> LocalNamesakes(string fileName, string? mapTitle)
    {
        string nameKey = MapFileNames.Released(fileName).ToUpperInvariant();
        string titleKey = LocalMapInventory.TitleKey(mapTitle);
        if (nameKey.Length == 0 && titleKey.Length == 0)
            return [];
        lock (gate)
        {
            const string matchesNameOrTitle =
                "metadata.filename_key = ? OR (metadata.title_key = ? AND metadata.title_key <> '')";
            var indexed = Query(
                    $"""
                    SELECT metadata.document FROM local_map_metadata AS metadata
                    WHERE {matchesNameOrTitle}
                    """,
                    nameKey,
                    titleKey
                )
                .Select(Json.Read<LocalMapMetadata>)
                .ToDictionary(m => m.Path, StringComparer.OrdinalIgnoreCase);
            var files = Query(
                    $"""
                    SELECT location.document FROM map_locations AS location
                    JOIN local_map_metadata AS metadata ON metadata.path = location.path
                    WHERE {matchesNameOrTitle}
                    """,
                    nameKey,
                    titleKey
                )
                .Select(Json.Read<FileFingerprint>)
                .ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
            if (nameKey.Length != 0)
                foreach (var file in LocationsReleased(fileName))
                    files[file.Path] = file;
            var rows = new List<LocalNamesake>();
            foreach (
                string path in indexed
                    .Keys.Union(files.Keys, StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.OrdinalIgnoreCase)
            )
            {
                indexed.TryGetValue(path, out var map);
                files.TryGetValue(path, out var fingerprint);
                if (map != null && fingerprint != null && !Fingerprints.Matches(fingerprint, map.Stamp))
                    fingerprint = null;
                rows.Add(
                    new(
                        path,
                        map?.Title ?? "",
                        map,
                        fingerprint,
                        MapFileNames.SameRelease(path, fileName),
                        titleKey.Length != 0 && LocalMapInventory.TitleKey(map?.Title) == titleKey
                    )
                );
            }
            return rows;
        }
    }
}
