using System.IO.Compression;
using System.Numerics;

namespace Wc3.Mpq;

internal static class MpqCodecs
{
    private delegate int Decoder(Stream input, Span<byte> output, int capacity);
    private static readonly (int Mask, Decoder Decode)[] Chain =
    [
        (0x10, Bzip2.Decode),
        (0x08, Explode.Decode),
        (0x02, Inflate),
        (0x01, Huffman.Decode),
        (0x80, Adpcm.Stereo),
        (0x40, Adpcm.Mono),
        (0x20, Sparse.Decode),
    ];

    // StormLib SCompression.cpp, SCompDecompressInternal. Every stage gets the
    // original output capacity. Only the bytes actually produced feed the next.
    internal static void Decode(
        Stream packed,
        MpqFileFlags flags,
        ArraySegment<byte> output,
        int expected,
        bool zlibOnly = false
    )
    {
        if (output.Count > expected)
            throw new MpqReadException("Chunk output exceeds its declared capacity.");
        try
        {
            int mask = flags.HasFlag(MpqFileFlags.Compressed) ? Byte(packed) : 0x08;
            if (zlibOnly && mask != 0x02)
                throw new MpqUnsupportedException("Metadata lookup supports stored and zlib data.");
            if (mask == 0x12)
                throw new MpqUnsupportedException("LZMA");
            if (mask == 0 || (mask & 4) != 0)
                throw new MpqReadException($"Invalid compression mask 0x{mask:X2}.");

            byte[]? scratch = null;
            ArraySegment<byte> fullOutput = output;
            int remaining = BitOperations.PopCount((uint)mask);
            foreach (var codec in Chain)
            {
                if ((mask & codec.Mask) == 0)
                    continue;
                mask ^= codec.Mask;
                remaining--;
                if (remaining == 0)
                {
                    if (codec.Decode(packed, output.AsSpan(), expected) != output.Count)
                        throw new MpqReadException("Short decoded chunk.");
                    return;
                }

                ArraySegment<byte> work;
                if ((remaining & 1) != 0)
                    work = scratch ??= new byte[expected];
                else
                {
                    // A prefix read has no full-sized caller buffer to alternate with.
                    if (fullOutput.Count < expected)
                        fullOutput = new byte[expected];
                    work = fullOutput;
                }
                int used = codec.Decode(packed, work.AsSpan(), expected);
                if (used <= 0 || used > expected)
                    throw new MpqReadException("Invalid intermediate chunk length.");
                packed = new MpqChunkInput(new MemoryStream(work.Array!, work.Offset, used, false), used, null);
            }
        }
        catch (Exception ex)
            when (ex is InvalidDataException or EndOfStreamException || (!zlibOnly && ex is IOException))
        {
            throw new MpqReadException("Truncated or corrupt compressed chunk.", ex);
        }
    }

    internal static int Byte(Stream input)
    {
        if (input.Position >= input.Length)
            throw new MpqReadException("Unexpected end of compressed data.");
        int value = input.ReadByte();
        return value >= 0 ? value : throw new MpqReadException("Unexpected end of compressed data.");
    }

    private static int Inflate(Stream input, Span<byte> output, int capacity)
    {
        using var zlib = new ZLibStream(input, CompressionMode.Decompress, leaveOpen: true);
        int written = 0;
        while (written < output.Length)
        {
            int count = zlib.Read(output[written..]);
            if (count == 0)
                break;
            written += count;
        }
        if (written == capacity && zlib.ReadByte() != -1)
            throw new MpqReadException("Zlib output exceeds the declared size.");
        return written;
    }
}

// Both DCL and Blizzard Huffman pack codes least significant bit first.
internal sealed class LowBits(Stream input)
{
    private int bits;
    private int count;

    internal int Read(int width)
    {
        while (count < width)
        {
            bits |= MpqCodecs.Byte(input) << count;
            count += 8;
        }
        int result = bits & ((1 << width) - 1);
        bits >>= width;
        count -= width;
        return result;
    }
}
