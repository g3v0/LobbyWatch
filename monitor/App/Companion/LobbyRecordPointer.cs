using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// A software pointer drawn by the game is behind our layered windows.
// Show a click-through arrow only where a record would obscure it. Never
// change the system cursor, grab input or draw over a visible OS pointer.
internal sealed class LobbyRecordPointer : Form
{
    [StructLayout(LayoutKind.Sequential)]
    struct CursorInfo
    {
        public int Size,
            Flags;
        public nint Cursor;
        public Point Position;
    }

    [DllImport("user32.dll")]
    static extern bool GetCursorInfo(ref CursorInfo info);

    internal static bool SystemCursorHidden()
    {
        var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        // CURSOR_SUPPRESSED (touch or pen) must not produce an arrow either.
        return GetCursorInfo(ref info) && info.Flags == 0;
    }

    readonly System.Windows.Forms.Timer timer = new();
    Func<Point?>? locate;
    internal Bitmap? Frame { get; private set; }

    internal LobbyRecordPointer()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        timer.Tick += (_, _) => Follow();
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

    internal void Track(Func<Point?>? position)
    {
        locate = position;
        timer.Enabled = position != null;
        Follow();
    }

    void Follow()
    {
        if (locate?.Invoke() is not { } point)
        {
            if (Visible)
                Hide();
            timer.Interval = 32;
            return;
        }
        timer.Interval = 15;
        if (Location != point)
            Location = point;
        if (Visible)
            return;
        Frame ??= DrawArrow(DeviceDpi / 96f);
        if (LayeredWindow.Present(Handle, new(point, Frame.Size), Frame, 1, out _))
            Show();
    }

    internal static Bitmap DrawArrow(float scale)
    {
        var bitmap = new Bitmap(
            (int)Math.Ceiling(17 * scale),
            (int)Math.Ceiling(23 * scale),
            PixelFormat.Format32bppPArgb
        );
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(scale, scale);
        Point[] outline = [new(1, 1), new(1, 18), new(5, 14), new(8, 21), new(12, 19), new(9, 13), new(15, 13)];
        using var edge = new Pen(Color.Black, 1.5f) { LineJoin = LineJoin.Round };
        g.FillPolygon(Brushes.White, outline);
        g.DrawPolygon(edge, outline);
        return bitmap;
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
}
