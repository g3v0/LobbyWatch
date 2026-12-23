using System.Buffers.Binary;

namespace Wc3.Mpq;

internal static class MpqCrypto
{
    private static readonly uint[] Table = CreateTable();

    internal static ReadOnlySpan<uint> CryptTable => Table;

    private static uint[] CreateTable()
    {
        uint[] table = new uint[0x500];
        uint seed = 0x00100001;
        for (int i = 0; i < 256; i++)
        {
            for (int j = i; j < table.Length; j += 256)
            {
                seed = (seed * 125 + 3) % 0x2AAAAB;
                uint hi = (seed & 0xFFFF) << 16;
                seed = (seed * 125 + 3) % 0x2AAAAB;
                table[j] = hi | (seed & 0xFFFF);
            }
        }
        return table;
    }

    internal static uint Hash(ReadOnlySpan<byte> name, int type)
    {
        unchecked
        {
            uint first = 0x7FED7FED;
            uint second = 0xEEEEEEEE;
            foreach (byte value in name)
            {
                int c = value switch
                {
                    >= (byte)'a' and <= (byte)'z' => value - 32,
                    (byte)'/' => (byte)'\\',
                    _ => value,
                };
                first = Table[type * 256 + c] ^ (first + second);
                second = (uint)c + first + second + (second << 5) + 3;
            }
            return first;
        }
    }

    // Tables are decrypted incrementally. Each member sector starts a fresh cipher.
    internal struct Cipher(uint initialKey)
    {
        private uint key = initialKey;
        private uint seed = 0xEEEEEEEE;

        internal void Decrypt(Span<byte> data)
        {
            unchecked
            {
                while (data.Length >= sizeof(uint))
                {
                    seed += Table[0x400 + (key & 0xFF)];
                    uint input = BinaryPrimitives.ReadUInt32LittleEndian(data);
                    uint output = input ^ (key + seed);
                    BinaryPrimitives.WriteUInt32LittleEndian(data, output);
                    key = ((~key << 21) + 0x11111111) | (key >> 11);
                    seed += output + (seed << 5) + 3;
                    data = data[sizeof(uint)..];
                }
            }
        }
    }
}
