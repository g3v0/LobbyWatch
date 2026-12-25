using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using LobbyWatch;

// Small vector symbols keep the visual language sharp at any Windows scale.
internal enum WardIcon
{
    Map,
    Players,
    Matches,
    File,
    Settings,
    Guard,
    Shield,
    Check,
    Warning,
    Search,
    Arrow,
    Clock,
    Note,
    Pause,
    Source,
    PopOut,
    Review,
    Question,
    Cross,
    Dash,
    Folder,
    ChevronRight,
    ChevronDown,
    Filter,
    Copy,
    Add,
    Edit,
    Logo,
    ArrowUp,
}

internal static class WardPaint
{
    public static GraphicsPath Round(RectangleF r, float radius = 8)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        if (d <= 0)
            return p;
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static Color Tint(Color c) => Color.FromArgb(26 + c.R / 9, 35 + c.G / 9, 47 + c.B / 9);

    public static void Icon(Graphics g, WardIcon icon, Rectangle bounds, Color color, float strokeWidth = 1.65f)
    {
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(bounds.X, bounds.Y);
        g.ScaleTransform(bounds.Width / 24f, bounds.Height / 24f);
        using var p = new Pen(color, strokeWidth)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        void Lines(params PointF[] points) => g.DrawLines(p, points);
        switch (icon)
        {
            case WardIcon.Logo:
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                var logo = AppTheme.Logo;
                if (color.A == 255)
                    g.DrawImage(logo, 0, 0, 24, 24);
                else
                {
                    using var attributes = new ImageAttributes();
                    attributes.SetColorMatrix(new ColorMatrix { Matrix33 = color.A / 255f });
                    g.DrawImage(
                        logo,
                        new Rectangle(0, 0, 24, 24),
                        0,
                        0,
                        logo.Width,
                        logo.Height,
                        GraphicsUnit.Pixel,
                        attributes
                    );
                }
                break;
            case WardIcon.Edit:
                Lines(new(4, 16), new(16, 4), new(20, 8), new(8, 20), new(3, 21), new(4, 16));
                g.DrawLine(p, 13, 7, 17, 11);
                break;
            case WardIcon.Filter:
                Lines(new(3, 5), new(21, 5), new(14, 13), new(14, 19), new(10, 21), new(10, 13), new(3, 5));
                break;
            case WardIcon.Map:
                Lines(
                    new(3, 5),
                    new(9, 3),
                    new(15, 6),
                    new(21, 4),
                    new(21, 19),
                    new(15, 21),
                    new(9, 18),
                    new(3, 20),
                    new(3, 5)
                );
                g.DrawLine(p, 9, 3, 9, 18);
                g.DrawLine(p, 15, 6, 15, 21);
                break;
            case WardIcon.Guard:
            case WardIcon.Shield:
                Lines(
                    new(12, 2),
                    new(21, 6),
                    new(20, 14),
                    new(17, 19),
                    new(12, 22),
                    new(7, 19),
                    new(4, 14),
                    new(3, 6),
                    new(12, 2)
                );
                if (icon == WardIcon.Shield)
                    Lines(new(8, 12), new(11, 15), new(16, 9));
                break;
            case WardIcon.Question:
                g.DrawEllipse(p, 2, 2, 20, 20);
                g.DrawArc(p, 8, 6, 8, 7, 190, 260);
                g.DrawLine(p, 12, 13, 12, 15);
                g.DrawEllipse(p, 11.5f, 17, 1, 1);
                break;
            case WardIcon.Cross:
                Lines(new(5, 5), new(19, 19));
                Lines(new(5, 19), new(19, 5));
                break;
            case WardIcon.Dash:
                Lines(new(5, 12), new(19, 12));
                break;
            case WardIcon.Check:
                Lines(new(5, 12), new(10, 17), new(20, 6));
                break;
            case WardIcon.Players:
                g.DrawEllipse(p, 8, 3, 7, 7);
                g.DrawArc(p, 4, 13, 15, 10, 180, 180);
                g.DrawArc(p, 16, 5, 5, 5, 250, 220);
                g.DrawArc(p, 17, 13, 6, 8, 250, 100);
                break;
            case WardIcon.Matches:
                Lines(new(4, 3), new(9, 6), new(19, 18));
                Lines(new(3, 4), new(6, 9), new(18, 19));
                g.DrawLine(p, 14, 19, 19, 14);
                Lines(new(20, 3), new(15, 6), new(5, 18));
                Lines(new(21, 4), new(18, 9), new(6, 19));
                g.DrawLine(p, 5, 14, 10, 19);
                break;
            case WardIcon.Warning:
                Lines(new(12, 3), new(22, 21), new(2, 21), new(12, 3));
                g.DrawLine(p, 12, 9, 12, 14);
                g.DrawEllipse(p, 11.5f, 17, 1, 1);
                break;
            case WardIcon.Search:
                g.DrawEllipse(p, 3, 3, 12, 12);
                g.DrawLine(p, 14, 14, 21, 21);
                break;
            case WardIcon.Add:
                g.DrawLine(p, 5, 12, 19, 12);
                g.DrawLine(p, 12, 5, 12, 19);
                break;
            case WardIcon.Folder:
                Lines(new(2, 19), new(2, 5), new(9, 5), new(11, 8), new(20, 8), new(20, 11));
                Lines(new(2, 19), new(6, 11), new(22, 11), new(18, 19), new(2, 19));
                break;
            case WardIcon.Copy:
                g.DrawRectangle(p, 8, 8, 12, 13);
                Lines(new(5, 16), new(3, 16), new(3, 3), new(15, 3), new(15, 5));
                break;
            case WardIcon.Arrow:
                g.DrawLine(p, 4, 12, 20, 12);
                Lines(new(14, 6), new(20, 12), new(14, 18));
                break;
            case WardIcon.ArrowUp:
                g.DrawLine(p, 12, 4, 12, 20);
                Lines(new(5, 11), new(12, 4), new(19, 11));
                break;
            case WardIcon.ChevronRight:
                Lines(new(9, 6), new(15, 12), new(9, 18));
                break;
            case WardIcon.ChevronDown:
                Lines(new(6, 9), new(12, 15), new(18, 9));
                break;
            case WardIcon.Clock:
                g.DrawEllipse(p, 3, 3, 18, 18);
                Lines(new(12, 7), new(12, 12), new(16, 14));
                break;
            case WardIcon.Pause:
                g.DrawLine(p, 8, 5, 8, 19);
                g.DrawLine(p, 16, 5, 16, 19);
                break;
            case WardIcon.Settings:
                g.DrawEllipse(p, 5, 5, 14, 14);
                g.DrawEllipse(p, 9, 9, 6, 6);
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    g.DrawLine(
                        p,
                        12 + (float)Math.Cos(a) * 8,
                        12 + (float)Math.Sin(a) * 8,
                        12 + (float)Math.Cos(a) * 10,
                        12 + (float)Math.Sin(a) * 10
                    );
                }
                break;
            case WardIcon.PopOut:
                Lines(new(12, 4), new(4, 4), new(4, 20), new(20, 20), new(20, 12));
                Lines(new(14, 2), new(22, 2), new(22, 10));
                g.DrawLine(p, 22, 2, 11, 13);
                break;
            case WardIcon.Review:
                Lines(new(8, 4), new(4, 4), new(4, 22), new(20, 22), new(20, 4), new(16, 4));
                g.DrawRectangle(p, 8, 2, 8, 4);
                Lines(new(8, 14), new(11, 17), new(17, 11));
                break;
            case WardIcon.Source:
                g.DrawEllipse(p, 3, 3, 18, 18);
                g.DrawEllipse(p, 8, 3, 8, 18);
                g.DrawLine(p, 3, 12, 21, 12);
                break;
            default:
                Lines(new(5, 2), new(14, 2), new(20, 8), new(20, 22), new(5, 22), new(5, 2));
                Lines(new(14, 2), new(14, 8), new(20, 8));
                g.DrawLine(p, 9, 13, 16, 13);
                g.DrawLine(p, 9, 17, 16, 17);
                break;
        }
        g.Restore(state);
    }
}

