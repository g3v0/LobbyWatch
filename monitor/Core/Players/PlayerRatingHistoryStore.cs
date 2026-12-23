using System.Text.Json;
using LobbyWatch.Replays;
using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed record PlayerRatingHistoryDocument(int SchemaVersion, IReadOnlyList<ImportedRatingReplay> Replays);

public sealed record PlayerRatingHistoryEntry(
    string BattleTag,
    string Provider,
    string MapFamily,
    string MapVersion,
    string Schema,
    string Mode,
    string Season,
    int Elo,
    int GamesPlayed,
    DateTimeOffset ReplaySavedUtc,
    DateTimeOffset ImportedUtc,
    string ReplaySha256,
    string MapSha256,
    string Provenance
);

/// <summary>Archive of older standalone replay imports. New reports belong in match history.</summary>
public sealed class PlayerRatingHistoryStore
{
    const int MaxBytes = 16 * 1024 * 1024,
        MaxReplays = 1000;

    // Zero is a valid reported stat. A missing Elo or GamesPlayed must fail the read.
    static readonly JsonSerializerOptions ReadOptions = new()
    {
        MaxDepth = 12,
        RespectRequiredConstructorParameters = true,
    };
    readonly string path;
    readonly object gate = new();
    Dictionary<string, ImportedRatingReplay> replays = new(StringComparer.Ordinal);
    PlayerRatingHistoryEntry[] history = [];
    Dictionary<string, PlayerRatingHistoryEntry[]> byPlayer = new(StringComparer.Ordinal);
    public long Revision { get; private set; }

    public PlayerRatingHistoryStore(string path)
    {
        this.path = Path.GetFullPath(path);
        Reload();
    }

    public IReadOnlyList<PlayerRatingHistoryEntry> All()
    {
        lock (gate)
            return Array.AsReadOnly(history);
    }

    public IReadOnlyList<PlayerRatingHistoryEntry> For(BattleTag tag)
    {
        lock (gate)
            return Array.AsReadOnly(byPlayer.GetValueOrDefault(tag.Key) ?? []);
    }

    public IReadOnlyList<RatingImportIssue> Issues(string replaySha256)
    {
        lock (gate)
            return replays.GetValueOrDefault(replaySha256)?.Issues ?? [];
    }

    // All() flattens away player IDs. Keep the verified archive records intact for linking.
    internal ImportedRatingReplay[] LegionImports()
    {
        lock (gate)
            return replays.Values.Where(r => r.Provider == LegionTdReplayRatingAdapter.ProviderId).ToArray();
    }

    public void Reload()
    {
        lock (gate)
            SetIfChanged(Read());
    }

    public bool Import(ImportedRatingReplay replay)
    {
        var frozen = ValidatedCopy(replay);
        return Mutate(frozen.ReplaySha256, frozen);
    }

    public bool RemoveReplay(string sha256)
    {
        if (!Hash(sha256))
            throw new InvalidDataException("Invalid replay hash.");
        return Mutate(sha256, null);
    }

