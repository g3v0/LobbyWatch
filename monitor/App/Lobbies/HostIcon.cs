using System.Drawing.Drawing2D;
using LobbyWatch;

// Only these two values affect the pixels. Keep private text out of the row bitmap cache.
internal readonly record struct HostIconStyle(int? Rating, bool HasNote)
{
    internal static HostIconStyle From(PlayerNote? note) =>
        new(note?.PersonalRating, !string.IsNullOrWhiteSpace(note?.Note));
}

// A person on a rounded square, visually distinct from the circular map verdict.
internal static class HostIcon
{
    internal static void Paint(Graphics g, Rectangle box, HostWarning warning, HostIconStyle personal = default)
    {
        if (warning == HostWarning.None || box.Width < 5)
            return;
        var state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(box.Left, box.Top);
            g.ScaleTransform(box.Width / 20f, box.Height / 20f);
            if (warning == HostWarning.Saved && personal != default)
            {
                DrawPersonal(g, personal);
                return;
            }
            bool cheater = warning.HasFlag(HostWarning.Cheater);
            Color avoid = Color.FromArgb(255, 192, 68);
            using var fill = new SolidBrush(
                cheater ? Color.FromArgb(255, 94, 89)
                : warning.HasFlag(HostWarning.Avoid) ? avoid
                : AppTheme.Info
            );
            using var ink = new SolidBrush(AppTheme.Canvas);
            using var edge = new Pen(ink, 1.1f);
            using var tile = WardPaint.Round(new(.5f, .5f, 19, 19), 4);
            g.FillPath(fill, tile);
            g.DrawPath(edge, tile);
            int x = cheater ? 7 : 10;
            g.FillEllipse(ink, x - 3, 3.5f, 6, 6);
            g.FillPie(ink, x - 5, 10.5f, 10, 10, 180, 180);
            if (cheater)
            {
                g.FillRectangle(ink, 13.5f, 4, 2.5f, 7);
                g.FillEllipse(ink, 13.25f, 13, 3, 3);
            }
            if (warning.HasFlag(HostWarning.Avoid))
            {
                using var slash = new Pen(avoid, 4);
                g.DrawLine(slash, x - 5, 15.5f, x + 5, 4.5f);
                slash.Color = AppTheme.Canvas;
                slash.Width = 1.8f;
                g.DrawLine(slash, x - 5, 15.5f, x + 5, 4.5f);
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    // The gap between columns and the host pane can both be just one icon wide.
    static void DrawPersonal(Graphics g, HostIconStyle personal)
    {
        using var background = new SolidBrush(AppTheme.Canvas);
        using var tile = WardPaint.Round(new(.5f, .5f, 19, 19), 4);
        g.FillPath(background, tile);
        if (personal.Rating is not int rating)
        {
            WardPaint.Icon(g, WardIcon.Note, new(0, 0, 20, 20), AppTheme.Info, 2.2f);
            return;
        }

        var color = AppTheme.PersonalRatingInk(rating);
        using var ink = new SolidBrush(color);
        using var edge = new Pen(color, 1.3f);
        g.DrawPath(edge, tile);
        if (personal.HasNote)
            g.FillPolygon(ink, new Point[] { new(13, 1), new(19, 7), new(13, 7) });
        using var font = new Font(AppTheme.Strong.FontFamily, 16, FontStyle.Bold, GraphicsUnit.Pixel);
        using var center = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        };
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.DrawString(rating.ToString(), font, ink, new RectangleF(personal.HasNote ? -1 : 0, 0, 20, 20), center);
    }
}