internal sealed class WardButton : Button
{
    protected override CreateParams CreateParams
    {
        get
        {
            // This control paints its own surface, including user-selected
            // alert swatches. Native dark button painting must not replace it.
            SetStyle(ControlStyles.ApplyThemingImplicitly, false);
            return base.CreateParams;
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public WardIcon? Symbol { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public bool Navigation { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public bool Selected
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Invalidate();
            if (IsHandleCreated)
                AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() =>
        Navigation ? new NavigationAccessibleObject(this) : base.CreateAccessibilityInstance();

    sealed class NavigationAccessibleObject(WardButton button) : ButtonBaseAccessibleObject(button)
    {
        public override AccessibleRole Role => AccessibleRole.PushButton;
        public override AccessibleStates State =>
            base.State
            | (button.Selected ? AccessibleStates.Selected | AccessibleStates.Pressed : AccessibleStates.None);
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public Color? SwatchColor { get; set; }
    internal Rectangle SwatchBounds =>
        new(
            (int)Math.Round(10 * DeviceDpi / 96f),
            (Height - (int)Math.Round(14 * DeviceDpi / 96f)) / 2,
            (int)Math.Round(14 * DeviceDpi / 96f),
            (int)Math.Round(14 * DeviceDpi / 96f)
        );
    bool hover;

    public WardButton()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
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

    Rectangle TextBounds(int width)
    {
        if (SwatchColor != null)
        {
            int left = SwatchBounds.Right + (int)Math.Round(8 * DeviceDpi / 96f);
            return new(left, 0, Math.Max(1, width - left - 8), Height);
        }
        return Symbol != null ? new(44, 0, width - 54, Height) : new(12, 0, width - 24, Height);
    }

    internal bool CanShowText(string text, int width) =>
        TextRenderer.MeasureText(text, Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width
        <= TextBounds(width).Width;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? AppTheme.Canvas);
        bool contrast = SystemInformation.HighContrast;
        bool highlight = Selected || hover && Enabled;
        Color hoverFill = !FlatAppearance.MouseOverBackColor.IsEmpty
            ? FlatAppearance.MouseOverBackColor
            : AppTheme.RailHover;
        Color disabledBg =
            Navigation ? AppTheme.Rail
            : BackColor == AppTheme.Accent ? Color.FromArgb(30, 52, 78)
            : BackColor == AppTheme.DangerSurface ? Color.FromArgb(36, 26, 34)
            : BackColor == AppTheme.Canvas ? AppTheme.Canvas
            : AppTheme.Inset;
        Color bg =
            contrast ? (highlight ? SystemColors.Highlight : SystemColors.Control)
            : !Enabled ? disabledBg
            : Selected ? AppTheme.RailHover
            : hover ? hoverFill
            : BackColor;
        Color ink =
            contrast
                ? (
                    !Enabled ? SystemColors.GrayText
                    : highlight ? SystemColors.HighlightText
                    : SystemColors.ControlText
                )
            : Enabled ? ForeColor
            : AppTheme.DisabledInk;
        using var path = WardPaint.Round(new Rectangle(0, 0, Width - 1, Height - 1), 7);
        using var fill = new SolidBrush(bg);
        g.FillPath(fill, path);
        if (contrast || !Navigation && FlatAppearance.BorderSize > 0)
        {
            Color borderColor =
                contrast ? ink
                : !Enabled ? AppTheme.DisabledBorder
                : FlatAppearance.BorderColor.IsEmpty ? AppTheme.Border
                : FlatAppearance.BorderColor;
            using var border = new Pen(borderColor);
            g.DrawPath(border, path);
        }
        if (Selected)
        {
            using var line = new Pen(contrast ? ink : AppTheme.SelectionAccent, 3);
            g.DrawLine(line, 1, 10, 1, Height - 10);
        }
        if (Symbol is { } symbol)
        {
            bool iconOnly = Text.Length == 0;
            int size = iconOnly ? (int)Math.Round(20 * DeviceDpi / 96f) : 20;
            WardPaint.Icon(
                g,
                symbol,
                new(iconOnly ? (Width - size) / 2 : 14, (Height - size) / 2, size, size),
                Selected && !contrast ? Color.FromArgb(140, 210, 255) : ink
            );
        }
        if (SwatchColor is { } swatch)
        {
            using var chip = WardPaint.Round(SwatchBounds, 3);
            using var brush = new SolidBrush(swatch);
            using var outline = new Pen(AppTheme.Muted);
            g.FillPath(brush, chip);
            g.DrawPath(outline, chip);
        }
        if (Text.Length > 0)
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                TextBounds(Width),
                ink,
                TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPrefix
                    | (
                        Navigation || Symbol != null || SwatchColor != null
                            ? TextFormatFlags.Left
                            : TextFormatFlags.HorizontalCenter
                    )
            );
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, new Rectangle(4, 4, Width - 8, Height - 8), ink, bg);
    }

    public override Size GetPreferredSize(Size proposedSize) => SizeForCaption(Text);

    internal Size SizeForCaption(string caption)
    {
        if (Symbol != null && caption.Length == 0)
        {
            int size = (int)Math.Round(36 * DeviceDpi / 96f);
            return new(Math.Max(MinimumSize.Width, size), Math.Max(MinimumSize.Height, size));
        }
        var text = TextRenderer.MeasureText(caption, Font);
        return new(
            Math.Max(MinimumSize.Width, text.Width + Padding.Horizontal + (Symbol != null ? 36 : 12)),
            Math.Max(MinimumSize.Height, Math.Max(34, text.Height + Padding.Vertical + 8))
        );
    }
}

internal sealed class WardProgressBar : ProgressBar
{
    readonly System.Windows.Forms.Timer pulse = new() { Interval = 35 };
    float phase;

    public WardProgressBar()
    {
        SetStyle(
            ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw,
            true
        );
        pulse.Tick += (_, _) =>
        {
            if (!Visible || Style != ProgressBarStyle.Marquee)
            {
                pulse.Stop();
                return;
            }
            phase = (phase + 0.035f) % 1.4f;
            Invalidate();
        };
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public new ProgressBarStyle Style
    {
        get => base.Style;
        set
        {
            if (base.Style == value)
                return;
            base.Style = value;
            SyncPulse();
            Invalidate();
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public new int Value
    {
        get => base.Value;
        set
        {
            if (base.Value == value)
                return;
            base.Value = value;
            Invalidate();
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public new int Maximum
    {
        get => base.Maximum;
        set
        {
            if (base.Maximum == value)
                return;
            base.Maximum = value;
            Invalidate();
        }
    }

    void SyncPulse()
    {
        bool run = Visible && IsHandleCreated && Style == ProgressBarStyle.Marquee;
        if (run && !pulse.Enabled)
            pulse.Start();
        else if (!run && pulse.Enabled)
            pulse.Stop();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        SyncPulse();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SyncPulse();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? AppTheme.Canvas);
        if (Width <= 2 || Height <= 2)
            return;
        bool contrast = SystemInformation.HighContrast;
        var track = new Rectangle(0, 0, Width - 1, Height - 1);
        float radius = Math.Min(Height / 2f, 5f);
        using var path = WardPaint.Round(track, radius);
        using var trackFill = new SolidBrush(contrast ? SystemColors.Control : AppTheme.Inset);
        using var trackBorder = new Pen(contrast ? SystemColors.WindowText : AppTheme.Border);
        g.FillPath(trackFill, path);

        var inner = Rectangle.Inflate(track, -1, -1);
        if (inner.Width > 0 && inner.Height > 0)
        {
            var saved = g.Save();
            g.SetClip(path, CombineMode.Intersect);
            using var barFill = new SolidBrush(contrast ? SystemColors.Highlight : AppTheme.Accent);
            if (Style == ProgressBarStyle.Marquee)
            {
                int seg = Math.Max(inner.Height * 2, inner.Width * 28 / 100);
                int x = (int)((phase - 0.35f) * (inner.Width + seg)) - seg / 2;
                using var fillPath = WardPaint.Round(new RectangleF(inner.X + x, inner.Y, seg, inner.Height), radius);
                g.FillPath(barFill, fillPath);
            }
            else
            {
                int range = Math.Max(1, Maximum - Minimum);
                float fraction = Math.Clamp((Value - Minimum) / (float)range, 0f, 1f);
                int fillWidth = (int)Math.Round(inner.Width * fraction);
                if (fillWidth > 0)
                {
                    using var fillPath = WardPaint.Round(
                        new RectangleF(inner.X, inner.Y, Math.Max(fillWidth, inner.Height), inner.Height),
                        radius
                    );
                    g.FillPath(barFill, fillPath);
                }
            }
            g.Restore(saved);
        }
        g.DrawPath(trackBorder, path);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            pulse.Dispose();
        base.Dispose(disposing);
    }
}

internal class WardCard : Panel
{
    protected virtual Color CardBorder => AppTheme.Border;

    public WardCard()
    {
        // Repaint the old rounded corners too. Painting just the newly exposed
        // strip leaves a trail of borders as the pane grows a few pixels at a time.
        ResizeRedraw = true;
        DoubleBuffered = true;
        BackColor = AppTheme.Surface;
        Padding = new(16);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? AppTheme.Canvas);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = WardPaint.Round(new Rectangle(0, 0, Width - 1, Height - 1), 10);
        using var fill = new SolidBrush(BackColor);
        using var pen = new Pen(CardBorder);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
    }
}

internal static class WardChip
{
    internal const int Gap = 6;
    static readonly Font hashWarningFont = new(AppTheme.ChipFont.FontFamily, 8.5f, AppTheme.ChipFont.Style);
    static readonly Dictionary<MapDisplayCategory, Color> defaults = Enum.GetValues<MapDisplayCategory>()
        .ToDictionary(
            category => category,
            category => ColorTranslator.FromHtml(CategoryPresentationSettings.Default(category).ColorRgb)
        );
#if !LOBBYWATCH_DISTRIBUTION
    // Smoke checks observe what each control actually painted, including owner-drawn grid cells.
    [ThreadStatic]
    internal static Action<MapFlags, Font, Rectangle, int>? ObservePaint;
#endif

    internal static int Px(int logical, int dpi) => (int)Math.Round(logical * dpi / 96.0);

    internal static int Height(int dpi, bool compact = false) =>
        Math.Max(Px(compact ? 20 : 24, dpi), WardText.LineHeight(AppTheme.ChipFont) + Px(compact ? 2 : 4, dpi));

    internal static Font FontFor(MapFlags flag) =>
        flag.HasFlag(MapFlags.OfficialNameDifferentHash) ? hashWarningFont : AppTheme.ChipFont;

    static readonly Color advertisedGreen = ColorTranslator.FromHtml(
        CompactMapStatus.Faded(CategoryPresentationSettings.Default(MapDisplayCategory.Trusted).ColorRgb)
    );

    // Keep the chosen accent intact. Only soften the default verified green.
    internal static Color ReleaseColor(Color color, MapFlags flags) =>
        flags.HasFlag(MapFlags.OlderRelease) && color.ToArgb() == AppTheme.Good.ToArgb()
            ? Color.FromArgb(112, 202, 150)
            : color;

    // Default swatches were selected for filled surfaces. Use the History palette
    // for outlines, but keep custom colors and the dimmer advertised green.
    internal static Color VerdictColor(
        MapDisplayCategory category,
        Color swatch,
        bool strong,
        bool suspicious,
        MapReputationKind? kind = null,
        MapFlags flags = MapFlags.None
    )
    {
        if (suspicious)
            return AppTheme.FakeMap;
        if (category == MapDisplayCategory.Trusted && !strong && swatch.ToArgb() == advertisedGreen.ToArgb())
            return Color.FromArgb(135, 186, 158);
        if (swatch.ToArgb() != defaults[category].ToArgb())
            return swatch;
        return category switch
        {
            MapDisplayCategory.Trusted when strong => ReleaseColor(AppTheme.Good, flags),
            MapDisplayCategory.KnownCheat => AppTheme.Danger,
            MapDisplayCategory.ReviewRequired => AppTheme.Suspicious,
            MapDisplayCategory.Unknown when kind == MapReputationKind.UnofficialVariant => AppTheme.Variant,
            MapDisplayCategory.Unknown
                when kind is MapReputationKind.PartlyScanned or MapReputationKind.ScanIncomplete => AppTheme.Warning,
            MapDisplayCategory.Unknown => AppTheme.Unverified,
            _ => swatch,
        };
    }

    static int PaddingWidth(int dpi, bool compact) => Px(compact ? 6 : 8, dpi);

    static int IconWidth(int dpi, bool compact) => Px(compact ? 17 : 20, dpi);

    internal static int Width(
        string text,
        WardIcon? icon,
        int dpi,
        MapFlags flag = MapFlags.None,
        bool compact = false
    ) =>
        WardText.LineWidth(text, FontFor(flag))
        + 2 * PaddingWidth(dpi, compact)
        + (icon == null ? 0 : IconWidth(dpi, compact));

    // Keep the exact outline, even for a very dark custom swatch. Lighten the
    // lettering and symbol only when necessary on the dark badge background.
    internal static Color Ink(Color accent)
    {
        static double Linear(byte component)
        {
            double x = component / 255.0;
            return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4);
        }
        static double Light(Color c) => .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B) + .05;
        if (Light(accent) >= 4.5 * Light(AppTheme.Inset))
            return accent;
        var lighter = AppTheme.ReadableAccent(accent);
        return Light(lighter) >= 4.5 * Light(AppTheme.Inset) ? lighter : AppTheme.Ink;
    }

    // The inline lobby caption uses a transparent center so clicks reach the game.
    internal static void Frame(Graphics g, Rectangle box, Color outline, Color backing, int dpi)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = WardPaint.Round(box, Math.Min(Px(6, dpi), Math.Min(box.Height, box.Width) / 2));
        using var fill = new SolidBrush(backing);
        using var pen = new Pen(outline);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);
        g.SmoothingMode = smoothing;
    }

    internal static void Draw(
        Graphics g,
        Rectangle slot,
        string text,
        WardIcon? icon,
        Color color,
        int dpi,
        MapFlags flag = MapFlags.None,
        Color? outlineBackground = null,
        bool compact = false
    )
    {
        int h = Height(dpi, compact),
            w = Math.Min(slot.Width, Width(text, icon, dpi, flag, compact));
        if (w < 2 || slot.Height < 1)
            return;
        var box = new Rectangle(slot.X, slot.Y + (slot.Height - h) / 2, w - 1, h - 1);
        var font = FontFor(flag);
#if !LOBBYWATCH_DISTRIBUTION
        ObservePaint?.Invoke(flag, font, box, dpi);
#endif
        Frame(
            g,
            box,
            flag == MapFlags.None ? color : WardFlagIcons.Color(flag),
            outlineBackground ?? AppTheme.Inset,
            dpi
        );
        var ink = Ink(color);
        int pad = PaddingWidth(dpi, compact),
            x = box.Left + pad,
            size = Px(compact ? 13 : 15, dpi);
        if (icon is { } symbol)
        {
            WardPaint.Icon(g, symbol, new(x, box.Y + (h - size) / 2, size, size), ink);
            x += IconWidth(dpi, compact);
        }
        WardFlagIcons.DrawText(g, flag, text, font, new(x, box.Y, Math.Max(0, slot.X + w - pad - x), h), ink);
    }
}

internal sealed class WardPill : Label
{
    WardIcon? symbol;

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal WardIcon? Symbol
    {
        get => symbol;
        set
        {
            if (symbol != value)
            {
                symbol = value;
                Invalidate();
            }
        }
    }
    MapFlags flag;

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal MapFlags Flag
    {
        get => flag;
        set
        {
            if (flag == value)
                return;
            flag = value;
            Font = WardChip.FontFor(flag);
        }
    }
    internal int NeededWidth => WardChip.Width(Text, Symbol, DeviceDpi, Flag);

