using System.Text.Json.Serialization;
using LobbyWatch.Replays;
using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed record LegionScoreboardRow(string Name, string Result, int? StartingElo, int? Change)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LeftAtSeconds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BoardName { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DisplayedElo { get; init; }

    [JsonIgnore]
    public int? ResultingElo =>
        StartingElo is int start && Change is int change && (long)start + change is >= 0 and <= int.MaxValue
            ? start + change
        : Change == 0 ? DisplayedElo
        : null;

    internal LegionScoreboardRow WithOpening(int? opening)
    {
        if (DisplayedElo.HasValue && StartingElo.HasValue)
            return this;
        if (
            (DisplayedElo ?? StartingElo) is not int shown
            || Change is not int delta
            || opening is not int start
            || (long)start + delta is < 0 or > int.MaxValue
            || (shown != start && shown != start + delta)
        )
            return this;
        return start == StartingElo ? this : this with { StartingElo = start, DisplayedElo = shown };
    }

    internal static LegionScoreboardRow Observed(string mapSha1, LegionScoreboardPlayer player, LegionBoardTable? table)
    {
        int? start = null;
        // The original hf9 writer adds the signed change before displaying a retained player's rating.
        if (
            mapSha1 == LegionReplayMaps.OriginalHf9
            && PlayerMatchResult.IsWinOrLoss(player.Result)
            && table?.PlayerField(player.Name, "Left At") == "Here"
            && player.DisplayedElo is int shown
            && player.Change is int delta
            && (long)shown - delta is >= 0 and <= int.MaxValue
        )
            start = shown - delta;
        return new(player.Name, player.Result, start, player.Change)
        {
            DisplayedElo = player.DisplayedElo,
            LeftAtSeconds = player.LeftAtSeconds,
        };
    }

    [JsonIgnore]
    public string PersonalResult =>
        Result == PlayerMatchResult.Draw && LeftAtSeconds.HasValue ? PlayerMatchResult.Loss : Result;
}

