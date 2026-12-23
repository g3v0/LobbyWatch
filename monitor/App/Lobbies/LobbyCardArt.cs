using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using LobbyWatch;

internal enum HistoryPlate
{
    Unidentified,
    Fortress,
    Tower,
    Atlas,
    Variant,
    Review,
    Mismatch,
    BrokenSeal,
}

internal readonly record struct LobbyCardArt(HistoryPlate Plate, string Wordmark = "")
{
    internal static LobbyCardArt For(MainForm.VisitState state)
    {
        if (state.Flags.HasFlag(MapFlags.NotTheAdvertisedFile))
            return new(HistoryPlate.Mismatch);
        if (state.Category == MapDisplayCategory.KnownCheat)
            return new(HistoryPlate.BrokenSeal);
        if (state.Kind == MapReputationKind.UnofficialVariant)
            return new(HistoryPlate.Variant);
        if (
            state.Suspicious
            || state.Category == MapDisplayCategory.ReviewRequired
            || state.Flags.HasFlag(MapFlags.OfficialNameDifferentHash)
        )
            return new(HistoryPlate.Review);
        if (!state.LocalBytes || state.PublisherFamily.Length == 0)
            return new(HistoryPlate.Unidentified);
        return new(
            state.PublisherFamily switch
            {
                "Legion TD" => HistoryPlate.Fortress,
                "Tower Survivors" or "YouTD" => HistoryPlate.Tower,
                _ => HistoryPlate.Atlas,
            },
            state.PublisherFamily.ToUpperInvariant()
        );
    }

    static readonly Font FamilyFont = new("Georgia", 12, FontStyle.Bold);
    static readonly Font EditionFont = new("Segoe UI Semibold", 8);
    static readonly Color Lettering = Color.FromArgb(159, 186, 173);
    const TextFormatFlags Line = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
    static readonly IReadOnlyDictionary<(HistoryPlate, string?), Bitmap> Illustrations = Load();

    internal static Color ResultInk(string result) =>
        result == PlayerMatchResult.Win ? Color.FromArgb(224, 194, 126) : Color.FromArgb(196, 167, 214);

    // Decode and tint the engraving sheet once. Only the ink is opaque, so the card's
    // normal fill and selection wash show cleanly through the spaces in the engraving.
    static Dictionary<(HistoryPlate, string?), Bitmap> Load()
    {
        using var stream = typeof(LobbyCardArt).Assembly.GetManifestResourceStream("LobbyWatch.History.Panoramas")!;
        using var sheet = new Bitmap(stream);
        var images = new Dictionary<(HistoryPlate, string?), Bitmap>();
        void Plate(HistoryPlate type, int top, int bottom, Color ink, float strength, Rectangle detail = default)
        {
            var image = new Bitmap(sheet.Width, bottom - top, PixelFormat.Format32bppPArgb);
            void Tint(Bitmap target, Rectangle area, Color color, float opacity)
            {
                using var attributes = new ImageAttributes();
                attributes.SetColorMatrix(
                    new ColorMatrix
                    {
                        Matrix00 = 0,
                        Matrix11 = 0,
                        Matrix22 = 0,
                        Matrix33 = 0,
                        Matrix03 = opacity,
                        Matrix40 = color.R / 255f,
                        Matrix41 = color.G / 255f,
                        Matrix42 = color.B / 255f,
                    }
                );
                using var g = Graphics.FromImage(target);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(sheet, area, area.X, top + area.Y, area.Width, area.Height, GraphicsUnit.Pixel, attributes);
            }
            Tint(image, new(Point.Empty, image.Size), ink, strength);
            images.Add((type, null), image);
            if (detail.IsEmpty)
                return;
            foreach (var result in new[] { PlayerMatchResult.Win, PlayerMatchResult.Loss })
            {
                var variant = image.Clone(new Rectangle(Point.Empty, image.Size), image.PixelFormat);
                Tint(variant, detail, ResultInk(result), 1);
                images.Add((type, result), variant);
            }
        }
        var official = Color.FromArgb(159, 198, 174);
        // Only the flag, crescent or compass takes the personal result colour.
        Plate(HistoryPlate.Fortress, 0, 121, official, 0.82f, new(608, 1, 166, 22));
        Plate(HistoryPlate.Tower, 129, 228, official, 0.82f, new(692, 0, 47, 62));
        Plate(HistoryPlate.Atlas, 236, 337, official, 0.74f, new(641, 24, 65, 54));
        Plate(HistoryPlate.Unidentified, 236, 337, AppTheme.Muted, 0.45f);
        Plate(HistoryPlate.Variant, 344, 443, AppTheme.Info, 0.72f);
        Plate(HistoryPlate.Review, 452, 552, AppTheme.Warning, 0.72f);
        Plate(HistoryPlate.Mismatch, 452, 552, AppTheme.Danger, 0.74f);
        Plate(HistoryPlate.BrokenSeal, 560, 680, AppTheme.Danger, 0.82f);
        return images;
    }

    internal void Draw(
        Graphics g,
        Rectangle card,
        int leftTextEnd,
        int rightTextStart,
        int dpi,
        string? result,
        Color background,
        bool selected
    )
    {
        var image = Illustrations.GetValueOrDefault((Plate, result)) ?? Illustrations[(Plate, null)];
        // Fill the card. On narrow rows crop the distant terrain around the landmark;
        // on wide rows keep the skyline and its flag or crescent in view.
        float aspect = (float)card.Width / card.Height;
        float width = Math.Min(image.Width, image.Height * aspect);
        float height = Math.Min(image.Height, image.Width / aspect * 1.16f);
        var source = new RectangleF((image.Width - width) * .64f, 0, width, height);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(image, card, source, GraphicsUnit.Pixel);

        int pad = WardChip.Px(8, dpi);
        const string edition = "VERIFIED RELEASE";
        int lettering =
            Wordmark.Length == 0
                ? 0
                : Math.Max(WardText.LineWidth(Wordmark, FamilyFont), WardText.LineWidth(edition, EditionFont));
        int textRight = Math.Min(card.Left + card.Width * 52 / 100, rightTextStart - pad);
        int titleHeight = Wordmark.Length == 0 ? 0 : WardText.LineHeight(FamilyFont);
        int subtitleHeight = Wordmark.Length == 0 ? 0 : WardText.LineHeight(EditionFont);
        bool showLettering =
            lettering > 0 && textRight - lettering >= leftTextEnd + pad && card.Height >= titleHeight + subtitleHeight;
        Fade(g, card, (showLettering ? textRight : leftTextEnd) + pad, rightTextStart - pad, background);
        if (selected)
        {
            using var wash = new SolidBrush(Color.FromArgb(72, AppTheme.Selection));
            g.FillRectangle(wash, card);
        }
        if (!showLettering)
            return;
        int mid = card.Top + (card.Height + titleHeight - subtitleHeight) / 2;
        var title = new Rectangle(textRight - lettering, mid - titleHeight, lettering, titleHeight);
        TextRenderer.DrawText(g, Wordmark, FamilyFont, title, Lettering, Line | TextFormatFlags.Right);
        var subtitle = new Rectangle(title.Left, mid, lettering, subtitleHeight);
        TextRenderer.DrawText(g, edition, EditionFont, subtitle, Lettering, Line | TextFormatFlags.Right);
    }

    static void Fade(Graphics g, Rectangle card, int leftEnd, int rightStart, Color background)
    {
        // Leave a little ink behind the text on both sides. Bring the landscape up
        // gradually in the space between them, including when that space is very small.
        const int opacity = 220;
        var quiet = Color.FromArgb(opacity, background);
        int gap = rightStart - leftEnd;
        if (gap <= 2 || card.Width <= 2)
        {
            using var veil = new SolidBrush(quiet);
            g.FillRectangle(veil, card);
            return;
        }
        float left = (leftEnd - card.Left) / (float)card.Width;
        float right = (rightStart - card.Left) / (float)card.Width;
        float center = Math.Clamp(.64f, left + (right - left) * .3f, right - (right - left) * .3f);
        var open = Color.FromArgb(opacity - (int)(169 * Math.Min(1f, gap / (2f * card.Height))), background);
        using var fade = new LinearGradientBrush(card, quiet, quiet, LinearGradientMode.Horizontal);
        fade.InterpolationColors = new ColorBlend
        {
            Positions = [0, left, center, right, 1],
            Colors = [quiet, quiet, open, quiet, quiet],
        };
        g.FillRectangle(fade, card);
    }
}