    public WardPill()
    {
        Font = AppTheme.ChipFont;
        ForeColor = AppTheme.Muted;
        Height = WardChip.Height(DeviceDpi);
        Margin = Padding.Empty;
        UseMnemonic = false;
    }

    protected override void OnPaint(PaintEventArgs e) =>
        WardChip.Draw(e.Graphics, ClientRectangle, Text, Symbol, ForeColor, DeviceDpi, Flag);
}

internal static class WardFlagIcons
{
    // A verified copy can coexist with a different file in use. Keep the copy's
    // verdict chip intact, but make the standalone indicator warn about the game.
    public static (WardIcon Symbol, Color Ink) Indicator(MapFlags flags, WardIcon symbol, Color ink)
    {
        var primary = MapFlagText.Primary(flags);
        return MapFlagText.Serious(primary) ? (For(primary), Color(primary)) : (symbol, ink);
    }

    public static void DrawText(Graphics g, MapFlags flag, string text, Font font, Rectangle bounds, Color color)
    {
        const TextFormatFlags format =
            TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine
            | TextFormatFlags.NoPrefix
            | TextFormatFlags.NoPadding
            | TextFormatFlags.EndEllipsis;
        if (flag.HasFlag(MapFlags.OfficialNameDifferentHash))
        {
            string prefix = MapFlagText.HashFailure;
            // Measured without the ellipsis flag: with it, an empty proposed size comes back
            // as the width of "H…", and the red words were drawn as that.
            int width = Math.Min(
                bounds.Width,
                TextRenderer
                    .MeasureText(
                        g,
                        prefix,
                        font,
                        new Size(int.MaxValue, int.MaxValue),
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding
                    )
                    .Width
            );
            TextRenderer.DrawText(
                g,
                prefix,
                font,
                new Rectangle(bounds.Location, new Size(width, bounds.Height)),
                AppTheme.Danger,
                format
            );
            bounds.X += width;
            bounds.Width -= width;
            text = text[prefix.Length..];
            color = AppTheme.Suspicious;
        }
        if (bounds.Width > 0)
            TextRenderer.DrawText(g, text, font, bounds, color, format);
    }

