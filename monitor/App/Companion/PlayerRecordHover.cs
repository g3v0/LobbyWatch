using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using LobbyWatch;
using Wc3.SimpleApi;

// The lobby icons and room chips are click-through, so they don't receive mouse events.
// The existing geometry check or a HUD cell entry starts a short dwell.
// Only a pending or visible card needs to keep checking the pointer.
internal sealed class PlayerRecordHover : Form
{
    internal sealed record Hit(
        nint Window,
        Rectangle Anchor,
        BattleTag Player,
        PlayerOwner Owner,
        PlayerMatchSummary? Stats,
        MatchLedger? Ledger,
        DateTimeOffset? Through = null
    )
    {
        internal PlayerNote? PersonalNote { get; init; }
    }

    internal static MatchReviewPlayer Unreported(BattleTag tag, bool self) =>
        new(tag.Display, tag, -1, "", "", "Not reported", "", self) { HasReportedElo = false };

    readonly System.Windows.Forms.Timer timer = new();
    Func<Point, Hit?>? locate;
    Hit? candidate;
    internal Func<Point> Pointer = () => Cursor.Position;
    internal Hit? Showing => Visible ? candidate : null;
    internal MatchReviewPlayer? Reading { get; private set; }
    internal Bitmap? Frame { get; private set; }

    [DllImport("user32.dll")]
    static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    static extern nint GetAncestor(nint window, uint flags);

    // GA_ROOT accepts a child of the game, but never a HUD over the chip.
    internal static bool OverWindow(Point point, nint window) => GetAncestor(WindowFromPoint(point), 2) == window;

