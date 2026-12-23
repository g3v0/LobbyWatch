// StormLib src/bzip2/decompress.c: BZ2_decompress (fast inverse BWT path),
// huffman.c: BZ2_hbCreateDecodeTables, bzlib.c: unRLE_obuf_to_output_FAST.
// Full reads verify both block and combined stream CRCs.
namespace Wc3.Mpq;

internal sealed class Bzip2
{
    private sealed class Bits(Stream input)
    {
        private uint buffer;
        private int count;

        internal int Read(int width)
        {
            while (count < width)
            {
                buffer = (buffer << 8) | (uint)MpqCodecs.Byte(input);
                count += 8;
            }
            count -= width;
            return (int)((buffer >> count) & ((1u << width) - 1));
        }

        internal uint Word() => ((uint)Read(16) << 16) | (uint)Read(16);
    }

    private static MpqReadException Invalid(string field) => new($"Invalid bzip2 {field}.");

    private sealed class Codebook
    {
        private readonly int[] limit = new int[21];
        private readonly int[] offsets = new int[22];
        private readonly int[] symbols = new int[258];
        private int shortest;
        private int longest;
        private int symbolCount;

        internal void Load(Bits bits, int alphabet)
        {
            Span<byte> lengths = stackalloc byte[258];
            Array.Clear(offsets);
            shortest = 20;
            longest = 1;
            int current = bits.Read(5);
            for (int i = 0; i < alphabet; i++)
            {
                while (true)
                {
                    if (current is < 1 or > 20)
                        throw Invalid("code length");
                    if (bits.Read(1) == 0)
                        break;
                    current += bits.Read(1) == 0 ? 1 : -1;
                }
                lengths[i] = (byte)current;
                offsets[current + 1]++;
                shortest = Math.Min(shortest, current);
                longest = Math.Max(longest, current);
            }

            symbolCount = 0;
            for (int len = shortest; len <= longest; len++)
            for (int i = 0; i < alphabet; i++)
                if (lengths[i] == len)
                    symbols[symbolCount++] = i;

            for (int i = 1; i < offsets.Length; i++)
                offsets[i] += offsets[i - 1];
            int code = 0;
            for (int len = shortest; len <= longest; len++)
            {
                code += offsets[len + 1] - offsets[len];
                if (code > 1 << len)
                    throw Invalid("oversubscribed codebook");
                limit[len] = code - 1;
                code <<= 1;
            }
            for (int len = shortest + 1; len <= longest; len++)
                offsets[len] = ((limit[len - 1] + 1) << 1) - offsets[len];
        }

        internal int Symbol(Bits bits)
        {
            int len = shortest;
            int code = bits.Read(len);
            while (code > limit[len])
            {
                if (++len > longest)
                    throw Invalid("Huffman code");
                code = (code << 1) | bits.Read(1);
            }
            int index = code - offsets[len];
            if ((uint)index >= symbolCount)
                throw Invalid("Huffman index");
            return symbols[index];
        }
    }

    // RLE1 can expand four equal bytes to five before BWT. Use fixed pages,
    // allocating only when decoded symbols actually reach a page.
    private readonly int[][] pages = new int[(900000 + 1023) / 1024][];
    private readonly byte[] selectors = new byte[18002];
    private readonly Codebook[] groups = [new(), new(), new(), new(), new(), new()];
    private readonly Bits bits;
    private int selectorCount;
    private int symbolIndex;

    private Bzip2(Stream input) => bits = new Bits(input);

    internal static int Decode(Stream input, Span<byte> output, int capacity)
    {
        var decoder = new Bzip2(input);
        return decoder.ReadStream(output, capacity);
    }

    private int ReadStream(Span<byte> output, int capacity)
    {
        if (bits.Read(24) != 0x425A68)
            throw Invalid("signature");
        int level = bits.Read(8) - '0';
        if (level is < 1 or > 9)
            throw Invalid("block size");
        int written = 0;
        uint combined = 0;
        while (true)
        {
            int first = bits.Read(24);
            int second = bits.Read(24);
            if (first == 0x177245 && second == 0x385090)
            {
                if (bits.Word() != combined)
                    throw Invalid("stream CRC");
                return written;
            }
            if (first != 0x314159 || second != 0x265359)
                throw Invalid("block marker");
            uint storedCrc = bits.Word();
            bool randomised = bits.Read(1) != 0;
            int origin = bits.Read(24);
            int bound = (int)Math.Min(level * 100000L, (capacity - written) * 5L / 4);
            int count = ReadBlock(bound);
            if (origin >= count)
                throw Invalid("BWT origin");
            uint crc = Invert(count, origin, randomised, output, capacity, ref written);
            if (written == output.Length && written < capacity)
                return written;
            if (crc != storedCrc)
                throw Invalid("block CRC");
            combined = ((combined << 1) | (combined >> 31)) ^ crc;
        }
    }

