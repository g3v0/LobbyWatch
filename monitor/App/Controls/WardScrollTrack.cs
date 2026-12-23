using System.Drawing.Drawing2D;

// Keep native layout, focus, wheel and keyboard scrolling. Cover only the
// vertical scrollbar gutter. A click pages the viewport and a drag tracks it.
internal sealed class WardScrollTrack : Control
{
    readonly Control view;
    readonly DataGridView? grid;
    readonly VScrollBar? native;
    readonly WardScrollPanel? panel;
    int position,
        page,
        limit,
        grab;
    bool dragging,
        hover;
    internal bool Above => position > 0;
    internal bool Below => position < limit;

    internal static void Attach(Control view)
    {
        var track = new WardScrollTrack(view);
        view.Parent!.Controls.Add(track);
        track.BringToFront();
        track.Sync();
    }

    internal static Panel Wrap(WardScrollPanel view)
    {
        var frame = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = view.BackColor,
        };
        frame.Controls.Add(view);
        Attach(view);
        return frame;
    }

    WardScrollTrack(Control view)
    {
        this.view = view;
        Name = view.Name + "Track";
        AccessibleRole = AccessibleRole.None; // The original accessible scrollbar remains in the tree.
        TabStop = false;
        DoubleBuffered = ResizeRedraw = true;
        BackColor = AppTheme.Surface;
        Visible = false;
        if (view is WardGrid table)
        {
            grid = table;
            table.Track = this;
            native = table.Controls.OfType<VScrollBar>().Single();
            native.VisibleChanged += (_, _) => Sync();
            native.SizeChanged += (_, _) => Sync();
            native.ValueChanged += (_, _) => Sync();
            table.Scroll += (_, _) => Sync();
            table.RowsAdded += (_, _) => Sync();
            table.RowsRemoved += (_, _) => Sync();
        }
        else
        {
            panel = (WardScrollPanel)view;
            panel.Scroll += (_, _) => Sync();
            foreach (Control child in view.Controls)
            {
                child.LocationChanged += (_, _) => Sync();
                child.SizeChanged += (_, _) => Sync();
            }
        }
        view.Layout += (_, _) => Sync();
        view.VisibleChanged += (_, _) => Sync();
        view.SizeChanged += (_, _) => Sync();
    }

    void Sync()
    {
        if (IsDisposed || view.IsDisposed || view.Disposing || Parent == null)
            return;
        bool show = view.Visible && (native?.Visible ?? panel!.VerticalScroll.Visible);
        if (!show)
        {
            position = limit = 0;
            this.SetVisible(false);
            return;
        }
        int next,
            visible,
            max;
        if (grid != null)
        {
            var bounds = native!.Bounds;
            bounds.Offset(view.Location);
            Bounds = bounds;
            next = Math.Max(0, grid.FirstDisplayedScrollingRowIndex);
            visible = Math.Max(1, grid.DisplayedRowCount(false));
            // Rows with notes or team headings can be taller than their neighbors.
            int remaining = native.Bottom - (grid.ColumnHeadersVisible ? grid.ColumnHeadersHeight : 0);
            max = grid.RowCount;
            while (max > 0 && (remaining -= grid.Rows[max - 1].Height) >= 0)
                max--;
            max = Math.Min(max, Math.Max(0, grid.RowCount - 1));
        }
        else
        {
            var scroll = panel!;
            SetBounds(
                view.Left + view.ClientSize.Width,
                view.Top,
                view.Width - view.ClientSize.Width,
                view.ClientSize.Height
            );
            visible = view.ClientSize.Height;
            max = Math.Max(0, scroll.DisplayRectangle.Height - visible);
            next = -scroll.AutoScrollPosition.Y;
        }
        this.SetVisible(true);
        if ((position, page, limit) == (next, visible, max))
            return;
        (position, page, limit) = (next, visible, max);
        Invalidate();
        // ScrollWindow can copy the old edge shadow along with the rows.
        if (grid != null)
            grid.Invalidate();
        else
            panel!.Invalidate(true);
    }

    int ThumbHeight => Math.Min(Height, Math.Max(LogicalToDeviceUnits(32), Height * page / Math.Max(1, limit + page)));
    int Travel => Height - ThumbHeight;
    int ThumbTop => Math.Clamp((int)Math.Round((double)Travel * position / Math.Max(1, limit)), 0, Travel);

    void MoveTo(int value)
    {
        int target = Math.Clamp(value, 0, limit);
        if (grid != null && target < grid.RowCount)
            grid.FirstDisplayedScrollingRowIndex = target;
        else if (panel != null)
            panel.AutoScrollPosition = new(0, target);
        Sync();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
            return;
        grab = e.Y - ThumbTop;
        if (grab < 0 || grab >= ThumbHeight)
            MoveTo(position + (grab < 0 ? -page : page));
        else
        {
            dragging = Capture = true;
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging && Travel > 0)
            MoveTo((int)Math.Round((e.Y - grab) * (double)limit / Travel));
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (view is WardGrid table)
            table.ScrollWheel(e);
        else
            panel!.ScrollWheel(e);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture)
        {
            dragging = false;
            Invalidate();
        }
        base.OnMouseCaptureChanged(e);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int width = Math.Min(Width, LogicalToDeviceUnits(hover || dragging ? 8 : 5));
        if (width <= 0 || ThumbHeight < width + 4)
            return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var ink = new SolidBrush(
            dragging ? AppTheme.Info
            : hover ? AppTheme.Muted
            : Color.FromArgb(91, 115, 144)
        );
        using var shape = WardPaint.Round(new((Width - width) / 2, ThumbTop + 2, width, ThumbHeight - 4), width / 2);
        e.Graphics.FillPath(ink, shape);
    }

    internal static void Shade(Graphics g, Rectangle area, bool above, bool below)
    {
        int depth = Math.Min(area.Height / 3, (int)Math.Round(g.DpiY / 8));
        if (depth < 2 || area.Width < 1)
            return;
        var edge = Color.FromArgb(168, AppTheme.Canvas);
        var clear = Color.FromArgb(0, AppTheme.Canvas);
        void Fade(int y, Color from, Color to)
        {
            var band = new Rectangle(area.Left, y, area.Width, depth);
            using var gradient = new LinearGradientBrush(band, from, to, LinearGradientMode.Vertical)
            {
                WrapMode = WrapMode.TileFlipY,
            };
            g.FillRectangle(gradient, band);
        }
        if (above)
            Fade(area.Top, edge, clear);
        if (below)
            Fade(area.Bottom - depth, clear, edge);
    }
}
