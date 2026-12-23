using System.Runtime.InteropServices;

internal static class LayeredWindow
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Blend
    {
        public byte Operation,
            Flags,
            Alpha,
            Format;
    }

    [DllImport("gdi32.dll")]
    static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    static extern nint SelectObject(nint dc, nint value);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(nint value);

    [DllImport("gdi32.dll")]
    static extern bool DeleteDC(nint dc);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(
        nint window,
        nint screen,
        ref Point location,
        ref Size size,
        nint source,
        ref Point origin,
        uint key,
        ref Blend blend,
        uint flags
    );

    internal static bool Present(nint window, Rectangle bounds, Bitmap picture, double opacity, out int error)
    {
        nint bitmap = picture.GetHbitmap(Color.FromArgb(0));
        nint dc = CreateCompatibleDC(0),
            previous = 0;
        try
        {
            previous = SelectObject(dc, bitmap);
            Point location = bounds.Location,
                origin = Point.Empty;
            Size size = bounds.Size;
            var blend = new Blend { Alpha = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255), Format = 1 };
            // The image, opacity, position and size enter the compositor as one
            // update, with no old GDI pixels copied into a resized client area.
            bool result = UpdateLayeredWindow(window, 0, ref location, ref size, dc, ref origin, 0, ref blend, 2);
            error = result ? 0 : Marshal.GetLastWin32Error();
            return result;
        }
        finally
        {
            if (previous != 0)
                SelectObject(dc, previous);
            if (dc != 0)
                DeleteDC(dc);
            DeleteObject(bitmap);
        }
    }
}
