using System.Drawing.Imaging;
using Wc3.SimpleApi;

internal abstract class LobbyIconWindow : Form
{
    protected LobbyIconWindow()
    {
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
    }

    // Native TOPMOST keeps icons above Warcraft without the focus change that
    // managed TopMost can cause when Show restores an overlay.
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x80000 | 0x80 | 0x20 | 8;
            return p;
        }
    }
}

// Keep the widely separated pane and row strip in independent click-through
// windows. Scrolling the details never repaints the list or expands its bitmap.
internal sealed class LobbyHostOverlay : LobbyIconWindow
{
    internal Bitmap? Frame { get; private set; }
    internal HostWarning Warning { get; private set; }
    HostIconStyle style;

    internal static Rectangle Position(LobbyHostField field, Rectangle client, float sx, float sy)
    {
        var name = field.Value;
        var pane = field.Options;
        if (!pane.Contains(name) || name.Width <= 0 || name.Height <= 0)
            return Rectangle.Empty;
        // Warcraft already shortens the value row when it reserves space for
        // scrolling. Keep a gap on both sides even in the narrower padding.
        int size = Math.Min(64, (int)Math.Floor(name.Height * sy));
        if (size < 8)
            return Rectangle.Empty;
        int gap = Math.Max(2, size / 3);
        int x = (int)Math.Ceiling(name.Right * sx) + gap;
        int y = (int)Math.Round((name.Top + name.Height / 2) * sy - size / 2f);
        if (x + size + gap > pane.Right * sx)
            return Rectangle.Empty;
        var box = new Rectangle(client.Left + x, client.Top + y, size, size);
        return client.Contains(box) ? box : Rectangle.Empty;
    }

    internal void Display(Rectangle box, HostWarning warning, LobbyRowSurface surface, HostIconStyle personal)
    {
        if (box.IsEmpty || warning == HostWarning.None)
        {
            if (Visible)
                Hide();
            return;
        }
        if (Visible && Warning == warning && style == personal && Bounds == box)
            return;
        if (Frame?.Size != box.Size || Warning != warning || style != personal)
        {
            Frame?.Dispose();
            Frame = new Bitmap(box.Width, box.Height, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(Frame);
            HostIcon.Paint(g, new(Point.Empty, box.Size), warning, personal);
            Warning = warning;
            style = personal;
        }
        if (Bounds != box)
            Bounds = box;
        if (!LayeredWindow.Present(Handle, box, Frame, 1, out _))
        {
            Hide();
            return;
        }
        if (!Visible)
            surface.Show(this);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Frame?.Dispose();
        base.Dispose(disposing);
    }
}
