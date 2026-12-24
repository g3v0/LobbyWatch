using System.Drawing.Drawing2D;
using LobbyWatch;

internal sealed partial class MainForm
{
    const TextFormatFlags RosterLine =
        TextFormatFlags.NoPrefix
        | TextFormatFlags.NoPadding
        | TextFormatFlags.SingleLine
        | TextFormatFlags.VerticalCenter;
    static readonly Font TeamTitle = new("Georgia", 13, FontStyle.Bold);
    static readonly Font TeamOutcome = new("Georgia", 10, FontStyle.Bold);
    static readonly Font RosterScore = new("Segoe UI Semibold", 11);
    static readonly Bitmap TeamRibbons = LoadTeamRibbons();

    static Bitmap LoadTeamRibbons()
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("LobbyWatch.Roster.TeamRibbons")!;
        using var source = new Bitmap(stream);
        return new Bitmap(source);
    }

    internal sealed class QuickPlayerCell : DataGridViewTextBoxCell
    {
        protected override Size GetPreferredSize(
            Graphics graphics,
            DataGridViewCellStyle cellStyle,
            int rowIndex,
            Size constraintSize
        )
        {
            if (
                DataGridView is not { } grid
                || rowIndex < 0
                || grid.Rows[rowIndex].DataBoundItem is not QuickPlayer player
            )
                return base.GetPreferredSize(graphics, cellStyle, rowIndex, constraintSize);
            int width = constraintSize.Width > 0 ? constraintSize.Width : OwningColumn!.Width;
            return new(width, LayoutQuickPlayer(player, new(0, 0, width, 0), grid.DeviceDpi));
        }
    }

    static int CompactTeamHeight(int dpi) => AppTheme.Strong.Height + WardChip.Px(6, dpi);

    // Paint and hit-test the same row-end target, excluding the team heading.
    internal static Rectangle QuickEditBounds(Rectangle cell, bool startsTeam, int dpi)
    {
        int top = cell.Top + (startsTeam ? CompactTeamHeight(dpi) : 0);
        return Rectangle.FromLTRB(cell.Right - WardChip.Px(26, dpi), top, cell.Right, cell.Bottom);
    }

    // The native grid owns focus, scrolling and accessible text. The header and rows
    // use exactly the same column bounds, including when a vertical scrollbar appears.
    internal static (Rectangle Player, Rectangle Rating, Rectangle Elo, Rectangle Notes, bool Narrow) QuickColumns(
        Rectangle row,
        int dpi,
        bool compact = false
    )
    {
        int Px(int n) => WardChip.Px(n, dpi);
        bool narrow = row.Width < Px(compact ? 540 : 386);
        int inset = Px(8),
            right = compact ? QuickEditBounds(row, false, dpi).Left - Px(3) : row.Right - inset;
        int rating = Px(narrow ? 70 : 105);
        // A scoreboard can include both ratings and the signed change. Preserve
        // room for the BattleTag before spending extra width on a single line.
        int minimum = Math.Max(
            Px(86),
            Math.Max(RosterWidth("Game ELO", AppTheme.Strong), RosterWidth("8888 → 8888", AppTheme.Strong)) + Px(4)
        );
        int full =
            (
                compact
                    ? RosterWidth("10010 → 9985 (-25)", AppTheme.Small)
                    : RosterWidth("8888 → 8888 (+888)", RosterScore)
            ) + Px(4);
        int elo = Math.Max(minimum, Math.Min(full, row.Width - rating - Px(182)));
        int metricsWidth = elo + rating + Px(6);
        int left = row.X + inset;
        var player = new Rectangle(left, row.Y, Math.Max(0, right - left - metricsWidth - Px(4)), row.Height);
        var notes = Rectangle.Empty;
        if (compact)
        {
            // Reserve a readable preview even with a scrollbar. Beyond a
            // comfortable BattleTag width, give all extra space to notes.
            int gap = Px(narrow ? 8 : 14),
                available = Math.Max(0, player.Width - gap);
            int preview = Math.Min(available / 2, Px(85));
            player.Width = Math.Min(available - preview, Math.Clamp(available / 2, Px(198), Px(264)));
            int noteWidth = available - player.Width;
            notes = new(right - noteWidth, row.Y, noteWidth, row.Height);
            right = notes.Left - gap;
        }
        return (
            player,
            new(right - metricsWidth, row.Y, rating, row.Height),
            new(right - elo, row.Y, elo, row.Height),
            notes,
            narrow
        );
    }

    static int RosterWidth(string text, Font font) =>
        TextRenderer
            .MeasureText(
                text,
                font,
                Size.Empty,
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
            )
            .Width;

    internal static (Font Font, string[] Lines) RosterElo(string value, int width, bool compact = false)
    {
        if (value.Length == 0)
            return (RosterScore, ["—"]);
        if (RosterWidth(value, RosterScore) <= width)
            return (RosterScore, [value]);
        if (compact)
            return (RosterWidth(value, AppTheme.Strong) <= width ? AppTheme.Strong : AppTheme.Small, [value]);
        // Keep the transition together when the change needs its own line.
        int split = value.LastIndexOf(" (", StringComparison.Ordinal);
        string score = split > 0 ? value[..split] : value;
        var font = RosterWidth(score, RosterScore) <= width ? RosterScore : AppTheme.Strong;
        var lines = new List<string>();
        foreach (var part in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (lines.Count > 0 && RosterWidth(lines[^1] + " " + part, font) <= width)
                lines[^1] += " " + part;
            else
                lines.Add(part);
        }
        return (font, lines.ToArray());
    }

    internal static void DrawQuickHeadings(Graphics g, Rectangle bounds, int dpi, bool compact, string playerHeading)
    {
        var columns = QuickColumns(bounds, dpi, compact);
        using var fill = new SolidBrush(AppTheme.Rail);
        g.FillRectangle(fill, bounds);
        TextRenderer.DrawText(g, playerHeading, AppTheme.Strong, columns.Player, AppTheme.Ink, RosterLine);
        TextRenderer.DrawText(
            g,
            "My rating",
            AppTheme.Strong,
            columns.Rating,
            AppTheme.Ink,
            RosterLine | TextFormatFlags.HorizontalCenter
        );
        TextRenderer.DrawText(
            g,
            "Game ELO",
            AppTheme.Strong,
            columns.Elo,
            AppTheme.Ink,
            RosterLine | (compact ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Right)
        );
        if (compact)
            TextRenderer.DrawText(g, "Notes", AppTheme.Strong, columns.Notes, AppTheme.Ink, RosterLine);
    }

    static void DrawTeamRibbon(Graphics g, Rectangle band, QuickPlayer player, int dpi)
    {
        using var ground = new SolidBrush(AppTheme.Rail);
        g.FillRectangle(ground, band);
        if (player.Compact)
        {
            TextRenderer.DrawText(
                g,
                player.Team,
                AppTheme.Strong,
                Rectangle.Inflate(band, -WardChip.Px(8, dpi), 0),
                AppTheme.Info,
                RosterLine
            );
            return;
        }
        int side = player.Team switch
        {
            "West" or "Team 1" => 0,
            "East" or "Team 2" => 1,
            _ => -1,
        };
        if (side >= 0)
        {
            int half = TeamRibbons.Height / 2;
            int width = Math.Min(band.Width, band.Height * TeamRibbons.Width / half);
            var art = new Rectangle(band.Right - width, band.Top, width, band.Height);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(TeamRibbons, art, 0, side * half, TeamRibbons.Width, half, GraphicsUnit.Pixel);
            using var fade = new LinearGradientBrush(art, AppTheme.Rail, Color.FromArgb(0, AppTheme.Rail), 0f);
            g.FillRectangle(fade, art);
        }
        string title = player.Team.ToUpperInvariant();
        int gap = WardChip.Px(8, dpi);
        var label = Rectangle.Inflate(band, -gap, 0);
        TextRenderer.DrawText(g, title, TeamTitle, label, Color.FromArgb(240, 222, 190), RosterLine);
        int start = label.Left + RosterWidth(title, TeamTitle) + gap;
        string outcome = player.TeamResult switch
        {
            PlayerMatchResult.Win => "WON",
            PlayerMatchResult.Loss => "LOST",
            PlayerMatchResult.Draw => "DRAW",
            _ => "",
        };
        if (outcome.Length > 0 && start < label.Right)
        {
            var ink = player.TeamResult == PlayerMatchResult.Win ? Color.FromArgb(243, 191, 110) : AppTheme.Info;
            TextRenderer.DrawText(
                g,
                "— " + outcome,
                TeamOutcome,
                Rectangle.FromLTRB(start, label.Top, label.Right, label.Bottom),
                ink,
                RosterLine
            );
        }
        using var rule = new Pen(Color.FromArgb(93, 109, 123));
        g.DrawLine(rule, band.Left, band.Bottom - 1, band.Right - 1, band.Bottom - 1);
    }

    internal static void DrawRosterRating(
        Graphics g,
        Rectangle area,
        int? rating,
        bool owner,
        bool narrow,
        int dpi,
        bool compact = false
    )
    {
        if (owner)
            return;
        const TextFormatFlags center = RosterLine | TextFormatFlags.HorizontalCenter;
        if (rating is not (>= 1 and <= 5))
        {
            TextRenderer.DrawText(g, "—", AppTheme.Body, area, AppTheme.Muted, center);
            return;
        }
        Color ink = AppTheme.PersonalRatingInk(rating);
        int star = WardChip.Px(13, dpi);
        string number = $"{rating}/5";
        int numberWidth = RosterWidth(number, AppTheme.Strong) + WardChip.Px(2, dpi);
        int gap = WardChip.Px(5, dpi);
        int left = area.Left + (area.Width - star * 5 - (narrow ? 0 : gap + numberWidth)) / 2;
        var stars = new Rectangle(left, area.Y, star, area.Height);
        var score = new Rectangle(left + star * 5 + gap, area.Y, numberWidth, area.Height);
        if (narrow && !compact)
        {
            score = new(area.Left, area.Top, area.Width, area.Height / 2);
            stars.Y = score.Bottom;
            stars.Height = area.Bottom - stars.Top;
        }
        if (!narrow || !compact)
            TextRenderer.DrawText(g, number, AppTheme.Strong, score, ink, center);
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var fill = new SolidBrush(ink);
        using var outline = new Pen(AppTheme.Muted, Math.Max(1f, dpi / 96f));
        var points = new PointF[10];
        for (int i = 0; i < 5; i++, stars.X += star)
        {
            float cx = stars.Left + star / 2f,
                cy = stars.Top + stars.Height / 2f;
            for (int j = 0; j < points.Length; j++)
            {
                float angle = (j / 5f - .5f) * MathF.PI;
                float radius = star * (j % 2 == 0 ? .45f : .21f);
                points[j] = new(cx + MathF.Cos(angle) * radius, cy + MathF.Sin(angle) * radius);
            }
            if (i < rating)
                g.FillPolygon(fill, points);
            else
                g.DrawPolygon(outline, points);
        }
        g.Restore(state);
    }

    internal static int LayoutQuickPlayer(
        QuickPlayer player,
        Rectangle cell,
        int dpi,
        Graphics? g = null,
        bool selected = false
    )
    {
        int Px(int n) => WardChip.Px(n, dpi);
        bool narrowPane = !player.Compact && cell.Width < Px(386);
        int ribbon =
            !player.StartsTeam ? 0
            : player.Compact ? CompactTeamHeight(dpi)
            : narrowPane ? Math.Max(TeamTitle.Height, TeamOutcome.Height) + Px(5)
            : Math.Max(Px(42), TeamTitle.Height + Px(10));
        int top = cell.Top + ribbon,
            pad = Px(
                player.Compact ? 3
                : narrowPane ? 4
                : 8
            );
        int line = Math.Max(Px(21), Math.Max(RosterScore.Height, AppTheme.Body.Height));
        // In Simple the team heading is the only extra height. A note or ELO
        // arriving mid-game must not move the player under the pointer.
        if (player.Compact && g == null)
            return ribbon + 2 * pad + line + Px(1);
        int small = Math.Max(Px(17), AppTheme.Small.Height);
        var columns = QuickColumns(new(cell.Left, top + pad, cell.Width, line), dpi, player.Compact);
        var name = columns.Player;
        int swatch = WardRosterPaint.ColorName(player.ColorIndex).Length > 0 ? Px(17) : 0;
        var runs = WardText.Player(player.Name, player.IsOwner);
        string flag =
            player.Avoid ? "Avoid"
            : player.IsOwner ? "(You)"
            : "";
        if (player.Result != player.TeamResult)
            flag = flag.Length > 0 ? flag + " · " + player.Result : player.Result;
        int flagWidth =
            flag.Length == 0 ? 0 : RosterWidth(flag, AppTheme.ChipFont) + Px(2) + (player.Avoid ? Px(18) : 0);
        int nameWidth = WardText.Measure(runs, emphasizeName: true);
        bool inline = player.Compact || nameWidth + swatch + Px(6) + flagWidth <= name.Width;
        bool splitTag = !player.Compact && runs.Length == 2 && nameWidth + swatch > name.Width;
        int extra = (splitTag ? line : 0) + (!inline && flagWidth > 0 ? small : 0);
        int noteWidth = Math.Max(1, cell.Width - 2 * Px(8) - swatch);
        const TextFormatFlags wrap = TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        int noteHeight =
            player.Compact || player.Note.Length == 0
                ? 0
                : Math.Min(
                    2 * small,
                    TextRenderer.MeasureText(player.Note, AppTheme.Small, new(noteWidth, int.MaxValue), wrap).Height
                );
        int metrics = line;
        var score = RosterElo(player.Elo, columns.Elo.Width, player.Compact);
        if (!player.Compact)
        {
            if (columns.Narrow && player.Rating.HasValue)
                metrics = Math.Max(line, AppTheme.Strong.Height + small);
            metrics = Math.Max(metrics, line * score.Lines.Length + (player.LastElo ? small : 0));
        }
        // Notes may span the pane. Give the rating and ELO their second line first.
        int height = 2 * pad + Math.Max(line + extra, metrics) + noteHeight + Px(1);
        if (g == null)
            return ribbon + height;
        if (ribbon > 0)
            DrawTeamRibbon(g, new(cell.Left, cell.Top, cell.Width, ribbon), player, dpi);
        var body = new Rectangle(cell.Left, top, cell.Width, height);
        using var fill = new SolidBrush(selected ? AppTheme.Selection : AppTheme.Inset);
        g.FillRectangle(fill, body);
        if (selected)
        {
            using var stripe = new SolidBrush(AppTheme.Info);
            g.FillRectangle(stripe, cell.Left, top, Px(3), height);
        }
        using var rule = new Pen(AppTheme.Border);
        g.DrawLine(rule, cell.Left, body.Bottom - 1, cell.Right - 1, body.Bottom - 1);
        name = WardRosterPaint.DrawPlayerColor(g, name, player.ColorIndex, faded: player.Empty);
        if (player.Empty)
        {
            if (swatch == 0)
                name.X += Px(17);
            TextRenderer.DrawText(
                g,
                player.Name,
                AppTheme.Italic,
                name,
                AppTheme.RunStyle(TextRole.Tag).Color,
                RosterLine
            );
            return ribbon + height;
        }
        int flagSpace = flagWidth > 0 ? flagWidth + Px(6) : 0;
        if (player.Compact)
            name.Width = nameWidth = Math.Min(nameWidth, Math.Max(0, name.Width - flagSpace));
        WardText.Draw(g, name, splitTag ? [runs[0]] : runs, emphasizeName: true);
        if (splitTag)
            WardText.Draw(g, new(name.Left, name.Bottom, name.Width, line), [runs[1]]);
        if (flagWidth > 0)
        {
            var mark = new Rectangle(
                inline ? name.Left + nameWidth + Px(6) : name.Left,
                inline ? name.Y : name.Bottom + (splitTag ? line : 0),
                flagWidth,
                inline ? line : small
            );
            if (player.Avoid)
            {
                int icon = Px(14);
                WardPaint.Icon(
                    g,
                    WardIcon.Warning,
                    new(mark.X, mark.Y + (mark.Height - icon) / 2, icon, icon),
                    AppTheme.Warning
                );
                mark.X += Px(18);
                mark.Width -= Px(18);
            }
            TextRenderer.DrawText(
                g,
                flag,
                AppTheme.ChipFont,
                mark,
                player.Avoid ? AppTheme.Warning : AppTheme.Muted,
                RosterLine
            );
        }
        var rating = columns.Rating;
        rating.Height = metrics;
        DrawRosterRating(g, rating, player.Rating, player.IsOwner, columns.Narrow, dpi, player.Compact);
        var elo = columns.Elo;
        var alignment = player.Compact && !player.LastElo ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Right;
        if (player.Compact && player.LastElo)
        {
            var label = elo;
            label.Width = Math.Max(0, elo.Width - RosterWidth(player.Elo, score.Font) - Px(6));
            TextRenderer.DrawText(
                g,
                RosterWidth("Last known", AppTheme.Small) <= label.Width ? "Last known" : "Last",
                AppTheme.Small,
                label,
                AppTheme.Muted,
                RosterLine | TextFormatFlags.Right
            );
        }
        foreach (string part in score.Lines)
        {
            TextRenderer.DrawText(
                g,
                part,
                score.Font,
                elo,
                player.Elo.Length > 0 ? AppTheme.Ink : AppTheme.Muted,
                RosterLine | alignment | TextFormatFlags.EndEllipsis
            );
            elo.Y += line;
        }
        if (player.LastElo && !player.Compact)
            TextRenderer.DrawText(
                g,
                "Last known",
                AppTheme.Small,
                new Rectangle(elo.Left, elo.Top, elo.Width, small),
                AppTheme.Muted,
                RosterLine | TextFormatFlags.Right
            );
        if (player.Compact && player.Note.Length > 0)
            TextRenderer.DrawText(
                g,
                player.Note,
                AppTheme.Small,
                columns.Notes,
                AppTheme.Muted,
                RosterLine | TextFormatFlags.EndEllipsis
            );
        else if (noteHeight > 0)
            TextRenderer.DrawText(
                g,
                player.Note,
                AppTheme.Small,
                new Rectangle(name.Left, body.Bottom - pad - noteHeight, noteWidth, noteHeight),
                AppTheme.Muted,
                wrap | TextFormatFlags.EndEllipsis
            );
        if (player.Compact && player.Editable)
        {
            var hit = QuickEditBounds(cell, player.StartsTeam, dpi);
            int size = Px(17);
            WardPaint.Icon(
                g,
                WardIcon.Edit,
                new(hit.X + (hit.Width - size) / 2, hit.Y + (hit.Height - size) / 2, size, size),
                selected ? AppTheme.Ink : AppTheme.Info
            );
        }
        return ribbon + height;
    }
}
