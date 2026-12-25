using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using LobbyWatch;
using Wc3.SimpleApi;

// A click-through strip containing only our glyphs. Warcraft supplies the
// visible row IDs and column boxes in renderer coordinates on each sample.
internal sealed class LobbyVerdictOverlay : LobbyIconWindow
{
    internal sealed record Glyph(int Id, ListingDisplayKey? Key, Rectangle Box, LobbyRowMark Mark)
    {
        internal GameListing? PaintedFor { get; init; }
        internal string? PersonalHost { get; init; }
        internal HostIconStyle Style { get; init; }

        internal bool SamePixels(Glyph other, Size offset) =>
            Box.Location + offset == other.Box.Location
            && Box.Size == other.Box.Size
            && Mark.Icon == other.Mark.Icon
            && Mark.Color == other.Mark.Color
            && Mark.Filled == other.Mark.Filled
            && Mark.Host == other.Mark.Host
            && Style == other.Style;
    }

    readonly Func<int, CancellationToken, Task<LobbyViewportSnapshot?>> observe;
    readonly Func<int, long, long, bool> current;
    readonly Func<int, long, long, bool>? possibleRedraw;
    readonly Func<ListingAssociation, ListingProofForDisplay, LobbyRowMark> verdict;
    readonly Func<nint, LobbyRowSurface> surface;
    readonly Func<IReadOnlyList<LobbyViewportRow>, IReadOnlyDictionary<int, LobbyRowMark>>? localMarks;
    readonly Func<string, HostWarning>? hostWarning;
    readonly Func<string, PlayerNote?>? hostNote;
    string? paneHost;
    internal PlayerRecordHover HostHover { get; } = new();
    internal LobbyHostOverlay HostPane { get; } = new();
    readonly ViewportPolling polling = new(ObservationSettings.DefaultListIconPollMilliseconds);
    internal int PollInterval => polling.Interval;

    internal void SetPollInterval(int milliseconds) =>
        polling.SetInterval(
            Math.Clamp(
                milliseconds,
                ObservationSettings.MinListIconPollMilliseconds,
                ObservationSettings.MaxListIconPollMilliseconds
            )
        );

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal OverlayTimings? Timings { get; init; }
    readonly Dictionary<ListingDisplayKey, (ListingProofForDisplay Proof, long Measured)> proofs = [];
    nint target;
    int pid;
    LobbyRowPlacement placement;
    long connection,
        activation;
    Rectangle lastClient;
    Glyph[] drawn = [];
    bool browserRows;
    Bitmap? frame;
    internal Bitmap? DisplayedFrame => frame;
    internal IReadOnlyList<Glyph> Drawn => drawn;

    internal LobbyVerdictOverlay(
        Func<int, CancellationToken, Task<LobbyViewportSnapshot?>> observe,
        Func<int, long, long, bool> current,
        Func<ListingAssociation, ListingProofForDisplay, LobbyRowMark> verdict,
        Func<nint, LobbyRowSurface> surface,
        Func<IReadOnlyList<LobbyViewportRow>, IReadOnlyDictionary<int, LobbyRowMark>>? localMarks = null,
        Func<string, HostWarning>? hostWarning = null,
        Func<string, PlayerNote?>? hostNote = null,
        Func<int, long, long, bool>? possibleRedraw = null
    )
    {
        this.observe = observe;
        this.current = current;
        this.possibleRedraw = possibleRedraw;
        this.verdict = verdict;
        this.surface = surface;
        this.localMarks = localMarks;
        this.hostWarning = hostWarning;
        this.hostNote = hostNote;
    }

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    static extern bool GetClientRect(nint hwnd, out Rectangle rect);

    [DllImport("user32.dll")]
    static extern bool ClientToScreen(nint hwnd, ref Point point);

    internal static Rectangle ClientBounds(nint hwnd)
    {
        var location = Point.Empty;
        return
            IsWindowVisible(hwnd)
            && !IsIconic(hwnd)
            && GetClientRect(hwnd, out var rect)
            && ClientToScreen(hwnd, ref location)
            ? new(location, rect.Size)
            : Rectangle.Empty;
    }

    public void Track(nint window, int process, LobbyRowPlacement where)
    {
        if (where == LobbyRowPlacement.Off || process <= 0)
            window = 0;
        else if (window == 0 && pid == process && placement == where && KeepPausedFrame())
            return;
        if (target == window && (window == 0 || pid == process && placement == where))
            return;
        polling.Stop();
        target = window;
        pid = process;
        placement = where;
        ClearMarks();
        if (target != 0)
        {
            Timings?.Record(OverlayEvent.ListStart);
            polling.Start(Sample);
        }
    }

