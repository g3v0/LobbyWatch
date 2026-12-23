using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Wc3.SimpleApi;

/// <summary>A full BattleTag, never a display nickname or a session player ID.</summary>
public sealed record BattleTag
{
    public string Display { get; }
    public string Key { get; }

    private BattleTag(string display)
    {
        Display = display;
        Key = "battlenet:" + display.ToUpperInvariant();
    }

    public bool Equals(BattleTag? other) => other is not null && Key == other.Key;

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);

    public static bool TryParse(string? text, out BattleTag? tag)
    {
        tag = null;
        if (text is null || text.Length is < 4 or > 80 || text != text.Trim())
            return false;
        int split = text.IndexOf('#');
        if (split is < 1 or > 48 || text.LastIndexOf('#') != split)
            return false;
        var number = text.AsSpan(split + 1);
        if (number.Length is < 2 or > 12 || number.ContainsAnyExceptInRange('0', '9'))
            return false;
        // Do not normalize Unicode compatibility characters or strip a discriminator.
        // EnumerateRunes yields the replacement character for an unpaired surrogate.
        foreach (var rune in text.EnumerateRunes())
            if (
                rune == Rune.ReplacementChar
                || Rune.IsWhiteSpace(rune)
                || Rune.GetUnicodeCategory(rune)
                    is UnicodeCategory.Control
                        or UnicodeCategory.Format
                        or UnicodeCategory.OtherNotAssigned
            )
                return false;
        tag = new(text);
        return true;
    }

    public override string ToString() => Display;
}

/// <summary>Canonical equivalence for displayed nicknames and searches only. Account keys keep the original spelling.</summary>
public static class PlayerName
{
    public static bool MatchesSearch(string name, string query) =>
        Canonical(name).Contains(Canonical(query), StringComparison.OrdinalIgnoreCase);

    public static bool SameNickname(string first, string second) =>
        string.Equals(Canonical(first), Canonical(second), StringComparison.OrdinalIgnoreCase);

    static string Canonical(string value)
    {
        if (Ascii.IsValid(value))
            return value;
        try
        {
            return value.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return value;
        } // A partial character while typing.
    }
}

public sealed record LobbyPlayer(
    int Slot,
    int PlayerId,
    int Team,
    string Name,
    BattleTag? Identity,
    bool IsSelf,
    bool IsObserver,
    string Region,
    string Gateway
)
{
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
    public int? ColorIndex { get; init; }
}

/// <summary>An explicitly open playable seat. Never a participant or an account.</summary>
public readonly record struct OpenPlayerSlot(
    [property: System.Text.Json.Serialization.JsonRequired] int Slot,
    [property: System.Text.Json.Serialization.JsonRequired] int Team
)
{
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
    public int? ColorIndex { get; init; }
}

/// <summary>Stateless, bounded decoding of human players in a full server lobby snapshot.
/// Duplicate slots invalidate the snapshot; duplicate account identities remain unbound.</summary>
public static class LobbyPlayers
{
    public static bool TryParse(string json, out IReadOnlyList<LobbyPlayer> players) =>
        TryParse(json, out players, out _);

    public static bool TryParse(
        string json,
        out IReadOnlyList<LobbyPlayer> players,
        out IReadOnlyList<OpenPlayerSlot> openSlots
    )
    {
        players = Array.Empty<LobbyPlayer>();
        openSlots = [];
        if (json.Length > 2 * 1024 * 1024)
            return false;
        try
        {
            using var document = JsonDocument.Parse(json, new() { MaxDepth = 32 });
            var root = document.RootElement;
            if (
                Text(root, "messageType") != "GameLobbySetup"
                || root.TryGetProperty("message", out _)
                || !root.TryGetProperty("payload", out var payload)
                || payload.ValueKind != JsonValueKind.Object
                || !payload.TryGetProperty("players", out var array)
                || array.ValueKind != JsonValueKind.Array
                || array.GetArrayLength() > 32
            )
                return false;
            List<LobbyPlayer> result = [];
            List<OpenPlayerSlot> open = [];
            HashSet<int> slots = [];
            foreach (var row in array.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object)
                    return false;
                int? slot = Number(row, "slot", 31),
                    status = Number(row, "slotStatus", 2),
                    type = Number(row, "slotType", 1);
                if (slot is null || status is null || type is null || !slots.Add(slot.Value))
                    return false;
                if (type != 0 || status == 1)
                    continue;
                if (status == 0)
                {
                    if (!Bool(row, "isObserver") && Number(row, "team", 23) is int side)
                        open.Add(new(slot.Value, side) { ColorIndex = Number(row, "color", 23) });
                    continue;
                }
                int? id = Number(row, "id", 255),
                    team = Number(row, "team", 32);
                if (id is null || team is null)
                    return false;
                string name = Text(row, "name", 80);
                BattleTag.TryParse(name, out var identity);
                // Unidentified/LAN slots must not gain a persistent account key
                // merely because their chosen display name resembles a BattleTag.
                if (Number(row, "gatewayId", int.MaxValue) is not > 0)
                    identity = null;
                result.Add(
                    new(
                        slot.Value,
                        id.Value,
                        team.Value,
                        SafeDisplay(name),
                        identity,
                        Bool(row, "isSelf"),
                        Bool(row, "isObserver"),
                        Text(row, "playerRegion", 64),
                        Text(row, "gatewayId", 64)
                    )
                    {
                        ColorIndex = Bool(row, "isObserver") ? null : Number(row, "color", 23),
                    }
                );
            }
            var duplicates = result
                .Where(p => p.Identity != null)
                .GroupBy(p => p.Identity!.Key)
                .Where(g => g.Count() != 1)
                .Select(g => g.Key)
                .ToHashSet(StringComparer.Ordinal);
            var duplicateIds = result
                .GroupBy(p => p.PlayerId)
                .Where(g => g.Count() != 1)
                .Select(g => g.Key)
                .ToHashSet();
            players = Array.AsReadOnly(
                result
                    .Select(p =>
                        (p.Identity != null && duplicates.Contains(p.Identity.Key)) || duplicateIds.Contains(p.PlayerId)
                            ? p with
                            {
                                Identity = null,
                            }
                            : p
                    )
                    .OrderBy(p => p.Slot)
                    .ToArray()
            );
            openSlots = open.OrderBy(s => s.Slot).ToList().AsReadOnly();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        } // Invalid escaped surrogate in a JSON string.
        catch (ArgumentException)
        {
            return false;
        } // Invalid UTF-16 input.
    }

    static string SafeDisplay(string value)
    {
        var display = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
            if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format))
                display.Append(rune);
        return display.ToString();
    }

    static string Text(JsonElement item, string key, int limit = 128)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(key, out var value))
            return "";
        string text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()!,
            JsonValueKind.Number => value.GetRawText(),
            _ => "",
        };
        return text.Length <= limit ? text : "";
    }

    static int? Number(JsonElement row, string key, int maximum) =>
        row.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out int n)
        && n >= 0
        && n <= maximum
            ? n
            : null;

    static bool Bool(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
}
