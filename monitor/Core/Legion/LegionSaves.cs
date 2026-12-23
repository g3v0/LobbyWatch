using LobbyWatch.Replays;
using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed record LegionSaveSnapshot(string Code, string Sha256, DateTimeOffset WrittenUtc)
{
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
    public LegionSaveStats? Historical { get; init; }

    internal void ValidateHistorical()
    {
        if (Historical is not { } stats)
            return;
        const string invalid = "Invalid historical counters.";
        if (Code != "" || stats.GamesPlayed < 0 || stats.Elo < 0)
            throw new InvalidDataException(invalid);

        if (stats.Wins < 0 || stats.Wins > stats.GamesPlayed || stats.Losses != stats.GamesPlayed - stats.Wins)
            throw new InvalidDataException(invalid);
        if (stats.GamesLeftEarly < 0 || stats.GamesLeftEarly > stats.GamesPlayed)
            throw new InvalidDataException(invalid);
        if (stats.MvpCount < 0 || stats.MvpCount > stats.GamesPlayed)
            throw new InvalidDataException(invalid);
        if (stats.WinStreak < 0 || stats.WinStreak > stats.HighestWinStreak || stats.HighestWinStreak > stats.Wins)
            throw new InvalidDataException(invalid);
    }
}

public sealed record LegionLiveReceipt(
    string Id,
    string MapSha256,
    string OwnBattleTag,
    IReadOnlyList<string> Players,
    DateTimeOffset StartedUtc,
    DateTimeOffset EndedUtc,
    DateTimeOffset SaveObservedUtc,
    LegionSaveSnapshot Before,
    LegionSaveSnapshot After
);

public sealed record LegionLiveResult(LegionLiveReceipt Receipt, int WinnerTeam, LegionSaveStats Stats);

public sealed record ObservedPlayerElo(string PlayerKey, int Before, int After);

public sealed record ObservedCounterResult(int? Winner, string? EarlyLeaverKey, ObservedPlayerElo? PlayerElo = null);

internal sealed record StartupCounters(int GamesPlayed, int Wins, int GamesLeftEarly, int Elo);

internal sealed record LegionStartupReading(
    IReadOnlyDictionary<int, StartupCounters> Players,
    IReadOnlyList<RatingImportIssue> Issues,
    string UnavailableReason = ""
)
{
    public static LegionStartupReading Unavailable(string reason = "") =>
        new(new Dictionary<int, StartupCounters>(), [], reason);
}

public sealed partial record LegionFinalSave(string BattleTag, LegionSaveSnapshot Snapshot)
{
    public (LegionSaveStats Stats, int? Winner, bool Left)? Compare(RecordedMatch match) =>
        LegionSaves.Compare(this, match);
}

public static partial class LegionSaves
{
    internal static (LegionSaveStats Stats, int? Winner, bool Left)? Compare(
        LegionFinalSave save,
        RecordedMatch match
    ) => save.CompareHistorical(match);

    internal static ObservedCounterResult? Winner(PostGameSession session, LegionLiveReceipt receipt) =>
        HistoricalEvidence.Winner(session, receipt);

    internal static LegionLiveResult? Bind(RecordedMatch match, LegionLiveReceipt receipt) =>
        HistoricalEvidence.Bind(match, receipt);

    internal static bool IsSha256(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    internal static ObservedCounterResult? AgreedCounters(
        PostGameSession session,
        IEnumerable<ObservedCounterResult> candidates
    )
    {
        ObservedCounterResult? agreed = null;
        foreach (var candidate in candidates)
        {
            agreed ??= candidate;
            if (agreed.Winner != candidate.Winner || agreed.EarlyLeaverKey != candidate.EarlyLeaverKey)
                return null;
            if (agreed.PlayerElo != null && agreed.PlayerElo != candidate.PlayerElo)
                agreed = agreed with { PlayerElo = null };
        }
        // Legion often reports no unanimous score-screen winner. Only a definite
        // score winner that disagrees with the saved result invalidates the receipt.
        return session.ScoreWinner is int scored && agreed?.Winner is int saved && scored != saved ? null : agreed;
    }

    public static void Validate(LegionLiveReceipt r)
    {
        const string invalid = "Invalid Legion live-save receipt.";
        if (r == null || !Digests.IsHex(r.Id, 32) || (r.MapSha256 != "" && !IsSha256(r.MapSha256)))
            throw new InvalidDataException(invalid);

        if (!BattleTag.TryParse(r.OwnBattleTag, out var me) || r.Players is not { Count: >= 2 and <= 8 })
            throw new InvalidDataException(invalid);
        if (r.Players.Any(player => !BattleTag.TryParse(player, out _)))
            throw new InvalidDataException(invalid);
        var roster = r.Players.Select(MatchLedger.Key).ToHashSet();
        if (roster.Count != r.Players.Count || !roster.Contains(me!.Key))
            throw new InvalidDataException(invalid);

        if (r.Before == null || r.After == null || r.Before.Sha256 == r.After.Sha256)
            throw new InvalidDataException(invalid);
        if (!Digests.IsLowerSha256(r.Before.Sha256) || !Digests.IsLowerSha256(r.After.Sha256))
            throw new InvalidDataException(invalid);

        if (r.StartedUtc == default || r.EndedUtc <= r.StartedUtc || r.EndedUtc - r.StartedUtc > TimeSpan.FromHours(8))
            throw new InvalidDataException(invalid);
        if (
            r.SaveObservedUtc < r.StartedUtc.AddMinutes(2)
            || r.SaveObservedUtc > r.EndedUtc
            || r.EndedUtc - r.SaveObservedUtc > TimeSpan.FromMinutes(2)
        )
            throw new InvalidDataException(invalid);
        if (
            r.Before.WrittenUtc > r.StartedUtc
            || r.After.WrittenUtc < r.StartedUtc
            || r.After.WrittenUtc > r.SaveObservedUtc
        )
            throw new InvalidDataException(invalid);

        if ((r.Before.Historical == null) != (r.After.Historical == null))
            throw new InvalidDataException("Incomplete historical receipt.");
        r.Before.ValidateHistorical();
        r.After.ValidateHistorical();
    }
}
