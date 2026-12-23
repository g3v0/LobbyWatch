using LobbyWatch;
using Row = PlayersForm.Row;

internal sealed partial class GameHudForm
{
    internal PlayerRecordHover RecordHover { get; } = new();
    bool recordFocus = true;

    internal void SetRecordFocus(bool focused)
    {
        if (recordFocus == focused)
            return;
        recordFocus = focused;
        if (!focused)
            RecordHover.Dismiss();
    }

    PlayerRecordHover.Hit? RecordAt(Point point)
    {
        var table = SelectedTable();
        if (!recordFocus || !table.Visible || !Visible)
            return null;
        var client = table.PointToClient(point);
        var cell = table.HitTest(client.X, client.Y);
        if (
            cell.Type != DataGridViewHitTestType.Cell
            || table.Columns[cell.ColumnIndex].Name is not ("Record" or "WinRate")
            || table.Rows[cell.RowIndex].DataBoundItem is not Row { Identity: { } tag } row
        )
            return null;
        var anchor = table.GetCellDisplayRectangle(cell.ColumnIndex, cell.RowIndex, true);
        return new(
            Handle,
            table.RectangleToScreen(anchor),
            tag,
            TableOwner(table),
            row.Tracked,
            history?.Snapshot,
            table == lastGrid ? lastEnded : null
        );
    }

    bool showLocalSkill;

    internal void SetLocalSkill(bool enabled)
    {
        if (showLocalSkill == enabled)
            return;
        showLocalSkill = enabled;
        FitRoster();
    }

    bool StackWinRate => workArea.Width <= LogicalToDeviceUnits(700);

    // Reserve editing space on every tab, including a scrollbar and the search page's margins.
    void FitColumns(DataGridView table)
    {
        int Px(int n) => LogicalToDeviceUnits(n);
        int room = workArea.Width - layout.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - Px(10);
        var columns = table.Columns;
        // Side stays visible alongside the editable columns, even if stats have to fold.
        if (table != results)
            room -= columns["Team"]!.Width;
        foreach (var name in new[] { "Name", "Rating", "Avoid", "Note" })
            room -= columns[name]!.MinimumWidth;
        var record = columns["Record"]!;
        var rate = columns["WinRate"]!;
        bool fullRecord = room >= Px(100) + rate.Width;
        int minimum = Px(StackWinRate && !fullRecord ? 78 : 100);
        if (record.MinimumWidth != minimum)
            record.MinimumWidth = minimum;
        bool recordFits = room >= minimum;
        int width = fullRecord || StackWinRate || !recordFits ? minimum : Math.Min(room, Px(128));
        if (record.Width != width)
            record.Width = width;
        string header = fullRecord ? "W / L / D" : "Record";
        if (record.HeaderText != header)
            record.HeaderText = header;
        if (record.Visible != recordFits)
            record.Visible = recordFits;
        if (rate.Visible != fullRecord)
            rate.Visible = fullRecord;
        room -= width + (fullRecord ? rate.Width : 0);
        foreach (var name in new[] { "LastSeen", "Elo", "Skill" })
        {
            if (columns[name] is not { } column)
                continue;
            bool visible = (name != "Skill" || showLocalSkill) && room >= column.Width;
            if (column.Visible != visible)
                column.Visible = visible;
            if (visible)
                room -= column.Width;
        }
    }

    Row WithStats(Row row, DataGridView table, MatchReviewPlayer? member = null)
    {
        if (row.Identity is not { } tag)
            return row;
        var ledger = history?.Snapshot;
        var me = TableOwner(table).Identity;
        if (ledger?.Summary(tag, null, me) is { } summary)
        {
            var seen = row.SeenUtc ?? summary.LastSeenUtc;
            row = PlayersForm.WithMatchSummary(row, summary, me) with
            {
                Tracked = summary,
                SeenUtc = seen,
                LastSeen = seen?.ToLocalTime().ToString("yy-MM-dd HH:mm") ?? "—",
            };
        }

        bool last = table == lastGrid;
        var reading = (member ?? PlayerRecordHover.Unreported(tag, row.IsOwner)).WithRatingHistory(
            ledger,
            last ? lastEnded : null
        );
        string elo =
            last ? reading.RosterElo
            : reading.LastEloDate != null ? reading.GameElo
            : "—";
        return row with { Elo = elo, EloHelp = reading.EloHelp, Reading = reading };
    }

    string? StatHelp(string column, Row row, bool last)
    {
        if (column == "Name")
            return WardRosterPaint.WithColorName(row.BattleTag, row.ColorIndex);
        // Report only the counters from the same dated reading as the visible ELO.
        if (column == "Elo" && row.Identity == null)
            return "This player has no verified BattleTag.";
        if (column == "Elo" && row.Identity != null)
            return last && row.Reading is { HasReportedElo: true, LastEloDate: null } && lastEnded is { } date
                ? $"{row.EloHelp}\nGame: {date.ToLocalTime():g}"
                : row.EloHelp;
        if (column == "Team" && row.Reading is { Result.Length: > 0 } player)
            return (row.SideResult.Length > 0 ? $"Team result: {row.SideResult}\n" : "")
                + $"Personal result: {player.Result}\nDeparture: {player.Departure}";
        if (column == "Skill")
            return "Local team skill, calculated per map family. An asterisk marks fewer than 20 decided games.";
        if (column is not ("Record" or "WinRate"))
            return null;
        RecordHover.Dismiss(); // Let right-click or keyboard help take its place.
        var latest =
            last && row.Identity is { } playerTag
                ? PlayerRecordHover.Unreported(playerTag, row.IsOwner).WithRatingHistory(history?.Snapshot, lastEnded)
                : row.Reading;
        string elo = latest?.LastEloDate is { } at
            ? $"Last known ELO: {latest.GameElo} ({at.ToLocalTime():g})"
            : "Last known ELO: —";
        if (row.Tracked is not { Seen: > 0 } stat)
            return $"No locally tracked matches for this player.\n{elo}";
        List<string> lines =
        [
            $"Locally tracked across all maps: {stat.Wins} wins, {stat.Losses} losses, {stat.Draws} draws.",
            $"Games tracked: {stat.Seen}   Unresolved: {stat.Unresolved}",
        ];
        foreach (var (label, count) in PlayerRecordHover.Reasons(stat))
            lines.Add($"{label}: {count}");
        lines.Add($"Games left: {stat.EarlyExits}   Disconnects reported: {stat.DisconnectRecords}");
        if (stat.WinRate.HasValue)
            lines.Add($"Win rate: {row.WinRate} of games with a win or loss.");
        if (stat.Together > 0)
            lines.Add(
                $"Your record together: {stat.TogetherWins}W {stat.TogetherLosses}L {stat.TogetherDraws}D ({stat.Together} encounters)"
            );
        if (stat.Opposed > 0)
            lines.Add(
                $"Your record against: {stat.AgainstWins}W {stat.AgainstLosses}L {stat.AgainstDraws}D ({stat.Opposed} encounters)"
            );
        lines.Add(elo);
        if (row.SeenUtc is { } seen)
            lines.Add($"Last seen: {seen.ToLocalTime():g}");
        return string.Join(Environment.NewLine, lines);
    }
}