    public void ForegroundChanged(nint window)
    {
        if (target == 0)
            return;
        if (window == target)
            Readable(out _);
        else if (window != 0 || !KeepPausedFrame())
            Track(0, 0, placement);
    }

    bool KeepPausedFrame() => target != 0 && Visible && KeepPausedFrame(surface(target));

    bool KeepPausedFrame(LobbyRowSurface view)
    {
        if (
            !view.Paused
            || !Visible
            || view.Bounds != lastClient
            || polling.Expired
            || !current(pid, connection, activation)
            || !view.Position(this)
        )
            return false;
        HostPane.Hide();
        HostHover.Dismiss();
        polling.PauseRead();
        return true;
    }

    bool Readable(out LobbyRowSurface view)
    {
        view = surface(target);
        if (!view.CanHover)
            HostHover.Dismiss();
        if (
            !view.Paused
            && view.Bounds is { Width: > 0, Height: > 0 }
            && view.Position(this)
            && view.Position(HostPane)
        )
            return true;
        if (!KeepPausedFrame(view))
            Track(0, 0, placement);
        return false;
    }

    internal void ClearIfRetired()
    {
        if (drawn.Length == 0 && !HostPane.Visible || current(pid, connection, activation))
            return;
        // After a scrollbar drag the list can disappear for one or two polls
        // despite an unchanged browser session. Let FrameExpired bound those
        // misses until the renderer can positively identify a screen change.
        if (browserRows && possibleRedraw?.Invoke(pid, connection, activation) == true)
        {
            HostPane.Hide();
            HostHover.Dismiss();
            return;
        }
        ClearMarks(OverlayEvent.ListRetired);
    }

