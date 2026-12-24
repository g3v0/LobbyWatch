using Wc3.SimpleApi;

namespace LobbyWatch;

public enum MatchResultKind
{
    Unknown,
    TeamWin,
    Draw,
    Excluded,
}

/// <summary>
/// What is known about the map file a game was played on, and so what the game
/// is allowed to do. <c>Official</c> and <c>Accepted</c> games are treated
/// normally. An <c>Unreviewed</c> game keeps its result but is not counted
/// (no win or loss, no local skill change) until the file is recognised or
/// accepted. A <c>Cheat</c> game is discarded: no result, no win or loss.
/// <c>NotTracked</c> is a map LobbyWatch keeps no records for at all. The standing
/// comes from the file's identity only, never from what happened in the game.
/// </summary>
public enum MapStanding
{
    NotTracked,
    Official,
    Accepted,
    Unreviewed,
    Cheat,
}

public sealed record MapVerdict(MapStanding Standing, string Reason)
{
    public static readonly MapVerdict NotTracked = new(MapStanding.NotTracked, "");
    public const string Discarded = " The result of this game is discarded.";
}

/// <summary>What the map catalog says about an advertised SHA-1: publisher lists, trusted entries, known cheats and saved scans.</summary>
public enum MapKnowledge
{
    Unknown,
    Trusted,
    Cheat,
}

public sealed record MapFacts(MapKnowledge Knowledge, string Label);

/// <summary>The user's decision about one map file, by advertised SHA-1. It outranks every other source.</summary>
public sealed record MapReview(string Sha1, bool Cheat, DateTimeOffset ChangedUtc);

/// <summary>An exact link to an older Personal import. These two values cannot establish a result.</summary>
public sealed record LegacyStartup(
    [property: System.Text.Json.Serialization.JsonRequired] int Elo,
    [property: System.Text.Json.Serialization.JsonRequired] int GamesPlayed
);

public sealed record MatchPlayer(
    string BattleTag,
    int PlayerId,
    int Team,
    int Color,
    int? ReportedElo,
    int? ReportedGames,
    int? ReportedWins,
    int? ReportedLeaves,
    bool LeftEarly
)
{
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
    public int? Slot { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
    public LegacyStartup? LegacyStartup { get; init; }
    public bool RemoteStartupVerified { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault
    )]
    public RecoveryStatus Recovery { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault
    )]
    public bool MigratedStartup { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal bool PendingConversion { get; init; }
    public string StartupEloIssue { get; init; } = "";
    public long? LeftAtMilliseconds { get; init; }
    public bool DisconnectReported { get; init; }
}

public sealed record RecordedMatch(
    string Id,
    string ReplaySha256,
    string FileName,
    DateTimeOffset SavedUtc,
    DateTimeOffset ImportedUtc,
    string MapName,
    string MapSha1,
    string Pool,
    string CounterProfile,
    long DurationMilliseconds,
    bool TeamsReliable,
    string TeamEvidence,
    IReadOnlyList<MatchPlayer> Players,
    int? ExplicitWinnerTeam,
    string OutcomeEvidence
)
{
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
    public IReadOnlyList<OpenPlayerSlot>? OpenSlots { get; init; }
    public LegionFinalSave? FinalSave { get; init; }
    public string MapFile { get; init; } = "";
    public string LobbyName { get; init; } = "";
    public string Host { get; init; } = "";
    public int ReplayEvidenceVersion { get; init; }
    public int RemoteStartupVersion { get; init; }
    public string InterruptionReason { get; init; } = "";
    public bool ExplicitDraw { get; init; }
    public bool ConflictingOutcomeEvidence { get; init; }

    /// <summary>One rating across versions of the same map; per-version figures use <see cref="Pool"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Family => Replays.LegionReplayMaps.IsLegion(this) ? Replays.LegionReplayMaps.Family : Pool;
}

public sealed record MatchDecision(string MatchId, MatchResultKind Result, int? WinnerTeam, DateTimeOffset ChangedUtc);

public sealed record PlayerSighting(string BattleTag, DateTimeOffset SeenUtc);

public enum MatchSourceKind
{
    Evidence,
    Unresolved,
    Conflict,
    OwnerReview,
}

internal readonly record struct MatchResultSource(string Label, MatchSourceKind Kind = MatchSourceKind.Evidence)
{
    public static readonly MatchResultSource Unresolved = new("Unresolved", MatchSourceKind.Unresolved);
    public static readonly MatchResultSource Conflict = new("Conflicting evidence", MatchSourceKind.Conflict);
    public static readonly MatchResultSource OwnerReview = new("Your review", MatchSourceKind.OwnerReview);

    // Existing callers can construct or copy a ResolvedMatch with a source label.
    public static MatchResultSource FromLabel(string label)
    {
        if (label == Unresolved.Label)
            return Unresolved;
        if (label == Conflict.Label)
            return Conflict;
        if (label == OwnerReview.Label)
            return OwnerReview;
        return new(label);
    }
}

