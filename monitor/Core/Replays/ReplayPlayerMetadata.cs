using System.Text;
using Wc3.SimpleApi;

namespace LobbyWatch.Replays;

/// <summary>Pinned 10200/7003 subtype-3 schema: repeated field 1 contains
/// player messages with field 1 = player ID and field 2 = full BattleTag.
/// These are claims in a local replay, not authenticated account attestations.</summary>
internal static class ReplayPlayerMetadata
{
    public static IReadOnlyList<ReplayPlayer> Parse(byte[] data)
    {
        List<ReplayPlayer> result = [];
        foreach (var field in Fields(data))
        {
            if (field.Number != 1 || field.Wire != 2)
                continue;
            if (result.Count >= 32)
                throw new InvalidDataException("Too many replay player identities.");
            var player = Fields(field.Bytes!);
            var ids = player.Where(f => f.Number == 1).ToArray();
            var names = player.Where(f => f.Number == 2).ToArray();
            if (
                ids.Length != 1
                || names.Length != 1
                || ids[0].Wire != 0
                || names[0].Wire != 2
                || ids[0].Value is < 1 or > 255
                || names[0].Bytes!.Length > 320
            )
                continue;
            string name;
            try
            {
                name = new UTF8Encoding(false, true).GetString(names[0].Bytes!);
            }
            catch (DecoderFallbackException)
            {
                continue;
            }
            if (BattleTag.TryParse(name, out var tag))
                result.Add(new((int)ids[0].Value, tag!));
        }
        return result;
    }

    sealed record Field(int Number, int Wire, ulong Value, byte[]? Bytes);

    static List<Field> Fields(byte[] data)
    {
        int pos = 0;
        List<Field> fields = [];
        ulong Varint()
        {
            ulong value = 0;
            for (int shift = 0; shift < 70; shift += 7)
            {
                if (pos >= data.Length)
                    throw new InvalidDataException("Truncated replay protobuf.");
                byte part = data[pos++];
                if (shift == 63 && part > 1)
                    throw new InvalidDataException("Replay protobuf integer overflow.");
                value |= (ulong)(part & 127) << shift;
                if (part < 128)
                    return value;
            }
            throw new InvalidDataException("Replay protobuf integer overflow.");
        }
        byte[] Bytes(int count)
        {
            if (count < 0 || count > data.Length - pos)
                throw new InvalidDataException("Truncated replay protobuf field.");
            var result = data.AsSpan(pos, count).ToArray();
            pos += count;
            return result;
        }
        while (pos < data.Length)
        {
            if (fields.Count >= 256)
                throw new InvalidDataException("Replay protobuf field limit exceeded.");
            ulong key = Varint();
            int wire = (int)(key & 7);
            if (key >> 3 is 0 or > 536870911)
                throw new InvalidDataException("Invalid replay protobuf field number.");
            int number = (int)(key >> 3);
            switch (wire)
            {
                case 0:
                    fields.Add(new(number, wire, Varint(), null));
                    break;
                case 1:
                    fields.Add(new(number, wire, 0, Bytes(8)));
                    break;
                case 5:
                    fields.Add(new(number, wire, 0, Bytes(4)));
                    break;
                case 2:
                    ulong length = Varint();
                    if (length > 1024 * 1024)
                        throw new InvalidDataException("Replay protobuf allocation limit.");
                    fields.Add(new(number, wire, 0, Bytes((int)length)));
                    break;
                default:
                    throw new InvalidDataException("Unsupported replay protobuf wire type.");
            }
        }
        return fields;
    }
}