    public static Color HeadlineColor(MapFlags flag) => MapFlagText.Suspicious(flag) ? AppTheme.Danger : Color(flag);

    public static WardIcon For(MapFlags flag) =>
        flag switch
        {
            MapFlags.OfficialNameDifferentHash or MapFlags.UnpublishedVersion => WardIcon.Warning,
            MapFlags.SameNameDifferentFile => WardIcon.File,
            MapFlags.OlderRelease or MapFlags.OlderUnsupported or MapFlags.AnnouncedVersion => WardIcon.Clock,
            MapFlags.NewerUnconfirmed => WardIcon.ArrowUp,
            _ => WardIcon.Warning,
        };

    /// <summary>
    /// Red when the game is using a file that is not the advertised one; dark orange for a map
    /// that has a publisher's name and another hash; blue for a note about a shared file name.
    /// </summary>
    public static Color Color(MapFlags flag)
    {
        if (MapFlagText.Serious(flag))
            return AppTheme.Danger;
        if (flag is MapFlags.OlderUnsupported or MapFlags.AnnouncedVersion or MapFlags.NewerUnconfirmed)
            return AppTheme.Unverified;
        return MapFlagText.Suspicious(flag) ? AppTheme.Suspicious : AppTheme.Info;
    }
}

internal sealed class WardFlags : Control
{
    readonly WardPill pill = new() { Name = "MapFlag0", Visible = false };
    MapFlags flags;

