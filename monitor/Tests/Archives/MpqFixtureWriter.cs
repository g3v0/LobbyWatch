using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Wc3.Mpq;

internal sealed class MpqFixtureWriter
{
    internal sealed record Entry(
        byte[] Name,
        byte[] Data,
        MpqFileFlags Flags,
        ushort Locale,
        Func<byte[], byte[]>? ChangePayload
    );

    private readonly List<Entry> entries = [];
    internal const int SectorSize = 512;
    internal int PrefixBytes { get; init; }
    internal bool MapPrefix { get; init; }
    internal bool BlockTableInPrefix { get; init; }
    internal byte[] GapBeforeSecondBlock { get; init; } = [];
    internal byte[] Trailer { get; init; } = [];
    internal int? Slots { get; init; }
    internal Action<byte[]>? ChangeHeader { get; set; }
    internal Action<byte[]>? ChangeHashTable { get; set; }
    internal Action<byte[]>? ChangeBlockTable { get; set; }

    internal void Add(
        string name,
        byte[] data,
        MpqFileFlags flags = 0,
        ushort locale = 0,
        Func<byte[], byte[]>? changePayload = null
    )
    {
        Add(Encoding.UTF8.GetBytes(name), data, flags, locale, changePayload);
    }

    internal void Add(
        byte[] name,
        byte[] data,
        MpqFileFlags flags = 0,
        ushort locale = 0,
        Func<byte[], byte[]>? changePayload = null
    )
    {
        entries.Add(new Entry(name, data, flags | MpqFileFlags.Exists, locale, changePayload));
    }

    internal void AddListfile(params string[] names)
    {
        Add("(listfile)", Encoding.UTF8.GetBytes(string.Join("\r\n", names)));
    }

    internal static void Set(byte[] bytes, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }

    internal byte[] Build()
    {
        using var output = new MemoryStream();
        byte[] prefix = new byte[PrefixBytes];
        if (MapPrefix)
            "HM3W"u8.CopyTo(prefix);
        output.Write(prefix);
        output.Write(new byte[32]);
        int slots = Slots ?? Math.Max(8, entries.Count * 2);
        byte[] hashes = new byte[slots * 16];
        Array.Fill(hashes, (byte)0xFF);
        byte[] blocks = new byte[entries.Count * 16];

        for (int i = 0; i < entries.Count; i++)
        {
            Entry entry = entries[i];
            if (i == 1)
                output.Write(GapBeforeSecondBlock);
            uint offset = (uint)(output.Position - PrefixBytes);
            byte[] payload = Pack(entry, offset);
            if (entry.ChangePayload is not null)
                payload = entry.ChangePayload(payload);
            output.Write(payload);

            Set(blocks, i * 16, offset);
            Set(blocks, i * 16 + 4, (uint)payload.Length);
            Set(blocks, i * 16 + 8, (uint)entry.Data.Length);
            Set(blocks, i * 16 + 12, (uint)entry.Flags);
            int slot = (int)(MpqCrypto.Hash(entry.Name, 0) % slots);
            int probes = 0;
            while (BinaryPrimitives.ReadUInt32LittleEndian(hashes.AsSpan(slot * 16 + 12)) != uint.MaxValue)
            {
                if (++probes == slots)
                    throw new InvalidOperationException("Fixture hash table is full.");
                slot = (slot + 1) % slots;
            }
            Set(hashes, slot * 16, MpqCrypto.Hash(entry.Name, 1));
            Set(hashes, slot * 16 + 4, MpqCrypto.Hash(entry.Name, 2));
            Set(hashes, slot * 16 + 8, entry.Locale);
            Set(hashes, slot * 16 + 12, (uint)i);
        }

        uint hashOffset = (uint)(output.Position - PrefixBytes);
        ChangeHashTable?.Invoke(hashes);
        Encrypt(hashes, MpqCrypto.Hash("(hash table)"u8, 3));
        output.Write(hashes);
        uint blockOffset = (uint)(output.Position - PrefixBytes);
        ChangeBlockTable?.Invoke(blocks);
        Encrypt(blocks, MpqCrypto.Hash("(block table)"u8, 3));
        if (BlockTableInPrefix)
        {
            int position = PrefixBytes - blocks.Length;
            if (position < (MapPrefix ? 512 : 0))
                throw new InvalidOperationException("Insufficient prefix space for block table.");
            blockOffset = unchecked((uint)(position - PrefixBytes));
            long end = output.Position;
            output.Position = position;
            output.Write(blocks);
            output.Position = end;
        }
        else
            output.Write(blocks);

        byte[] header = new byte[32];
        "MPQ\x1A"u8.CopyTo(header);
        Set(header, 4, 32);
        Set(header, 8, (uint)(output.Length - PrefixBytes));
        Set(header, 16, hashOffset);
        Set(header, 20, blockOffset);
        Set(header, 24, (uint)slots);
        Set(header, 28, (uint)entries.Count);
        ChangeHeader?.Invoke(header);
        output.Position = PrefixBytes;
        output.Write(header);
        output.Position = output.Length;
        output.Write(Trailer);
        return output.ToArray();
    }

