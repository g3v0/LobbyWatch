using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Wc3.SimpleApi;

namespace LobbyWatch.Replays;

public sealed record ReplaySync(int PlayerId, long Milliseconds, int Offset, string Prefix, string Data);

public sealed record ReplayUnknownAction(int Id, int Offset, int BytesSkipped);

public sealed record ReplayPlayer(int PlayerId, BattleTag Identity);

public sealed record ReplaySlot(int PlayerId, int Team, int Color, bool Occupied, bool Computer)
{
    public bool Open { get; init; }

    internal static IReadOnlyList<OpenPlayerSlot> OpenSeats(IEnumerable<ReplaySlot> slots) =>
        slots
            .Select((slot, index) => (slot, index))
            .Where(x => x.slot is { Open: true, Occupied: false, Computer: false, Team: >= 0 and < 24 })
            .Select(x => new OpenPlayerSlot(x.index, x.slot.Team)
            {
                ColorIndex = x.slot.Color is >= 0 and < 24 ? x.slot.Color : null,
            })
            .ToList()
            .AsReadOnly();
}

public sealed record ReplayLeave(int PlayerId, uint Reason, uint Result, uint Counter, long Milliseconds);

public sealed record ReplayInspection(
    string Sha256,
    int GameVersion,
    int Build,
    string MapPath,
    string AdvertisedMapDigest,
    bool Post202,
    int Timeslots,
    int Commands,
    int ChatRecords,
    IReadOnlyList<ReplaySync> Syncs,
    IReadOnlyList<ReplayUnknownAction> UnknownActions,
    int PlayerMetadataRecords,
    bool FrameComplete,
    IReadOnlyList<ReplayPlayer> Players
)
{
    internal ReplayOutcomeEvidence? LegionEnding { get; init; }
    public string ContentSha256 { get; init; } = "";
    public string Host { get; init; } = "";
    public string GameName { get; init; } = "";
    public long DurationMilliseconds { get; init; }
    public IReadOnlyList<ReplaySlot> Slots { get; init; } = [];
    public IReadOnlyList<ReplayLeave> Leaves { get; init; } = [];
}

/// <summary>Offline evidence inspection, not a validated rating feed. Modern 68-byte
/// replay headers only. Protocol framing informed by MIT w3gjs; see notices.
/// Does not authenticate replay checksums or infer account identity from slot/name.</summary>
public static partial class ReplayInspector
{
    public const int MaxFileBytes = 16 * 1024 * 1024,
        MaxInflatedBytes = 32 * 1024 * 1024;