    public WardFlags()
    {
        TabStop = false;
        Controls.Add(pill);
        Height = WardChip.Height(DeviceDpi);
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal MapFlags Flags
    {
        get => flags;
        set
        {
            if (flags == value)
                return;
            flags = value;
            var primary = MapFlagText.Primary(flags);
            pill.Flag = primary;
            pill.Symbol = WardFlagIcons.For(primary);
            pill.ForeColor = WardFlagIcons.HeadlineColor(primary);
            pill.Text = MapFlagText.Headline(primary);
            pill.AccessibleName = pill.Text;
            pill.AccessibleDescription = MapFlagText.Label(primary);
            ControlHelp.SetDetail(pill, pill.AccessibleDescription);
            pill.SetVisible(primary != MapFlags.None);
            Arrange();
        }
    }

    internal int NeededWidth => flags == MapFlags.None ? 0 : pill.NeededWidth;
    internal (string Text, Rectangle Bounds, int Needed)[] Shown =>
        flags == MapFlags.None ? [] : [(pill.Text, pill.Bounds, NeededWidth)];

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Arrange();
    }

    void Arrange()
    {
        if (pill != null)
            pill.SetBounds(0, 0, Math.Min(Width, NeededWidth), WardChip.Height(DeviceDpi));
    }
}

/// <summary>
/// Two panes side by side or stacked with a bar between them to drag. The stock
/// SplitContainer repaints its bar through a temporary Graphics on every layout
/// and throws from GDI+ when its window is not on screen, so this lays the two
/// children out itself. Resizing preserves the chosen proportion within pane minima.
/// </summary>
internal sealed class WardSplit : Panel
{
    // The hover and press happen before pane composition starts. Present
    // all three dots together even when the pointer hasn't moved yet.
    sealed class Grip : Control
    {
        public Grip() => DoubleBuffered = true;
    }

    int Bar => LogicalToDeviceUnits(12);
    readonly Grip bar = new()
    {
        Cursor = Cursors.VSplit,
        TabStop = true,
        AccessibleRole = AccessibleRole.Separator,
    };
    readonly bool stacked;
    int Room => Math.Max(0, (stacked ? ClientSize.Height : ClientSize.Width) - Bar);