    internal PlayerRecordHover()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        timer.Tick += (_, _) => CheckPointer(true);
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x80000 | 0x80 | 0x20 | 8; // NOACTIVATE, LAYERED, TOOLWINDOW, TRANSPARENT, TOPMOST
            return p;
        }
    }

    internal void Probe(Func<Point, Hit?> hitTest)
    {
        locate = hitTest;
        CheckPointer(false);
    }

    void CheckPointer(bool tick)
    {
        var point = Pointer();
        var hit = locate?.Invoke(point);
        if (hit == null || !OverWindow(point, hit.Window))
        {
            Dismiss();
            return;
        }
        var previous = candidate;
        if (previous != hit)
        {
            candidate = hit;
            if (!Visible || previous?.Player != hit.Player || previous.Anchor != hit.Anchor)
            {
                if (Visible)
                    Hide();
                timer.Stop();
                timer.Interval = 250;
                timer.Start();
                return;
            }
        }
        else if (Visible || !tick)
            return;
        var reading = Unreported(hit.Player, hit.Owner.IsOwner(hit.Player)).WithRatingHistory(hit.Ledger, hit.Through);
        // A new sighting alone changes neither the record nor the ELO date.
        if (
            Visible
            && previous?.Owner == hit.Owner
            && Reading == reading
            && hit.Stats is { } stats
            && previous.Stats == stats with { LastSeenUtc = previous.Stats?.LastSeenUtc }
        )
            return;
        Reading = reading;
        Size LayoutContent(Graphics? graphics) =>
            hit.PersonalNote is { } note ? LayoutNote(hit, note, graphics) : LayoutCard(hit, reading, graphics);
        var size = LayoutContent(null);
        var area = Screen.FromRectangle(hit.Anchor).WorkingArea;
        int gap = AppTheme.Body.Height / 2;
        int x = hit.Anchor.Left;
        int y = hit.Anchor.Bottom + gap;
        if (y + size.Height > area.Bottom)
        {
            y = hit.Anchor.Top - gap - size.Height;
            if (y < area.Top)
                x =
                    hit.Anchor.Right + gap + size.Width <= area.Right
                        ? hit.Anchor.Right + gap
                        : hit.Anchor.Left - gap - size.Width;
        }
        var box = new Rectangle(
            Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - size.Width)),
            Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - size.Height)),
            size.Width,
            size.Height
        );
        // GDI text needs an opaque backing. Submit the new pixels and bounds
        // together so a resize never exposes the previous player's card.
        using var surface = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(surface))
        {
            g.Clear(AppTheme.Canvas);
            LayoutContent(g);
        }
        Frame?.Dispose();
        Frame = new(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(Frame))
            g.DrawImageUnscaled(surface, 0, 0);
        if (!LayeredWindow.Present(Handle, box, Frame, 1, out _))
        {
            Dismiss();
            return;
        }
        // UpdateLayeredWindow can resize an open card without WM_SIZE.
        // Sync WinForms' cached bounds with the newly published surface.
        if (Bounds != box)
            UpdateBounds();
        if (!Visible)
            Show();
        timer.Interval = 65;
    }

    internal void Dismiss()
    {
        timer.Stop();
        locate = null;
        candidate = null;
        Reading = null;
        if (Visible)
            Hide();
        Frame?.Dispose();
        Frame = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            Frame?.Dispose();
        }
        base.Dispose(disposing);
    }

    internal static IEnumerable<(string Label, int Count)> Reasons(PlayerMatchSummary? stat)
    {
        if (stat is not { Unresolved: > 0 })
            yield break;
        if (stat.MissingResults > 0)
            yield return ("No confirmed result", stat.MissingResults);
        if (stat.ConflictingResults > 0)
            yield return ("Conflicting results", stat.ConflictingResults);
        if (stat.UnconfirmedTeams > 0)
            yield return ("Unconfirmed teams", stat.UnconfirmedTeams);
        if (stat.AwaitingMapReview > 0)
            yield return ("Awaiting map review", stat.AwaitingMapReview);
    }

    static Size LayoutNote(Hit hit, PlayerNote note, Graphics? g)
    {
        int pad = AppTheme.Body.Height * 3 / 4;
        int line = AppTheme.Strong.Height + pad / 2;
        var name = WardText.Player(hit.Player.Display);
        var area = Screen.FromRectangle(hit.Anchor).WorkingArea;
        string detail = note.PersonalRating is int rating ? $"{rating}★" : "";
        if (note.Avoid)
            detail = detail.Length == 0 ? "Avoid" : "Avoid  ·  " + detail;
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        int label = TextRenderer.MeasureText(detail, AppTheme.Strong, Size.Empty, flags).Width;
        int header = WardText.Measure(name, true) + (label > 0 ? pad * 2 + label : 0);
        string body = note.Note.Trim().ReplaceLineEndings("\n").Replace("\t", "    ");
        int maxWidth = Math.Min(Math.Max(header, line * 18), Math.Max(1, area.Width - 2 * pad));
        var lines = WardEvidence.WrapPlain(body, AppTheme.Body, maxWidth);
        int width = Math.Min(maxWidth, Math.Max(header, lines.Max(s => WardText.LineWidth(s, AppTheme.Body))));
        int visible = body.Length == 0 ? 0 : Math.Min(lines.Count, Math.Clamp(area.Height / (2 * line), 1, 18));
        int y = pad + line;
        var size = new Size(width + 2 * pad, y + pad + (visible > 0 ? pad + visible * line : 0));
        if (g == null)
            return size;
        WardText.Draw(g, new(pad, pad, width - label, line), name, emphasizeName: true);
        if (label > 0)
            TextRenderer.DrawText(
                g,
                detail,
                AppTheme.Strong,
                new Rectangle(pad, pad, width, line),
                note.Avoid ? AppTheme.Warning : AppTheme.PersonalRatingInk(note.PersonalRating),
                flags | TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
            );
        if (visible > 0)
        {
            using var rule = new Pen(AppTheme.Border);
            g.DrawLine(rule, pad, y + pad / 2, width + pad, y + pad / 2);
            y += pad;
            for (int i = 0; i < visible; i++, y += line)
            {
                string value = i == visible - 1 && lines.Count > visible ? lines[i] + "…" : lines[i];
                TextRenderer.DrawText(
                    g,
                    value,
                    AppTheme.Body,
                    new Rectangle(pad, y, width, line),
                    AppTheme.Ink,
                    flags | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                );
            }
        }
        using var edge = new Pen(AppTheme.Accent);
        g.DrawRectangle(edge, 0, 0, size.Width - 1, size.Height - 1);
        return size;
    }

    static Size LayoutCard(Hit hit, MatchReviewPlayer reading, Graphics? g)
    {
        const TextFormatFlags text = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        static int WidthOf(string value) => TextRenderer.MeasureText(value, AppTheme.Strong, Size.Empty, text).Width;
        int pad = AppTheme.Body.Height * 3 / 4,
            line = AppTheme.Strong.Height + pad / 2;
        var stat = hit.Stats;
        bool self = hit.Owner.IsOwner(hit.Player);
        var name = WardText.Player(hit.Player.Display, self);
        var rows = new List<string[]> { new[] { "All maps", "Games", "W", "L", "D", "Win rate" } };
        void Add(string label, int games, int wins, int losses, int draws)
        {
            string rate = wins + losses > 0 ? (100.0 * wins / (wins + losses)).ToString("0.#") + "%" : "—";
            rows.Add([
                label,
                games.ToString(),
                games > 0 ? wins.ToString() : "—",
                games > 0 ? losses.ToString() : "—",
                games > 0 ? draws.ToString() : "—",
                rate,
            ]);
        }
        if (stat is { Seen: > 0 })
        {
            Add(self ? "Your record" : "Their record", stat.Seen, stat.Wins, stat.Losses, stat.Draws);
            if (!self && hit.Owner.Identity != null)
            {
                Add("Your record with them", stat.Together, stat.TogetherWins, stat.TogetherLosses, stat.TogetherDraws);
                Add("Your record against them", stat.Opposed, stat.AgainstWins, stat.AgainstLosses, stat.AgainstDraws);
            }
        }
        string info =
            stat is not { Seen: > 0 } ? "No locally tracked games"
            : hit.Owner.Identity == null ? "Set your BattleTag to see shared results"
            : "";
        var leaves = stat is { Seen: > 0 }
            ? WardText.Fact(self ? "Your early leaves" : "Their early leaves", stat.EarlyExits.ToString())
            : [];
        var dc = stat is { Seen: > 0 } ? WardText.Fact("Disconnect reports", stat.DisconnectRecords.ToString()) : [];
        var elo = WardText.Fact("Last known ELO", reading.LastEloDate != null ? reading.GameElo : "—");
        string date = reading.LastEloDate?.ToLocalTime().ToString("g") ?? "";
        var reasons = Reasons(stat).Select(r => WardText.Fact(r.Label, r.Count.ToString())).ToArray();
        var unresolved = stat is { Unresolved: > 0 }
            ? WardText.Fact("Unresolved games", stat.Unresolved.ToString())
            : [];
        string foot = stat is { Seen: > 0 } ? "Win rate uses only wins and losses." : "";
        int[] widths = Enumerable.Range(0, rows[0].Length).Select(i => rows.Max(r => WidthOf(r[i]))).ToArray();
        int width = new[]
        {
            WardText.Measure(name, true),
            widths.Sum() + pad * (widths.Length - 1),
            WardText.Measure(leaves) + pad * 2 + WardText.Measure(dc),
            WardText.Measure(elo) + pad + WidthOf(date),
            WardText.Measure(unresolved),
            reasons.Select(r => pad + WardText.Measure(r)).DefaultIfEmpty().Max(),
            WidthOf(info),
            TextRenderer.MeasureText(foot, AppTheme.Small, Size.Empty, text).Width,
        }.Max();
        int right = pad + width,
            y = pad;
        void Draw(string value, int x, int w, Color color, Font font, bool alignRight = false)
        {
            if (g != null)
                TextRenderer.DrawText(
                    g,
                    value,
                    font,
                    new Rectangle(x, y, w, line),
                    color,
                    text | TextFormatFlags.VerticalCenter | (alignRight ? TextFormatFlags.Right : 0)
                );
        }
        void Rule()
        {
            y += pad / 2;
            if (g != null)
            {
                using var pen = new Pen(AppTheme.Border);
                g.DrawLine(pen, pad, y, right, y);
            }
            y += pad / 2;
        }
        if (g != null)
            WardText.Draw(g, new(pad, y, width, line), name, emphasizeName: true);
        y += line;
        Rule();
        if (rows.Count > 1)
        {
            int extra = width - widths.Sum();
            for (int i = 0; i < rows.Count; i++)
            {
                int x = pad;
                for (int j = 0; j < widths.Length; j++)
                {
                    int left = x + j * extra / (widths.Length - 1);
                    var color =
                        i == 0 ? AppTheme.Muted
                        : j == 0 ? AppTheme.Info
                        : AppTheme.Ink;
                    Draw(rows[i][j], left, widths[j], color, i == 0 ? AppTheme.Small : AppTheme.Strong, j != 0);
                    x += widths[j];
                }
                y += line;
            }
        }
        if (info.Length > 0)
        {
            Draw(info, pad, width, AppTheme.Muted, AppTheme.Body);
            y += line;
        }
        if (leaves.Length > 0)
        {
            Rule();
            if (g != null)
            {
                WardText.Draw(g, new(pad, y, width, line), leaves);
                WardText.Draw(g, new(right - WardText.Measure(dc), y, WardText.Measure(dc), line), dc);
            }
            y += line;
        }
        if (g != null)
            WardText.Draw(g, new(pad, y, width, line), elo);
        Draw(date, pad, width, AppTheme.Muted, AppTheme.Strong, true);
        y += line;
        if (unresolved.Length > 0)
        {
            Rule();
            if (g != null)
                WardText.Draw(g, new(pad, y, width, line), unresolved);
            y += line;
            foreach (var reason in reasons)
            {
                if (g != null)
                    WardText.Draw(g, new(2 * pad, y, width - pad, line), reason);
                y += line;
            }
        }
        if (foot.Length > 0)
        {
            Draw(foot, pad, width, AppTheme.Muted, AppTheme.Small);
            y += line;
        }
        var size = new Size(right + pad, y + pad);
        if (g != null)
        {
            using var outline = new Pen(AppTheme.Accent);
            g.DrawRectangle(outline, 0, 0, size.Width - 1, size.Height - 1);
        }
        return size;
    }
}