    private static byte MoveToFront(Span<byte> list, int index)
    {
        byte value = list[index];
        list[..index].CopyTo(list[1..]);
        list[0] = value;
        return value;
    }

    private int ReadBlock(int bound)
    {
        Span<byte> alphabet = stackalloc byte[256];
        int used = 0;
        int inUse = bits.Read(16);
        for (int i = 0; i < 16; i++)
            if ((inUse & (0x8000 >> i)) != 0)
                for (int j = 0; j < 16; j++)
                    if (bits.Read(1) != 0)
                        alphabet[used++] = (byte)(16 * i + j);
        if (used == 0)
            throw Invalid("empty alphabet");

        int groupCount = bits.Read(3);
        selectorCount = bits.Read(15);
        if (groupCount is < 2 or > 6 || selectorCount < 1 || selectorCount > selectors.Length)
            throw Invalid("selector counts");
        Span<byte> order = stackalloc byte[] { 0, 1, 2, 3, 4, 5 };
        for (int i = 0; i < selectorCount; i++)
        {
            int index = 0;
            while (bits.Read(1) != 0)
                if (++index >= groupCount)
                    throw Invalid("selector");
            selectors[i] = MoveToFront(order, index);
        }
        for (int i = 0; i < groupCount; i++)
            groups[i].Load(bits, used + 2);

        symbolIndex = 0;
        int symbol = NextSymbol();
        int count = 0;
        while (symbol != used + 1)
        {
            int run = 1;
            byte value;
            if (symbol < 2)
            {
                run = 0;
                int weight = 1;
                do
                {
                    run += (symbol + 1) * weight;
                    if (run > bound - count)
                        throw Invalid("MTF run length");
                    weight <<= 1;
                    symbol = NextSymbol();
                } while (symbol < 2);
                value = alphabet[0];
            }
            else
            {
                if (symbol > used)
                    throw Invalid("MTF position");
                value = MoveToFront(alphabet, symbol - 1);
                symbol = NextSymbol();
            }
            if (run > bound - count)
                throw Invalid("block length");
            while (run > 0)
            {
                int[] page = pages[count >> 10] ??= new int[1024];
                int offset = count & 1023;
                int take = Math.Min(1024 - offset, run);
                page.AsSpan(offset, take).Fill(value);
                count += take;
                run -= take;
            }
        }
        return count;
    }

    private int NextSymbol()
    {
        int index = symbolIndex++ / 50;
        if (index >= selectorCount)
            throw Invalid("exhausted selector table");
        return groups[selectors[index]].Symbol(bits);
    }

    private ref int Entry(int position) => ref pages[position >> 10][position & 1023];

    private uint Invert(int count, int origin, bool randomised, Span<byte> output, int capacity, ref int written)
    {
        Span<int> starts = stackalloc int[257];
        starts.Clear();
        for (int i = 0; i < count; i++)
            starts[(Entry(i) & 255) + 1]++;
        for (int i = 1; i < starts.Length; i++)
            starts[i] += starts[i - 1];
        for (int i = 0; i < count; i++)
        {
            int symbol = Entry(i) & 255;
            Entry(starts[symbol]++) |= i << 8;
        }

        int position = Entry(origin) >> 8;
        int previous = -1,
            repeated = 0,
            randomIndex = 0,
            randomLeft = 0;
        uint crc = uint.MaxValue;
        for (int i = 0; i < count; i++)
        {
            int entry = Entry(position);
            int value = entry & 255;
            position = entry >> 8;
            if (randomised)
            {
                if (randomLeft == 0)
                {
                    randomLeft = RandomNumbers[randomIndex];
                    randomIndex = (randomIndex + 1) & 511;
                }
                if (--randomLeft == 1)
                    value ^= 1;
            }

            int run = 1;
            if (repeated == 4)
            {
                run = value;
                value = previous;
                repeated = 0;
            }
            else
                repeated = value == previous ? repeated + 1 : 1;
            previous = value;
            if (run > capacity - written)
                throw Invalid("output length");
            int take = Math.Min(run, output.Length - written);
            output.Slice(written, take).Fill((byte)value);
            written += take;
            if (written == output.Length && written < capacity)
                return 0;
            for (int j = 0; j < run; j++)
                crc = (crc << 8) ^ CrcTable[(crc >> 24) ^ (uint)value];
        }
        if (repeated == 4)
            throw Invalid("truncated RLE count");
        return ~crc;
    }