    private static byte[] Pack(Entry entry, uint relativeOffset)
    {
        MpqFileFlags flags = entry.Flags;
        byte[] data = entry.Data;
        int slash = entry.Name.AsSpan().LastIndexOfAny((byte)'/', (byte)'\\');
        uint key = MpqCrypto.Hash(entry.Name.AsSpan(slash + 1), 3);
        if (flags.HasFlag(MpqFileFlags.KeyAdjusted))
            key = unchecked((key + relativeOffset) ^ (uint)data.Length);
        bool encrypted = flags.HasFlag(MpqFileFlags.Encrypted);
        bool packed = flags.HasFlag(MpqFileFlags.Compressed) || flags.HasFlag(MpqFileFlags.Imploded);
        if (flags.HasFlag(MpqFileFlags.SingleUnit))
        {
            byte[] chunk = Chunk(data, packed);
            if (encrypted)
                Encrypt(chunk, key);
            return chunk;
        }

        int sectors = (data.Length + SectorSize - 1) / SectorSize;
        bool checksums = flags.HasFlag(MpqFileFlags.SectorChecksums);
        int offsets = sectors + 1;
        if (checksums)
            offsets++;
        byte[] table = packed ? new byte[offsets * sizeof(uint)] : [];
        using var output = new MemoryStream();
        output.Write(table);
        for (int i = 0; i < sectors; i++)
        {
            if (packed)
                Set(table, i * 4, (uint)output.Position);
            int start = i * SectorSize;
            int count = Math.Min(SectorSize, data.Length - start);
            byte[] chunk = Chunk(data.AsSpan(start, count), packed);
            if (encrypted)
                Encrypt(chunk, unchecked(key + (uint)i));
            output.Write(chunk);
        }
        if (packed)
        {
            Set(table, sectors * 4, (uint)output.Position);
            if (checksums)
            {
                output.Write(new byte[sectors * 4]);
                Set(table, (sectors + 1) * 4, (uint)output.Position);
            }
            if (encrypted)
                Encrypt(table, unchecked(key - 1));
            output.Position = 0;
            output.Write(table);
        }
        return output.ToArray();
    }

    // Independent inverse of the library's reader. Only the generated crypt table is shared.
    private static void Encrypt(Span<byte> data, uint key)
    {
        unchecked
        {
            uint seed = 0xEEEEEEEE;
            for (int i = 0; i <= data.Length - 4; i += 4)
            {
                seed += MpqCrypto.CryptTable[0x400 + (int)(key & 255)];
                uint plain = BinaryPrimitives.ReadUInt32LittleEndian(data[i..]);
                BinaryPrimitives.WriteUInt32LittleEndian(data[i..], plain ^ (key + seed));
                key = ((~key << 21) + 0x11111111) | (key >> 11);
                seed = plain + seed + (seed << 5) + 3;
            }
        }
    }

    internal static byte[] SparseRun(byte[] prefix, int zeros, byte[] suffix)
    {
        using var output = new MemoryStream();
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, prefix.Length + zeros + suffix.Length);
        output.Write(size);
        void Literal(byte[] bytes)
        {
            if (bytes.Length == 0)
                return;
            output.WriteByte((byte)(0x80 | (bytes.Length - 1)));
            output.Write(bytes);
        }
        Literal(prefix);
        output.WriteByte((byte)(zeros - 3));
        Literal(suffix);
        return output.ToArray();
    }

    internal static byte[] AdpcmSilence(int channels, int frames)
    {
        using var stream = new MemoryStream();
        stream.Write(new byte[2 + channels * 2]);
        for (int i = channels; i < frames * channels; i++)
            stream.WriteByte(0x80);
        return stream.ToArray();
    }

    private sealed class Bits
    {
        private readonly List<byte> bytes = [];
        private int count;

        internal void Put(int value, int width)
        {
            for (int i = 0; i < width; i++, count++)
            {
                if ((count & 7) == 0)
                    bytes.Add(0);
                bytes[^1] |= (byte)(((value >> i) & 1) << (count & 7));
            }
        }

        internal byte[] Finish() => bytes.ToArray();
    }

    // Small inverse for binary literals, ASCII 'A', and a distance-one match of length 31.
    internal static byte[] Dcl(byte[] literals, int dictionary, bool ascii = false, bool repeat = false)
    {
        var bits = new Bits();
        bits.Put(ascii ? 1 : 0, 8);
        bits.Put(dictionary, 8);
        foreach (byte value in literals)
        {
            bits.Put(0, 1);
            if (ascii && value != 'A')
                throw new InvalidOperationException("Fixture only encodes ASCII A.");
            bits.Put(ascii ? 0x31 : value, ascii ? 6 : 8);
        }
        if (repeat)
        {
            bits.Put(1, 1);
            bits.Put(0x30, 6); // length base 22, plus 7 extra and the implicit 2
            bits.Put(7, 4);
            bits.Put(3, 2); // distance symbol zero
            bits.Put(0, dictionary);
        }
        bits.Put(1, 1);
        bits.Put(0, 7);
        bits.Put(255, 8);
        return bits.Finish();
    }

    // Type 1 contains every byte in its initial tree and never rebalances.
    // Root-to-leaf codes for the two ADPCM bytes and the end symbol, LSB first.
    internal static byte[] HuffmanAudio(byte[] bytes)
    {
        var bits = new Bits();
        bits.Put(1, 8);
        foreach (byte value in bytes)
        {
            if (value == 0)
                bits.Put(7, 4);
            else if (value == 0x80)
                bits.Put(91, 7);
            else
                throw new InvalidOperationException("Fixture expects zero or repeat.");
        }
        bits.Put(561, 10);
        return bits.Finish();
    }

    internal static byte[] Chunk(ReadOnlySpan<byte> data, bool compress)
    {
        if (!compress)
            return data.ToArray();
        using var output = new MemoryStream();
        output.WriteByte(0x02);
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return output.Length < data.Length ? output.ToArray() : data.ToArray();
    }
}
