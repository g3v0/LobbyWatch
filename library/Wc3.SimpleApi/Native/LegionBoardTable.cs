using System.Globalization;
using System.Text.RegularExpressions;

namespace Wc3.SimpleApi;

/// <summary>The displayed final table, including unrecognized statistics, empty cells and footers.</summary>
public sealed partial class LegionBoardTable
{
    public IReadOnlyList<IReadOnlyList<string>> Cells { get; }

    public string Title { get; }

    public LegionBoardTable(IReadOnlyList<IReadOnlyList<string>> cells, string? title = null)
    {
        if (
            cells is not { Count: >= 3 and <= 64 }
            || cells[0] is not { Count: >= 2 and <= 24 } header
            || cells.Any(row =>
                row == null
                || row.Count != header.Count
                || row.Any(cell => cell == null || cell.Length > 128 || cell.Any(char.IsControl))
            )
        )
            throw new InvalidDataException("Invalid Legion scoreboard dimensions or cell text.");
        if (title is { Length: > 512 } || title?.Any(char.IsControl) == true)
            throw new InvalidDataException("Invalid Legion scoreboard title.");
        Title = title ?? "";
        Cells = Array.AsReadOnly(cells.Select(row => (IReadOnlyList<string>)Array.AsReadOnly(row.ToArray())).ToArray());
    }

    internal static string Label(string value) => value.TrimEnd(':').TrimEnd();

    internal static int UniqueIndex(IEnumerable<string> values, string label)
    {
        int found = -1,
            index = 0;
        foreach (string value in values)
        {
            if (string.Equals(value, label, StringComparison.OrdinalIgnoreCase))
            {
                if (found >= 0)
                    return -1;
                found = index;
            }
            index++;
        }
        return found;
    }

    internal int FieldRow(string label) => UniqueIndex(Cells.Select(row => Label(row[0])), label);

    public string? PlayerField(string displayedName, string label)
    {
        if (IsSummaryLabel(label))
            return null;
        int row = FieldRow(label),
            column = UniqueIndex(Cells[0], displayedName);
        return row > 0 && column > 0 && Cells[row][column].Length > 0 ? Cells[row][column] : null;
    }

    public int? PlayerCount(string displayedName, string label) => Number(PlayerField(displayedName, label));

    public (int Wins, int Percent)? Wins(string displayedName)
    {
        var match = WinsCell().Match(PlayerField(displayedName, "Wins") ?? "");
        return
            match.Success
            && Number(match.Groups[1].Value) is int wins
            && Number(match.Groups[2].Value) is int percent
            && percent <= 100
            ? (wins, percent)
            : null;
    }

    public (int First, int Second)? Workers(string displayedName)
    {
        var parts = PlayerField(displayedName, "Workers")?.Split('/');
        return parts is [var first, var second] && Number(first) is int a && Number(second) is int b ? (a, b) : null;
    }

    public string? SummaryField(string label)
    {
        var footer = Cells
            .Skip(1)
            .SkipWhile(row =>
                !IsSummaryLabel(row[0])
                && !row.Skip(1)
                    .Any(value =>
                        Label(value)
                            is "Team West MVP"
                                or "Team East MVP"
                                or "Most Value"
                                or "Most Wood"
                                or "Most Leaks Caught"
                    )
            );
        var hits = footer
            .SelectMany(row =>
                Enumerable
                    .Range(0, row.Count - 1)
                    .Where(c => string.Equals(Label(row[c]), label, StringComparison.OrdinalIgnoreCase))
                    .Select(c => row[c + 1])
            )
            .Take(2)
            .ToArray();
        return hits is [var only] && only.Length > 0 ? only : null;
    }

    static bool IsSummaryLabel(string value) =>
        Label(value).Equals("Game Length", StringComparison.OrdinalIgnoreCase)
        || Label(value).Equals("Winner's King", StringComparison.OrdinalIgnoreCase);

    public (int West, int East)? TeamElo()
    {
        var match = TeamRatings().Match(Title);
        return match.Success && Number(match.Groups[1].Value) is int west && Number(match.Groups[2].Value) is int east
            ? (west, east)
            : null;
    }

    public (int HitPoints, int Heals)? WinningKing()
    {
        var match = KingCell().Match(SummaryField("Winner's King") ?? "");
        return match.Success && Number(match.Groups[1].Value) is int hp && Number(match.Groups[2].Value) is int heals
            ? (hp, heals)
            : null;
    }

    [GeneratedRegex(
        @"\bELO:\s*\(([0-9]+)\s+vs\s+([0-9]+)\)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex TeamRatings();

    [GeneratedRegex(@"^([0-9]+) HP \(([0-9]+) Heals?\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KingCell();

    public (TimeSpan Duration, int Level)? GameLength()
    {
        var match = LengthCell().Match(SummaryField("Game Length") ?? "");
        return
            match.Success
            && TryClock(match.Groups[1].Value, out var duration)
            && Number(match.Groups[2].Value) is int level
            ? (duration, level)
            : null;
    }

    internal static bool TryClock(string text, out TimeSpan duration) =>
        TimeSpan.TryParseExact(text, [@"h\:mm\:ss", @"m\:ss"], CultureInfo.InvariantCulture, out duration);

    static int? Number(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : null;

    [GeneratedRegex(@"^([0-9]+)\s+\(([0-9]+)%\)$")]
    private static partial Regex WinsCell();

    [GeneratedRegex(@"^([0-9:]+)\s+\(Level ([0-9]+)\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LengthCell();

    // Rows and columns belong to a single display. Never splice two different layouts.
    public LegionBoardTable Merge(LegionBoardTable next)
    {
        if (
            Cells.Count != next.Cells.Count
            || !Cells[0].SequenceEqual(next.Cells[0])
            || !Cells.Select(row => row[0]).SequenceEqual(next.Cells.Select(row => row[0]))
        )
            return
                next.Cells.Sum(row => row.Count(s => s.Length != 0)) >= Cells.Sum(row => row.Count(s => s.Length != 0))
                ? next
                : this;
        if (ReferenceEquals(this, next))
            return this;
        string title = next.Title.Length == 0 ? Title : next.Title;
        bool changed = title != Title;
        var rows = Cells
            .Select(
                (row, r) =>
                {
                    var incoming = next.Cells[r];
                    // A footer can put an award and its recipient in adjacent cells. If the label
                    // changed, an old adjacent value must never be paired with the new award.
                    if (row.Where((old, c) => old.Length != 0 && incoming[c].Length != 0 && old != incoming[c]).Any())
                    {
                        changed = true;
                        return incoming;
                    }
                    return row.Select(
                            (old, c) =>
                            {
                                if (old.Length != 0 || incoming[c].Length == 0)
                                    return old;
                                changed = true;
                                return incoming[c];
                            }
                        )
                        .ToArray();
                }
            )
            .ToArray();
        return changed ? new(rows, title) : this;
    }
}