    private static readonly uint[] CrcTable = MakeCrcTable();

    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i << 24;
            for (int bit = 0; bit < 8; bit++)
                value = (value << 1) ^ ((value & 0x80000000) == 0 ? 0u : 0x04C11DB7u);
            table[i] = value;
        }
        return table;
    }

    private static ReadOnlySpan<int> RandomNumbers =>
        [
            619,
            720,
            127,
            481,
            931,
            816,
            813,
            233,
            566,
            247,
            985,
            724,
            205,
            454,
            863,
            491,
            741,
            242,
            949,
            214,
            733,
            859,
            335,
            708,
            621,
            574,
            73,
            654,
            730,
            472,
            419,
            436,
            278,
            496,
            867,
            210,
            399,
            680,
            480,
            51,
            878,
            465,
            811,
            169,
            869,
            675,
            611,
            697,
            867,
            561,
            862,
            687,
            507,
            283,
            482,
            129,
            807,
            591,
            733,
            623,
            150,
            238,
            59,
            379,
            684,
            877,
            625,
            169,
            643,
            105,
            170,
            607,
            520,
            932,
            727,
            476,
            693,
            425,
            174,
            647,
            73,
            122,
            335,
            530,
            442,
            853,
            695,
            249,
            445,
            515,
            909,
            545,
            703,
            919,
            874,
            474,
            882,
            500,
            594,
            612,
            641,
            801,
            220,
            162,
            819,
            984,
            589,
            513,
            495,
            799,
            161,
            604,
            958,
            533,
            221,
            400,
            386,
            867,
            600,
            782,
            382,
            596,
            414,
            171,
            516,
            375,
            682,
            485,
            911,
            276,
            98,
            553,
            163,
            354,
            666,
            933,
            424,
            341,
            533,
            870,
            227,
            730,
            475,
            186,
            263,
            647,
            537,
            686,
            600,
            224,
            469,
            68,
            770,
            919,
            190,
            373,
            294,
            822,
            808,
            206,
            184,
            943,
            795,
            384,
            383,
            461,
            404,
            758,
            839,
            887,
            715,
            67,
            618,
            276,
            204,
            918,
            873,
            777,
            604,
            560,
            951,
            160,
            578,
            722,
            79,
            804,
            96,
            409,
            713,
            940,
            652,
            934,
            970,
            447,
            318,
            353,
            859,
            672,
            112,
            785,
            645,
            863,
            803,
            350,
            139,
            93,
            354,
            99,
            820,
            908,
            609,
            772,
            154,
            274,
            580,
            184,
            79,
            626,
            630,
            742,
            653,
            282,
            762,
            623,
            680,
            81,
            927,
            626,
            789,
            125,
            411,
            521,
            938,
            300,
            821,
            78,
            343,
            175,
            128,
            250,
            170,
            774,
            972,
            275,
            999,
            639,
            495,
            78,
            352,
            126,
            857,
            956,
            358,
            619,
            580,
            124,
            737,
            594,
            701,
            612,
            669,
            112,
            134,
            694,
            363,
            992,
            809,
            743,
            168,
            974,
            944,
            375,
            748,
            52,
            600,
            747,
            642,
            182,
            862,
            81,
            344,
            805,
            988,
            739,
            511,
            655,
            814,
            334,
            249,
            515,
            897,
            955,
            664,
            981,
            649,
            113,
            974,
            459,
            893,
            228,
            433,
            837,
            553,
            268,
            926,
            240,
            102,
            654,
            459,
            51,
            686,
            754,
            806,
            760,
            493,
            403,
            415,
            394,
            687,
            700,
            946,
            670,
            656,
            610,
            738,
            392,
            760,
            799,
            887,
            653,
            978,
            321,
            576,
            617,
            626,
            502,
            894,
            679,
            243,
            440,
            680,
            879,
            194,
            572,
            640,
            724,
            926,
            56,
            204,
            700,
            707,
            151,
            457,
            449,
            797,
            195,
            791,
            558,
            945,
            679,
            297,
            59,
            87,
            824,
            713,
            663,
            412,
            693,
            342,
            606,
            134,
            108,
            571,
            364,
            631,
            212,
            174,
            643,
            304,
            329,
            343,
            97,
            430,
            751,
            497,
            314,
            983,
            374,
            822,
            928,
            140,
            206,
            73,
            263,
            980,
            736,
            876,
            478,
            430,
            305,
            170,
            514,
            364,
            692,
            829,
            82,
            855,
            953,
            676,
            246,
            369,
            970,
            294,
            750,
            807,
            827,
            150,
            790,
            288,
            923,
            804,
            378,
            215,
            828,
            592,
            281,
            565,
            555,
            710,
            82,
            896,
            831,
            547,
            261,
            524,
            462,
            293,
            465,
            502,
            56,
            661,
            821,
            976,
            991,
            658,
            869,
            905,
            758,
            745,
            193,
            768,
            550,
            608,
            933,
            378,
            286,
            215,
            979,
            792,
            961,
            61,
            688,
            793,
            644,
            986,
            403,
            106,
            366,
            905,
            644,
            372,
            567,
            466,
            434,
            645,
            210,
            389,
            550,
            919,
            135,
            780,
            773,
            635,
            389,
            707,
            100,
            626,
            958,
            165,
            504,
            920,
            176,
            193,
            713,
            857,
            265,
            203,
            50,
            668,
            108,
            645,
            990,
            626,
            197,
            510,
            357,
            358,
            850,
            858,
            364,
            936,
            638,
        ];
}
