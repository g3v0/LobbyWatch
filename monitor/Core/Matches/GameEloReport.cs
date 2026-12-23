using LobbyWatch.Replays;
using Wc3.SimpleApi;

namespace LobbyWatch;

// Serialized values are append-only. Unknown is deliberately distinct from a failed read.
public enum BoardCaptureStatus
{
    Unknown,
    Polled,
    UnsupportedBuild,
    MonitoringDisabled,
    ReadFailed,
    Captured,
    Unidentified,
}

public enum RecoveryStatus
{
    None,
    NoPair,
    InvalidPair,
    Unsupported,
    MissingFile,
    DifferentFile,
    Unavailable,
    Rejected,
    Conflict,
    Cancelled,
}

public enum ReplayAvailability
{
    Unknown,
    Linked,
    Unmatched,
    Ambiguous,
    MissingFile,
    Replaced,
}

public enum PlayerColumnStatus
{
    Unknown,
    Matched,
    Unidentified,
}

public enum EloOrigin
{
    Missing,
    BoardEnding,
    OwnerSave,
    BoardDisplay,
    OnlineOpening,
    PreservedOpening,
    Archive,
}

public enum EloGap
{
    None,
    NoHistory,
    Unknown,
    NoBoard,
    UnsupportedBuild,
    MonitoringDisabled,
    ReadFailed,
    NoEloRow,
    EmptyCell,
    InvalidCell,
    Identity,
    Ambiguous,
    Held,
    Excluded,
    NoReplay,
    NoOpening,
    PendingConversion,
}

