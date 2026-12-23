using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using Wc3.SimpleApi;

namespace LobbyWatch.Replays;

public sealed record RecordingSetup(
    string Key,
    string LobbyName,
    MapCandidate Map,
    IReadOnlyList<LobbyPlayer> Players,
    bool CompleteRoster = true
)
{
    public IReadOnlyList<OpenPlayerSlot> OpenSlots { get; init; } = [];
}

public static partial class ReplayInspector
{
    // The writer reserves the envelope before appending 8 KiB compressed blocks.
    // Read only through the slot table (including the match's random seed).
    internal static RecordingSetup? ReadRecordingSetup(Stream stream)
    {
        byte[] header = new byte[68];
        stream.ReadExactly(header);
        bool reserved = header.AsSpan().IndexOfAnyExcept((byte)0) < 0;
        if (
            !reserved
            && (
                !header.AsSpan(0, 28).SequenceEqual("Warcraft III recorded game\u001a\0"u8)
                || BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(28)) != 68
                || BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(52)) != 10200
                || BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(56)) != 7003
            )
        )
            return null;
        const int blockSize = 8192;
        byte[] data = new byte[4 * blockSize],
            blockHeader = new byte[12];
        for (int offset = 0; offset < data.Length; offset += blockSize)
        {
            stream.ReadExactly(blockHeader);
            int size = BinaryPrimitives.ReadInt32LittleEndian(blockHeader);
            if (
                size is < 1 or > blockSize + 256
                || BinaryPrimitives.ReadInt32LittleEndian(blockHeader.AsSpan(4)) != blockSize
            )
                return null;
            byte[] compressed = new byte[size];
            stream.ReadExactly(compressed);
            using var z = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress);
            z.ReadExactly(data.AsSpan(offset, blockSize));
            if (z.ReadByte() != -1)
                return null;
            var cursor = new Cursor(data, end: offset + blockSize);
            try
            {
                var setup = ReadSetup(cursor, 10200, 7003);
                if (
                    !setup.Modern
                    || setup.Map == null
                    || setup.Name.Length is 0 or > 180
                    || setup.Name.Any(char.IsControl)
                )
                    return null;
                var slots = setup.Slots.Where(s => s.Occupied && !s.Computer).ToArray();
                var people = UniquePlayers(setup.Players, slots);
                if (slots.Any(s => s.Team > 32))
                    return null;
                var byId = people.ToDictionary(p => p.PlayerId);
                var roster = setup
                    .Slots.Select((s, index) => (s, index))
                    .Where(x => x.s.Occupied && !x.s.Computer && byId.ContainsKey(x.s.PlayerId))
                    .Select(x =>
                    {
                        var tag = byId[x.s.PlayerId].Identity;
                        return new LobbyPlayer(
                            x.index,
                            x.s.PlayerId,
                            x.s.Team,
                            tag.Display,
                            tag,
                            false,
                            x.s.Team >= 24,
                            "",
                            ""
                        )
                        {
                            ColorIndex = x.s.Team < 24 && x.s.Color is >= 0 and <= 23 ? x.s.Color : null,
                        };
                    })
                    .ToArray();
                return new(
                    Convert.ToHexStringLower(SHA256.HashData(data.AsSpan(0, cursor.Position))),
                    setup.Name,
                    setup.Map,
                    roster,
                    roster.Length > 0 && roster.Length == slots.Length
                )
                {
                    OpenSlots = ReplaySlot.OpenSeats(setup.Slots),
                };
            }
            catch (InvalidDataException) when (offset + blockSize < data.Length && stream.Position < stream.Length)
            { /* The setup can cross a block boundary. */
            }
        }
        return null;
    }
}
