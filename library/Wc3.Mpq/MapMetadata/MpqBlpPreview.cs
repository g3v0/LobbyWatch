using System.Buffers.Binary;

namespace Wc3.Mpq;

public sealed partial class MpqArchive
{
    private static (int Width, int Height, byte[] Bgra)? BlpPreview(
        byte[] blp,
        Func<byte[], int, int, byte[]?>? decodeJpeg,
        CancellationToken token,
        int edgeLimit
    )
    {
        const int header = 156,
            paletteSize = 256 * 4;
        if (blp.Length < header)
            return null;
        uint width = Word(blp, 12),
            height = Word(blp, 16),
            alphaBits = Word(blp, 8);
        uint offset = Word(blp, 28),
            size = Word(blp, 92);
        if (
            width == 0
            || width > edgeLimit
            || height == 0
            || height > edgeLimit
            || offset > blp.Length
            || size == 0
            || size > blp.Length - offset
        )
            return null;
        int pixels = (int)(width * height);
        var mip = blp.AsSpan((int)offset, (int)size);
        byte[]? bgra;
        switch (Word(blp, 4))
        {
            case 0: // BLP1 JPEG shares a header between its mip levels.
                if (decodeJpeg == null || blp.Length < header + 4 || alphaBits is not (0 or 8))
                    return null;
                uint shared = Word(blp, header);
                if (offset < header + 4 || shared > offset - (header + 4))
                    return null;
                byte[] jpeg = new byte[(int)(shared + size)];
                blp.AsSpan(header + 4, (int)shared).CopyTo(jpeg);
                mip.CopyTo(jpeg.AsSpan((int)shared));
                if (!HasPreviewFrame(jpeg, (int)width, (int)height))
                    return null;
                token.ThrowIfCancellationRequested();
                bgra = decodeJpeg(jpeg, (int)width, (int)height);
                if (bgra?.Length != pixels * 4)
                    return null;
                if (alphaBits == 0)
                {
                    for (int i = 3; i < bgra.Length; i += 4)
                        bgra[i] = 255;
                }
                break;
            case 1: // BGR palette followed by indices and a separate packed alpha plane.
                if (
                    offset < header + paletteSize
                    || alphaBits is not (0 or 1 or 4 or 8)
                    || mip.Length < pixels + (pixels * alphaBits + 7) / 8
                )
                    return null;
                bgra = new byte[pixels * 4];
                for (int i = 0; i < pixels; i++)
                {
                    if (i % width == 0)
                        token.ThrowIfCancellationRequested();
                    blp.AsSpan(header + mip[i] * 4, 3).CopyTo(bgra.AsSpan(i * 4));
                    bgra[i * 4 + 3] = alphaBits switch
                    {
                        1 => (byte)(((mip[pixels + i / 8] >> (i % 8)) & 1) * 255),
                        4 => (byte)(((mip[pixels + i / 2] >> ((i % 2) * 4)) & 15) * 17),
                        8 => mip[pixels + i],
                        _ => 255,
                    };
                }
                break;
            default:
                return null;
        }
        return ((int)width, (int)height, bgra);
    }

    // Verify the JPEG's own dimensions before the desktop codec gets a chance to allocate pixels.
    private static bool HasPreviewFrame(ReadOnlySpan<byte> jpeg, int width, int height)
    {
        if (jpeg.Length < 2 || jpeg[0] != 0xff || jpeg[1] != 0xd8)
            return false;
        int pos = 2;
        bool found = false;
        while (pos < jpeg.Length && jpeg[pos++] == 0xff)
        {
            while (pos < jpeg.Length && jpeg[pos] == 0xff)
                pos++;
            if (pos >= jpeg.Length - 2)
                return false;
            byte marker = jpeg[pos++];
            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[pos..]);
            if (length < 2 || length > jpeg.Length - pos)
                return false;
            if (marker == 0xda)
                return found;
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
            {
                if (
                    found
                    || marker is not (0xc0 or 0xc1 or 0xc2)
                    || length < 8
                    || jpeg[pos + 2] != 8
                    || BinaryPrimitives.ReadUInt16BigEndian(jpeg[(pos + 3)..]) != height
                    || BinaryPrimitives.ReadUInt16BigEndian(jpeg[(pos + 5)..]) != width
                    || jpeg[pos + 7] is not (1 or 3 or 4)
                    || length != 8 + 3 * jpeg[pos + 7]
                )
                    return false;
                found = true;
            }
            pos += length;
        }
        return false;
    }
}