/// <summary>One game's evidence. No cumulative counters are borrowed from a different game.</summary>
public sealed record GameEloReport(string MatchId, string BattleTag, DateTimeOffset SavedUtc)
{
    public DateTimeOffset ObservedUtc { get; init; } = SavedUtc;
    public int? Elo { get; init; }
    public int? OpeningElo { get; init; }
    public bool Online { get; init; }
    public int? StartingElo { get; init; }
    public int? DisplayedElo { get; init; }
    public int? EndingElo { get; init; }
    public int? SavedEnding { get; init; }
    public int? Change { get; init; }
    public int? GamesPlayed { get; init; }
    public int? Wins { get; init; }
    public int? Leaves { get; init; }
    public EloOrigin Origin { get; init; }
    public EloGap Gap { get; init; }
    public RecoveryStatus Recovery { get; init; }
    public bool RecoveryAvailable { get; init; }
    public bool Conflict { get; init; }
    public bool Eligible => Gap is not (EloGap.Excluded or EloGap.Held or EloGap.Ambiguous or EloGap.NoHistory);
    public string Source { get; init; } = "";
    public string FallbackReason { get; init; } = "";
    public BoardCaptureStatus Capture { get; init; }
    public bool ReplayLinked { get; init; }
    public PlayerColumnStatus Column { get; init; }
    public ReplayAvailability Replay { get; init; }
    public string Number => Elo?.ToString() ?? "—";
    public string Compact => Elo.HasValue && Change.HasValue ? $"{Elo} ({Change:+0;-0;0})" : Number;
    public string Formatted =>
        Gap == EloGap.Excluded ? "Ignored"
        : !Conflict && StartingElo.HasValue && EndingElo.HasValue ? $"{StartingElo} → {Compact}"
        : Compact;
    public string Details =>
        string.Join(
            "\n",
            new[]
            {
                Source,
                Elo is int value
                    ? $"Selected ELO {value} · {Origin switch
        {
            EloOrigin.OwnerSave => "historical ending save",
            EloOrigin.BoardEnding => "confirmed scoreboard ending",
            EloOrigin.BoardDisplay => "displayed scoreboard value",
            EloOrigin.Archive => "linked archive",
            EloOrigin.OnlineOpening => "Worker-verified opening",
            _ => "preserved opening"
        }}"
                    : "",
                GamesPlayed is int games
                    ? $"Reported at replay start\nGames: {games}"
                        + (Wins.HasValue && Leaves.HasValue ? $"   Wins: {Wins}   Leaves: {Leaves}" : "")
                    : "",
                RecoveryAvailable ? "Manual recovery can check the saved replay for starting ELO." : "",
                FallbackReason,
            }.Where(t => t.Length > 0)
        );
    public string Help =>
        SavedUtc == default
            ? Details
            : $"{(Elo.HasValue ? "Game ELO recorded" : "Game")} {SavedUtc.ToLocalTime():g}. {Details}";

    internal static GameEloReport Missing(string tag, EloGap gap, string reason) =>
        new("", tag, default) { Gap = gap, Source = reason };

    static (EloGap, string) BoardGap(LegionScoreboard? board, LegionScoreboardRow? row, BoardCaptureStatus status)
    {
        if (board == null)
            return status switch
            {
                BoardCaptureStatus.Unidentified => (
                    EloGap.Identity,
                    "No scoreboard column could be uniquely linked to this player."
                ),
                BoardCaptureStatus.Polled => (
                    EloGap.NoBoard,
                    "No final scoreboard was captured before the game ended."
                ),
                BoardCaptureStatus.UnsupportedBuild => (
                    EloGap.UnsupportedBuild,
                    "Scoreboard capture does not support this Warcraft build."
                ),
                BoardCaptureStatus.MonitoringDisabled => (
                    EloGap.MonitoringDisabled,
                    "Monitoring was disabled during this game."
                ),
                BoardCaptureStatus.ReadFailed => (
                    EloGap.ReadFailed,
                    "The final scoreboard could not be read reliably."
                ),
                _ => (EloGap.Unknown, "No scoreboard was saved. The capture reason was not recorded."),
            };
        if (
            board.Table is { } table
            && !table.Cells.Any(r => r[0].Trim().TrimEnd(':').Equals("ELO", StringComparison.OrdinalIgnoreCase))
        )
            return (EloGap.NoEloRow, "The captured scoreboard has no ELO row.");
        if (row == null)
            return (EloGap.Identity, "No scoreboard column could be uniquely linked to this player.");
        if (board.Table == null)
            return (EloGap.Unknown, "The original ELO cell was not recorded.");
        var cell = board.PlayerField(row.Name, "ELO");
        if (
            row.BoardName == null
            || board.Table.Cells[0].Count(n => n.Equals(row.BoardName, StringComparison.OrdinalIgnoreCase)) != 1
        )
            return (EloGap.Identity, "No unique scoreboard column was recorded for this player.");
        return string.IsNullOrWhiteSpace(cell) || cell.Equals("N/A", StringComparison.OrdinalIgnoreCase)
            ? (EloGap.EmptyCell, "The player's ELO cell was empty or N/A.")
            : (EloGap.InvalidCell, "The player's ELO cell used an unsupported format.");
    }

    internal static GameEloReport Resolve(
        string id,
        string tag,
        DateTimeOffset when,
        MatchPlayer? player,
        LegionScoreboard? board,
        LegionScoreboardRow? row,
        int? savedEnd,
        BoardCaptureStatus status,
        bool hasReplay,
        bool recoverable,
        EloGap blocked = EloGap.None,
        string reason = "",
        int? savedStart = null
    )
    {
        var legacy = player?.ReportedElo == null ? player?.LegacyStartup : null;
        int? opening = player?.ReportedElo ?? legacy?.Elo ?? savedStart;
        int? end = row?.ResultingElo ?? savedEnd;
        int? displayed = row?.DisplayedElo;
        int? value = end ?? displayed ?? opening;
        var origin =
            row?.ResultingElo != null ? EloOrigin.BoardEnding
            : savedEnd != null ? EloOrigin.OwnerSave
            : displayed != null ? EloOrigin.BoardDisplay
            : opening == null ? EloOrigin.Missing
            : legacy != null ? EloOrigin.Archive
            : player?.RemoteStartupVerified == true ? EloOrigin.OnlineOpening
            : EloOrigin.PreservedOpening;
        List<string> facts = [];
        if (blocked != EloGap.None)
            facts.Add(reason);
        if (row?.Change != null)
        {
            string detail = row.StartingElo.HasValue ? $"Starting ELO {row.StartingElo}, " : "";
            if (displayed.HasValue)
                detail += $"Displayed ELO {displayed}, ";
            facts.Add(
                $"{LegionScoreboard.Source}. {detail}change {row.Change:+0;-0;0}."
                    + (
                        row.ResultingElo is int final ? $" Resulting ELO {final}."
                        : end == null ? " Ending ELO unconfirmed."
                        : ""
                    )
            );
        }
        if (savedEnd.HasValue)
            facts.Add($"Ending ELO {savedEnd} from the player's save.");
        if (opening.HasValue)
        {
            string source =
                legacy != null ? "a linked Replay ELO import"
                : player?.RemoteStartupVerified == true ? "the online decoder"
                : savedStart != null ? "the earlier owner save"
                : player?.MigratedStartup == true ? "preserved Personal history"
                : "this replay";
            facts.Add($"Starting ELO from {source}. Opening value {opening}.");
        }
        bool conflict =
            (opening.HasValue && row?.Change != null && row.WithOpening(opening).StartingElo != opening)
            || (savedEnd.HasValue && row?.ResultingElo is int boardEnd && savedEnd != boardEnd)
            || (player?.Recovery == RecoveryStatus.Conflict);
        if (conflict)
            facts.Add("The observations disagree. The original readings have been retained.");
        var gap = blocked;
        if (row?.Change == null && (value == null || board != null || status != BoardCaptureStatus.Unknown))
        {
            var (cause, detail) = BoardGap(board, row, status);
            facts.Add(detail);
            if (gap == EloGap.None && value == null)
                gap = cause;
        }
        if (value == null)
        {
            if (player?.PendingConversion == true)
            {
                facts.Add("An earlier Personal reading is preserved and requires offline conversion.");
                if (gap == EloGap.Unknown)
                    gap = EloGap.PendingConversion;
            }
            if (!hasReplay)
                facts.Add("No matching saved replay was found.");
            else if (!recoverable && player?.StartupEloIssue.Length is not > 0 && player?.PendingConversion != true)
                facts.Add("This replay cannot provide a supported Legion opening.");
        }
        if (player?.StartupEloIssue is { Length: > 0 } issue)
            facts.Add(issue);
        if (player is { LegacyStartup: { } linked, ReportedElo: int stronger })
        {
            facts.Add($"Linked archive opening {linked.Elo} from {linked.GamesPlayed} games.");
            if (stronger != linked.Elo && !conflict)
            {
                conflict = true;
                facts.Add("The linked opening disagrees with the verified replay.");
            }
        }
        return new(id, tag, when)
        {
            ObservedUtc = origin is EloOrigin.BoardDisplay or EloOrigin.BoardEnding ? board?.CapturedUtc ?? when : when,
            Column =
                row != null ? PlayerColumnStatus.Matched
                : board != null || status == BoardCaptureStatus.Unidentified ? PlayerColumnStatus.Unidentified
                : PlayerColumnStatus.Unknown,
            Replay = !hasReplay
                ? ReplayAvailability.Unmatched
                : player?.Recovery switch
                {
                    RecoveryStatus.MissingFile => ReplayAvailability.MissingFile,
                    RecoveryStatus.DifferentFile => ReplayAvailability.Replaced,
                    _ => ReplayAvailability.Linked,
                },
            ReplayLinked = hasReplay,
            Capture = board != null ? BoardCaptureStatus.Captured : status,
            Elo = blocked == EloGap.Excluded ? null : value,
            Origin = origin,
            Gap = gap,
            OpeningElo = opening,
            Online = player?.RemoteStartupVerified == true,
            StartingElo = opening ?? row?.StartingElo,
            EndingElo = end,
            SavedEnding = savedEnd,
            DisplayedElo = displayed,
            Change = row?.Change,
            Source = string.Join("\n", facts),
            GamesPlayed = player?.ReportedGames ?? legacy?.GamesPlayed,
            Wins = player?.ReportedWins,
            Leaves = player?.ReportedLeaves,
            Recovery = player?.Recovery ?? RecoveryStatus.None,
            Conflict = conflict,
            RecoveryAvailable =
                recoverable
                && blocked != EloGap.Excluded
                && player?.RemoteStartupVerified != true
                && player is not { MigratedStartup: true, ReportedGames: not null }
                && player?.Recovery
                    is not (
                        RecoveryStatus.NoPair
                        or RecoveryStatus.InvalidPair
                        or RecoveryStatus.Unsupported
                        or RecoveryStatus.MissingFile
                        or RecoveryStatus.DifferentFile
                    ),
        };
    }
}
