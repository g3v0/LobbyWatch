using System.Runtime.InteropServices;

// Keep the Windows codec in the worker, including for shared-header BLP1. Use
// GDI+ directly so the published reader needs neither WinForms nor a CLR install.
internal static class BlpJpeg
{
    [StructLayout(LayoutKind.Sequential)]
    struct Startup
    {
        public uint Version;
        public nint Debug;
        public int NoThread,
            NoExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int X,
            Y,
            Width,
            Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Bits
    {
        public int Width,
            Height,
            Stride,
            Format;
        public nint Scan0,
            Reserved;
    }

    [DllImport("shlwapi.dll", ExactSpelling = true)]
    static extern nint SHCreateMemStream(byte[] bytes, uint length);

    [DllImport("gdiplus.dll")]
    static extern int GdiplusStartup(out nuint token, ref Startup input, nint output);

    [DllImport("gdiplus.dll")]
    static extern void GdiplusShutdown(nuint token);

    [DllImport("gdiplus.dll")]
    static extern int GdipLoadImageFromStream(nint stream, out nint image);

    [DllImport("gdiplus.dll")]
    static extern int GdipDisposeImage(nint image);

    [DllImport("gdiplus.dll")]
    static extern int GdipGetImageWidth(nint image, out int width);

    [DllImport("gdiplus.dll")]
    static extern int GdipGetImageHeight(nint image, out int height);

    [DllImport("gdiplus.dll")]
    static extern int GdipGetImagePixelFormat(nint image, out int format);

    [DllImport("gdiplus.dll")]
    static extern int GdipBitmapLockBits(nint image, ref Rect rect, uint flags, int format, ref Bits bits);

    [DllImport("gdiplus.dll")]
    static extern int GdipBitmapUnlockBits(nint image, ref Bits bits);

    internal static byte[]? Decode(byte[] jpeg, int width, int height)
    {
        var startup = new Startup { Version = 1, NoExternalCodecs = 1 };
        if (GdiplusStartup(out nuint token, ref startup, 0) != 0)
            return null;
        nint stream = 0,
            image = 0;
        try
        {
            stream = SHCreateMemStream(jpeg, (uint)jpeg.Length);
            if (
                stream == 0
                || GdipLoadImageFromStream(stream, out image) != 0
                || GdipGetImageWidth(image, out int w) != 0
                || w != width
                || GdipGetImageHeight(image, out int h) != 0
                || h != height
                || GdipGetImagePixelFormat(image, out int format) != 0
            )
                return null;
            // Warcraft stores BGRA samples in four-component JPEG. GDI+ exposes
            // their complements as CMYK. Converting via RGB would lose alpha.
            const int cmyk = 0x200f,
                argb = 0x26200a;
            var rect = new Rect { Width = width, Height = height };
            Bits bits = default;
            if (GdipBitmapLockBits(image, ref rect, 1, format == cmyk ? cmyk : argb, ref bits) != 0)
                return null;
            try
            {
                int stride = checked(width * 4);
                if (
                    bits.Width != width
                    || bits.Height != height
                    || Math.Abs((long)bits.Stride) < stride
                    || bits.Scan0 == 0
                )
                    return null;
                byte[] pixels = new byte[checked(stride * height)];
                for (int y = 0; y < height; y++)
                    Marshal.Copy(bits.Scan0 + checked(y * bits.Stride), pixels, y * stride, stride);
                if (format == cmyk)
                    for (int i = 0; i < pixels.Length; i++)
                        pixels[i] ^= 255;
                return pixels;
            }
            finally
            {
                GdipBitmapUnlockBits(image, ref bits);
            }
        }
        finally
        {
            if (image != 0)
                GdipDisposeImage(image);
            if (stream != 0)
                Marshal.Release(stream);
            GdiplusShutdown(token);
        }
    }
}