/// <summary>Final multiboard cells observed in one game. Stored names are full lobby BattleTags.</summary>
public sealed record LegionScoreboard(DateTimeOffset CapturedUtc, IReadOnlyList<LegionScoreboardRow> Rows)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegionBoardTable? Table { get; init; }

    public const string Source = "Legion scoreboard";
    internal const string Profile = "legion-oze:final-scoreboard";

    public LegionScoreboardRow? For(MatchPlayer player) =>
        Rows.FirstOrDefault(r => string.Equals(r.Name, player.BattleTag, StringComparison.OrdinalIgnoreCase));

    public string? PlayerField(string battleTag, string label)
    {
        var row = Rows.FirstOrDefault(r => string.Equals(r.Name, battleTag, StringComparison.OrdinalIgnoreCase));
        return row?.BoardName is string header ? Table?.PlayerField(header, label) : null;
    }

    public string? FinishStatus(string battleTag) =>
        PlayerField(battleTag, "Left At") switch
        {
            "Here" => "Present at end",
            "End" => "Left after game end",
            _ => null,
        };

    // Legion sometimes substitutes a color for the entire nickname. Only the map's
    // padded labels qualify. "Teal" and "(Teal)" can be ordinary nicknames.
    static readonly string[] ColorHeaders =
    [
        "( Red )",
        "( Blue )",
        "( Teal )",
        "( Purple )",
        "( Yellow )",
        "( Orange )",
        "( Green )",
        "( Pink )",
    ];

    static BattleTag? Identify(PostGameSession session, string? name, bool literal = false)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 80)
            return null;
        bool full = name.Contains('#');
        int color =
            full || literal
                ? -1
                : Array.FindIndex(ColorHeaders, h => h.Equals(name, StringComparison.OrdinalIgnoreCase));
        bool Matches(LobbyPlayer player)
        {
            if (player.IsObserver)
                return false;
            if (color >= 0)
                return player.ColorIndex == color;
            if (full)
                return string.Equals(player.Name, name, StringComparison.OrdinalIgnoreCase);

            string nickname = player.Name.Split('#')[0];
            return literal
                ? string.Equals(nickname, name, StringComparison.OrdinalIgnoreCase)
                : PlayerName.SameNickname(nickname, name);
        }

        // A second candidate makes the heading ambiguous, even if only one has a full tag.
        var matches = session.Players.Where(Matches).Take(2).ToArray();
        return matches is [var only] && only.Identity?.Display == only.Name ? only.Identity : null;
    }

    public static IReadOnlyList<LegionScoreboardRow> IdentifiedRows(
        PostGameSession session,
        IReadOnlyList<LegionScoreboardRow> rows
    )
    {
        if (rows.Count > 24)
            return [];
        return rows.Select(row => (Row: row, Tag: Identify(session, row.Name)))
            .Where(pair => pair.Tag != null)
            .GroupBy(pair => pair.Tag!.Key)
            .Where(group => group.Count() == 1)
            .Select(group => group.Single())
            .Select(pair => pair.Row with { Name = pair.Tag!.Display, BoardName = pair.Row.Name })
            .ToArray();
    }

    // Older readers validate BoardName as a literal nickname. Keep the full account
    // and all raw cells on disk and derive alternate column links when projecting history.
    internal static PostGameSession ForStorage(PostGameSession session)
    {
        static bool Alternate(LegionScoreboardRow row) =>
            row.BoardName is { } header
            && !header.Equals(row.Name, StringComparison.OrdinalIgnoreCase)
            && !header.Equals(row.Name.Split('#')[0], StringComparison.OrdinalIgnoreCase);
        if (session.Scoreboard is not { } board || !board.Rows.Any(Alternate))
            return session;
        return session with
        {
            Scoreboard = board with
            {
                Rows = board.Rows.Select(row => Alternate(row) ? row with { BoardName = null } : row).ToArray(),
            },
        };
    }

    // This is a view over retained evidence. Never rewrite the lobby roster or replace
    // an observed value. The caller has already checked both directions of the replay join.
    internal static PostGameSession RestoreColumns(PostGameSession session, RecordedMatch? replay = null)
    {
        if (
            session.Scoreboard is not { Table: { } table } board
            || board.Rows.Count == session.Players.Count && board.Rows.All(r => r.BoardName != null)
        )
            return session;
        if (
            replay is { TeamsReliable: true }
            && LegionReplayMaps.IsLegion(replay)
            && replay.Players.All(p => p.Color is >= 0 and < 24)
            && replay.Players.DistinctBy(p => p.Color).Count() == replay.Players.Count
        )
        {
            var colors = replay.Players.ToDictionary(p => MatchLedger.Key(p.BattleTag), p => p.Color);
            if (
                session.Players.All(p =>
                    p.Identity != null
                    && colors.TryGetValue(p.Identity.Key, out int color)
                    && (p.ColorIndex == null || p.ColorIndex == color)
                )
            )
                session = session with
                {
                    Players = session.Players.Select(p => p with { ColorIndex = colors[p.Identity!.Key] }).ToArray(),
                };
        }
        var observed = LegionScoreboardReader
            .ParseTable(table)
            .Select(p => LegionScoreboardRow.Observed(session.MapSha1, p, table))
            .ToArray();
        var additions = IdentifiedRows(session, observed)
            .Where(row => !board.Rows.Any(old => old.Name == row.Name && old.BoardName != null))
            .ToArray();
        if (additions.Length == 0)
            return session;
        try
        {
            return Attach(session, board.CapturedUtc, additions);
        }
        catch (InvalidDataException)
        {
            return session;
        } // Preserve previously captured rows on disagreement.
    }

    public static PostGameSession Attach(
        PostGameSession session,
        DateTimeOffset capturedUtc,
        IReadOnlyList<LegionScoreboardRow> rows,
        LegionBoardTable? table = null
    )
    {
        bool outsideGame = session.StartedUtc == default || capturedUtc < session.StartedUtc;
        bool tooLate = session.EndedUtc != default && capturedUtc - session.EndedUtc > TimeSpan.FromMinutes(2);
        if (
            outsideGame
            || tooLate
            || rows is not { Count: >= 1 and <= 24 }
            || LegionReplayMaps.VersionFor(session.MapSha1, session.MapFile) == null
        )
            throw new InvalidDataException("The final scoreboard does not identify a Legion game in this session.");

        var merged = (session.Scoreboard?.Rows ?? []).ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (row == null || !ValidRow(row))
                throw new InvalidDataException("Invalid player result or ELO on the final scoreboard.");
            if (Identify(session, row.Name) is not { } tag || !names.Add(tag.Key))
                throw new InvalidDataException("A scoreboard player does not identify exactly one lobby BattleTag.");
            string? header = row.BoardName
                ?? (table?.Cells[0].Contains(row.Name, StringComparer.OrdinalIgnoreCase) == true ? row.Name : null);
            // A stored full tag may already have a unique literal link from an older
            // reader, even if a second nickname becomes equivalent after normalization.
            if (
                header != null
                && Identify(session, header)?.Key != tag.Key
                && (!row.Name.Contains('#') || Identify(session, header, literal: true)?.Key != tag.Key)
            )
                throw new InvalidDataException("The displayed column name conflicts with its lobby identity.");
            var bound = row with { Name = tag.Display, BoardName = header };
            merged[tag.Display] = merged.TryGetValue(tag.Display, out var previous) ? MergeRow(previous, bound) : bound;
        }

        var ordered = session
            .Players.Where(p => p.Identity != null && merged.ContainsKey(p.Identity.Display))
            .Select(p => merged[p.Identity!.Display])
            .ToArray();
        if (ordered.Length != merged.Count)
            throw new InvalidDataException("The final scoreboard no longer matches the observed roster.");
        if (session.Scoreboard is { } existing)
        {
            if (existing.Table is { } saved)
                table = table == null ? saved : saved.Merge(table);
            if (existing.Rows.SequenceEqual(ordered) && ReferenceEquals(existing.Table, table))
                return session;
            if (existing.CapturedUtc < capturedUtc)
                capturedUtc = existing.CapturedUtc;
        }

        var board = new LegionScoreboard(capturedUtc, Array.AsReadOnly(ordered)) { Table = table };
        return session with { Scoreboard = board };
    }

    static bool ValidRow(LegionScoreboardRow row)
    {
        if (string.IsNullOrEmpty(row.Name) || row.Name.Length > 80)
            return false;
        if (!PlayerMatchResult.IsKnown(row.Result) && row.Result != PlayerMatchResult.Unresolved)
            return false;
        if (row.LeftAtSeconds is < 0 or >= 86400)
            return false;

        if (row.StartingElo < 0 || row.DisplayedElo < 0)
            return false;
        bool hasRating = row.StartingElo.HasValue || row.DisplayedElo.HasValue;
        if (row.Change.HasValue != hasRating)
            return false;
        return !row.StartingElo.HasValue || row.ResultingElo != null;
    }

    static LegionScoreboardRow MergeRow(LegionScoreboardRow previous, LegionScoreboardRow current)
    {
        static bool Conflicts(int? before, int? after) => before.HasValue && after.HasValue && before != after;

        bool hasResult = PlayerMatchResult.IsKnown(previous.Result);
        bool resultChanged =
            hasResult && PlayerMatchResult.IsKnown(current.Result) && previous.Result != current.Result;
        if (
            resultChanged
            || Conflicts(previous.LeftAtSeconds, current.LeftAtSeconds)
            || Conflicts(previous.DisplayedElo, current.DisplayedElo)
            || Conflicts(previous.StartingElo, current.StartingElo)
            || Conflicts(previous.Change, current.Change)
        )
            throw new InvalidDataException("Two final scoreboards disagree about the same player.");

        return current with
        {
            BoardName = current.BoardName ?? previous.BoardName,
            Result = hasResult ? previous.Result : current.Result,
            LeftAtSeconds = current.LeftAtSeconds ?? previous.LeftAtSeconds,
            DisplayedElo = current.DisplayedElo ?? previous.DisplayedElo,
            StartingElo = current.StartingElo ?? previous.StartingElo,
            Change = current.Change ?? previous.Change,
        };
    }

    internal static RecordedMatch AsMatch(PostGameSession session)
    {
        string version = LegionReplayMaps.VersionFor(session.MapSha1, session.MapFile) ?? "";
        var players = session
            .Players.Where(p => p.Identity != null && !p.IsObserver)
            .Select(p => new MatchPlayer(
                p.Identity!.Display,
                p.PlayerId,
                p.Team,
                p.ColorIndex ?? -1,
                null,
                null,
                null,
                null,
                false
            ))
            .ToArray();
        bool teams =
            players.Length == session.Players.Count(p => !p.IsObserver)
            && players.Length <= 8
            && players.All(p => p.Team is 0 or 1)
            && players.Select(p => p.Team).Distinct().Count() == 2
            && players.DistinctBy(p => p.BattleTag, StringComparer.OrdinalIgnoreCase).Count() == players.Length;
        return new(
            session.Id,
            "",
            "",
            session.EndedUtc,
            session.Scoreboard!.CapturedUtc,
            session.MapName.Length > 0 ? session.MapName : "Legion TD " + version,
            session.MapSha1,
            "Legion TD · " + version,
            Profile,
            (long)
                (
                    session.Scoreboard.Table?.GameLength()?.Duration ?? (session.EndedUtc - session.StartedUtc)
                ).TotalMilliseconds,
            teams,
            "Teams from the observed lobby.",
            Array.AsReadOnly(players),
            null,
            "Individual results from the final Legion scoreboard."
        )
        {
            MapFile = session.MapFile,
            LobbyName = session.LobbyName,
            Host = session.Host,
        };
    }

    // Some older boards kept only named rows, losing a color-only column. A
    // missing winner could have taken a personal loss, so never infer that case.
    internal bool CorroboratesMissingLoss(RecordedMatch match, int winner)
    {
        if (
            Table != null
            || !match.TeamsReliable
            || match.ReplaySha256.Length != 0
            || match.Players.Count != 8
            || Rows.Count != 7
            || match.Players.Count(p => p.Team == winner) != 4
        )
            return false;
        return match.Players.All(p =>
            p.Team == winner
                ? For(p) is { Result: PlayerMatchResult.Win, LeftAtSeconds: null }
                : For(p) is null or { Result: PlayerMatchResult.Loss }
        );
    }

    internal (MatchResultKind Kind, int? Winner)? TeamOutcome(RecordedMatch match)
    {
        if (
            !match.TeamsReliable
            || Rows.Count != match.Players.Count
            || Rows.Any(r => !PlayerMatchResult.IsKnown(r.Result))
        )
            return null;
        if (Rows.Any(r => r.Result == PlayerMatchResult.Draw))
        {
            // Both sides can record a draw alongside a personal loss.
            bool bothDrew =
                match
                    .Players.Where(p => For(p)?.Result == PlayerMatchResult.Draw)
                    .Select(p => p.Team)
                    .Distinct()
                    .Count() == 2;
            return bothDrew && Rows.All(r => r.Result != PlayerMatchResult.Win) ? (MatchResultKind.Draw, null) : null;
        }
        var winners = match
            .Players.Where(p => For(p)?.Result == PlayerMatchResult.Win)
            .Select(p => p.Team)
            .Distinct()
            .ToArray();
        return winners is [var winner] ? (MatchResultKind.TeamWin, winner) : null;
    }
}