    async void Sample()
    {
        if (target == 0 || IsDisposed)
            return;
        if (!Readable(out var initial))
            return;
        var bounds = initial.Bounds;
        ClearIfRetired();
        if ((drawn.Length > 0 || HostPane.Visible) && (lastClient != bounds || polling.FrameExpired(browserRows)))
            ClearMarks(lastClient != bounds ? OverlayEvent.ListHidden : OverlayEvent.ListExpired);
        using var attempt = polling.Begin();
        if (attempt == null)
            return;
        bool success = false;
        try
        {
            var snapshot = await observe(pid, attempt.Token);
            if (attempt.IsCancellationRequested)
                return;
            if (snapshot == null)
            {
                Timings?.Record(OverlayEvent.ListRejected);
                HostPane.Hide();
                HostHover.Dismiss();
                return;
            }
            long at = snapshot.GeometryCheckedAt;
            long queued = Environment.TickCount64 - at;
            if (queued >= 16)
                Timings?.Record(OverlayEvent.ListQueue, duration: TimeSpan.FromMilliseconds(queued));
            if (!ViewportPolling.Fresh(at))
            {
                Timings?.Record(OverlayEvent.ListStale);
                return;
            }
            long composing = Stopwatch.GetTimestamp();
            if (
                !current(pid, snapshot.Connection, snapshot.Activation)
                || !Readable(out var measured)
                || measured.Bounds != bounds
            )
                return;
            bool sameView = connection == snapshot.Connection && activation == snapshot.Activation;
            if (!sameView)
                proofs.Clear();
            var view = snapshot.Viewport;
            float sx = bounds.Width / view.Width,
                sy = bounds.Height / view.Height;
            if (!float.IsFinite(sx) || !float.IsFinite(sy) || sy <= 0 || Math.Abs(sx / sy - 1) > .03)
            {
                ClearMarks();
                return;
            }
            int normalSize = Math.Clamp((int)Math.Round(view.RowHeight * sy * .39f), 6, 64);
            var files = view.CreateGame ? localMarks?.Invoke(view.Rows) : null;
            var next = new List<Glyph>(view.Rows.Count);
            var visible = new HashSet<int>();
            foreach (var row in view.Rows)
            {
                visible.Add(row.Id);
                ListingDisplayKey? key = null;
                GameListing? paintedFor = null;
                string? personalHost = null;
                var mark = LobbyRowMark.Pending;
                int size = normalSize;
                if (view.CreateGame)
                {
                    if (row.LocalFile == null)
                        continue;
                    mark = files?.GetValueOrDefault(row.Id) ?? LobbyRowMark.Pending;
                    if (placement == LobbyRowPlacement.BeforeGameName)
                        size = Math.Min(size, (int)Math.Floor(row.IconSpace * sx));
                    if (size < 5)
                        continue;
                }
                else if (snapshot.Listings.TryGetValue(row.Id, out var item))
                {
                    key = ListingDisplayRow.KeyFor(item.Listing);
                    // A brief scroll away may overlap a native hash refresh. Only reuse
                    // evidence after a new row binding, never a position or a cached mark.
                    var proof =
                        proofs.TryGetValue(key, out var prior) && ViewportPolling.Fresh(prior.Measured)
                            ? prior.Proof
                            : new ListingProofForDisplay();
                    proofs[key] = (proof, at);
                    mark = verdict(item, proof);
                    if ((mark.Host & (HostWarning.Saved | HostWarning.Avoid)) != 0)
                        personalHost = item.Listing.Host;
                    if (proof.Current != null)
                        paintedFor = item.Listing;
                }
                float x = placement == LobbyRowPlacement.AfterPing ? row.PingRight * sx - size : row.NameLeft * sx;
                int left = bounds.X + (int)Math.Round(x - size / 2f);
                int top = bounds.Y + (int)Math.Round(row.CenterY * sy - size / 2f);
                var box = new Rectangle(left, top, size, size);
                if (!bounds.Contains(box))
                    continue;
                if (!bounds.Contains(mark.Bounds(box)))
                    mark = mark with { Host = HostWarning.None };
                // A closing row can move when another row disappears. Only
                // follow the same identity through consecutive measurements.
                if (
                    sameView
                    && !view.CreateGame
                    && key == null
                    && snapshot.Departed?.GetValueOrDefault(row.Id) is { } closed
                )
                {
                    // Retire the proof immediately. The renderer, not a hash
                    // timestamp, determines the lifetime of these pixels.
                    if (
                        drawn.FirstOrDefault(g => g.Id == row.Id) is { PaintedFor: { } original } previous
                        && ListingProofForDisplay.SameIdentity(original, closed)
                    )
                    {
                        // A departing row may keep its pixels, never a hover target.
                        var retained = previous with { Box = box, PersonalHost = null };
                        if (!bounds.Contains(retained.Mark.Bounds(box)))
                            retained = retained with { Mark = retained.Mark with { Host = HostWarning.None } };
                        next.Add(retained);
                        continue;
                    }
                }
                next.Add(
                    new(row.Id, key, box, mark)
                    {
                        PaintedFor = paintedFor,
                        PersonalHost = mark.Host == HostWarning.None ? null : personalHost,
                        Style = PersonalStyle(mark.Host, personalHost),
                    }
                );
            }
            // Unbound or replaced IDs (including departed rows) immediately lose
            // their proof. Keep at most one second of offscreen evidence.
            bool trim = proofs.Count > 128 || view.RecycledRows > 0;
            foreach (var (key, entry) in proofs)
                if (
                    visible.Contains(key.Id)
                        ? !snapshot.Listings.TryGetValue(key.Id, out var live)
                            || live.Listing.Generation != key.Generation
                            || live.Listing.ConnectionId != key.ConnectionId
                        : trim || !ViewportPolling.Fresh(entry.Measured)
                )
                    proofs.Remove(key);
            var warning = HostWarning.None;
            var hostBox = Rectangle.Empty;
            if (
                !view.CreateGame
                && view.HostField is { } field
                && field.Selection.ListingId == view.SelectedId
                && hostWarning != null
            )
            {
                warning = hostWarning(field.Selection.Host);
                hostBox = LobbyHostOverlay.Position(field, bounds, sx, sy);
            }
            if (!Readable(out measured))
                return;
            if (measured.Bounds != bounds || !current(pid, snapshot.Connection, snapshot.Activation))
            {
                ClearMarks(OverlayEvent.ListRetired);
                return;
            }
            if (!ViewportPolling.Fresh(at))
            {
                ClearMarks(OverlayEvent.ListStale);
                return;
            }
            connection = snapshot.Connection;
            activation = snapshot.Activation;
            polling.Confirm(at);
            lastClient = bounds;
            if (!view.CreateGame && Timings != null)
            {
                int changed = Math.Abs(next.Count - drawn.Length);
                for (int i = 0; i < Math.Min(next.Count, drawn.Length); i++)
                    if (next[i].Key != drawn[i].Key || !drawn[i].SamePixels(next[i], Size.Empty))
                        changed++;
                Timings.Record(
                    OverlayEvent.ListFrame,
                    composing,
                    next.Count,
                    changed,
                    next.Count(g => g.Mark.Label == LobbyRowMark.Pending.Label),
                    view.Rows.Count - snapshot.Listings.Count
                );
            }
            Publish(next.ToArray(), measured);
            browserRows = !view.CreateGame && drawn.Length > 0;
            paneHost = (warning & (HostWarning.Saved | HostWarning.Avoid)) != 0 ? view.HostField?.Selection.Host : null;
            HostPane.Display(hostBox, warning, measured, PersonalStyle(warning, paneHost));
            if (measured.CanHover && hostNote != null)
                HostHover.Probe(HostAt);
            success = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        finally
        {
            polling.End(attempt, success, browserRows);
            if (!success && !attempt.IsCancellationRequested && !IsDisposed)
            {
                // A join or Back invalidates the frame even during a redraw.
                ClearIfRetired();
                if ((drawn.Length > 0 || HostPane.Visible) && polling.FrameExpired(browserRows))
                    ClearMarks(OverlayEvent.ListExpired);
                else if (browserRows && Visible)
                    Timings?.Record(OverlayEvent.ListHeld, rows: drawn.Length);
            }
        }
    }

    HostIconStyle PersonalStyle(HostWarning warning, string? name) =>
        warning == HostWarning.Saved && name != null ? HostIconStyle.From(hostNote?.Invoke(name)) : default;

    PlayerRecordHover.Hit? HostAt(Point point)
    {
        if (target == 0 || polling.Expired || hostNote == null)
            return null;
        if (HostPane.Visible && HostPane.Bounds.Contains(point))
            return Hit(paneHost, HostPane.Bounds);
        if (Visible && Bounds.Contains(point))
            foreach (var row in drawn)
            {
                var box = row.Mark.HostBox(row.Box);
                if (row.PersonalHost != null && box.Contains(point))
                    return Hit(row.PersonalHost, box);
            }
        return null;

        PlayerRecordHover.Hit? Hit(string? name, Rectangle box)
        {
            if (
                name == null
                || !current(pid, connection, activation)
                || surface(target) is not { CanHover: true } view
                || view.Bounds != lastClient
                || hostNote(name) is not { } note
                || !BattleTag.TryParse(note.BattleTag, out var tag)
                || tag == null
            )
                return null;
            return new(target, box, tag, default, null, null) { PersonalNote = note };
        }
    }

    void ClearMarks(OverlayEvent reason = OverlayEvent.ListHidden)
    {
        HostHover.Dismiss();
        paneHost = null;
        HostPane.Hide();
        ClearRows(reason);
    }

    void ClearRows(OverlayEvent reason)
    {
        if (drawn.Length != 0)
            Timings?.Record(reason, rows: drawn.Length);
        proofs.Clear();
        browserRows = false;
        localMarks?.Invoke([]);
        if (Visible)
            Hide();
        if (drawn.Length == 0)
            return;
        drawn = [];
        frame?.Dispose();
        frame = null;
    }

    void Publish(Glyph[] next, LobbyRowSurface view)
    {
        if (next.Length == 0)
        {
            ClearRows(OverlayEvent.ListEmpty);
            return;
        }
        long started = Stopwatch.GetTimestamp();
        if (drawn.Length == next.Length)
        {
            var offset = new Size(next[0].Box.X - drawn[0].Box.X, next[0].Box.Y - drawn[0].Box.Y);
            if (drawn.Zip(next, (old, item) => old.SamePixels(item, offset)).All(same => same))
            {
                // Scrolling a whole strip needs one move and no bitmap upload.
                if (!offset.IsEmpty)
                {
                    Location += offset;
                    Timings?.Record(OverlayEvent.ListMove, started, next.Length);
                }
                drawn = next;
                if (!Visible)
                    view.Show(this);
                return;
            }
        }
        var strip = Rectangle.Inflate(next.Select(g => g.Mark.Bounds(g.Box)).Aggregate(Rectangle.Union), 2, 2);
        var bitmap = new Bitmap(strip.Width, strip.Height, PixelFormat.Format32bppPArgb);
        try
        {
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.TranslateTransform(-strip.X, -strip.Y);
                foreach (var glyph in next)
                    glyph.Mark.Paint(graphics, glyph.Box, glyph.Style);
            }
            // UpdateLayeredWindow moves, sizes and paints together. Moving a visible
            // window beforehand briefly puts the previous pixels over different rows.
            if (!Visible && Bounds != strip)
                Bounds = strip;
            if (!LayeredWindow.Present(Handle, strip, bitmap, 1, out _))
            {
                bitmap.Dispose();
                ClearMarks(OverlayEvent.ListUploadFailed);
                return;
            }
            // A layered upload can change the native rectangle without a
            // WinForms layout notification. Refresh the cache before the next move.
            if (Bounds != strip)
                UpdateBounds();
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
        frame?.Dispose();
        frame = bitmap;
        drawn = next;
        if (!Visible)
            view.Show(this);
        Timings?.Record(OverlayEvent.ListPaint, started, next.Length);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            target = 0;
            polling.Dispose();
            HostHover.Dispose();
            HostPane.Dispose();
            localMarks?.Invoke([]);
            frame?.Dispose();
            frame = null;
        }
        base.Dispose(disposing);
    }
}