public sealed record ResolvedMatch(
    RecordedMatch Match,
    MatchResultKind Result,
    int? WinnerTeam,
    string Source,
    string Detail
)
{
    readonly MatchResultSource origin = MatchResultSource.FromLabel(Source);

    internal ResolvedMatch(
        RecordedMatch match,
        MatchResultKind result,
        int? winnerTeam,
        MatchResultSource origin,
        string detail
    )
        : this(match, result, winnerTeam, origin.Label, detail) => this.origin = origin;

    public string Source
    {
        get => origin.Label;
        init => origin = MatchResultSource.FromLabel(value);
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public MatchSourceKind SourceKind => origin.Kind;
    public LegionLiveResult? LiveResult { get; init; }
    public LegionScoreboard? Scoreboard { get; init; }

    public LegionScoreboardRow? ScoreboardFor(MatchPlayer player) =>
        Scoreboard?.For(player)?.WithOpening(player.ReportedElo);

    public long? DepartureMilliseconds(MatchPlayer player) =>
        ScoreboardFor(player)?.LeftAtSeconds * 1000L
        ?? (player.LeftEarly || player.DisconnectReported ? player.LeftAtMilliseconds : null);

    public int? ReportedEndElo(MatchPlayer player)
    {
        return ScoreboardFor(player)?.ResultingElo ?? SavedEndElo(player);
    }

    internal int? SavedEndElo(MatchPlayer player)
    {
        if (
            Counted
            && LiveResult is { } live
            && live.WinnerTeam == WinnerTeam
            && MatchLedger.Key(live.Receipt.OwnBattleTag) == MatchLedger.Key(player.BattleTag)
        )
            return live.Stats.Elo;
        if (
            EndingCounters is { } ending
            && MatchLedger.Key(Match.FinalSave!.BattleTag) == MatchLedger.Key(player.BattleTag)
        )
            return ending.Stats.Elo;
        return null;
    }

    public (Replays.LegionSaveStats Stats, int? Winner, bool Left)? EndingCounters { get; init; }
    public string TeamResult
    {
        get
        {
            if (WinnerTeam is not int winner)
                return "Unresolved";
            if (Replays.LegionReplayMaps.IsLegion(Match))
                return winner == 0 ? "West won" : "East won";
            return $"Team {winner + 1} won";
        }
    }
    public MapVerdict Map { get; init; } = MapVerdict.NotTracked;
    public bool ShortRecording { get; init; }

    /// <summary>The result is known, but the map file is not, so it moves no rating yet.</summary>
    public bool HeldForMapReview => Map.Standing == MapStanding.Unreviewed;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IgnoredDraw =>
        Result == MatchResultKind.Excluded
        && Source == "Ignored replay"
        && (Match.ExplicitDraw || Scoreboard?.TeamOutcome(Match)?.Kind == MatchResultKind.Draw);
    public bool Counted => Match.TeamsReliable && Result == MatchResultKind.TeamWin && !HeldForMapReview;

    // An increased save counter documents a departure only for its owner.
    bool SaveRecordsLeave(MatchPlayer player) =>
        EndingCounters?.Left == true
        && Match.FinalSave is { } save
        && MatchLedger.Key(save.BattleTag) == MatchLedger.Key(player.BattleTag);

    public bool LeftEarly(MatchPlayer player) =>
        player.LeftEarly || SaveRecordsLeave(player) || ScoreboardFor(player)?.LeftAtSeconds != null;

    public bool OwnLeaveLoss(MatchPlayer player) =>
        SaveRecordsLeave(player)
        && Match.TeamsReliable
        && !HeldForMapReview
        && Result != MatchResultKind.Excluded
        && SourceKind != MatchSourceKind.Conflict;

    public bool OwnLeaveOnly => !Counted && Match.Players.Any(OwnLeaveLoss);
    bool UsesPersonalResult =>
        Result != MatchResultKind.Excluded
        && SourceKind != MatchSourceKind.Conflict
        && (
            SourceKind != MatchSourceKind.OwnerReview
            || Result == MatchResultKind.TeamWin && Scoreboard?.TeamOutcome(Match)?.Winner == WinnerTeam
        );

    public bool CountsPersonal(MatchPlayer player) => PlayerMatchResult.IsWinOrLoss(RecordResultFor(player));

    public bool CountsAnyPersonal => Counted || Match.Players.Any(CountsPersonal);

    // A summary records a known team draw even while map review holds the W/L record.
    // A draw reported only for this player requires a map that is not held for review.
    internal string? RecordResultFor(MatchPlayer player)
    {
        string result = ResultFor(player);
        if (result == PlayerMatchResult.Draw)
            return Result == MatchResultKind.Draw || !HeldForMapReview ? result : null;
        return Match.TeamsReliable && !HeldForMapReview && PlayerMatchResult.IsWinOrLoss(result) ? result : null;
    }

    public string ResultFor(MatchPlayer player)
    {
        if (Result == MatchResultKind.Draw)
        {
            // Legion can label every column Draw, even for someone who left before the vote.
            if (LeftEarly(player))
                return PlayerMatchResult.Loss;
            if (
                UsesPersonalResult
                && ScoreboardFor(player)?.Result == PlayerMatchResult.Loss
                && Scoreboard!.Rows.All(r => r.Result != PlayerMatchResult.Win)
            )
                return PlayerMatchResult.Loss;
            return PlayerMatchResult.Draw;
        }
        if (UsesPersonalResult && ScoreboardFor(player) is { } row && PlayerMatchResult.IsKnown(row.Result))
            return row.PersonalResult;
        return OwnLeaveLoss(player) || Counted && LeftEarly(player) ? PlayerMatchResult.Loss : ResultFor(player.Team);
    }

    public string ResultFor(int team) =>
        Result switch
        {
            MatchResultKind.TeamWin => WinnerTeam == team ? PlayerMatchResult.Win : PlayerMatchResult.Loss,
            MatchResultKind.Draw => PlayerMatchResult.Draw,
            MatchResultKind.Excluded => PlayerMatchResult.Ignored,
            _ => PlayerMatchResult.Unresolved,
        };
}

public sealed record LocalRatingPoint(
    string MatchId,
    string BattleTag,
    string Pool,
    DateTimeOffset SavedUtc,
    double Before,
    double After,
    string Result
);

public sealed record PlayerMatchSummary(
    string BattleTag,
    string Pool,
    int Seen,
    int Wins,
    int Losses,
    int Draws,
    int Unresolved,
    double? Rating,
    DateTimeOffset? LastSeenUtc,
    int Together,
    int TogetherWins,
    int TogetherLosses,
    int TogetherDraws,
    int Opposed,
    int AgainstWins,
    int AgainstLosses,
    int AgainstDraws,
    int MyOtherWins,
    int MyOtherLosses
)
{
    public int RatedGames => Wins + Losses;
    public string CompactRecord =>
        RatedGames + Draws == 0 ? "" : $"{Wins}W {Losses}L" + (Draws == 0 ? "" : $" {Draws}D");
    public double? WinRate => Wins + Losses == 0 ? null : 100.0 * Wins / (Wins + Losses);
    public int EarlyExits { get; init; }
    public int DisconnectRecords { get; init; }
    public int ConflictingResults { get; init; }
    public int UnconfirmedTeams { get; init; }
    public int AwaitingMapReview { get; init; }
    public int MissingResults => Unresolved - ConflictingResults - UnconfirmedTeams - AwaitingMapReview;
}

public sealed class ReplayHistorySettings
{
    public string Folder { get; set; } = "";
    public string OwnBattleTag { get; set; } = "";
    public bool AutoImport { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
    public DateTimeOffset? ImportSinceUtc { get; set; }

    // Retired option, kept only for compatibility. The evidence rules apply to
    // real two-team matches regardless of this old opt-in value.
    public bool CountInferredResults => false;
    public int RecentCount { get; set; } = 50;

    public ReplayHistorySettings Normalize()
    {
        Folder = (Folder ?? "").Trim();
        OwnBattleTag = (OwnBattleTag ?? "").Trim();
        if (Folder.Length > 2000)
        {
            Folder = "";
            AutoImport = false;
        }
        if (OwnBattleTag.Length > 80 || (OwnBattleTag.Length > 0 && !BattleTag.TryParse(OwnBattleTag, out _)))
            OwnBattleTag = "";
        RecentCount = Math.Clamp(RecentCount, 1, 500);
        return this;
    }

    public ReplayHistorySettings DeepClone() =>
        new ReplayHistorySettings
        {
            Folder = Folder,
            OwnBattleTag = OwnBattleTag,
            AutoImport = AutoImport,
            RecentCount = RecentCount,
            ImportSinceUtc = ImportSinceUtc,
        }.Normalize();
}