    // A content-sized default still gives way to the user's divider position.
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal Func<int, int>? PreferredFirstSize { get; init; }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal double? DefaultShare { get; init; }
    double InitialShare =>
        PreferredFirstSize is { } size
            ? size(Room) / (double)Math.Max(1, Room)
            : DefaultShare ?? (stacked ? Math.Max(0.54, 1 - 14.0 * AppTheme.Body.Height / Math.Max(1, Room)) : 0.6);
    Control? first,
        second;
    double? chosenShare;
    bool dragging,
        hover;
    double? beforeDrag;
    int grab;
    const int FrameMs = 16;
    readonly System.Windows.Forms.Timer dragTimer = new() { Interval = FrameMs };
    long nextFrame,
        burstUntil;
    bool framePosted;
    int pendingPosition;

    // Share measurements between layout and paint, only for this drag.
    [ThreadStatic]
    static WardSplit? composing;
    Size? oldBuffer;

    internal static bool Composing(Control child) => composing?.Contains(child) == true;

    WardText.Measurements? measurements;
    internal static WardText.Measurements? CurrentMeasurements => composing?.measurements;
#if !LOBBYWATCH_DISTRIBUTION
    internal Action<long, long, long>? FrameMeasured;
#endif

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public int FirstMinimum { get; set; } = 320;

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public int SecondMinimum { get; set; } = 300;

    /// <summary>Raised for a completed drag, keyboard adjustment or reset. Window resizing is temporary.</summary>
    public event Action<double>? ShareChosen;

    /// <summary>The share of available space, less the bar, given to the first pane.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public double Share
    {
        get => chosenShare ?? InitialShare;
        set
        {
            double? next = double.IsFinite(value) ? Math.Clamp(value, 0.1, 0.9) : null;
            if (chosenShare != next)
            {
                chosenShare = next;
                PerformLayout();
            }
        }
    }
    internal Rectangle BarBounds => bar.Bounds;
    internal bool HasChosenShare => chosenShare.HasValue;

