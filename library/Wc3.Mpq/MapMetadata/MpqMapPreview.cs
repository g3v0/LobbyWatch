namespace Wc3.Mpq;

public sealed partial class MpqArchive
{
    /// <summary>Reads only named preview images. The optional JPEG decoder handles shared-header BLP1 on the desktop.</summary>
    public static (int Width, int Height, byte[] Bgra)? ReadMapPreview(
        Stream file,
        ushort locale,
        CancellationToken token = default
    ) => ReadMapPreview(file, locale, token, null);

    public static (int Width, int Height, byte[] Bgra)? ReadMapPreview(
        Stream file,
        ushort locale,
        CancellationToken token,
        Func<byte[], int, int, byte[]?>? decodeJpeg
    )
    {
        const int previewBytes = 2 * 1024 * 1024;
        token.ThrowIfCancellationRequested();
        try
        {
            using var archive = OpenMetadata(file, previewBytes, token);
            return archive.PreviewImage(locale, token, decodeJpeg);
        }
        catch (Exception e) when (e is MpqException or EndOfStreamException or OverflowException) { }
        return null;
    }

    private (int Width, int Height, byte[] Bgra)? PreviewImage(
        ushort locale,
        CancellationToken token,
        Func<byte[], int, int, byte[]?>? decodeJpeg
    )
    {
        foreach (
            string name in new[] { "war3mapPreview.tga", "war3mapPreview.blp", "war3mapMap.tga", "war3mapMap.blp" }
        )
            if (ReadImage(name, locale, 2 * 1024 * 1024, 512, decodeJpeg, token) is { } image)
                return image;
        return null;
    }

    private (int Width, int Height, byte[] Bgra)? ReadImage(
        string name,
        ushort locale,
        int byteLimit,
        int edgeLimit,
        Func<byte[], int, int, byte[]?>? decodeJpeg,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (MetadataEntry(name, locale, byteLimit) is not { } entry)
                return null;
            var bytes = Read(entry);
            if (bytes.AsSpan().StartsWith("DDS "u8))
                return DdsPreview(bytes, token, edgeLimit);
            return bytes.AsSpan().StartsWith("BLP1"u8)
                ? BlpPreview(bytes, decodeJpeg, token, edgeLimit)
                : TgaPreview(bytes, token, edgeLimit);
        }
        catch (Exception e) when (e is MpqException or EndOfStreamException or OverflowException)
        {
            return null;
        }
    }

    // Standard loading models (including Legion TD) can use Fullscreen.dds.
    // Only decode the base level of classic 2D BC1/2/3 textures. As for TGA,
    // show opaque artwork, without loading a model, mip chain or external codec.
    private static (int Width, int Height, byte[] Bgra)? DdsPreview(byte[] data, CancellationToken token, int edgeLimit)
    {
        if (
            data.Length < 128
            || Word(data, 4) != 124
            || Word(data, 76) != 32
            || (Word(data, 80) & 4) == 0
            || Word(data, 112) != 0
        )
            return null;
        int width = (int)Word(data, 16),
            height = (int)Word(data, 12);
        if (width <= 0 || height <= 0 || width > edgeLimit || height > edgeLimit)
            return null;
        var format = data.AsSpan(84, 4);
        int stride =
            format.SequenceEqual("DXT1"u8) ? 8
            : format.SequenceEqual("DXT3"u8) || format.SequenceEqual("DXT5"u8) ? 16
            : 0;
        if (stride == 0 || ((width + 3) / 4) * ((height + 3) / 4) * stride > data.Length - 128)
            return null;

        static void Color565(int value, Span<byte> color)
        {
            color[0] = (byte)((value & 31) * 255 / 31);
            color[1] = (byte)(((value >> 5) & 63) * 255 / 63);
            color[2] = (byte)((value >> 11) * 255 / 31);
        }
        byte[] bgra = new byte[width * height * 4];
        Span<byte> colors = stackalloc byte[16];
        colors.Fill(255);
        int offset = 128 + stride - 8;
        for (int y = 0; y < height; y += 4)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x += 4, offset += stride)
            {
                int a = HalfWord(data, offset),
                    b = HalfWord(data, offset + 2);
                Color565(a, colors);
                Color565(b, colors[4..]);
                bool three = stride == 8 && a <= b;
                for (int i = 0; i < 3; i++)
                {
                    int first = colors[i],
                        second = colors[i + 4];
                    colors[i + 8] = (byte)(three ? (first + second) / 2 : (2 * first + second) / 3);
                    colors[i + 12] = (byte)(three ? 0 : (first + 2 * second) / 3);
                }
                uint indices = Word(data, offset + 4);
                for (int row = 0; row < 4 && y + row < height; row++)
                for (int col = 0; col < 4 && x + col < width; col++)
                {
                    int slot = (int)(indices >> (8 * row + 2 * col)) & 3;
                    colors.Slice(slot * 4, 4).CopyTo(bgra.AsSpan(((y + row) * width + x + col) * 4));
                }
            }
        }
        return (width, height, bgra);
    }

    private static (int Width, int Height, byte[] Bgra)? TgaPreview(byte[] tga, CancellationToken token, int edgeLimit)
    {
        if (
            tga.Length < 18
            || tga[1] != 0
            || tga[2] is not (2 or 10)
            || tga[16] is not (24 or 32)
            || (tga[17] & 0xc0) != 0
        )
            return null;
        int width = HalfWord(tga, 12),
            height = HalfWord(tga, 14);
        if (width <= 0 || width > edgeLimit || height <= 0 || height > edgeLimit)
            return null;
        int count = width * height,
            stride = tga[16] / 8,
            offset = 18 + tga[0];
        bool rightFirst = (tga[17] & 0x10) != 0,
            topFirst = (tga[17] & 0x20) != 0;
        if (offset > tga.Length || (tga[2] == 2 && count * stride > tga.Length - offset))
            return null;
        byte[] bgra = new byte[count * 4];
        for (int pixel = 0; pixel < count; )
        {
            token.ThrowIfCancellationRequested();
            int run = Math.Min(128, count - pixel);
            bool repeat = false;
            if (tga[2] == 10)
            {
                if (offset >= tga.Length)
                    return null;
                int packet = tga[offset++];
                run = (packet & 127) + 1;
                repeat = (packet & 128) != 0;
            }
            if (run > count - pixel || (repeat ? 1 : run) * stride > tga.Length - offset)
                return null;
            for (int i = 0; i < run; i++, pixel++)
            {
                int x = pixel % width,
                    y = pixel / width;
                int target = ((topFirst ? y : height - 1 - y) * width + (rightFirst ? width - 1 - x : x)) * 4;
                tga.AsSpan(offset, 3).CopyTo(bgra.AsSpan(target));
                bgra[target + 3] = 255;
                if (!repeat)
                    offset += stride;
            }
            if (repeat)
                offset += stride;
        }
        return (width, height, bgra);
    }
}
