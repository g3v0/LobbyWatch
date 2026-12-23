using System.Drawing.Drawing2D;

// A person on a rounded square, visually distinct from the circular map verdict.
internal static class HostIcon
{
    internal static void Paint(Graphics g, Rectangle box, HostWarning warning)
    {
        if (warning == HostWarning.None || box.Width < 5)
            return;
        var state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(box.Left, box.Top);
            g.ScaleTransform(box.Width / 20f, box.Height / 20f);
            bool cheater = warning.HasFlag(HostWarning.Cheater);
            Color avoid = Color.FromArgb(255, 192, 68);
            using var fill = new SolidBrush(cheater ? Color.FromArgb(255, 94, 89) : avoid);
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
}