    // Nested tabs and grids paint in separate windows. Present them together
    // during a drag, and explicitly finish each frame in PaintDragFrame even
    // when new mouse input keeps the normal WM_PAINT queue from draining.
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            if (oldBuffer.HasValue)
                p.ExStyle |= WS_EX_COMPOSITED;
            return p;
        }
    }

    [DllImport("user32.dll")]
    static extern bool RedrawWindow(nint window, nint rect, nint region, uint flags);

    [DllImport("user32.dll")]
    static extern nint SendMessageW(nint window, int message, nint wParam, nint lParam);

    // Input takes precedence over WM_PAINT and WM_TIMER. Paint the first move
    // immediately, then sample the newest position on the input path itself.
    // The timer only catches up if the pointer stops between frames.
    void DragTo(int position)
    {
        pendingPosition = position;
        long now = Stopwatch.GetTimestamp();
        if (now < nextFrame)
        {
            dragTimer.Start();
            return;
        }
        // When a frame used its whole budget, coalesce a burst of synchronous
        // moves in one message-loop turn without waiting for another timer tick.
        if (now < burstUntil)
        {
            if (!framePosted)
            {
                framePosted = true;
                BeginInvoke(() =>
                {
                    if (framePosted)
                        PaintDragFrame();
                });
            }
            return;
        }
        PaintDragFrame();
    }

    void PaintDragFrame()
    {
        framePosted = false;
        dragTimer.Stop();
        if (!dragging || !IsHandleCreated || Disposing)
            return;
        long start = Stopwatch.GetTimestamp();
        if (
            !TryMove(pendingPosition, out double share)
            || singlePane != null
            || second is not { Visible: true, IsHandleCreated: true }
        )
            return;
        if (!oldBuffer.HasValue)
            BeginComposition();
        var prior = composing;
        composing = this;
        try
        {
            RenderDragFrame(second.Handle, share, start);
        }
        finally
        {
            composing = prior;
        }

        // Carry small scheduling errors forward, but never chase missed frames.
        long tick = Stopwatch.Frequency / 60;
        nextFrame = Math.Clamp(nextFrame + tick, start + tick - Stopwatch.Frequency / 500, start + tick);
        burstUntil = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000;
    }

    void RenderDragFrame(nint moving, double share, long start)
    {
        // A native combo or edit box can force a paint while its siblings
        // still have their old bounds. Hold only the pane whose origin moves,
        // for this layout pass only. Never suspend the grip or the message loop.
        const int WM_SETREDRAW = 0x000B;
        SendMessageW(moving, WM_SETREDRAW, 0, 0);
        try
        {
            Share = share;
        }
        finally
        {
            SendMessageW(moving, WM_SETREDRAW, 1, 0);
            RedrawWindow(moving, 0, 0, 0x0485); // INVALIDATE | ERASE | FRAME | ALLCHILDREN
        }
        bar.Invalidate();
        // Flush the composed frame now, even with more mouse input pending.
#if !LOBBYWATCH_DISTRIBUTION
        long laidOut = Stopwatch.GetTimestamp();
#endif
        RedrawWindow(Handle, 0, 0, 0x0180); // RDW_ALLCHILDREN | RDW_UPDATENOW
#if !LOBBYWATCH_DISTRIBUTION
        FrameMeasured?.Invoke(start, laidOut, Stopwatch.GetTimestamp());
#endif
    }

    const int GWL_EXSTYLE = -20,
        WS_EX_COMPOSITED = 0x02000000;

    [DllImport("user32.dll")]
    static extern int GetWindowLongW(nint window, int index);

    [DllImport("user32.dll")]
    static extern int SetWindowLongW(nint window, int index, int value);

    void BeginComposition()
    {
        // Wait for a real move. Composing the click alone repaints the old
        // layout. WinForms can reuse its backing store for the grids and
        // scrollable document if they fit within the buffer limit.
        var context = BufferedGraphicsManager.Current;
        var previous = context.MaximumBuffer;
        measurements = new();
        oldBuffer = previous;
        context.MaximumBuffer = new Size(
            Math.Max(previous.Width, ClientSize.Width + 1),
            Math.Max(previous.Height, ClientSize.Height * 2 + 1)
        );
        SetWindowLongW(Handle, GWL_EXSTYLE, GetWindowLongW(Handle, GWL_EXSTYLE) | WS_EX_COMPOSITED);
    }

    void SetDragging(bool value)
    {
        if (dragging == value)
            return;
        dragging = value;
        if (!value && oldBuffer is { } previous)
        {
            oldBuffer = null;
            BufferedGraphicsManager.Current.MaximumBuffer = previous;
            measurements = null;
            // UpdateStyles would invalidate all descendants just after the
            // final composed frame, exposing partially repainted controls.
            if (IsHandleCreated && !Disposing)
                SetWindowLongW(Handle, GWL_EXSTYLE, GetWindowLongW(Handle, GWL_EXSTYLE) & ~WS_EX_COMPOSITED);
        }
        dragTimer.Stop();
        framePosted = false;
        nextFrame = burstUntil = 0;
        if (Disposing || !IsHandleCreated)
            return;
        if (bar.Capture != value)
            bar.Capture = value;
        bar.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SetDragging(false);
            dragTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    public WardSplit(bool stacked = false, string? label = null)
    {
        this.stacked = stacked;
        dragTimer.Tick += (_, _) => PaintDragFrame();
        if (stacked)
            bar.Cursor = Cursors.HSplit;
        label ??= stacked ? "Resize upper and lower panes" : "Resize left and right panes";
        bar.AccessibleName = label;
        ControlHelp.Set(
            bar,
            label,
            $"Drag or use the {(stacked ? "up and down" : "left and right")} arrows. Double-click or press Home to reset."
        );
        BackColor = AppTheme.Canvas;
        bar.BackColor = AppTheme.Canvas;
        bar.SizeChanged += (_, _) => bar.Invalidate(); // The grip moves with the center of the bar.
        bar.MouseEnter += (_, _) =>
        {
            hover = true;
            bar.Invalidate();
        };
        bar.MouseLeave += (_, _) =>
        {
            hover = false;
            bar.Invalidate();
        };
        bar.GotFocus += (_, _) => bar.Invalidate();
        bar.LostFocus += (_, _) => bar.Invalidate();
        bar.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            bool active = dragging || hover || bar.Focused;
            using var dot = new SolidBrush(
                SystemInformation.HighContrast ? SystemColors.ControlText
                : active ? AppTheme.Info
                : AppTheme.Muted
            );
            int diameter = LogicalToDeviceUnits(4),
                step = LogicalToDeviceUnits(9);
            for (int i = -1; i <= 1; i++)
                e.Graphics.FillEllipse(
                    dot,
                    (bar.Width - diameter) / 2 + (stacked ? i * step : 0),
                    (bar.Height - diameter) / 2 + (stacked ? 0 : i * step),
                    diameter,
                    diameter
                );
            if (bar.Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(
                    e.Graphics,
                    Rectangle.Inflate(bar.ClientRectangle, -1, -1),
                    dot.Color,
                    bar.BackColor
                );
        };
        bar.PreviewKeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Home or Keys.Left or Keys.Right or Keys.Up or Keys.Down)
                e.IsInputKey = true;
        };
        bar.KeyDown += (_, e) =>
        {
            if (dragging || e.Modifiers != Keys.None)
                return;
            if (e.KeyCode == Keys.Home)
                ResetShare();
            else
            {
                int direction =
                    e.KeyCode == (stacked ? Keys.Up : Keys.Left) ? -1
                    : e.KeyCode == (stacked ? Keys.Down : Keys.Right) ? 1
                    : 0;
                if (direction == 0)
                    return;
                if (TryMove(FirstSize() + direction * LogicalToDeviceUnits(16), out double share))
                {
                    Share = share;
                    ShareChosen?.Invoke(Share);
                }
            }
            e.SuppressKeyPress = true;
        };
        bar.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
                return;
            beforeDrag = chosenShare;
            grab = stacked ? e.Y : e.X;
            SetDragging(true);
        };
        bar.MouseCaptureChanged += (_, _) =>
        {
            if (!dragging || bar.Capture)
                return;
            Share = beforeDrag ?? double.NaN;
            SetDragging(false);
        };
        int PointerPosition(MouseEventArgs e) => (stacked ? bar.Top + e.Y : bar.Left + e.X) - grab;
        bar.MouseMove += (_, e) =>
        {
            if (dragging)
                DragTo(PointerPosition(e));
        };
        bar.MouseUp += (_, e) =>
        {
            if (!dragging || e.Button != MouseButtons.Left)
                return;
            // Mouse-up can be newer than both the last move and the last frame.
            pendingPosition = PointerPosition(e);
            PaintDragFrame();
            SetDragging(false);
            if (beforeDrag != chosenShare)
                ShareChosen?.Invoke(Share);
        };
        bar.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ResetShare();
        };
        Controls.Add(bar);
    }

    bool TryMove(int position, out double share)
    {
        share = 0;
        int room = Room;
        if (room <= FirstMinimum + SecondMinimum)
            return false;
        int size = Math.Clamp(position, FirstMinimum, room - SecondMinimum);
        if (size == FirstSize())
            return false;
        share = Math.Clamp((double)size / room, 0.1, 0.9);
        return share != chosenShare;
    }

    void ResetShare()
    {
        SetDragging(false);
        Share = double.NaN;
        bar.Invalidate();
        ShareChosen?.Invoke(Share);
    }

    public void SetPanes(Control left, Control right)
    {
        first = left;
        second = right;
        left.Dock = right.Dock = DockStyle.None;
        Controls.Add(left);
        Controls.Add(right);
        PerformLayout();
    }

    int FirstSize()
    {
        int room = Room;
        if (room < FirstMinimum + SecondMinimum)
            return room * FirstMinimum / Math.Max(1, FirstMinimum + SecondMinimum);
        return Math.Clamp((int)Math.Round(room * Share), FirstMinimum, room - SecondMinimum);
    }

    Control? singlePane;

    internal void ShowFirstOnly(bool value) => ShowPane(value ? first : null);

    internal void ShowSecondOnly(bool value) => ShowPane(value ? second : null);

    void ShowPane(Control? pane)
    {
        if (singlePane == pane)
            return;
        if (dragging)
            bar.Capture = false;
        singlePane = pane;
        bar.SetVisible(pane == null);
        first!.SetVisible(pane != second);
        second!.SetVisible(pane != first);
        PerformLayout();
    }

    [DllImport("user32.dll")]
    static extern nint BeginDeferWindowPos(int count);

    [DllImport("user32.dll")]
    static extern nint DeferWindowPos(
        nint batch,
        nint window,
        nint after,
        int x,
        int y,
        int width,
        int height,
        uint flags
    );

    [DllImport("user32.dll")]
    static extern bool EndDeferWindowPos(nint batch);

    // Move the three sibling windows together. In particular a native tab can
    // repaint synchronously inside SetBounds, while its neighbour is still at
    // the previous position. Keep normal WinForms layout for initial sizing.
    static nint Place(nint batch, Control child, Rectangle bounds)
    {
        if (batch == 0)
            return 0;
        uint flags = 0x0014; // SWP_NOZORDER | SWP_NOACTIVATE
        // Copying the old client pixels to the new origin moves right/bottom
        // aligned controls in the wrong direction until they paint again.
        if (bounds.Location != child.Location)
            flags |= 0x0100; // SWP_NOCOPYBITS
        return DeferWindowPos(batch, child.Handle, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (first == null || second == null)
            return;
        if (singlePane != null)
        {
            singlePane.Bounds = ClientRectangle;
            return;
        }
        int size = FirstSize(),
            height = ClientSize.Height,
            width = ClientSize.Width;
        Rectangle firstBounds = stacked ? new(0, 0, width, size) : new(0, 0, size, height);
        Rectangle grip = stacked ? new(0, size, width, Bar) : new(size, 0, Bar, height);
        Rectangle secondBounds = stacked
            ? new(0, grip.Bottom, width, Room - size)
            : new(grip.Right, 0, Room - size, height);
        if (dragging && first.IsHandleCreated && bar.IsHandleCreated && second.IsHandleCreated)
        {
            if (first.Bounds == firstBounds && bar.Bounds == grip && second.Bounds == secondBounds)
                return;
            nint batch = Place(BeginDeferWindowPos(3), first, firstBounds);
            batch = Place(batch, bar, grip);
            batch = Place(batch, second, secondBounds);
            if (batch != 0 && EndDeferWindowPos(batch))
                return;
        }
        first.Bounds = firstBounds;
        bar.Bounds = grip;
        second.Bounds = secondBounds;
    }
}

