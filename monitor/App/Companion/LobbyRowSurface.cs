using System.Runtime.InteropServices;

// The renderer always describes the full client. In the background, put the
// layered windows immediately above Warcraft so Windows clips even a moving
// window edge, without redrawing icons or changing their game coordinates.
internal readonly record struct LobbyRowSurface(Rectangle Bounds, bool Paused = false)
{
    const int Topmost = -1,
        NotTopmost = -2;
    nint? InsertAfter { get; init; }
    HashSet<nint>? InPlace { get; init; }

    internal bool CanHover => !Paused && InsertAfter == null && Bounds is { Width: > 0, Height: > 0 };

    internal bool Position(Form mark)
    {
        if (!mark.Visible)
            return true;
        nint handle = mark.Handle;
        if (InsertAfter == null ? IsTopmost(handle) : InPlace?.Contains(handle) == true)
            return true;
        return MoveTo(handle, InsertAfter ?? Topmost);
    }

    internal void Show(Form mark)
    {
        // Set the order while hidden too. An incoming host warning or player
        // must not first flash in the foreground's topmost band.
        if (InsertAfter is { } after && !MoveTo(mark.Handle, after))
            return;
        mark.Show();
        if (!Position(mark))
            mark.Hide();
    }

    static bool MoveTo(nint handle, nint after)
    {
        // HWND_NOTOPMOST does nothing to a normal window already below the game.
        if (after == NotTopmost && !IsTopmost(handle))
            after = 0;
        const uint noSize = 1,
            noMove = 2,
            noActivate = 0x10,
            noOwnerZOrder = 0x200;
        return SetWindowPos(handle, after, 0, 0, 0, 0, noSize | noMove | noActivate | noOwnerZOrder);
    }

    internal static LobbyRowSurface Locate(nint game, nint focusedGame, nint foreground)
    {
        if (focusedGame == game)
            return new(LobbyVerdictOverlay.ClientBounds(game));
        if (focusedGame != 0 || foreground == 0)
            return default;
        var client = LobbyVerdictOverlay.ClientBounds(game);
        if (client.Width <= 0 || client.Height <= 0 || Cloaked(game))
            return default;

        // Remember the last real window above the game even if it's on
        // another monitor. It can move over the game between observations.
        bool pinned = IsTopmost(game);
        nint after = pinned ? Topmost : NotTopmost;
        HashSet<nint>? placed = null;
        List<Rectangle>? covers = null;
        nint window = GetTopWindow(0);
        for (int visited = 0; window != 0 && visited < 96; visited++, window = GetWindow(window, 2))
        {
            if (window == game)
            {
                if (covers is { Count: > 1 })
                {
                    using var exposed = new Region(client);
                    foreach (var cover in covers)
                        exposed.Exclude(cover);
                    using var identity = new System.Drawing.Drawing2D.Matrix();
                    if (exposed.GetRegionScans(identity).Length == 0)
                        return default;
                }
                return new(client) { InsertAfter = after, InPlace = placed };
            }
            if (!IsWindowVisible(window) || IsIconic(window))
                continue;
            if (Control.FromHandle(window) is LobbyIconWindow or JoinedLobbyOverlay.Chip)
            {
                if (IsTopmost(window) == pinned)
                    (placed ??= []).Add(window);
                continue;
            }
            if (!WindowBounds(window, client, out var box))
                return default;
            if (box.Width <= 0 || box.Height <= 0 || Cloaked(window))
                continue;
            if (IsTopmost(window) == pinned)
            {
                after = window;
                placed?.Clear();
            }
            if (box.Contains(client))
                return default;
            if (client.IntersectsWith(box))
                (covers ??= []).Add(box);
        }
        return default;
    }

    // GetWindowRect includes invisible resize borders. A maximized window
    // on an adjacent monitor can extend several pixels into the game.
    static bool WindowBounds(nint window, Rectangle area, out Rectangle bounds)
    {
        const int extendedFrameBounds = 9;
        bool ok = GetWindowRect(window, out var rect);
        bounds = rect.Bounds;
        if (
            ok
            && area.IntersectsWith(bounds)
            && DwmGetWindowAttribute(window, extendedFrameBounds, out rect, Marshal.SizeOf<NativeRect>()) == 0
        )
            bounds = rect.Bounds;
        return ok;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect
    {
        public int Left,
            Top,
            Right,
            Bottom;
        public readonly Rectangle Bounds => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    static bool Cloaked(nint window) =>
        DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    static bool IsTopmost(nint window) => (GetWindowLongW(window, -20) & 8) != 0;

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(nint window, int attribute, out NativeRect value, int bytes);

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int bytes);

    [DllImport("user32.dll")]
    static extern nint GetTopWindow(nint window);

    [DllImport("user32.dll")]
    static extern nint GetWindow(nint window, int command);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(nint window, out NativeRect rect);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    static extern int GetWindowLongW(nint window, int index);
}
