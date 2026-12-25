using System.Diagnostics;
using System.Drawing.Imaging;
using LobbyWatch;
using Wc3.SimpleApi;
using RoomKey = LobbyWatch.MenuObserver.RoomKey;

// Small independent windows leave the rest of the game (including the space
// between two team columns) available for normal clicks and scrolling.
internal sealed class JoinedLobbyOverlay(
    Func<RoomKey, CancellationToken, Task<RoomViewport?>> read,
    Func<int, RoomKey?> current,
    Func<nint, LobbyRowSurface> client,
    Action<BattleTag> edit,
    Action<Rectangle> chipShown
) : IDisposable
{
    internal sealed record Mark(
        string Text,
        WardIcon? Icon,
        Color Ink,
        BattleTag? Player = null,
        string Hint = "",
        int Slot = -1,
        bool RecordOnly = false
    );

    internal sealed class Chip : Form
    {
        readonly ToolTip? tip;
        internal Mark? Content { get; private set; }
        internal Bitmap? Frame { get; private set; }
        internal RoomPlayerField? Field { get; private set; }
        internal long CheckedAt { get; private set; }

        internal Chip(bool interactive)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            if (interactive)
            {
                tip = new()
                {
                    ShowAlways = true,
                    InitialDelay = 300,
                    ReshowDelay = 100,
                    AutoPopDelay = 30000,
                };
                Cursor = Cursors.Hand;
            }
        }

        public event Action<Chip, Point>? Picked;
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x80000 | 0x80 | 8; // NOACTIVATE, LAYERED, TOOLWINDOW, TOPMOST
                if (tip?.Active != true)
                    p.ExStyle |= 0x20; // WS_EX_TRANSPARENT on a layered window passes clicks through.
                return p;
            }
        }

        internal void SetInteractive(bool enabled)
        {
            if (tip == null || tip.Active == enabled)
                return;
            if (!enabled && IsHandleCreated)
                tip.Hide(this);
            tip.Active = enabled;
            if (IsHandleCreated)
                UpdateStyles();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21)
            {
                m.Result = 3;
                return;
            } // MA_NOACTIVATE, deliver the click
            base.WndProc(ref m);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left)
                Choose(PointToScreen(e.Location));
        }

        internal void Choose(Point screen) => Picked?.Invoke(this, screen);

        internal string? HoverText => tip?.GetToolTip(this);

        internal static Size Natural(Mark mark)
        {
            if (mark.Player == null)
            {
                int text = TextRenderer
                    .MeasureText(
                        mark.Text,
                        AppTheme.Strong,
                        Size.Empty,
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix
                    )
                    .Width;
                return new(text + 12 + (mark.Icon.HasValue ? 19 : 0), 22);
            }
            return new(
                mark.Text.Length == 0 ? WardChip.Height(96) : WardChip.Width(mark.Text, mark.Icon, 96),
                WardChip.Height(96)
            );
        }

        static void DrawVerdict(Graphics g, Mark mark, Size size)
        {
            var natural = Natural(mark);
            g.ScaleTransform((float)size.Width / natural.Width, (float)size.Height / natural.Height);
            WardChip.Frame(g, new(0, 0, natural.Width - 1, natural.Height - 1), mark.Ink, Color.Transparent, 96);
            int x = 6;
            if (mark.Icon is { } icon)
            {
                WardPaint.Icon(g, icon, new(x, (natural.Height - 16) / 2, 16, 16), mark.Ink);
                x += 19;
            }
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var ink = new SolidBrush(mark.Ink);
            using var format = StringFormat.GenericTypographic;
            format.LineAlignment = StringAlignment.Center;
            format.FormatFlags |= StringFormatFlags.NoWrap;
            g.DrawString(
                mark.Text,
                AppTheme.Strong,
                ink,
                new RectangleF(x, 0, natural.Width - x - 6, natural.Height),
                format
            );
        }

        static void DrawPlayer(Graphics g, Mark mark, Size size)
        {
            var area = new Rectangle(Point.Empty, size);
            using var path = WardPaint.Round(area, Math.Max(2, size.Height / 4));
            g.SetClip(path);
            if (mark.Text.Length == 0 && mark.Icon is { } icon)
            {
                using var backing = new SolidBrush(AppTheme.Canvas);
                g.FillPath(backing, path);
                int inset = Math.Max(1, (int)Math.Round(size.Height * (icon == WardIcon.Add ? .08 : .16)));
                WardPaint.Icon(
                    g,
                    icon,
                    Rectangle.Inflate(area, -inset, -inset),
                    mark.Ink,
                    icon == WardIcon.Add ? 2.4f : 2
                );
                return;
            }
            // The rating uses GDI text, which needs an opaque backing to retain its ink.
            var natural = Natural(mark);
            using var bitmap = new Bitmap(natural.Width, natural.Height, PixelFormat.Format24bppRgb);
            using (var canvas = Graphics.FromImage(bitmap))
            {
                canvas.Clear(AppTheme.Canvas);
                WardChip.Draw(canvas, new(Point.Empty, natural), mark.Text, mark.Icon, mark.Ink, 96);
            }
            g.DrawImage(bitmap, area);
        }

        internal bool Present(Mark mark, Rectangle box, RoomPlayerField? field, long at, LobbyRowSurface surface)
        {
            Field = field;
            CheckedAt = at;
            if (Content == mark && Bounds == box && Visible)
                return false;
            tip?.Hide(this);
            if (Content != mark || Frame?.Size != box.Size)
            {
                Frame?.Dispose();
                Frame = new Bitmap(box.Width, box.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(Frame))
                {
                    if (mark.Player == null)
                        DrawVerdict(g, mark, box.Size);
                    else
                        DrawPlayer(g, mark, box.Size);
                }
                tip?.SetToolTip(this, mark.Hint);
                AccessibleName = mark.RecordOnly ? $"{mark.Player}: {mark.Text}" : mark.Player?.Display ?? mark.Text;
                Content = mark;
            }
            if (Bounds != box)
                Bounds = box;
            if (!LayeredWindow.Present(Handle, box, Frame, 1, out int error))
                throw new System.ComponentModel.Win32Exception(error);
            if (!Visible)
                surface.Show(this);
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tip?.Dispose();
                Frame?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    readonly ViewportPolling polling = new(240);
    internal OverlayTimings? Timings { get; init; }
    bool waitingForPlayers;
    readonly Dictionary<string, Chip> chips = [];
    internal IReadOnlyDictionary<string, Chip> Chips => chips;
    const string Header = "verdict";
    nint target;
    RoomKey? room;
    IReadOnlyList<LobbyPlayer> roster = [];
    PlayerOwner owner;
    PlayerNotesStore? notes;
    MatchLedger? ledger;
    readonly Dictionary<BattleTag, PlayerMatchSummary> records = [];
    internal PlayerRecordHover RecordHover { get; } = new();
    internal LobbyRecordPointer RecordPointer { get; } = new();
    internal Func<bool> CursorHidden = LobbyRecordPointer.SystemCursorHidden;
    Mark? verdict;
    Rectangle lastClient;
    (SizeF Size, RectangleF PlayerBounds, float ScrollY) lastLayout;
    (RoomKey Room, BattleTag Tag, Point Location)? click;
    bool focused = true;
    int focusRevision;

    internal void SetFocused(bool value)
    {
        if (focused == value)
            return;
        focused = value;
        focusRevision++;
        click = null;
        if (!focused)
            RecordHover.Dismiss();
        foreach (var chip in chips.Values)
            chip.SetInteractive(focused);
        TrackPointer();
    }

    internal void Track(
        nint window,
        RoomKey? key,
        IReadOnlyList<LobbyPlayer> players,
        PlayerOwner self,
        PlayerNotesStore? store,
        Mark? header,
        MatchLedger? history = null
    )
    {
        if (ledger != history || owner != self)
        {
            ledger = history;
            records.Clear();
        }
        roster = players;
        owner = self;
        notes = store;
        verdict = header;
        if (window == 0 || key == null)
        {
            window = 0;
            key = null;
        }
        if (window == target && room == key)
            return;
        if (window == target && key is { } update && update.SameStay(room))
        {
            room = update;
            click = null;
            RemoveWhere(chip =>
                chip.Content is { Player: { } tag, Slot: var slot }
                && !roster.Any(p =>
                    p.Slot == slot && p.Identity == tag && (chip.Content.RecordOnly || !owner.IsOwner(tag, p.IsSelf))
                )
            );
            polling.RequestRead();
            Sample();
            return;
        }
        Stop();
        target = window;
        room = key;
        if (window == 0)
            return;
        waitingForPlayers = true;
        Timings?.Record(OverlayEvent.RoomStart, rows: roster.Count);
        polling.Start(Sample);
    }

    internal void ForegroundChanged(nint gameWindow)
    {
        if (target != 0 && (gameWindow != target || !PositionChips(client(target))))
            Stop();
    }

    bool PositionChips(LobbyRowSurface surface) =>
        !surface.Paused && !surface.Bounds.IsEmpty && chips.Values.All(surface.Position);

    void Stop()
    {
        target = 0;
        room = null;
        records.Clear();
        polling.Stop();
        Clear();
    }

    void Clear()
    {
        click = null;
        RecordHover.Dismiss();
        RecordPointer.Track(null);
        foreach (var chip in chips.Values)
            chip.Dispose();
        chips.Clear();
    }

    void RemoveWhere(Func<Chip, bool> remove)
    {
        foreach (var (id, chip) in chips)
            if (remove(chip))
            {
                chips.Remove(id);
                chip.Dispose();
            }
        TrackPointer();
    }

    void Expire(Rectangle visible) =>
        RemoveWhere(chip => !visible.Contains(chip.Bounds) || !ViewportPolling.Fresh(chip.CheckedAt));

    // Saving a sighting replaces the ledger before the next viewport arrives.
    // The hover and the chip must be able to repopulate the same cache.
    PlayerMatchSummary? RecordFor(BattleTag tag)
    {
        if (!records.TryGetValue(tag, out var stats) && ledger != null)
            records[tag] = stats = ledger.Summary(tag, null, owner.Identity);
        return stats;
    }

    Chip? RecordChipAt(Point point)
    {
        foreach (var chip in chips.Values)
            if (
                chip.Content is { RecordOnly: true }
                && chip.Bounds.Contains(point)
                && ViewportPolling.Fresh(chip.CheckedAt)
            )
                return chip;
        return null;
    }

    PlayerRecordHover.Hit? RecordAt(Point point)
    {
        if (
            RecordChipAt(point) is { Content.Player: { } tag } chip
            && RecordFor(tag) is { } stats
            && stats.RatedGames + stats.Draws > 0
        )
            return new(target, chip.Bounds, tag, owner, stats, ledger);
        return null;
    }

    void TrackPointer() =>
        RecordPointer.Track(focused && chips.Values.Any(c => c.Content?.RecordOnly == true) ? PointerAtRecord : null);

    Point? PointerAtRecord()
    {
        var point = RecordHover.Pointer();
        return RecordChipAt(point) != null && CursorHidden() && PlayerRecordHover.OverWindow(point, target)
            ? point
            : null;
    }

    async void Sample()
    {
        if (target == 0 || room is not { } key)
            return;
        var surface = client(target);
        var bounds = surface.Bounds;
        var latest = current(key.Pid);
        if (!key.SameStay(latest) || !PositionChips(surface))
        {
            Stop();
            return;
        }
        if (lastClient != bounds)
            Clear();
        else
            Expire(bounds);
        if (focused)
            RecordHover.Probe(RecordAt);
        if (latest != key)
            return; // Track receives the new roster on the lobby event.
        using var attempt = polling.Begin();
        if (attempt == null)
            return;
        var requested = click;
        int requestedFocus = focusRevision;
        click = null;
        bool success = false;
        try
        {
            var (view, at) = await ViewportPolling.Observe(read(key, attempt.Token));
            if (attempt.IsCancellationRequested)
                return;
            latest = current(key.Pid);
            surface = client(target);
            if (!key.SameStay(latest) || surface.Bounds != bounds || !PositionChips(surface))
            {
                Clear();
                return;
            }
            if (latest != room)
                return;
            if (view == null || !ViewportPolling.Fresh(at))
                return;
            lastClient = bounds;
            var measured = Publish(view, surface, at);
            if (focused)
                RecordHover.Probe(RecordAt);
            success = true;
            // Accept clicks only after a subsequent geometry and identity read.
            if (
                focused
                && focusRevision == requestedFocus
                && requested is { } action
                && action.Room == key
                && measured.Contains(action.Tag.Key)
                && chips.TryGetValue(action.Tag.Key, out var chip)
                && chip.Bounds.Contains(action.Location)
                && current(key.Pid) == key
            )
                edit(action.Tag);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (!attempt.IsCancellationRequested)
                Expire(surface.Bounds);
        }
        finally
        {
            polling.End(attempt, success);
        }
    }

    void Pick(Chip chip, Point screen)
    {
        if (!focused || room is not { } key || chip.Content?.Player is not { } tag || !chip.Bounds.Contains(screen))
            return;
        click = (key, tag, screen);
        polling.RequestRead();
        Sample();
    }

    HashSet<string> Publish(RoomViewport view, LobbyRowSurface surface, long at)
    {
        long started = Stopwatch.GetTimestamp();
        int changed = 0;
        const int minimumRecordHeight = 14;
        var bounds = surface.Bounds;
        float sx = bounds.Width / view.Size.Width,
            sy = bounds.Height / view.Size.Height;
        if (!float.IsFinite(sx) || !float.IsFinite(sy) || sy <= 0 || Math.Abs(sx / sy - 1) > .03f)
        {
            Clear();
            return [];
        }
        var visible = new HashSet<string>();
        RectangleF Place(
            string id,
            Mark mark,
            Size natural,
            RectangleF space,
            float height,
            RoomPlayerField? field = null
        )
        {
            float scale = Math.Min(
                height / natural.Height,
                Math.Min(space.Width / natural.Width, space.Height / natural.Height)
            );
            var size = new Size(
                (int)Math.Round(natural.Width * scale * sx),
                (int)Math.Round(natural.Height * scale * sy)
            );
            if (size.Height < (mark.RecordOnly ? minimumRecordHeight : 10) || size.Width < 8)
                return RectangleF.Empty;
            var box = new Rectangle(
                bounds.X + (int)Math.Round(space.Right * sx) - size.Width,
                bounds.Y + (int)Math.Round((space.Top + space.Height / 2) * sy) - size.Height / 2,
                size.Width,
                size.Height
            );
            if (!bounds.Contains(box) || !visible.Add(id))
                return RectangleF.Empty;
            if (!chips.TryGetValue(id, out var chip))
            {
                bool editable = mark.Player != null && !mark.RecordOnly;
                chips.Add(id, chip = new(editable));
                chip.SetInteractive(focused);
                if (editable)
                    chip.Picked += Pick;
            }
            bool showing = !chip.Visible;
            if (chip.Present(mark, box, field, at, surface))
                changed++;
            if (!chip.Visible)
            {
                visible.Remove(id);
                return RectangleF.Empty;
            }
            if (showing && focused)
                chipShown(box);
            return new((box.Left - bounds.Left) / sx, (box.Top - bounds.Top) / sy, box.Width / sx, box.Height / sy);
        }
        if (verdict != null)
        {
            var above = view.HeaderSpace;
            var line = view.BesideGameName;
            float height = above.Height * .64f;
            float inlineHeight = height > 0 ? Math.Min(height, line.Height) : line.Height;
            float pad = Math.Max(above.Height * .35f, inlineHeight * .5f);
            line.Inflate(-pad, 0);
            var natural = Chip.Natural(verdict);
            if (inlineHeight * sy >= 10 && line.Width >= natural.Width * inlineHeight / natural.Height)
                Place(Header, verdict, natural, line, inlineHeight);
            else
            {
                // A long lobby name owns its whole line. Use the bottom of
                // the free band above it, inside the same Game Name cell.
                var band = RectangleF.FromLTRB(
                    above.Left + pad,
                    above.Bottom - height,
                    above.Right - pad,
                    above.Bottom
                );
                Place(Header, verdict, natural, band, height);
            }
        }
        foreach (var field in view.Players)
        {
            var player = roster.FirstOrDefault(p =>
                p.Slot == field.Slot && p.Name.Equals(field.Name, StringComparison.OrdinalIgnoreCase)
            );
            if (player?.Identity is not { } tag)
                continue;
            string record = RecordFor(tag)?.CompactRecord ?? "";
            bool editable = notes != null && !owner.IsOwner(tag, player.IsSelf);
            var note = editable ? notes!.Find(tag) : null;
            bool hasNote = !string.IsNullOrWhiteSpace(note?.Note);
            var rating = note?.PersonalRating;
            var fieldBox = field.NameField;
            float pad = fieldBox.Height * .12f,
                height = fieldBox.Height * (hasNote ? .64f : .76f);
            float bottom = fieldBox.Bottom - fieldBox.Height * .16f;
            var space = RectangleF.FromLTRB(field.TextRight + pad, fieldBox.Top, fieldBox.Right - pad, bottom);
            var gutter = RectangleF.FromLTRB(field.GutterLeft + pad, fieldBox.Top, field.RowLeft - pad, bottom);
            if (editable)
            {
                string hint = hasNote ? note!.Note : "Add a note for " + tag.Display;
                if (record.Length > 0)
                    hint += "\nTracked record: " + record;
                var mark = new Mark(
                    rating is int stars ? $"{stars}★" : "",
                    hasNote ? WardIcon.Note : WardIcon.Add,
                    rating != null ? AppTheme.PersonalRatingInk(rating)
                        : hasNote ? AppTheme.Info
                        : AppTheme.Muted,
                    tag,
                    hint,
                    field.Slot
                );
                var natural = Chip.Natural(mark);
                bool inGutter = space.Width < natural.Width * height / natural.Height && gutter.Width > space.Width;
                var placed = Place(tag.Key, mark, natural, inGutter ? gutter : space, height, field);
                if (!placed.IsEmpty)
                {
                    if (inGutter)
                        gutter.Width = placed.Left - pad - gutter.Left;
                    else
                        space.Width = placed.Left - pad - space.Left;
                }
            }
            if (record.Length == 0)
                continue;
            var recordMark = new Mark(record, null, AppTheme.Info, tag, Slot: field.Slot, RecordOnly: true);
            var recordSize = Chip.Natural(recordMark);
            // On a short row the preferred height can fall below the legible
            // minimum even with ample room. Place still enforces both bounds.
            float recordHeight = Math.Max(fieldBox.Height * .64f, minimumRecordHeight / sy);
            var available =
                space.Width < recordSize.Width * recordHeight / recordSize.Height && gutter.Width > space.Width
                    ? gutter
                    : space;
            Place("record:" + tag.Key, recordMark, recordSize, available, recordHeight, field);
        }
        // A roster update can remount fields independently. A missing field
        // may keep its existing pixels, never its click authorization or a
        // newer timestamp. Scrolling, replacement and measured layout changes
        // take effect immediately, including a record that no longer fits.
        var layout = (view.Size, view.PlayerBounds, view.ScrollY);
        foreach (var (id, chip) in chips)
        {
            if (visible.Contains(id))
                continue;
            if (
                layout == lastLayout
                && chip.Field is { } old
                && bounds.Contains(chip.Bounds)
                && ViewportPolling.Fresh(chip.CheckedAt)
                && !view.Players.Any(p =>
                    p.Slot == old.Slot || p.Name == old.Name || p.NameField.IntersectsWith(old.NameField)
                )
            )
                continue;
            chips.Remove(id);
            chip.Dispose();
        }
        lastLayout = layout;
        TrackPointer();
        if (Timings != null)
        {
            bool first = waitingForPlayers && chips.Values.Any(c => c.Visible && c.Content?.Player != null);
            if (first)
                waitingForPlayers = false;
            if (first || changed > 0 || Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 16)
                Timings.Record(
                    first ? OverlayEvent.RoomFirstPaint : OverlayEvent.RoomPaint,
                    started,
                    chips.Count,
                    changed
                );
        }
        return visible;
    }

    public void Dispose()
    {
        Stop();
        polling.Dispose();
        RecordHover.Dispose();
        RecordPointer.Dispose();
    }
}
