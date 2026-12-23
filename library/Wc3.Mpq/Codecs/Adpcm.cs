// StormLib src/adpcm/adpcm.cpp: DecompressADPCM, DecodeSample and GetNextStepIndex.
namespace Wc3.Mpq;

internal static class Adpcm
{
    internal static int Mono(Stream input, Span<byte> output, int capacity) => Decode(input, output, capacity, 1);

    internal static int Stereo(Stream input, Span<byte> output, int capacity) => Decode(input, output, capacity, 2);

    private static int Decode(Stream input, Span<byte> output, int capacity, int channels)
    {
        MpqCodecs.Byte(input);
        int shift = MpqCodecs.Byte(input);
        if (shift > 31)
            throw new MpqReadException("Invalid ADPCM step shift.");
        Span<int> predicted = stackalloc int[2];
        Span<int> steps = stackalloc int[] { 44, 44 };
        int written = 0;
        for (int i = 0; i < channels; i++)
        {
            predicted[i] = (short)(MpqCodecs.Byte(input) | (MpqCodecs.Byte(input) << 8));
            WriteSample(output, capacity, ref written, predicted[i]);
            if (written == output.Length && written < capacity)
                return written;
        }

        int channel = 0;
        while (input.Position < input.Length)
        {
            int sample = MpqCodecs.Byte(input);
            if (sample == 0x81)
            {
                steps[channel] = Math.Min(88, steps[channel] + 8);
                continue;
            }
            if (sample == 0x80)
                steps[channel] = Math.Max(0, steps[channel] - 1);
            else
            {
                int step = StepSizeTable[steps[channel]];
                int difference = step >> shift;
                for (int i = 0; i < 6; i++)
                    if ((sample & (1 << i)) != 0)
                        difference += step >> i;
                int delta = (sample & 0x40) == 0 ? difference : -difference;
                predicted[channel] = Math.Clamp(predicted[channel] + delta, short.MinValue, short.MaxValue);
                steps[channel] = Math.Clamp(steps[channel] + NextStepTable[sample & 31], 0, 88);
            }
            WriteSample(output, capacity, ref written, predicted[channel]);
            if (written == output.Length && written < capacity)
                break;
            channel = (channel + 1) % channels;
        }
        return written;
    }

    private static void WriteSample(Span<byte> output, int capacity, ref int written, int value)
    {
        if (capacity - written < 2 || written >= output.Length)
            throw new MpqReadException("ADPCM sample exceeds output.");
        output[written++] = (byte)value;
        if (written < output.Length)
            output[written++] = (byte)(value >> 8);
    }

    private static ReadOnlySpan<int> NextStepTable =>
        [
            -1,
            0,
            -1,
            4,
            -1,
            2,
            -1,
            6,
            -1,
            1,
            -1,
            5,
            -1,
            3,
            -1,
            7,
            -1,
            1,
            -1,
            5,
            -1,
            3,
            -1,
            7,
            -1,
            2,
            -1,
            4,
            -1,
            6,
            -1,
            8,
        ];

    private static ReadOnlySpan<int> StepSizeTable =>
        [
            7,
            8,
            9,
            10,
            11,
            12,
            13,
            14,
            16,
            17,
            19,
            21,
            23,
            25,
            28,
            31,
            34,
            37,
            41,
            45,
            50,
            55,
            60,
            66,
            73,
            80,
            88,
            97,
            107,
            118,
            130,
            143,
            157,
            173,
            190,
            209,
            230,
            253,
            279,
            307,
            337,
            371,
            408,
            449,
            494,
            544,
            598,
            658,
            724,
            796,
            876,
            963,
            1060,
            1166,
            1282,
            1411,
            1552,
            1707,
            1878,
            2066,
            2272,
            2499,
            2749,
            3024,
            3327,
            3660,
            4026,
            4428,
            4871,
            5358,
            5894,
            6484,
            7132,
            7845,
            8630,
            9493,
            10442,
            11487,
            12635,
            13899,
            15289,
            16818,
            18500,
            20350,
            22385,
            24623,
            27086,
            29794,
            32767,
        ];
}
