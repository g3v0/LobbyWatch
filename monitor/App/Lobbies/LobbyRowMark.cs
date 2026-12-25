using System.Drawing.Drawing2D;
using LobbyWatch;

internal sealed record LobbyRowMark(WardIcon Icon, string Label, Color Color, bool Filled)
{
    internal static readonly LobbyRowMark Pending = new(WardIcon.Question, "Pending", AppTheme.Unverified, false);
    internal HostWarning Host { get; init; }

    internal Rectangle HostBox(Rectangle map) =>
        Host == HostWarning.None
            ? Rectangle.Empty
            : new(map.Left - map.Width - Math.Max(2, map.Width / 6), map.Top, map.Width, map.Height);

    internal Rectangle Bounds(Rectangle map) => Host == HostWarning.None ? map : Rectangle.Union(map, HostBox(map));

    static readonly Dictionary<MapDisplayCategory, string> DefaultColors = Enum.GetValues<MapDisplayCategory>()
        .ToDictionary(category => category, category => CategoryPresentationSettings.Default(category).ColorRgb);

    public static LobbyRowMark FromVerdict(
        PresentationSettings settings,
        MapDisplayCategory category,
        MapFlags flags,
        MapReputationKind? kind,
        string caption,
        bool filled
    )
    {
        if (category != MapDisplayCategory.KnownCheat && MapFlagText.Fraud(flags))
            return new(WardIcon.Warning, MapFlagText.Fraudulent, AppTheme.FakeMap, filled);
        var (glyph, label, accent) = category switch
        {
            MapDisplayCategory.KnownCheat => (WardIcon.Cross, "Cheat", Color.FromArgb(255, 75, 70)),
            MapDisplayCategory.ReviewRequired => (WardIcon.Warning, "Review", Color.FromArgb(255, 162, 32)),
            MapDisplayCategory.Trusted when flags.HasFlag(MapFlags.OlderRelease) => (
                WardIcon.Clock,
                "Older release",
                WardChip.ReleaseColor(AppTheme.Good, flags)
            ),
            MapDisplayCategory.Trusted => (
                WardIcon.Check,
                kind == MapReputationKind.OfficialRelease ? "Official" : "Trusted",
                AppTheme.Good
            ),
            _ when kind == MapReputationKind.UnofficialVariant => (WardIcon.Source, "Variant", AppTheme.Variant),
            _ when (flags & MapFlagText.VersionInfo) != 0 => (
                WardFlagIcons.For(flags & MapFlagText.VersionInfo),
                MapFlagText.Label(flags & MapFlagText.VersionInfo),
                AppTheme.Unverified
            ),
            _ => (WardIcon.Question, caption, AppTheme.Unverified),
        };
        // Small symbols use vivid defaults. The user's category swatch is exact,
        // including for advertised hashes. The outline carries that distinction.
        string swatch = settings.Style(category).ColorRgb;
        if (!string.Equals(swatch, DefaultColors[category], StringComparison.OrdinalIgnoreCase))
            accent = StatusDisplayForm.ParseColor(swatch);
        return new(glyph, label, accent, filled);
    }

    public void Paint(DataGridViewCellPaintingEventArgs e, int size)
    {
        e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
        var box = e.CellBounds;
        var icon = new Rectangle(box.Left + (box.Width - size) / 2, box.Top + (box.Height - size) / 2, size, size);
        icon.Offset((Bounds(icon).Width - size) / 2, 0);
        Paint(e.Graphics!, icon);
        e.Handled = true;
    }

    public void Paint(Graphics g, Rectangle icon, HostIconStyle personal = default)
    {
        HostIcon.Paint(g, HostBox(icon), Host, personal);
        int size = icon.Height;
        var state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // GDI+ centers the stroke on the path. Keep even a thick
            // advertised outline inside the measured gap beside a filename.
            g.SetClip(icon, CombineMode.Intersect);
            g.PixelOffsetMode = PixelOffsetMode.Half;
            // Choose a contrasting symbol (or backing for an outlined mark),
            // including for very dark custom colors on Warcraft's dark rows.
            static double Linear(byte channel)
            {
                double c = channel / 255d;
                return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
            }
            double luminance = .2126 * Linear(Color.R) + .7152 * Linear(Color.G) + .0722 * Linear(Color.B);
            var contrast = luminance < .19 ? AppTheme.Ink : AppTheme.Canvas;
            using var pen = new Pen(Filled ? contrast : Color, Math.Max(1, size / (Filled ? 20f : 10f)));
            using var background = new SolidBrush(Filled ? Color : contrast);
            var circle = RectangleF.Inflate(icon, -pen.Width / 2, -pen.Width / 2);
            g.FillEllipse(background, circle);
            g.DrawEllipse(pen, circle);
            int inset = Math.Max(2, size / 7);
            WardPaint.Icon(
                g,
                Icon,
                Rectangle.Inflate(icon, -inset, -inset),
                Filled ? contrast : Color,
                strokeWidth: 3f
            );
        }
        finally
        {
            g.Restore(state);
        }
    }
}
