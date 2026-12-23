using System.Globalization;
using System.Text;
using LobbyWatch;

internal static class WardRosterPaint
{
    // Warcraft's 24 player colors, in the order used by lobby and replay slots.
    static readonly (string Name, int Rgb)[] PlayerColors =
    [
        ("Red", 0xFF0303),
        ("Blue", 0x0042FF),
        ("Teal", 0x1CE6B9),
        ("Purple", 0x540081),
        ("Yellow", 0xFFFC01),
        ("Orange", 0xFE8A0E),
        ("Green", 0x20C000),
        ("Pink", 0xE55BB0),
        ("Gray", 0x959697),
        ("Light blue", 0x7EBFF1),
        ("Dark green", 0x106246),
        ("Brown", 0x4E2A04),
        ("Maroon", 0x9B0000),
        ("Navy", 0x0000C3),
        ("Turquoise", 0x00EAFF),
        ("Violet", 0xBE00FE),
        ("Wheat", 0xEBCD87),
        ("Peach", 0xF8A48B),
        ("Mint", 0xBFFF80),
        ("Lavender", 0xDCB9EB),
        ("Coal", 0x282828),
        ("Snow", 0xEBF0FF),
        ("Emerald", 0x00781E),
        ("Peanut", 0xA46F33),
    ];

    internal static string ColorName(int? index) => index is >= 0 and < 24 ? PlayerColors[index.Value].Name : "";

    internal static string WithColorName(string text, int? index) =>
        ColorName(index) is { Length: > 0 } name ? text + " · " + name : text;

    internal static Rectangle DrawPlayerColor(Graphics g, Rectangle bounds, int? index, bool faded = false)
    {
        if (index is not (>= 0 and < 24))
            return bounds;
        int side = Math.Min(bounds.Height - 2, (int)Math.Round(12 * g.DpiX / 96));
        if (side < 1 || bounds.Width < side)
            return bounds;
        var box = new Rectangle(bounds.Left, bounds.Top + (bounds.Height - side) / 2, side, side);
        int opacity = faded ? 145 : 255;
        using var fill = new SolidBrush(Color.FromArgb(opacity, Color.FromArgb(PlayerColors[index.Value].Rgb)));
        using var edge = new Pen(Color.FromArgb(opacity, AppTheme.Muted));
        g.FillRectangle(fill, box);
        g.DrawRectangle(edge, box.X, box.Y, side - 1, side - 1);
        int used = side + (int)Math.Round(5 * g.DpiX / 96);
        return new(bounds.X + used, bounds.Y, Math.Max(0, bounds.Width - used), bounds.Height);
    }

    internal static void RatingColors(DataGridViewCellStyle style, int? rating) =>
        style.ForeColor = style.SelectionForeColor = AppTheme.PersonalRatingInk(rating);

    internal static void NoteInk(TextBoxBase note, int? rating)
    {
        Color ink =
            SystemInformation.HighContrast ? SystemColors.WindowText
            : rating is >= 1 and <= 5 ? AppTheme.PersonalRatingInk(rating)
            : AppTheme.Ink;
        if (note.ForeColor != ink)
            note.ForeColor = ink;
    }

    internal static void OwnerRating(DataGridViewCellPaintingEventArgs e)
    {
        e.PaintBackground(e.ClipBounds, true);
        WardText.Draw(e.Graphics!, Rectangle.Inflate(e.CellBounds, -5, 0), [new("(You)", TextRole.Muted)]);
        e.Handled = true;
    }

    public static void Avatar(Graphics g, string name, Rectangle r, bool avoid = false)
    {
        // Initials repeat constantly in a sorted list, so the colour carries the
        // identity. Warm tones stay reserved for the Avoid flag.
        uint hash = 2166136261;
        foreach (char c in name.ToUpperInvariant())
            hash = (hash ^ c) * 16777619;
        var (back, ink) = AvatarTones[hash % (uint)AvatarTones.Length];
        using var fill = new SolidBrush(avoid ? Color.FromArgb(82, 58, 40) : back);
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.FillEllipse(fill, r);
        g.SmoothingMode = smoothing;
        TextRenderer.DrawText(
            g,
            Initials(name),
            AppTheme.Strong,
            r,
            avoid ? AppTheme.Warning : ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding
        );
    }

