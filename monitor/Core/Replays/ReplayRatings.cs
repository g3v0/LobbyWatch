using Wc3.SimpleApi;

namespace LobbyWatch.Replays;

public sealed record LegionSaveStats(
    [property: System.Text.Json.Serialization.JsonRequired] int GamesPlayed,
    [property: System.Text.Json.Serialization.JsonRequired] int Wins,
    [property: System.Text.Json.Serialization.JsonRequired] int Losses,
    [property: System.Text.Json.Serialization.JsonRequired] int GamesLeftEarly,
    [property: System.Text.Json.Serialization.JsonRequired] int Elo,
    [property: System.Text.Json.Serialization.JsonRequired] int WinStreak,
    [property: System.Text.Json.Serialization.JsonRequired] int HighestWinStreak,
    [property: System.Text.Json.Serialization.JsonRequired] int MvpCount
);

public sealed record RatingObservation(
    BattleTag Player,
    string Provider,
    string MapFamily,
    string Schema,
    string MapSha256,
    string Mode,
    string Season,
    decimal Value,
    DateTimeOffset ObservedUtc,
    string ReplaySha256,
    int GamesPlayed,
    string MapVersion,
    int ReplayPlayerId,
    string Provenance
);

public sealed record RatingImportIssue(int PlayerId, string BattleTag, string Reason);

public sealed record RatingReadResult(string Status, string Detail, IReadOnlyList<RatingObservation> Observations)
{
    public IReadOnlyList<RatingImportIssue> Issues { get; init; } = [];
}

public sealed record RatingReplayContext(
    ReplayInspection Replay,
    string? VerifiedMapSha256,
    IReadOnlyDictionary<int, BattleTag> VerifiedPlayers,
    DateTimeOffset ObservedUtc
);

/// <summary>Map-specific adapters consume framed evidence and explicitly verified
/// identities. Metadata binding is not authentication. They cannot change notes,
/// flags, map trust, or monitoring policy.</summary>
public interface IReplayRatingAdapter
{
    string Provider { get; }
    RatingReadResult Read(RatingReplayContext context);
}

public sealed partial class LegionTdReplayRatingAdapter : IReplayRatingAdapter
{
    internal const string ProviderId = "team-oze-legion-td";
    public string Provider => ProviderId;

    public RatingReadResult Read(RatingReplayContext context) =>
        new("Unsupported", "The replay archive is for inspection only. Use Matches for manual ELO recovery.", []);
}
