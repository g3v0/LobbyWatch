namespace Wc3.Mpq;

public sealed partial class MpqArchive
{
    public byte[] Read(MpqMember member) => ReadMember(member, int.MaxValue);

    private byte[] ReadMember(MpqMember member, int maxBytes)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(member);
        if (!blocks.TryGetValue(member.BlockIndex, out var own) || own != member)
            throw new MpqReadException("Member belongs to a different archive.");
        if (member.Size > limits.MemberBytes || member.Size > Array.MaxLength)
            throw new MpqLimitException($"Block {member.BlockIndex} exceeds the unpacked member limit.");
        if (member.NotReadableReason is string reason)
            throw new MpqReadException(reason);

        try
        {
            lock (readLock)
                return ReadBlock(member, maxBytes);
        }
        catch (Exception ex)
            when (ex is InvalidDataException or EndOfStreamException or OverflowException
                || (!metadataOnly && ex is IOException)
            )
        {
            throw new MpqReadException($"Invalid data in block {member.BlockIndex}.", ex);
        }
    }

    private readonly object readLock = new();

    internal bool TryRecoverKey(MpqMember block, out uint key)
    {
        key = 0;
        if (block.PackedSize < 8 || block.Size == 0)
            return false;
        Span<byte> encrypted = stackalloc byte[8];
        ReadAt(block.Offset, encrypted);
        bool single = block.Flags.HasFlag(MpqFileFlags.SingleUnit);
        if (!single && (block.Flags & (MpqFileFlags.Compressed | MpqFileFlags.Imploded)) != 0)
        {
            // DetectFileKeyBySectorSize guesses four possible first offsets and
            // checks the second decrypted word against the first sector's extent.
            uint sectors = (block.Size - 1) / (uint)Header.SectorSize + 1;
            uint minimum = (sectors + 1) * 4;
            bool checksum = block.Flags.HasFlag(MpqFileFlags.SectorChecksums);
            uint nominal = minimum + (checksum ? 4u : 0u);
            if (minimum > block.PackedSize)
                return false;
            long extent = block.PackedSize + GapFollowing(block.Offset + block.PackedSize);
            for (int pass = 0; pass < (checksum ? 2 : 1); pass++)
            {
                uint start = pass == 0 ? nominal : minimum;
                for (uint first = start; first < start + 4 && first < block.PackedSize; first++)
                {
                    uint end = (uint)Math.Min(extent, (long)first + Header.SectorSize);
                    int nextLowByte = 0;
                    while (DetectKey(encrypted, first, first + 1, end, out uint tableKey, nextLowByte))
                    {
                        nextLowByte = (int)(tableKey & 255) + 1;
                        uint candidate = unchecked(tableKey + 1);
                        if (candidate == 0)
                            continue;
                        if (!ReserveTableProbe(block, sectors))
                            return false;
                        try
                        {
                            // Confirm all data offsets before publishing the key.
                            ReadSectorTable(block, sectors, candidate, probing: true);
                            key = candidate;
                            return true;
                        }
                        catch (MpqReadException)
                        {
                            // An ambiguous crib can still have another valid key.
                        }
                    }
                }
            }
            return false;
        }

        // DetectFileKeyByContent uses two known words of RIFF, MZ or XML.
        uint available = Math.Min(block.Size, block.PackedSize);
        if (!single)
            available = Math.Min(available, (uint)Header.SectorSize);
        bool found =
            (available >= 12 && DetectKey(encrypted, 0x46464952, block.Size - 8, block.Size - 8, out key))
            || (available > 64 && DetectKey(encrypted, 0x00905A4D, 3, 3, out key))
            || (available >= 8 && DetectKey(encrypted, 0x6D783F3C, 0x6576206C, 0x6576206C, out key));
        return found && key != 0;
    }

    private static bool DetectKey(
        ReadOnlySpan<byte> encrypted,
        uint first,
        uint min,
        uint max,
        out uint key,
        int firstLowByte = 0
    )
    {
        uint combined = unchecked((Word(encrypted) ^ first) - 0xEEEEEEEE);
        Span<byte> words = stackalloc byte[8];
        for (int low = firstLowByte; low < 256; low++)
        {
            uint candidate = unchecked(combined - MpqCrypto.CryptTable[0x400 + low]);
            if ((candidate & 255) != low)
                continue;
            encrypted.CopyTo(words);
            new MpqCrypto.Cipher(candidate).Decrypt(words);
            uint second = Word(words, 4);
            if (Word(words) == first && second >= min && second <= max)
            {
                key = candidate;
                return true;
            }
        }
        key = 0;
        return false;
    }

    private byte[] ReadBlock(MpqMember member, int maxBytes)
    {
        int size = (int)member.Size;
        if (size == 0)
            return [];

        bool single = member.Flags.HasFlag(MpqFileFlags.SingleUnit);
        bool compressible = (member.Flags & (MpqFileFlags.Compressed | MpqFileFlags.Imploded)) != 0;
        long sectors = (member.Size + (long)Header.SectorSize - 1) / Header.SectorSize;
        byte[]? offsets = compressible && !single ? ReadSectorTable(member, sectors, member.Key) : null;
        byte[] result = new byte[Math.Min(size, maxBytes)];

        if (single)
        {
            ReadChunk(member, 0, member.PackedSize, member.Key, result, size);
            return result;
        }

        for (long position = 0; position < result.Length; position += Header.SectorSize)
        {
            cancellation.ThrowIfCancellationRequested();
            long i = position / Header.SectorSize;
            int expected = (int)Math.Min(Header.SectorSize, size - position);
            long start = position;
            long stored = expected;
            if (offsets is not null)
            {
                int entry = (int)(i * sizeof(uint));
                start = Word(offsets, entry);
                stored = Word(offsets, entry + sizeof(uint)) - start;
            }
            int needed = (int)Math.Min(expected, result.Length - position);
            ReadChunk(
                member,
                start,
                stored,
                unchecked(member.Key + (uint)i),
                new ArraySegment<byte>(result, (int)position, needed),
                expected
            );
        }
        return result;
    }

    private readonly HashSet<uint> notedSectorAdjustments = [];

    // Bound the total cost of testing candidate sector tables independently of the
    // decode budget. Repeated bad layouts must not turn tiny reads into terabytes of I/O.
    private bool ReserveTableProbe(MpqMember member, long sectors)
    {
        if (!exceedsExpansionLimit)
            return true;
        long bytes = (sectors + 1) * sizeof(uint);
        if (bytes > member.PackedSize)
            return true; // ReadSectorTable rejects this before reading.
        if (bytes > remainingProbeBytes)
        {
            member.BlockReason = "Sector table probe byte budget exhausted";
            return false;
        }
        remainingProbeBytes -= bytes;
        return true;
    }

    private byte[] ReadSectorTable(MpqMember member, long sectors, uint? fileKey, bool probing = false)
    {
        MpqReadException Invalid(string reason) =>
            probing ? new MpqReadException(reason) : InvalidSectorTable(member, reason);
        long minimum = (sectors + 1) * sizeof(uint);
        if (minimum > member.PackedSize)
            throw Invalid("Sector offset table extends past the block.");

        // AllocateSectorOffsets examines adjacent DATA offsets, never the
        // optional checksum offset. Only the mandatory words need buffering.
        byte[] table = new byte[(int)minimum];
        ReadAt(member.Offset, table);
        if (fileKey is uint key)
            new MpqCrypto.Cipher(unchecked(key - 1)).Decrypt(table);
        uint first = Word(table);
        long nominal = minimum + (member.Flags.HasFlag(MpqFileFlags.SectorChecksums) ? 4 : 0);
        if (first > member.PackedSize || ((first & ~3u) > nominal && first > nominal + 0x400))
            throw Invalid("Invalid first sector offset.");
        uint previous = first;
        long sectorBound = member.PackedSize;
        for (int entry = 4; entry < table.Length; entry += 4)
        {
            uint next = Word(table, entry);
            if (!metadataOnly && next > sectorBound && sectorBound == member.PackedSize)
                sectorBound += GapFollowing(member.Offset + member.PackedSize);
            if (next <= previous || next > sectorBound || next - previous > Header.SectorSize)
                throw Invalid("Invalid sector length or offset outside the physical file extent.");
            previous = next;
        }
        bool checksums = member.Flags.HasFlag(MpqFileFlags.SectorChecksums);
        if (
            !probing
            && (
                first != nominal
                || previous > member.PackedSize
                || (!checksums && previous != member.PackedSize)
                || (checksums && previous == member.PackedSize)
            )
            && notedSectorAdjustments.Add(member.BlockIndex)
        )
            Note(
                MpqNoteCode.SectorTableAdjusted,
                "Sector data or checksum extent differs from the declared layout.",
                member.BlockIndex
            );
        return table;
    }

    private MpqReadException InvalidSectorTable(MpqMember member, string reason)
    {
        if (member.BlockReason is null)
        {
            member.BlockReason = reason;
            Note(MpqNoteCode.SectorTableInvalid, reason, member.BlockIndex);
        }
        return new MpqReadException(reason);
    }

    private void ReadChunk(
        MpqMember member,
        long relative,
        long stored,
        uint? key,
        ArraySegment<byte> destination,
        int expected
    )
    {
        Span<byte> output = destination.AsSpan();
        long absolute = member.Offset + relative;
        if (stored >= expected)
        {
            ReadAt(absolute, output);
            if (key is uint rawKey)
            {
                var cipher = new MpqCrypto.Cipher(rawKey);
                cipher.Decrypt(output);
                // Padding can put the last logical bytes inside one more encrypted word.
                int aligned = output.Length & ~3;
                if (aligned != output.Length && stored - aligned >= sizeof(uint))
                {
                    Span<byte> tail = stackalloc byte[sizeof(uint)];
                    ReadAt(absolute + aligned, tail);
                    cipher.Decrypt(tail);
                    tail[..(output.Length - aligned)].CopyTo(output[aligned..]);
                }
            }
            return;
        }
        if (stored == 0)
            throw new MpqReadException("Packed sector contains no data.");

        if (absolute < 0 || absolute > length - stored)
            throw new MpqReadException("Packed chunk extends past the file.");
        stream.Position = absolute;
        using var packed = new MpqChunkInput(stream, stored, key);
        MpqCodecs.Decode(packed, member.Flags, destination, expected, zlibOnly: metadataOnly);
    }
}