    internal static string Initials(string name)
    {
        var elements = StringInfo.GetTextElementEnumerator(name);
        var initials = new StringBuilder();
        int count = 0;
        while (count < 2 && elements.MoveNext())
        {
            if (name[elements.ElementIndex] == '#')
                break;
            if (!Rune.TryGetRuneAt(name, elements.ElementIndex, out var start) || !Rune.IsLetterOrDigit(start))
                continue;
            initials.Append(elements.GetTextElement());
            count++;
        }
        return initials.ToString().ToUpperInvariant();
    }

    static readonly (Color Back, Color Ink)[] AvatarTones =
    [
        (Color.FromArgb(42, 68, 87), Color.FromArgb(153, 211, 239)),
        (Color.FromArgb(34, 78, 74), Color.FromArgb(134, 220, 205)),
        (Color.FromArgb(44, 76, 52), Color.FromArgb(160, 218, 160)),
        (Color.FromArgb(64, 56, 98), Color.FromArgb(190, 178, 245)),
        (Color.FromArgb(84, 48, 82), Color.FromArgb(236, 170, 225)),
        (Color.FromArgb(48, 58, 108), Color.FromArgb(165, 180, 250)),
        (Color.FromArgb(62, 72, 88), Color.FromArgb(203, 213, 225)),
    ];

    /// <summary>Lists show the words of a map or lobby name, not Warcraft's colour codes.</summary>
    public static string Plain(string text) => GameText.Plain(text);

    /// <summary>Two-line cell: a strong first line and a quieter second line.</summary>
    /// <param name="reserveRight">Room kept clear at the right edge, for icons the caller draws there.</param>
    public static void TwoLine(
        DataGridViewCellPaintingEventArgs e,
        string first,
        string second,
        int reserveRight = 0,
        WardIcon? mapIcon = null,
        Color iconColor = default
    )
    {
        first = Plain(first);
        second = Plain(second);
        e.PaintBackground(e.ClipBounds, true);
        var r = Rectangle.Inflate(e.CellBounds, -8, 0);
        r.Width = Math.Max(1, r.Width - reserveRight);
        const TextFormatFlags flags =
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        if (second.Length == 0 && mapIcon == null)
            TextRenderer.DrawText(
                e.Graphics!,
                first,
                AppTheme.Body,
                r,
                AppTheme.Ink,
                flags | TextFormatFlags.VerticalCenter
            );
        else
        {
            int line = WardText.LineHeight(AppTheme.Body) + 2,
                top = r.Y + (r.Height - line * 2) / 2;
            TextRenderer.DrawText(
                e.Graphics!,
                first,
                AppTheme.Body,
                new Rectangle(r.X, top, r.Width, line),
                AppTheme.Ink,
                flags | TextFormatFlags.VerticalCenter
            );
            if (mapIcon is { } icon)
            {
                WardPaint.Icon(e.Graphics!, icon, new(r.X, top + line + (line - 16) / 2, 16, 16), iconColor);
                r.X += 20;
                r.Width = Math.Max(1, r.Width - 20);
            }
            TextRenderer.DrawText(
                e.Graphics!,
                second,
                AppTheme.Small,
                new Rectangle(r.X, top + line, r.Width, line),
                AppTheme.Muted,
                flags | TextFormatFlags.VerticalCenter
            );
        }
        e.Handled = true;
    }

    public static void Badge(
        DataGridViewCellPaintingEventArgs e,
        string label,
        Color color,
        WardIcon? icon = null,
        MapFlags flag = MapFlags.None
    )
    {
        e.PaintBackground(e.ClipBounds, true);
        var r = Rectangle.Inflate(e.CellBounds, -6, 0);
        WardChip.Draw(e.Graphics!, r, label, icon, color, (int)Math.Round(e.Graphics!.DpiX), flag);
        e.Handled = true;
    }
}
