/// <summary>Native keyboard/accessibility tab behavior with a fully dark surface.</summary>
internal sealed class LobbyWatchTabs : TabControl
{
    // The divider already composites the whole tab subtree. Only the tab
    // strip needs our paint here, so avoid a second page-sized buffer.
    protected override bool DoubleBuffered
    {
        get => base.DoubleBuffered && !WardSplit.Composing(this);
        set => base.DoubleBuffered = value;
    }
    int dimmedIndex = -1;
    readonly HashSet<TabPage> pendingPages = [];

    internal void SetPendingChanges(TabPage page, bool pending)
    {
        bool changed = pending ? pendingPages.Add(page) : pendingPages.Remove(page);
        if (!changed)
            return;
        page.AccessibleDescription = pending ? "Unsaved changes" : null;
        if (IsHandleCreated)
            Invalidate(GetTabRect(TabPages.IndexOf(page)));
    }

    internal void DimTab(int index)
    {
        if (dimmedIndex == index)
            return;
        dimmedIndex = index;
        Invalidate();
    }

    readonly Font? headerFont;
    readonly WardIcon[] symbols;

    public LobbyWatchTabs(Font? headerFont = null, params WardIcon[] symbols)
    {
        this.headerFont = headerFont;
        this.symbols = symbols;
        SetStyle(
            ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer,
            true
        );
        Padding =
            symbols.Length > 0 ? new(20, 10)
            : headerFont == null ? new(12, 7)
            : new(16, 9);
        if (headerFont != null)
            Font = headerFont; // Let the native tabs measure the same font we paint.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(AppTheme.Surface);
        if (headerFont != null && TabCount > 0)
        {
            if (symbols.Length > 0)
            {
                using var baseline = new Pen(AppTheme.Border);
                e.Graphics.DrawLine(baseline, 0, DisplayRectangle.Top - 2, Width, DisplayRectangle.Top - 2);
            }
            else
            {
                using var strip = new SolidBrush(AppTheme.Rail);
                e.Graphics.FillRectangle(strip, 0, 0, ClientSize.Width, DisplayRectangle.Top);
            }
        }
        for (int i = 0; i < TabCount; i++)
        {
            Rectangle bounds = GetTabRect(i);
            if (i < symbols.Length)
            {
                DrawNavigationTab(e.Graphics, bounds, i);
                continue;
            }
            using var brush = new SolidBrush(
                i == SelectedIndex ? AppTheme.Selection
                : headerFont != null ? AppTheme.Rail
                : AppTheme.Surface
            );
            e.Graphics.FillRectangle(brush, bounds);
            if (headerFont != null)
                TextRenderer.DrawText(
                    e.Graphics,
                    TabPages[i].Text,
                    headerFont,
                    bounds,
                    i == SelectedIndex ? AppTheme.Ink : AppTheme.Muted,
                    TextFormatFlags.HorizontalCenter
                        | TextFormatFlags.VerticalCenter
                        | TextFormatFlags.SingleLine
                        | TextFormatFlags.NoPrefix
                );
            else
            {
                var role =
                    i == dimmedIndex ? TextRole.Muted
                    : i == SelectedIndex ? TextRole.Strong
                    : TextRole.Value;
                var runs = new[] { new TextRun(TabPages[i].Text, role) };
                int width = Math.Min(bounds.Width, WardText.Measure(runs));
                WardText.Draw(
                    e.Graphics,
                    new(bounds.X + (bounds.Width - width) / 2, bounds.Y, width, bounds.Height),
                    runs
                );
            }
            if (pendingPages.Contains(TabPages[i]))
            {
                // The existing trailing padding keeps both the caption and its hit area still.
                int size = LogicalToDeviceUnits(6);
                int x = bounds.Right - LogicalToDeviceUnits(5) - size;
                var smoothing = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var dot = new SolidBrush(AppTheme.Info);
                e.Graphics.FillEllipse(dot, x, bounds.Top + (bounds.Height - size) / 2, size, size);
                e.Graphics.SmoothingMode = smoothing;
            }
            if (i == SelectedIndex)
            {
                using var accent = new Pen(headerFont != null ? AppTheme.Info : AppTheme.Accent, 2);
                e.Graphics.DrawLine(accent, bounds.Left, bounds.Bottom - 2, bounds.Right - 1, bounds.Bottom - 2);
                if (Focused)
                    ControlPaint.DrawFocusRectangle(
                        e.Graphics,
                        Rectangle.Inflate(bounds, -3, -3),
                        AppTheme.Ink,
                        AppTheme.Selection
                    );
            }
        }
    }

    void DrawNavigationTab(Graphics g, Rectangle bounds, int index)
    {
        bool selected = index == SelectedIndex;
        int gap = LogicalToDeviceUnits(5),
            icon = LogicalToDeviceUnits(16);
        var face = Rectangle.Inflate(bounds, -LogicalToDeviceUnits(2), -LogicalToDeviceUnits(3));
        if (selected)
        {
            using var accent = new SolidBrush(AppTheme.Info);
            int height = LogicalToDeviceUnits(3);
            g.FillRectangle(accent, face.Left, DisplayRectangle.Top - 1 - height, face.Width, height);
        }
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        string caption = TabPages[index].Text;
        int width = TextRenderer.MeasureText(g, caption, Font, Size.Empty, flags).Width;
        int left = face.Left + Math.Max(0, (face.Width - icon - gap - width) / 2);
        WardPaint.Icon(
            g,
            symbols[index],
            new(left, face.Top + (face.Height - icon) / 2, icon, icon),
            selected ? AppTheme.Info : AppTheme.Muted
        );
        var text = Rectangle.FromLTRB(left + icon + gap, face.Top, face.Right, face.Bottom);
        TextRenderer.DrawText(
            g,
            caption,
            Font,
            text,
            selected ? AppTheme.Ink : AppTheme.Muted,
            flags | TextFormatFlags.VerticalCenter
        );
        if (selected && Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(face, -3, -3), AppTheme.Ink, AppTheme.Selection);
    }
}
