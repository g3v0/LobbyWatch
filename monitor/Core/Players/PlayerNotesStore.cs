using System.Text.Json;
using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed record PlayerNote(string BattleTag, string Note, bool Avoid, DateTimeOffset UpdatedUtc, string Version)
{
    public int? PersonalRating { get; init; }
}

public sealed record PlayerNotesDocument(int SchemaVersion, IReadOnlyList<PlayerNote> Players);

/// <summary>Local user-authored notes only. Atomic replacement, bounded input, and
/// per-record optimistic concurrency keep another window/process from losing edits.</summary>
public sealed class PlayerNotesStore
{
    const int MaxBytes = 16 * 1024 * 1024,
        MaxPlayers = 10000;
    readonly object gate = new();
    readonly string path;
    Dictionary<string, PlayerNote> notes;
    IReadOnlyList<PlayerNote> orderedNotes;
    public long Revision { get; private set; } = 1;

    public PlayerNotesStore(string path)
    {
        this.path = Path.GetFullPath(path);
        notes = Read();
        orderedNotes = InDisplayOrder(notes);
    }

    public IReadOnlyList<PlayerNote> All()
    {
        lock (gate)
            return orderedNotes;
    }

    public PlayerNote? Find(BattleTag tag)
    {
        lock (gate)
            return notes.GetValueOrDefault(tag.Key);
    }

    public void Reload()
    {
        lock (gate)
        {
            var latest = Read();
            if (latest.Count == notes.Count && latest.All(pair => notes.GetValueOrDefault(pair.Key) == pair.Value))
                return;
            SetNotes(latest, InDisplayOrder(latest));
        }
    }

    static IReadOnlyList<PlayerNote> InDisplayOrder(Dictionary<string, PlayerNote> records) =>
        Array.AsReadOnly(records.Values.OrderBy(p => p.BattleTag, StringComparer.OrdinalIgnoreCase).ToArray());

    void SetNotes(Dictionary<string, PlayerNote> latest, IReadOnlyList<PlayerNote> ordered)
    {
        notes = latest;
        orderedNotes = ordered;
        Revision++;
    }

    public PlayerNote Save(BattleTag tag, string note, bool avoid, string? expectedVersion)
    {
        lock (gate)
            return SaveWithRating(tag, note, avoid, Find(tag)?.PersonalRating, expectedVersion);
    }

    public PlayerNote SaveWithRating(
        BattleTag tag,
        string note,
        bool avoid,
        int? personalRating,
        string? expectedVersion
    )
    {
        ValidateText(note);
        if (personalRating is < 1 or > 5)
            throw new InvalidDataException("Your rating must be 1 to 5, or unrated.");
        var next = new PlayerNote(tag.Display, note, avoid, DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N"))
        {
            PersonalRating = personalRating,
        };
        Mutate(tag, expectedVersion, next);
        return next;
    }

    public void Delete(BattleTag tag, string expectedVersion) => Mutate(tag, expectedVersion, null);

    void Mutate(BattleTag tag, string? expectedVersion, PlayerNote? next)
    {
        lock (gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Lock only during the transaction. Another app can read the previous
            // complete file; simultaneous writers fail visibly and can retry.
            using var writer = new FileStream(
                path + ".lock",
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None
            );
            var latest = Read();
            if (latest.GetValueOrDefault(tag.Key)?.Version != expectedVersion)
                throw new IOException("This player was edited elsewhere. Reload the saved notes before saving.");
            if (next == null)
                latest.Remove(tag.Key);
            else
                latest[tag.Key] = next;
            if (latest.Count > MaxPlayers)
                throw new InvalidDataException("The player notes limit is 10,000 records.");
            // Older apps must not silently overwrite personal ratings they cannot retain.
            var ordered = InDisplayOrder(latest);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new PlayerNotesDocument(2, ordered));
            if (bytes.Length > MaxBytes)
                throw new InvalidDataException("Player notes exceed 16 MiB.");
            StoredFile.WriteWithBackup(path, bytes);
            SetNotes(latest, ordered);
        }
    }

    static readonly JsonSerializerOptions ReadOptions = new() { MaxDepth = 8 };

    Dictionary<string, PlayerNote> Read()
    {
        var result = new Dictionary<string, PlayerNote>(StringComparer.Ordinal);
        using var stream = StoredFile.OpenReadIfPresent(path);
        if (stream == null)
            return result;
        if (stream.Length > MaxBytes)
            throw new InvalidDataException("Player notes exceed 16 MiB.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        PlayerNotesDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<PlayerNotesDocument>(bytes, ReadOptions);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("Player notes could not be read. The original file has been preserved.", e);
        }
        if (document?.SchemaVersion is not (1 or 2) || document.Players is null || document.Players.Count > MaxPlayers)
            throw new InvalidDataException("Unsupported player notes file.");
        foreach (var item in document.Players)
        {
            if (
                item == null
                || !BattleTag.TryParse(item.BattleTag, out var tag)
                || !Guid.TryParseExact(item.Version, "N", out _)
                || item.UpdatedUtc == default
            )
                throw new InvalidDataException("Invalid player note identity or version.");
            if (item.PersonalRating is < 1 or > 5)
                throw new InvalidDataException("Invalid personal player rating.");
            ValidateText(item.Note);
            if (!result.TryAdd(tag!.Key, item))
                throw new InvalidDataException("Duplicate BattleTag in player notes.");
        }
        return result;
    }

    static void ValidateText(string text)
    {
        if (text is null || text.Length > 4000 || text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            throw new InvalidDataException("Notes must contain at most 4,000 characters, without control characters.");
    }
}
