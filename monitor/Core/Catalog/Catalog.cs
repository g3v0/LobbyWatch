namespace LobbyWatch;

public sealed partial class Catalog : IDisposable
{
    long revision;
    public long Revision
    {
        get
        {
            lock (gate)
            {
                ThrowIfDisposed();
                return revision;
            }
        }
    }

    public Catalog(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        try
        {
            Check(sqlite3_open_v2(file, out db, OpenReadWrite | OpenCreate | OpenFullMutex, 0));
            Execute("PRAGMA journal_mode=WAL");
            Execute("PRAGMA busy_timeout=3000");
            Execute(
                "CREATE TABLE IF NOT EXISTS catalog(hash TEXT NOT NULL, kind TEXT NOT NULL, document TEXT NOT NULL, PRIMARY KEY(hash,kind))"
            );
            Execute(
                """
                CREATE TABLE IF NOT EXISTS scans (
                    hash TEXT NOT NULL, engine TEXT NOT NULL, rules TEXT NOT NULL,
                    document TEXT NOT NULL, PRIMARY KEY(hash, engine, rules)
                )
                """
            );
            CreateScanSummaryIndex();
            Execute("CREATE TABLE IF NOT EXISTS decisions(hash TEXT PRIMARY KEY, decision TEXT NOT NULL)");
            Execute("CREATE TABLE IF NOT EXISTS history(path TEXT PRIMARY KEY, document TEXT NOT NULL)");
            Execute(
                "CREATE TABLE IF NOT EXISTS hash_aliases(sha1 TEXT NOT NULL, sha256 TEXT NOT NULL, PRIMARY KEY(sha1,sha256))"
            );
            Execute(
                """
                CREATE TABLE IF NOT EXISTS map_locations (
                    path TEXT PRIMARY KEY COLLATE NOCASE,
                    sha1 TEXT NOT NULL,
                    document TEXT NOT NULL,
                    name TEXT NOT NULL COLLATE NOCASE
                )
                """
            );
            Execute("CREATE INDEX IF NOT EXISTS locations_by_name ON map_locations(name)");
            Execute("CREATE INDEX IF NOT EXISTS locations_by_sha1 ON map_locations(sha1)");
            CreateLocalInventory();
            Execute(
                "CREATE TABLE IF NOT EXISTS recent_lobbies(id TEXT PRIMARY KEY, seen TEXT NOT NULL, document TEXT NOT NULL)"
            );
            Execute("CREATE INDEX IF NOT EXISTS lobbies_by_time ON recent_lobbies(seen DESC)");
            CreateHostHistory();
            revision = 0;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static void Validate(CatalogEntry entry)
    {
        if (entry == null)
            throw new InvalidDataException("Invalid catalog record");
        NormalizeHash(entry.Sha256, 64);
        if (entry.Classification is not ("trusted_release" or "personal_trust" or "known_cheat"))
            throw new InvalidDataException("Invalid trust classification");
        if (entry.Family is not { Length: <= 128 } || entry.Family.Any(char.IsControl))
            throw new InvalidDataException("Use a single line of up to 128 characters for the map series.");
        if (
            string.IsNullOrWhiteSpace(entry.Name)
            || entry.Name.Length > 512
            || entry.Version == null
            || entry.Source == null
            || entry.Source.Length > 2048
            || entry.Notes == null
            || entry.Notes.Length > 8192
        )
            throw new InvalidDataException("Invalid catalog record");
        if (
            entry.Classification == "trusted_release"
            && (
                !Uri.TryCreate(entry.Source, UriKind.Absolute, out var uri)
                || (uri.Scheme != "https" && uri.Scheme != "http")
            )
        )
            throw new InvalidDataException("A trusted release needs a publisher/source URL");
    }

    public void Import(CatalogDocument document)
    {
        if (
            document == null
            || document.SchemaVersion != 1
            || document.Entries == null
            || document.Entries.Count > 10000
        )
            throw new InvalidDataException("Unsupported catalog");
        foreach (var entry in document.Entries)
            Validate(entry);
        lock (gate)
        {
            Execute("SAVEPOINT catalog_import");
            try
            {
                foreach (var entry in document.Entries)
                {
                    var normalized = entry with { Sha256 = entry.Sha256.ToLowerInvariant(), FromHive = false };
                    Execute(
                        "INSERT OR REPLACE INTO catalog (hash, kind, document) VALUES (?, ?, ?)",
                        normalized.Sha256,
                        normalized.Classification,
                        Json.Write(normalized)
                    );
                }
                Execute("RELEASE catalog_import");
            }
            catch
            {
                RollBackSavepoint("catalog_import");
                throw;
            }
        }
    }

    // Older versions imported the shipped warnings into the editable table on every launch.
    // Exclude identical legacy rows from personal exports without deleting or rewriting them.
    Dictionary<string, CatalogEntry> bundled = new(StringComparer.OrdinalIgnoreCase);
    bool personalEnabled = true,
        useBundledWarnings = true;
    internal IEnumerable<CatalogEntry> Bundled => useBundledWarnings ? bundled.Values : [];

    internal void UseBundledWarnings(bool enabled)
    {
        lock (gate)
        {
            if (useBundledWarnings == enabled)
                return;
            useBundledWarnings = enabled;
            revision++;
        }
    }

    public bool IsBundled(CatalogEntry entry)
    {
        if (!bundled.TryGetValue(entry.Sha256, out var warning))
            return false;
        if (entry == warning)
            return true;
        if (entry.Classification != "known_cheat" || entry.Family != "" || entry.Notes == "")
            return false;
        // Identify the five old seed records exactly, without shipping their notes or hiding a user's edits.
        string original = string.Join('\0', entry.Sha256, entry.Name, entry.Version, entry.Source, entry.Notes);
        return Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(original))
        )
            is "92AF5B68C3DA2E8094F227B1BA9890E464F3F327C575A8F61529D1A4046B16A7"
                or "CC18D3B3C84DC995EAD18E32CC341ABFAA1B385FF28EF1E8300C6E015F355B6D"
                or "D40E4DEC927EE53001DFB908CD7EBC2717BA44788B57C7F5DA1DCFFD4DC4E30F"
                or "FF33D6E2DA655C11EDE3330FB8E2A27A80802DACC97F7D883D0A481667B200A5"
                or "D234323BC573C5FFE8183816B4E931F2A4E4AC9691AA916727ABFB1A29C9AA6F";
    }

