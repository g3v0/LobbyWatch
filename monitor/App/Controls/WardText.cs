using LobbyWatch;
using Wc3.SimpleApi;

internal enum TextRole
{
    Label,
    Value,
    Name,
    OwnerName,
    Tag,
    Muted,
    Strong,
    Mono,
    Alarm,
    Caution,
    Good,
}

internal readonly record struct TextRun(string Text, TextRole Role);

internal class WardText : Label
{
    const TextFormatFlags Format = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
    internal TextRun[] Runs { get; private set; } = [];
    internal HostWarning HostMark { get; private set; }

    internal void SetHostMark(HostWarning mark)
    {
        if (HostMark == mark)
            return;
        HostMark = mark;
        Invalidate();
    }

    // Preserve both the beginning and the identifying suffix of a path or BattleTag.
    internal static string ShortenMiddle(string text, Func<string, bool> fits)
    {
        if (text.Length == 0 || fits(text))
            return text;
        var offsets = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        string Shorten(int count)
        {
            int head = (count + 1) / 2,
                tail = count / 2;
            return text[..offsets[head]] + "…" + (tail == 0 ? "" : text[offsets[^tail]..]);
        }
        int lo = 0,
            hi = offsets.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (fits(Shorten(mid)))
                lo = mid;
            else
                hi = mid - 1;
        }
        return Shorten(lo);
    }

    internal static TextRun[] Player(string raw, bool owner = false)
    {
        var role = owner ? TextRole.OwnerName : TextRole.Name;
        string name = CompactMapStatus.SafeText(raw, int.MaxValue);
        if (!BattleTag.TryParse(name, out var tag) || tag == null)
            return [new(name, role)];
        int split = tag.Display.IndexOf('#');
        return [new(tag.Display[..split], role), new(tag.Display[split..], TextRole.Tag)];
    }

    internal static TextRun[] Fact(string label, string value, TextRole role = TextRole.Value)
    {
        if (value.Length == 0)
            return [];
        var caption = new TextRun(label + ":", TextRole.Label);
        // Map names, including their versions, are a single value. BattleTags have separately styled parts.
        return role == TextRole.Name ? [caption, .. Player(value)] : [caption, new(value, role)];
    }

    internal void SetRuns(params TextRun[] runs)
    {
        if (Runs.SequenceEqual(runs))
            return;
        Runs = runs;
        string plain = string.Concat(runs.Select(r => r.Role == TextRole.Label ? r.Text + " " : r.Text)).TrimEnd();
        if (Text != plain)
            Text = plain;
        else
            Invalidate();
    }

    static readonly Font StrongItalic = new("Segoe UI Semibold", 10, FontStyle.Italic);

    static Font FontFor(TextRun run, bool emphasizeName)
    {
        var font = AppTheme.RunStyle(run.Role).Font;
        return emphasizeName && run.Role is TextRole.Name or TextRole.OwnerName
            ? (font.Italic ? StrongItalic : AppTheme.Strong)
            : font;
    }

    // Available room changes with the divider, but font metrics do not.
    // Reference keys avoid native Font property lookups on every cache hit.
    internal sealed class Measurements
    {
        readonly Dictionary<Font, (int Height, Dictionary<string, int> Widths)> fonts = new(
            ReferenceEqualityComparer.Instance
        );

        internal (int Height, Dictionary<string, int>? Widths) For(Font font)
        {
            // Font.Height allocates native drawing resources even on a cache hit.
            // A different font has a different identity. DPI changes clear both caches.
            if (fonts.TryGetValue(font, out var metrics))
                return metrics;
            if (fonts.Count >= 16)
                return (font.Height, null);
            return fonts[font] = (font.Height, []);
        }

        internal void Clear() => fonts.Clear();
    }

    // Bounded UI-thread cache avoids repeated GDI MeasureText calls during scrolling
    // when no WardSplit drag measurement scope is active.
    [ThreadStatic]
    static Measurements? sharedMeasurements;

    [ThreadStatic]
    static Dictionary<(int Rgb, int Background, int Fallback), Color>? contrastCache;

    internal static void ClearCache()
    {
        sharedMeasurements?.Clear();
        WardSplit.CurrentMeasurements?.Clear();
        contrastCache?.Clear();
    }

    internal static int LineHeight(Font font) =>
        (WardSplit.CurrentMeasurements ?? (sharedMeasurements ??= new())).For(font).Height;

    internal static bool Fits(WarcraftText.ColorRun[] colors, Font font, int width) =>
        colors.Length > 0 && colors.Sum(r => LineWidth(r.Text, font)) <= width;

    internal static WarcraftText.ColorRun[] Slice(WarcraftText.ColorRun[] runs, int start, int length)
    {
        List<WarcraftText.ColorRun> result = [];
        foreach (var run in runs)
        {
            if (start >= run.Text.Length)
            {
                start -= run.Text.Length;
                continue;
            }
            int take = Math.Min(length, run.Text.Length - start);
            if (take != 0)
                result.Add(new(run.Text.Substring(start, take), run.Rgb));
            start = 0;
            length -= take;
            if (length == 0)
                break;
        }
        return result.ToArray();
    }

    internal static void DrawColors(
        Graphics g,
        Rectangle bounds,
        WarcraftText.ColorRun[] colors,
        Font font,
        Color fallback,
        Color background
    )
    {
        static double Luminance(Color color)
        {
            static double Linear(double v) => v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
            return .2126 * Linear(color.R / 255d) + .7152 * Linear(color.G / 255d) + .0722 * Linear(color.B / 255d);
        }
        int bgKey = background.ToArgb(),
            fallbackKey = fallback.ToArgb();
        double surface = -1;
        var cache = contrastCache ??= [];
        foreach (var run in colors)
        {
            Color ink = fallback;
            if (run.Rgb is int rgb)
            {
                var key = (rgb, bgKey, fallbackKey);
                if (!cache.TryGetValue(key, out ink))
                {
                    if (surface < 0)
                        surface = Luminance(background) + .05;
                    ink = Color.FromArgb(rgb | unchecked((int)0xff000000));
                    for (int step = 0; step < 5; step++)
                    {
                        double value = Luminance(ink) + .05;
                        if (Math.Max(surface, value) >= Math.Min(surface, value) * 4.5)
                            break;
                        ink =
                            step == 4
                                ? fallback
                                : Color.FromArgb(
                                    (ink.R + fallback.R) / 2,
                                    (ink.G + fallback.G) / 2,
                                    (ink.B + fallback.B) / 2
                                );
                    }
                    if (cache.Count >= 512)
                        cache.Clear();
                    cache[key] = ink;
                }
            }
            int width = LineWidth(run.Text, font);
            TextRenderer.DrawText(
                g,
                run.Text,
                font,
                new Rectangle(bounds.X, bounds.Y, width, bounds.Height),
                ink,
                Format | TextFormatFlags.VerticalCenter
            );
            bounds.X += width;
        }
    }

    internal static int LineWidth(string text, Font font)
    {
        var measurements = WardSplit.CurrentMeasurements ?? (sharedMeasurements ??= new());
        var cache = measurements.For(font).Widths;
        if (cache != null && cache.TryGetValue(text, out int width))
            return width;
        width = TextRenderer.MeasureText(text, font, Size.Empty, Format).Width;
        if (cache != null && text.Length <= 512)
        {
            if (cache.Count >= 2048)
                cache.Clear();
            cache[text] = width;
        }
        return width;
    }

    static int WidthOf(TextRun run, bool emphasizeName) =>
        LineWidth(run.Text, FontFor(run, emphasizeName))
        + (run.Role == TextRole.Label ? (int)Math.Ceiling(LineHeight(AppTheme.Body) * 0.5) : 0);

    internal static int Measure(IEnumerable<TextRun> runs, bool emphasizeName = false) =>
        runs.Sum(run => WidthOf(run, emphasizeName));

    internal static void Draw(
        Graphics g,
        Rectangle bounds,
        IReadOnlyList<TextRun> runs,
        Color? inkOverride = null,
        bool emphasizeName = false
    )
    {
        int left = bounds.Left;
        int remaining = Measure(runs, emphasizeName);
        foreach (var run in runs)
        {
            var ink = AppTheme.RunStyle(run.Role).Color;
            var font = FontFor(run, emphasizeName);
            int natural = WidthOf(run, emphasizeName);
            remaining -= natural;
            bool flexible = run.Role is TextRole.Value or TextRole.Name or TextRole.OwnerName or TextRole.Mono;
            int room = Math.Max(0, bounds.Right - left - (flexible ? remaining : 0));
            int width = Math.Min(room, natural);
            if (width > 0)
                TextRenderer.DrawText(
                    g,
                    run.Text,
                    font,
                    new Rectangle(left, bounds.Y, width, bounds.Height),
                    inkOverride ?? ink,
                    Format | TextFormatFlags.VerticalCenter | (flexible ? TextFormatFlags.EndEllipsis : 0)
                );
            left += width;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var box = ClientRectangle;
        if (HostMark != HostWarning.None && Runs is [{ Role: TextRole.Label } label, ..])
        {
            Draw(e.Graphics, box, [label]);
            int left = Measure([label]),
                size = Math.Min(Height, LogicalToDeviceUnits(18));
            HostIcon.Paint(e.Graphics, new(left, (Height - size) / 2, size, size), HostMark);
            left += size + LogicalToDeviceUnits(4);
            Draw(e.Graphics, new(left, 0, Math.Max(0, Width - left), Height), Runs[1..]);
        }
        else
            Draw(e.Graphics, box, Runs);
    }
}