    bool Mutate(string sha256, ImportedRatingReplay? import)
    {
        lock (gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var writer = new FileStream(
                path + ".lock",
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None
            );
            var latest = Read();
            bool changed = import == null ? latest.Remove(sha256) : latest.TryAdd(sha256, import);
            if (!changed)
            {
                SetIfChanged(latest);
                return false;
            }
            if (latest.Count > MaxReplays)
                throw new InvalidDataException("Rating history limit is 1,000 replays. Remove an old import first.");
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
                new PlayerRatingHistoryDocument(1, latest.Values.OrderBy(r => r.ReplaySha256).ToArray())
            );
            if (bytes.Length > MaxBytes)
                throw new InvalidDataException("Rating history exceeds 16 MiB.");
            StoredFile.WriteWithBackup(path, bytes);
            SetIfChanged(latest);
            return true;
        }
    }

    void SetIfChanged(Dictionary<string, ImportedRatingReplay> latest)
    {
        if (
            Revision != 0
            && latest.Count == replays.Count
            && latest.Values.All(next =>
                replays.TryGetValue(next.ReplaySha256, out var previous) && SameReplay(previous, next)
            )
        )
            return;
        replays = latest;
        history = latest
            .Values.SelectMany(r =>
                r.Players.Select(p => new PlayerRatingHistoryEntry(
                    p.BattleTag,
                    r.Provider,
                    r.MapFamily,
                    r.MapVersion,
                    r.Schema,
                    r.Mode,
                    r.Season,
                    p.Elo,
                    p.GamesPlayed,
                    r.ReplaySavedUtc,
                    r.ImportedUtc,
                    r.ReplaySha256,
                    r.MapSha256,
                    r.Provenance
                ))
            )
            .OrderByDescending(p => p.ReplaySavedUtc)
            .ThenBy(p => p.ReplaySha256, StringComparer.Ordinal)
            .ThenBy(p => p.BattleTag, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        byPlayer = history
            .GroupBy(p => Key(p.BattleTag))
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        Revision++;
    }

    // Record equality covers the metadata. Its two list properties compare by reference.
    static bool SameReplay(ImportedRatingReplay previous, ImportedRatingReplay next) =>
        previous with { Players = next.Players, Issues = next.Issues } == next
        && previous.Players.SequenceEqual(next.Players)
        && previous.Issues.SequenceEqual(next.Issues);

    Dictionary<string, ImportedRatingReplay> Read()
    {
        var result = new Dictionary<string, ImportedRatingReplay>(StringComparer.Ordinal);
        using var file = StoredFile.OpenReadIfPresent(path);
        if (file == null)
            return result;
        if (file.Length > MaxBytes)
            throw new InvalidDataException("Rating history exceeds 16 MiB.");
        byte[] data = new byte[checked((int)file.Length)];
        file.ReadExactly(data);
        PlayerRatingHistoryDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<PlayerRatingHistoryDocument>(data, ReadOptions);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("Rating history could not be read; the original file was preserved.", e);
        }
        if (document?.SchemaVersion != 1 || document.Replays == null || document.Replays.Count > MaxReplays)
            throw new InvalidDataException("Unsupported rating history file.");
        foreach (var replay in document.Replays)
        {
            var frozen = ValidatedCopy(replay);
            if (!result.TryAdd(frozen.ReplaySha256, frozen))
                throw new InvalidDataException("Duplicate replay in rating history.");
        }
        return result;
    }

    static string Key(string tag)
    {
        if (!BattleTag.TryParse(tag, out var parsed))
            throw new InvalidDataException("Invalid rating identity.");
        return parsed!.Key;
    }

    static bool Hash(string? hash) => Digests.IsLowerSha256(hash);

    static bool Text(string? text, int limit = 120) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= limit && !text.Any(char.IsControl);

    static bool ValidPlayerCount(int rated, int skipped) => rated is >= 1 and <= 24 && skipped <= 24 - rated;

    static ImportedRatingReplay ValidatedCopy(ImportedRatingReplay r)
    {
        const string invalid = "Invalid rating history record.";
        if (r == null || !Hash(r.ReplaySha256) || !Hash(r.MapSha256))
            throw new InvalidDataException(invalid);
        if (!Text(r.Provider) || !Text(r.MapFamily) || !Text(r.MapVersion))
            throw new InvalidDataException(invalid);
        if (!Text(r.Schema) || !Text(r.Mode) || !Text(r.Season))
            throw new InvalidDataException(invalid);
        if (r.Provenance != "replay-startup-reported" || r.ReplaySavedUtc == default || r.ImportedUtc == default)
            throw new InvalidDataException(invalid);
        if (r.Players == null || r.Issues == null || !ValidPlayerCount(r.Players.Count, r.Issues.Count))
            throw new InvalidDataException(invalid);

        // Import accepts caller-owned lists. Check the copies that the store will retain.
        var players = r.Players.ToArray();
        var issues = r.Issues.ToArray();
        if (!ValidPlayerCount(players.Length, issues.Length))
            throw new InvalidDataException("Invalid rating history record.");
        HashSet<int> ids = [];
        HashSet<string> tags = new(StringComparer.Ordinal);
        foreach (var p in players)
            if (
                p == null
                || p.Elo < 0
                || p.GamesPlayed < 0
                || p.PlayerId is < 1 or > 255
                || !ids.Add(p.PlayerId)
                || !tags.Add(Key(p.BattleTag))
            )
                throw new InvalidDataException("Invalid or duplicate rating history player.");
        foreach (var issue in issues)
            if (
                issue == null
                || !Text(issue.Reason, 400)
                || issue.PlayerId is < 1 or > 255
                || !ids.Add(issue.PlayerId)
                || !tags.Add(Key(issue.BattleTag))
            )
                throw new InvalidDataException("Invalid or duplicate skipped player.");
        return r with { Players = Array.AsReadOnly(players), Issues = Array.AsReadOnly(issues) };
    }
}