    internal void LoadWarnings(CatalogDocument document)
    {
        if (document.SchemaVersion != 1 || document.Entries == null)
            throw new InvalidDataException("Invalid bundled warnings.");
        var next = new Dictionary<string, CatalogEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.Entries)
        {
            Validate(entry);
            if (entry.Classification != "known_cheat" || !next.TryAdd(entry.Sha256, entry))
                throw new InvalidDataException("Expected unique bundled warnings.");
        }
        // A reopened subscription manager can reuse the same SQLite catalog.
        lock (gate)
        {
            if (next.Count == bundled.Count && next.All(p => bundled.GetValueOrDefault(p.Key) == p.Value))
                return;
            bundled = next;
            revision++;
        }
    }

    internal void UsePersonal(bool enabled)
    {
        lock (gate)
        {
            if (personalEnabled == enabled)
                return;
            personalEnabled = enabled;
            revision++;
        }
    }

    public void RemoveEntry(string sha256, string kind)
    {
        lock (gate)
        {
            ExecuteStatement("DELETE FROM catalog WHERE hash=? AND kind=?", [NormalizeHash(sha256, 64), kind], false);
            if (sqlite3_changes(db) != 0)
                revision++;
        }
    }

    internal bool RememberHiveDownload(CatalogEntry entry, string sha1)
    {
        Validate(entry);
        if (!entry.FromHive || entry.Classification != "personal_trust")
            throw new InvalidDataException("Missing Hive receipt.");
        lock (gate)
        {
            if (!personalEnabled || Lookup(entry.Sha256).Any(e => e.Classification == "known_cheat"))
                return false;
            Execute("SAVEPOINT hive_download");
            try
            {
                // Keep any existing user decision and never index the temporary download as a playable map.
                Execute(
                    "INSERT OR IGNORE INTO catalog (hash, kind, document) VALUES (?, ?, ?)",
                    entry.Sha256,
                    entry.Classification,
                    Json.Write(entry)
                );
                RecordHashes(sha1, entry.Sha256);
                Execute("RELEASE hive_download");
            }
            catch
            {
                RollBackSavepoint("hive_download");
                throw;
            }
            return Lookup(entry.Sha256).Contains(entry);
        }
    }

    public List<CatalogEntry> Entries() =>
        Query("SELECT document FROM catalog ORDER BY hash,kind")
            .Select(Json.Read<CatalogEntry>)
            .Where(entry => !IsBundled(entry))
            .ToList();

    public List<CatalogEntry> Lookup(string hash) =>
        ReadLocked(() =>
        {
            var result = personalEnabled
                ? Query("SELECT document FROM catalog WHERE hash=? ORDER BY kind", hash)
                    .Select(Json.Read<CatalogEntry>)
                    .ToList()
                : [];
            if (bundled.TryGetValue(hash, out var warning))
            {
                result.RemoveAll(IsBundled);
                if (useBundledWarnings)
                    result.Add(warning);
            }
            return result;
        });

    public void RecordFingerprint(FileFingerprint fingerprint)
    {
        lock (gate)
        {
            RecordHashes(fingerprint.Sha1, fingerprint.Sha256);
            ExecuteStatement(
                """
                INSERT INTO map_locations (path, sha1, document, name)
                VALUES (?, ?, ?, ?)
                ON CONFLICT(path) DO UPDATE SET
                    path = excluded.path, sha1 = excluded.sha1,
                    document = excluded.document, name = excluded.name
                WHERE document <> excluded.document
                """,
                [
                    fingerprint.Path,
                    fingerprint.Sha1.ToLowerInvariant(),
                    Json.Write(fingerprint),
                    Path.GetFileName(fingerprint.Path),
                ],
                affectsReputation: false
            );
            if (sqlite3_changes(db) != 0)
                revision++;
        }
    }

    internal List<string> IndexedPaths() => Query("SELECT path FROM map_locations");

    public FileFingerprint? Location(string path) =>
        Query("SELECT document FROM map_locations WHERE path=?", path)
            .Select(Json.Read<FileFingerprint>)
            .FirstOrDefault();

    public IEnumerable<FileFingerprint> Locations(string sha1) =>
        Query("SELECT document FROM map_locations WHERE sha1=? ORDER BY path COLLATE NOCASE", sha1.ToLowerInvariant())
            .Select(Json.Read<FileFingerprint>);

    /// <summary>Every indexed file released under this name: the name itself and Warcraft's "~N" copies of it.</summary>
    public IEnumerable<FileFingerprint> LocationsReleased(string name)
    {
        string released = MapFileNames.Released(name),
            extension = Path.GetExtension(released);
        // LIKE only narrows the rows read; SameRelease decides, so a "_" or "%" in a name cannot widen the answer.
        return Query(
                "SELECT document FROM map_locations WHERE name=? OR name LIKE ? ORDER BY path COLLATE NOCASE",
                released,
                released[..^extension.Length] + "~%" + extension
            )
            .Select(Json.Read<FileFingerprint>)
            .Where(file => MapFileNames.SameRelease(file.Path, released));
    }

    public void ForgetLocation(string path)
    {
        lock (gate)
        {
            ExecuteStatement("DELETE FROM map_locations WHERE path=?", [path], false);
            if (sqlite3_changes(db) != 0)
                revision++;
        }
    }

    public List<LobbyVisit> RecentLobbies() =>
        Query("SELECT document FROM recent_lobbies ORDER BY seen DESC LIMIT 500")
            .Select(Json.Read<LobbyVisit>)
            .ToList();

    public void SaveLobby(LobbyVisit visit) => UpdateLobbies(visit, []);

    public void UpdateLobbies(LobbyVisit? visit, IReadOnlyList<string> removed)
    {
        lock (gate)
        {
            // Lobby history is independent of map reputation. This transaction must not invalidate map caches.
            ExecuteStatement("SAVEPOINT recent_visits", [], false);
            try
            {
                foreach (string id in removed)
                    ExecuteStatement("DELETE FROM recent_lobbies WHERE id=?", [id], false);
                if (visit != null)
                    ExecuteStatement(
                        "INSERT OR REPLACE INTO recent_lobbies VALUES(?,?,?)",
                        [visit.Id, visit.SeenUtc.UtcDateTime.ToString("O"), Json.Write(visit)],
                        false
                    );
                ExecuteStatement(
                    "DELETE FROM recent_lobbies WHERE id IN (SELECT id FROM recent_lobbies ORDER BY seen DESC LIMIT -1 OFFSET 500)",
                    [],
                    false
                );
                ExecuteStatement("RELEASE recent_visits", [], false);
            }
            catch
            {
                RollBackSavepoint("recent_visits");
                throw;
            }
        }
    }

    static string NormalizeHash(string value, int length)
    {
        if (!Digests.IsHex(value, length))
            throw new InvalidDataException("Invalid digest");
        return value.ToLowerInvariant();
    }

    void RecordHashes(string sha1, string sha256)
    {
        lock (gate)
        {
            ExecuteStatement(
                "INSERT OR IGNORE INTO hash_aliases VALUES(?,?)",
                [NormalizeHash(sha1, 40), NormalizeHash(sha256, 64)],
                false
            );
            // Reusing a verified fingerprint must not flush every reputation cache.
            if (sqlite3_changes(db) != 0)
                revision++;
        }
    }

    public List<string> LookupSha1(string sha1) =>
        Query("SELECT sha256 FROM hash_aliases WHERE sha1=? ORDER BY sha256", sha1.ToLowerInvariant());

    /// <summary>The SHA-1 of a file known by its SHA-256, when a local copy has been hashed.</summary>
    public List<string> Sha1For(string sha256) =>
        Query("SELECT sha1 FROM hash_aliases WHERE sha256=? ORDER BY sha1", sha256.ToLowerInvariant());

    public static string MatchLabel(IEnumerable<CatalogEntry> entries)
    {
        var kinds = entries.Select(e => e.Classification).ToHashSet();
        if (kinds.Contains("known_cheat"))
            return "Known cheat";
        if (kinds.Contains("trusted_release"))
            return "Trusted release match";
        return kinds.Contains("personal_trust") ? "Personally trusted" : "Unknown map";
    }

    public bool WasPrompted(string hash) => Query("SELECT decision FROM decisions WHERE hash=?", hash).Count != 0;

    public void Decide(string hash, string decision) =>
        ExecuteStatement("INSERT OR REPLACE INTO decisions VALUES(?,?)", [hash, decision], false);

    public void SaveScan(ScanRecord scan)
    {
        scan = scan with
        {
            Sha256 = NormalizeHash(scan.Sha256, 64),
            Sha1 = string.IsNullOrEmpty(scan.Sha1) ? "" : NormalizeHash(scan.Sha1, 40),
        };
        lock (gate)
        {
            Execute("SAVEPOINT save_scan");
            try
            {
                if (!string.IsNullOrEmpty(scan.Sha1))
                    RecordHashes(scan.Sha1, scan.Sha256);
                Execute(
                    "INSERT OR REPLACE INTO scans VALUES(?,?,?,?)",
                    scan.Sha256,
                    scan.EngineVersion,
                    scan.RulesVersion,
                    Json.Write(scan)
                );
                Execute("RELEASE save_scan");
            }
            catch
            {
                RollBackSavepoint("save_scan");
                throw;
            }
        }
    }

    public void SaveScannedFile(FileFingerprint file, ScanRecord report)
    {
        if (file.Sha1 != report.Sha1 || file.Sha256 != report.Sha256)
            throw new InvalidDataException("The scan report belongs to a different map file.");
        lock (gate)
        {
            ExecuteStatement("SAVEPOINT scanned_file", [], false);
            try
            {
                SaveScan(report);
                RecordFingerprint(file);
                Decide(report.Sha256, "analyzed");
                ExecuteStatement("RELEASE scanned_file", [], false);
            }
            catch
            {
                RollBackSavepoint("scanned_file");
                throw;
            }
        }
    }

    void RollBackSavepoint(string name)
    {
        // The names are internal constants. Preserve the original write error;
        // if rollback itself fails, closing the connection abandons its transaction.
        try
        {
            Execute("ROLLBACK TO " + name);
            Execute("RELEASE " + name);
        }
        catch
        {
            Dispose();
        }
    }

    public ScanRecord? FindScan(string hash, string engine, string rules) =>
        Query("SELECT document FROM scans WHERE hash=? AND engine=? AND rules=?", hash, engine, rules)
            .Select(Json.Read<ScanRecord>)
            .FirstOrDefault();

    public ScanRecord? LastSavedScan(string sha256) =>
        Query("SELECT document FROM scans WHERE hash=? ORDER BY rowid DESC LIMIT 1", sha256)
            .Select(Json.Read<ScanRecord>)
            .FirstOrDefault();

    // SQLite maintains the compact projection on insert, replace, update and rollback,
    // including for earlier catalog writers. Creating the index upgrades existing reports once.
    const string ScanProjection = """
        CASE WHEN json_valid(document) THEN json_object(
          'sha256',hash,'engine_version',engine,'rules_version',rules,
          'verdict',json_extract(document,'$.verdict'),'coverage',json_extract(document,'$.coverage'),
          'updated_utc',json_extract(document,'$.updated_utc')) END
        """;
    bool indexedScanSummaries;

    void CreateScanSummaryIndex()
    {
        try
        {
            Execute($"CREATE INDEX IF NOT EXISTS scans_by_summary ON scans(hash,engine,rules,{ScanProjection})");
            indexedScanSummaries = true;
        }
        catch (IOException e) when (e.Message.Contains("no such function: json", StringComparison.OrdinalIgnoreCase))
        { /* Older system SQLite builds can still read the original records. */
        }
    }

    ScanSummary? ReadScanSummary(string where, params string[] keys)
    {
        string select = indexedScanSummaries
            ? $"SELECT {ScanProjection} FROM scans INDEXED BY scans_by_summary"
            : "SELECT document FROM scans";
        return Query(select + " WHERE " + where, keys).FirstOrDefault() is { Length: > 0 } value
            ? Json.Read<ScanSummary>(value)
            : null;
    }

    public ScanSummary? FindScanSummary(string hash, string engine, string rules) =>
        ReadScanSummary("hash=? AND engine=? AND rules=?", hash, engine, rules);

    public ScanSummary? LastScanSummary(string hash) => ReadScanSummary("hash=? ORDER BY rowid DESC LIMIT 1", hash);

    public bool HasScan(string hash, string engine, string rules) =>
        Query("SELECT 1 FROM scans WHERE hash=? AND engine=? AND rules=?", hash, engine, rules).Count != 0;

    public void SaveHistory(string path, string document)
    {
        lock (gate)
        {
            ExecuteStatement("INSERT OR REPLACE INTO history VALUES(?,?)", [path, document], false);
            ExecuteStatement(
                "DELETE FROM history WHERE rowid NOT IN (SELECT rowid FROM history ORDER BY rowid DESC LIMIT 1000)",
                [],
                false
            );
        }
    }

    public List<string> History() => Query("SELECT document FROM history ORDER BY rowid DESC LIMIT 1000");
}