internal sealed class WardSymbol : Control
{
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public WardIcon Symbol { get; set; } = WardIcon.Shield;

    public WardSymbol()
    {
        ResizeRedraw = true;
        DoubleBuffered = true;
        ForeColor = Color.FromArgb(120, 201, 241);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int s = Math.Min(Width, Height);
        int size = s;
        if (Symbol != WardIcon.Logo)
        {
            using var p = WardPaint.Round(new Rectangle((Width - s) / 2, (Height - s) / 2, s - 1, s - 1), 12);
            using var b = new SolidBrush(WardPaint.Tint(ForeColor));
            e.Graphics.FillPath(b, p);
            size = s * 3 / 5;
        }
        WardPaint.Icon(e.Graphics, Symbol, new((Width - size) / 2, (Height - size) / 2, size, size), ForeColor);
    }
}

internal sealed class WardToggle : CheckBox
{
    protected override CreateParams CreateParams
    {
        get
        {
            SetStyle(ControlStyles.ApplyThemingImplicitly, false);
            return base.CreateParams;
        }
    }

    public WardToggle()
    {
        AutoSize = false;
        Height = 36;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    int Px(int value) => (int)Math.Round(value * DeviceDpi / 96f);

    public override Size GetPreferredSize(Size proposedSize)
    {
        int limit = MaximumSize.Width;
        if (limit <= 0)
            limit = proposedSize.Width > 0 ? proposedSize.Width : int.MaxValue;
        if (Text.Length == 0)
            return new(Px(38), Px(34));
        var label = TextRenderer.MeasureText(
            Text,
            Font,
            new Size(Math.Max(1, limit - Px(46)), int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix
        );
        return new(Math.Min(limit, label.Width + Px(46)), Math.Max(Px(34), label.Height + Px(10)));
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        base.OnCheckedChanged(e);
        Invalidate();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        bool contrast = SystemInformation.HighContrast;
        Color background = contrast ? SystemColors.Control : BackColor;
        Color ink =
            contrast ? (Enabled ? SystemColors.ControlText : SystemColors.GrayText)
            : Enabled ? ForeColor
            : AppTheme.Muted;
        e.Graphics.Clear(background);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(Px(3), (Height - Px(18)) / 2, Px(32), Px(18));
        using var path = WardPaint.Round(r, Px(9));
        using var fill = new SolidBrush(
            contrast ? ink
            : Enabled && Checked ? AppTheme.Accent
            : AppTheme.Border
        );
        e.Graphics.FillPath(fill, path);
        using var knob = new SolidBrush(
            contrast ? background
            : Enabled && Checked ? Color.White
            : AppTheme.Muted
        );
        e.Graphics.FillEllipse(knob, r.X + Px(Checked ? 17 : 3), r.Y + Px(3), Px(12), Px(12));
        TextRenderer.DrawText(
            e.Graphics,
            Text,
            Font,
            new Rectangle(Px(46), 0, Math.Max(1, Width - Px(46)), Height),
            ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix
        );
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -1, -1), ink, background);
    }
}

internal sealed class WardSearchFrame : Panel
{
    public WardSearchFrame()
    {
        ResizeRedraw = true;
        DoubleBuffered = true;
        Size = new(180, 36);
        MaximumSize = new(0, 38);
    }

    public override Size GetPreferredSize(Size proposedSize) => new(180, 36);

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? AppTheme.Canvas);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = WardPaint.Round(new Rectangle(0, 0, Width - 1, Height - 1), 7);
        using var fill = new SolidBrush(AppTheme.Surface);
        using var border = new Pen(AppTheme.Border);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(border, path);
    }
}
