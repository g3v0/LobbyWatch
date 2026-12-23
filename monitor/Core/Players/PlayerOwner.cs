using Wc3.SimpleApi;

namespace LobbyWatch;

public readonly record struct PlayerOwner(BattleTag? Identity)
{
    public static PlayerOwner Resolve(IEnumerable<LobbyPlayer>? roster, string? configured)
    {
        var self = roster?.FirstOrDefault(p => p.IsSelf);
        if (self != null)
            return new(self.Identity);
        BattleTag.TryParse(configured, out var tag);
        return new(tag);
    }

    public bool IsOwner(BattleTag? player, bool isSelf = false) =>
        isSelf || player != null && player.Key == Identity?.Key;

    public bool ExactSearch(string query) => BattleTag.TryParse(query.Trim(), out var tag) && IsOwner(tag);
}
