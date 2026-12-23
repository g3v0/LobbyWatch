// StormLib src/sparse/sparse.cpp: DecompressSparse.
using System.Buffers.Binary;

namespace Wc3.Mpq;

internal static class Sparse
{
    internal static int Decode(Stream input, Span<byte> output, int capacity)
    {
        Span<byte> header = stackalloc byte[4];
        input.ReadExactly(header);
        uint size = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (size > capacity || input.Position == input.Length)
            throw new MpqReadException("Invalid sparse stream size.");

        int written = 0;
        while (input.Position < input.Length)
        {
            int marker = MpqCodecs.Byte(input);
            bool literal = (marker & 0x80) != 0;
            int run = (marker & 0x7f) + (literal ? 1 : 3);
            if (literal && run > input.Length - input.Position)
                throw new MpqReadException("Truncated sparse literal run.");
            // The reference clips runs to the declared remaining output.
            int take = Math.Min(run, (int)size - written);
            take = Math.Min(take, output.Length - written);
            Span<byte> chunk = output.Slice(written, take);
            if (literal)
                input.ReadExactly(chunk);
            else
                chunk.Clear();
            written += take;
            if (written == output.Length && written < capacity)
                return written;
        }
        if (written != size)
            throw new MpqReadException("Sparse runs end before the declared size.");
        return written;
    }
}