    internal static bool IsSavedReplayName(string path) =>
        string.Equals(Path.GetExtension(path), ".w3g", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(Path.GetFileName(path), "TempReplay.w3g", StringComparison.OrdinalIgnoreCase);

    public static ReplayInspection Read(string path, CancellationToken token = default) => Read(path, out _, token);

    internal static ReplayInspection Read(
        string path,
        out DateTimeOffset savedUtc,
        CancellationToken token,
        bool recovery = false
    )
    {
        token.ThrowIfCancellationRequested();
        byte[] bytes;
        using (var stream = File.OpenRead(path))
        {
            savedUtc = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
            bytes = ReadBytes(stream);
        }
        var replay = Inspect(bytes, token, recovery);
        var current = new FileInfo(path);
        if (current.Length != bytes.Length || current.LastWriteTimeUtc != savedUtc.UtcDateTime)
            throw new IOException("Replay changed while reading.");
        return replay;
    }

    internal static byte[] ReadBytes(FileStream stream)
    {
        long length = stream.Length;
        if (length is < 68 or > MaxFileBytes)
            throw new InvalidDataException("Unsupported replay size.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    public static ReplayInspection Inspect(byte[] bytes, CancellationToken token = default) =>
        Inspect(bytes, token, false);

    internal static ReplayInspection Inspect(byte[] bytes, CancellationToken token, bool recovery)
    {
        token.ThrowIfCancellationRequested();
        if (
            bytes.Length is < 68 or > MaxFileBytes
            || !bytes.AsSpan(0, 28).SequenceEqual("Warcraft III recorded game\u001a\0"u8)
        )
            throw new InvalidDataException("Not a supported Warcraft replay.");
        var file = new Cursor(bytes);
        file.Skip(28);
        int header = file.U32(),
            total = file.U32(),
            version = file.U32(),
            inflated = file.U32(),
            blocks = file.U32();
        if (header != 68 || version != 1 || total != bytes.Length || inflated is < 1 or > MaxInflatedBytes)
            throw new InvalidDataException("Unsupported or incomplete replay header.");
        file.Skip(4);
        int gameVersion = file.U32(),
            build = file.U16();
        file.Skip(10);
        if (build < 6089)
            throw new InvalidDataException("Only modern 12-byte replay block headers are supported.");
        byte[] payload = InflateBlocks(file, inflated, blocks, token);
        return InspectFrames(
            payload,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            gameVersion,
            build,
            token,
            recovery
        );
    }

    static byte[] InflateBlocks(Cursor file, int inflated, int blockCount, CancellationToken token)
    {
        const int blockSize = 8192;
        if (blockCount != (inflated + blockSize - 1) / blockSize)
            throw new InvalidDataException("Replay block totals do not match the header.");
        // Check that every compressed block exists before allocating the declared payload.
        var blocks = new ArraySegment<byte>[blockCount];
        for (int i = 0; i < blocks.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            int compressed = file.U32(),
                size = file.U32();
            file.Skip(4);
            if (compressed is < 1 or > 1024 * 1024 || size != blockSize)
                throw new InvalidDataException("Unsupported replay block bounds.");
            blocks[i] = file.Segment(compressed);
        }
        if (file.Remaining != 0)
            throw new InvalidDataException("Replay block totals do not match the header.");

        byte[] payload = new byte[inflated];
        int offset = 0;
        foreach (var block in blocks)
        {
            token.ThrowIfCancellationRequested();
            using var data = new MemoryStream(block.Array!, block.Offset, block.Count, writable: false);
            using var z = new ZLibStream(data, CompressionMode.Decompress);
            int count = Math.Min(blockSize, payload.Length - offset);
            z.ReadExactly(payload.AsSpan(offset, count));
            offset += count;
            if (count < blockSize)
            {
                byte[] padding = new byte[blockSize - count];
                z.ReadExactly(padding);
                if (padding.AsSpan().IndexOfAnyExcept((byte)0) >= 0)
                    throw new InvalidDataException("Unexpected replay padding.");
            }
            if (z.ReadByte() != -1)
                throw new InvalidDataException("Replay block exceeded its declared size.");
        }
        return payload;
    }

    static IReadOnlyList<ReplayPlayer> UniquePlayers(List<ReplayPlayer> tags, IEnumerable<ReplaySlot> slots)
    {
        var humanIds = slots
            .Where(s => s.Occupied && !s.Computer)
            .GroupBy(s => s.PlayerId)
            .Where(g => g.Count() == 1)
            .Select(g => g.Key)
            .ToHashSet();
        return Array.AsReadOnly(
            tags.Where(p =>
                    humanIds.Contains(p.PlayerId)
                    && tags.Count(x => x.PlayerId == p.PlayerId) == 1
                    && tags.Count(x => x.Identity.Key == p.Identity.Key) == 1
                )
                .ToArray()
        );
    }

    static (
        string Name,
        MapCandidate? Map,
        bool Modern,
        int Metadata,
        List<ReplayPlayer> Players,
        List<ReplaySlot> Slots
    ) ReadSetup(Cursor c, int version, int build)
    {
        c.Skip(5);
        Player(c);
        string gameName = c.String();
        c.String();
        var encoded = c.ZeroBytes(2048);
        var map = StatString.Parse(encoded);
        c.Skip(12);
        int players = 1;
        while (c.Peek() == 0x16)
        {
            if (++players > 32)
                throw new InvalidDataException("Too many replay players.");
            c.Skip(1);
            Player(c);
            c.Skip(4);
        }
        bool post202 = false;
        int metadata = 0,
            metadataBlocks = 0;
        List<ReplayPlayer> playerTags = [];
        while (c.Peek() is 0x38 or 0x39)
        {
            if (++metadataBlocks > 256)
                throw new InvalidDataException("Too much player metadata.");
            post202 |= c.Byte() == 0x38;
            int subtype = c.Byte(),
                size = c.U32();
            if (size > 1024 * 1024)
                throw new InvalidDataException("Player metadata limit exceeded.");
            var payload = c.Segment(size);
            if (subtype == 3)
            {
                metadata++;
                if (post202 && version == 10200 && build == 7003)
                    playerTags.AddRange(ReplayPlayerMetadata.Parse(payload.AsSpan().ToArray()));
            }
        }
        if (c.Byte() != 0x19)
            throw new InvalidDataException("Unknown replay metadata boundary.");
        int slotBytes = c.U16(),
            slots = c.Byte();
        if (slots > 32 || slotBytes != 7 + 9 * slots)
            throw new InvalidDataException("Invalid replay slot framing.");
        List<ReplaySlot> slotRecords = [];
        for (int i = 0; i < slots; i++)
        {
            int playerId = c.Byte();
            c.Skip(1);
            int occupied = c.Byte(),
                computer = c.Byte();
            int team = c.Byte(),
                color = c.Byte();
            c.Skip(3);
            slotRecords.Add(new(playerId, team, color, occupied == 2, computer != 0) { Open = occupied == 0 });
        }
        c.Skip(6);
        if (post202 && (version != 10200 || build != 7003))
            throw new InvalidDataException(
                "The modern replay action profile is only validated for version 10200, build 7003."
            );
        return (gameName, map, post202, metadata, playerTags, slotRecords);
    }

    internal static ReplayInspection InspectFrames(
        byte[] data,
        string sha256,
        int version,
        int build,
        CancellationToken token = default,
        bool recovery = false
    )
    {
        if (data.Length > MaxInflatedBytes)
            throw new InvalidDataException("Replay data limit exceeded.");
        var c = new Cursor(data);
        var (gameName, map, post202, metadata, tags, slotRecords) = ReadSetup(c, version, build);
        List<ReplaySync> syncs = [];
        int syncCount = 0;
        List<ReplayUnknownAction> unknown = [];
        List<ReplayLeave> leaves = [];
        var ending =
            LegionReplayMaps.Find(map?.Sha1)?.ReplayEndingVerified == true ? new LegionReplayEnding(data) : null;
        int timeslots = 0,
            commands = 0,
            chats = 0;
        long time = 0;
        while (c.Remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int id = c.Byte();
            switch (id)
            {
                case 0x17:
                    if (leaves.Count >= 128)
                        throw new InvalidDataException("Replay leave-event limit exceeded.");
                    uint reason = c.UInt32();
                    int leavingPlayer = c.Byte();
                    leaves.Add(new(leavingPlayer, reason, c.UInt32(), c.UInt32(), time));
                    break;
                case 0x1a:
                case 0x1b:
                case 0x1c:
                    c.Skip(4);
                    break;
                case 0x1e:
                case 0x1f:
                    int count = c.U16();
                    var frame = c.Slice(count);
                    time += frame.U16();
                    timeslots++;
                    while (frame.Remaining > 0)
                    {
                        int player = frame.Byte(),
                            size = frame.U16();
                        var command = frame.Slice(size);
                        commands++;
                        Actions(
                            command,
                            player,
                            time,
                            post202,
                            recovery ? syncs : null,
                            ref syncCount,
                            unknown,
                            ending
                        );
                    }
                    break;
                case 0x20:
                    c.Skip(1);
                    int chatSize = c.U16();
                    c.Skip(chatSize);
                    chats++;
                    break;
                case 0x22:
                    c.Skip(c.Byte());
                    break;
                case 0x23:
                    c.Skip(10);
                    break;
                case 0x2f:
                    c.Skip(8);
                    break;
                default:
                    throw new InvalidDataException(
                        $"Unsupported replay block 0x{id:x2} at {c.Position - 1}; no resynchronization attempted."
                    );
            }
        }
        return new(
            sha256,
            version,
            build,
            map?.Path ?? "",
            map?.Sha1 ?? "",
            post202,
            timeslots,
            commands,
            chats,
            syncs.AsReadOnly(),
            unknown.AsReadOnly(),
            metadata,
            true,
            UniquePlayers(tags, slotRecords)
        )
        {
            ContentSha256 = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(),
            GameName = gameName,
            Host = map?.Host ?? "",
            LegionEnding = unknown.Count == 0 ? ending?.Resolve(time, slotRecords, leaves) : null,
            DurationMilliseconds = time,
            Slots = slotRecords.AsReadOnly(),
            Leaves = leaves.AsReadOnly(),
        };
    }

    static void Player(Cursor c)
    {
        c.Skip(1);
        c.String();
        c.Skip(c.Byte());
    }

    // Unknown action lengths abandon only their length-delimited command. Never
    // scan ahead for a promising byte and accidentally decode chat/object data.
    static void Actions(
        Cursor c,
        int player,
        long time,
        bool post202,
        List<ReplaySync>? syncs,
        ref int syncCount,
        List<ReplayUnknownAction> unknown,
        LegionReplayEnding? ending
    )
    {
        while (c.Remaining > 0)
        {
            // The inspected 10200/7003 replay removes the old opaque 0x77
            // command: string-sync is raw 0x77, then event codes shift by one.
            int offset = c.Position,
                raw = c.Byte(),
                id = post202 && raw >= 0x77 ? raw + 1 : raw;
            int length = id switch
            {
                // Pause (0x01), like resume (0x02), has no payload. Consuming
                // another byte rejects a standalone pause or eats the next action.
                0x03 or 0x75 => 1,
                0x01
                or 0x02
                or 0x04
                or 0x05
                or 0x1a
                or 0x20
                or 0x22
                or 0x23
                or 0x24
                or 0x25
                or 0x26
                or 0x29
                or 0x2a
                or 0x2b
                or 0x2c
                or 0x2f
                or 0x61
                or 0x66
                or 0x67 => 0,
                0x07 or 0x2e => 4,
                0x10 or 0xa0 => 14,
                0x11 => 22,
                0x12 => 30,
                0x13 => 38,
                0x14 => 43,
                0x15 => 51,
                0x18 => 2,
                0x19 or 0x62 or 0x68 => 12,
                0x1b or 0x1c or 0x51 or 0xa1 => 9,
                0x1d or 0x21 or 0x63 or 0x64 or 0x65 => 8,
                0x1e or 0x1f or 0x27 or 0x28 or 0x2d or 0x50 => 5,
                0x69 or 0x6a or 0x7b => 16,
                0x76 => 10,
                0x7a => 20,
                _ => -1,
            };
            if (ending != null && id is 0x18 or 0x19 or 0x62)
            {
                if (id == 0x18)
                {
                    ending.Select(time, player, id, c.Byte(), 0, 0);
                    c.Skip(1);
                }
                else if (id == 0x19)
                    ending.Unit(c.UInt32(), c.UnitRef());
                else
                    ending.Resume(time, c.UnitRef(), c.UInt32());
                continue;
            }
            if (length >= 0)
            {
                c.Skip(length);
                continue;
            }
            switch (id)
            {
                case 0x06:
                    c.String();
                    c.String();
                    c.Skip(1);
                    break;
                case 0x16:
                case 0x17:
                    int mode = c.Byte(),
                        count = c.U16(),
                        start = c.Position;
                    c.Skip(checked(count * 8));
                    ending?.Select(time, player, id, mode, start, count);
                    break;
                case 0x60:
                    c.Skip(8);
                    string command = c.String();
                    ending?.Command(time, player, command);
                    break;
                case 0x6b:
                case 0x6c:
                case 0x6d:
                case 0x70:
                case 0x71:
                case 0x72:
                case 0x73:
                    c.String();
                    c.String();
                    c.String();
                    c.Skip(
                        id switch
                        {
                            0x6b or 0x6c => 4,
                            0x6d => 1,
                            _ => 0,
                        }
                    );
                    break;
                case 0x77:
                    c.Skip(8);
                    int bytes = c.U32();
                    c.Skip(bytes);
                    break;
                case 0x78:
                    if (++syncCount > 10000)
                        throw new InvalidDataException("Sync record limit exceeded.");
                    if (syncs == null)
                    {
                        c.SkipString();
                        c.SkipString();
                    }
                    else
                    {
                        string prefix = c.String(),
                            value = c.String();
                        syncs.Add(new(player, time, offset, prefix, value));
                    }
                    c.Skip(4);
                    break;
                case 0x79:
                    c.Skip(16);
                    c.String();
                    break;
                default:
                    if (unknown.Count >= 10000)
                        throw new InvalidDataException("Unknown action limit exceeded.");
                    unknown.Add(new(raw, offset, c.Remaining));
                    c.Skip(c.Remaining);
                    return;
            }
        }
    }

    sealed class Cursor(byte[] data, int start = 0, int end = -1)
    {
        static readonly UTF8Encoding Utf8 = new(false, true);
        readonly int end = end < 0 ? data.Length : end;
        public int Position { get; private set; } = start;
        public int Remaining => end - Position;

        public byte Peek()
        {
            if (Remaining == 0)
                throw new InvalidDataException("Truncated replay record.");
            return data[Position];
        }

        public byte Byte()
        {
            var value = Peek();
            Position++;
            return value;
        }

        public int U16() => BinaryPrimitives.ReadUInt16LittleEndian(Segment(sizeof(ushort)).AsSpan());

        public uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Segment(sizeof(uint)).AsSpan());

        public int U32()
        {
            uint value = UInt32();
            if (value > int.MaxValue)
                throw new InvalidDataException("Oversized replay value.");
            return (int)value;
        }

        public ulong UnitRef() => UInt32() | ((ulong)UInt32() << 32);

        public void Skip(int count)
        {
            if (count < 0 || count > Remaining)
                throw new InvalidDataException("Truncated replay record.");
            Position += count;
        }

        public ArraySegment<byte> Segment(int count)
        {
            int offset = Position;
            Skip(count);
            return new(data, offset, count);
        }

        public Cursor Slice(int count)
        {
            int offset = Position;
            Skip(count);
            return new(data, offset, Position);
        }

        public ReadOnlySpan<byte> ZeroBytes(int limit = 16384)
        {
            int size = data.AsSpan(Position, Math.Min(Remaining, limit + 1)).IndexOf((byte)0);
            if (size < 0 || size > limit)
                throw new InvalidDataException("Unterminated or oversized replay string.");
            var bytes = Segment(size);
            Skip(1);
            return bytes.AsSpan();
        }

        // Validate the framing and strict UTF-8 without allocating or retaining payload strings.
        public void SkipString()
        {
            try
            {
                Utf8.GetCharCount(ZeroBytes());
            }
            catch (DecoderFallbackException)
            {
                throw new InvalidDataException("Invalid replay UTF-8.");
            }
        }

        public string String()
        {
            try
            {
                return Utf8.GetString(ZeroBytes());
            }
            catch (DecoderFallbackException)
            {
                throw new InvalidDataException("Invalid replay UTF-8.");
            }
        }
    }
}
