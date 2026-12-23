using System.Globalization;
using LobbyWatch.Replays;
using Wc3.SimpleApi;

namespace LobbyWatch;

internal sealed record StartupPair(int PlayerId, BattleTag Player, string Code, int Games);

internal sealed record LegionStartupPairs(
    IReadOnlyList<StartupPair> Pairs,
    IReadOnlyList<RatingImportIssue> Issues,
    string UnavailableReason = ""
)
{
    internal const string MissingSave = "The replay contains no startup save for this player.";
    internal const string EmptyPair =
        "Both startup records contain -1. There are no starting stats to recover for this player.";

    static LegionStartupPairs Unavailable(string reason) => new([], [], reason);

    internal static bool TryDecimal(string text, out int value)
    {
        value = 0;
        return text.Length is >= 1 and <= 10
            && (text.Length == 1 || text[0] != '0')
            && text.All(char.IsAsciiDigit)
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    internal static LegionStartupPairs Read(RatingReplayContext context)
    {
        var replay = context.Replay;
        if (replay.GameVersion != 10200 || replay.Build != 7003 || !replay.Post202)
            return Unavailable("LobbyWatch cannot read starting ELO from this replay version.");
        if (!replay.FrameComplete || replay.UnknownActions.Count != 0)
            return Unavailable("LobbyWatch could not read all actions in the replay.");
        if (
            replay.Players.Count is < 1 or > 24
            || replay.Syncs.Count > 256
            || replay.Sha256.Length != 64
            || !replay.Sha256.All(char.IsAsciiHexDigit)
            || context.ObservedUtc == default
        )
            return Unavailable("Replay evidence is outside supported bounds.");
        var players = replay.Players;
        if (
            players.Select(p => p.PlayerId).Distinct().Count() != players.Count
            || players.Select(p => p.Identity.Key).Distinct().Count() != players.Count
            || players.Any(p =>
                p.PlayerId is < 1 or > 255
                || !context.VerifiedPlayers.TryGetValue(p.PlayerId, out var identity)
                || identity.Key != p.Identity.Key
            )
            || replay.Syncs.Any(s => !players.Any(p => p.PlayerId == s.PlayerId))
        )
            return Unavailable("Replay player identities are incomplete or ambiguous.");
        List<StartupPair> pairs = [];
        List<RatingImportIssue> issues = [];
        foreach (var player in players)
        {
            var original = replay.Syncs.Where(s => s.PlayerId == player.PlayerId && s.Prefix == "SyncCode").ToArray();
            var combined = replay.Syncs.Where(s => s.PlayerId == player.PlayerId && s.Prefix == "SyncCode2").ToArray();
            try
            {
                if (original.Length == 0 && combined.Length == 0)
                    throw new InvalidDataException(MissingSave);
                if (original.Length != 1 || combined.Length != 1)
                    throw new InvalidDataException(
                        "The player's paired startup save records are incomplete or repeated."
                    );
                var a = original[0];
                var b = combined[0];
                if (
                    a.Milliseconds is < 0 or > 120000
                    || b.Milliseconds is < 0 or > 120000
                    || Math.Abs(a.Milliseconds - b.Milliseconds) > 1000
                )
                    throw new InvalidDataException(
                        "The player's save records were outside the expected startup timing."
                    );
                // Some players send the same placeholder on both channels. It has
                // neither a code nor a games count and must never be submitted.
                if (a.Data == "-1" && b.Data == "-1")
                    throw new InvalidDataException(EmptyPair);
                int split = b.Data.IndexOf('-');
                if (
                    split is < 1 or > 10
                    || !TryDecimal(b.Data[..split], out int games)
                    || b.Data[(split + 1)..] != a.Data
                )
                    throw new InvalidDataException("The player's paired startup save records disagree.");
                if (a.Data.Length is < 1 or > 256 || a.Data.Any(c => c is < '!' or > '~'))
                    throw new InvalidDataException("Unsupported save-code characters or length.");
                pairs.Add(new(player.PlayerId, player.Identity, a.Data, games));
            }
            catch (InvalidDataException e)
            {
                issues.Add(new(player.PlayerId, player.Identity.Display, e.Message));
            }
        }
        return new(pairs.AsReadOnly(), issues.AsReadOnly());
    }
}
