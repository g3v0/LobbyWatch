namespace Wc3.Mpq;

public sealed partial class MpqArchive
{
    private const int EntryBytes = 16;
    private const MpqFileFlags KnownFlags =
        MpqFileFlags.Exists
        | MpqFileFlags.Imploded
        | MpqFileFlags.Compressed
        | MpqFileFlags.Encrypted
        | MpqFileFlags.KeyAdjusted
        | MpqFileFlags.PatchFile
        | MpqFileFlags.SingleUnit
        | MpqFileFlags.DeleteMarker
        | MpqFileFlags.SectorChecksums
        | MpqFileFlags.Signature;

    private const uint IndexMask = 0x0FFFFFFF;
    private bool warcraftMap;
    private bool malformed;

    // SFileOpenArchive.cpp: CheckMapType and the aligned v1 header search.
    private MpqHeader LocateHeader()
    {
        // Some maps have an unusable candidate at 512 and the real archive at 1024.
        // Keep metadata reads within eight aligned candidates, independent of map size.
        long searchEnd = Math.Min(length, metadataOnly ? 4096 : 0x08000000);
        byte[] buffer = new byte[(int)Math.Min(searchEnd, 64 * 1024)];
        bool mapPrefix = false;
        for (long start = 0; start < searchEnd; )
        {
            int count = (int)Math.Min(buffer.Length, searchEnd - start);
            ReadAt(start, buffer.AsSpan(0, count));
            if (start == 0 && count > 16)
            {
                if (buffer.AsSpan(0, 4).SequenceEqual("RIFF"u8) && buffer.AsSpan(8, 8).SequenceEqual("AVI LIST"u8))
                    throw new MpqFormatException("Warcraft cinematic AVI.");
                mapPrefix = buffer.AsSpan(0, 4).SequenceEqual("HM3W"u8) && Word(buffer, 4) == 0;
                string? ext = stream is FileStream file ? Path.GetExtension(file.Name) : null;
                warcraftMap =
                    metadataOnly
                    || mapPrefix
                    || string.Equals(ext, ".w3x", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".w3m", StringComparison.OrdinalIgnoreCase)
                    || IsMixDll(buffer.AsSpan(0, Math.Min(count, 4096)));
            }
            for (int i = 0; i <= count - 4; i += 512)
            {
                ReadOnlySpan<byte> candidate = buffer.AsSpan(i, count - i);
                long offset = start + i;
                if (warcraftMap && candidate.StartsWith("MPQ\x1B"u8))
                    Note(MpqNoteCode.UserDataIgnored, $"Ignored Warcraft user-data pointer at {offset}.");
                if (!candidate.StartsWith("MPQ\x1A"u8))
                    continue;
                MpqHeader? header = ParseHeader(offset, candidate, mapPrefix);
                if (header != null)
                    return header;
                Note(MpqNoteCode.HeaderCandidateSkipped, $"Unusable MPQ header at file offset {offset}.");
            }
            start += count;
        }
        throw new MpqFormatException("No usable aligned MPQ v1 header was found.");
    }

    private static bool IsMixDll(ReadOnlySpan<byte> first)
    {
        if (first.Length <= 64 || !first.StartsWith("MZ"u8))
            return false;
        uint pe = Word(first, 60);
        return pe > 0 && pe <= first.Length - 24 && (HalfWord(first, (int)pe + 22) & 0x2000) != 0;
    }

    // SBaseFileTable.cpp: ConvertMpqHeaderToFormat4, DetermineArchiveSize_V1.
    private MpqHeader? ParseHeader(long offset, ReadOnlySpan<byte> data, bool mapPrefix)
    {
        if (data.Length < 32 || Word(data, 4) < 32)
            return null;
        uint hashOffset = Word(data, 16),
            blockOffset = Word(data, 20);
        long hashStart = unchecked((uint)(offset + hashOffset));
        long blockStart = unchecked((uint)(offset + blockOffset));
        if (hashStart > length || blockStart > length)
            return null;

        ushort sector = HalfWord(data, 14);
        int exponent = sector & 255;
        if (exponent > 21)
            throw new MpqFormatException("Sector size exceeds the v1 reader's positive Int32 range.");
        uint headerSize = Word(data, 4),
            archiveSize = Word(data, 8);
        ushort version = HalfWord(data, 12);
        uint hashCount = Word(data, 24),
            blockCount = Word(data, 28);
        long available = length - offset;
        long hashes = Math.Min(hashCount & IndexMask, (length - hashStart) / EntryBytes);
        long blocksAvailable = Math.Min(blockCount, (length - blockStart) / EntryBytes) & IndexMask;

        if (headerSize != 32)
            Note(MpqNoteCode.HeaderSizeIgnored, $"Interpreted header size {headerSize} as 32.");
        if (version != 0)
            Note(MpqNoteCode.FormatVersionIgnored, $"Interpreted format version {version} using the v1 layout.");
        if (sector != exponent)
            Note(MpqNoteCode.SectorHighByteIgnored, $"Used sector exponent {exponent} from field 0x{sector:X4}.");
        if (blockStart < offset || hashStart < offset)
            Note(MpqNoteCode.TablePositionWrapped, "A table position wrapped before the archive header.");
        bool unusual =
            blockCount > 1 && (hashOffset <= 32 || blockOffset <= 32 || ((hashOffset | blockOffset) & 0x80000000) != 0);
        if (unusual)
            Note(MpqNoteCode.TablePositionUnusual, "A v1 table has an unusual position.");
        if (((hashCount | blockCount) & ~IndexMask) != 0)
            Note(MpqNoteCode.TableCountMasked, "Table counts contain high index bits.");
        if (archiveSize != available)
            Note(MpqNoteCode.ArchiveSizeMismatch, $"Declared archive size {archiveSize}, available bytes {available}.");
        if (hashes != hashCount)
            Note(MpqNoteCode.HashTableClamped, $"Using {hashes} of {hashCount} hash entries.");
        if (blocksAvailable != blockCount)
            Note(MpqNoteCode.BlockTableClamped, $"Using {blocksAvailable} of {blockCount} block entries.");

        malformed = version != 0 || headerSize != 32 || sector != exponent || unusual || blockStart < offset;
        long effectiveSize = available;
        if (malformed)
        {
            if (
                blockOffset < archiveSize
                && (archiveSize - blockOffset == (long)blockCount * EntryBytes || archiveSize == available)
            )
                effectiveSize = Math.Min(archiveSize, available);
            else if (available > 260)
            {
                Span<byte> signature = stackalloc byte[4];
                ReadAt(length - 260, signature);
                if (signature.SequenceEqual("NGIS"u8))
                    effectiveSize -= 260;
            }
        }
        malformed |= hashes < (hashCount & IndexMask);
        return new MpqHeader(
            offset,
            headerSize,
            archiveSize,
            effectiveSize,
            version,
            512 << exponent,
            hashOffset,
            hashStart - offset,
            hashCount,
            hashes,
            blockOffset,
            blockStart - offset,
            blockCount,
            blocksAvailable,
            mapPrefix
        );
    }

    private delegate void VisitEntry(uint index, ReadOnlySpan<byte> data);

    private void VisitTable(long offset, long count, uint key, VisitEntry visit)
    {
        // Keep only live blocks and their references, even for huge, sparse tables.
        int batchSize = (int)Math.Min(count, 2048);
        byte[] buffer = new byte[batchSize * EntryBytes];
        var cipher = new MpqCrypto.Cipher(key);
        for (long index = 0; index < count; )
        {
            cancellation.ThrowIfCancellationRequested();
            int batch = (int)Math.Min(count - index, batchSize);
            Span<byte> bytes = buffer.AsSpan(0, batch * EntryBytes);
            ReadAt(Header.ArchiveOffset + offset + index * EntryBytes, bytes);
            cipher.Decrypt(bytes);
            for (int i = 0; i < batch; i++)
                visit((uint)(index + i), bytes.Slice(i * EntryBytes, EntryBytes));
            index += batch;
        }
    }

    private void LoadBlockTable()
    {
        long unpacked = 0;
        VisitTable(
            Header.EffectiveBlockTableOffset,
            Header.EffectiveBlockTableEntries,
            MpqCrypto.Hash("(block table)"u8, 3),
            (index, data) =>
            {
                uint relative = Word(data);
                long offset = unchecked((uint)(Header.ArchiveOffset + relative));
                uint packed = Word(data, 4);
                uint size = Word(data, 8);
                var flags = (MpqFileFlags)Word(data, 12);
                if (!flags.HasFlag(MpqFileFlags.Exists))
                    return;
                if (members.Count >= limits.Members)
                    throw new MpqLimitException("Archive member count exceeds Members.");
                unpacked += size;
                if (unpacked > limits.TotalBytes)
                {
                    if (!limits.ScanScriptsOnExpansionLimit && !limits.ScanMembersOnExpansionLimit)
                        throw new MpqLimitException("Sum of unpacked member sizes exceeds TotalBytes.");
                    exceedsExpansionLimit = true;
                }

                if (relative == 0 && size == 0)
                    offset = Header.ArchiveOffset + 32;
                MpqFileFlags valid = warcraftMap
                    ? KnownFlags & ~(MpqFileFlags.SingleUnit | MpqFileFlags.PatchFile)
                    : KnownFlags;
                if ((flags & ~KnownFlags) != 0)
                    Note(MpqNoteCode.UnknownFlags, $"Unknown flag bits 0x{(uint)(flags & ~KnownFlags):X8}.", index);
                if ((flags & ~valid) != 0)
                    Note(MpqNoteCode.BlockFlagsMasked, $"Removed flag bits 0x{(uint)(flags & ~valid):X8}.", index);
                flags &= valid;

                var member = new MpqMember(index, offset, packed, size, flags);
                members.Add(member);
                blocks.Add(index, member);
                bool stored = (flags & (MpqFileFlags.Compressed | MpqFileFlags.Imploded)) == 0;
                if (
                    offset >= length
                    || offset > length - packed
                    || (stored && (offset > length - size || packed < size))
                )
                {
                    member.BlockReason = "The block does not contain its declared data.";
                    Note(MpqNoteCode.BlockOutOfFile, member.BlockReason, index);
                }
                else if (flags.HasFlag(MpqFileFlags.PatchFile))
                {
                    member.BlockReason = "Patch files require a base member.";
                }
                if (size > limits.MemberBytes || size > Array.MaxLength)
                    member.BlockReason ??= "The unpacked size exceeds the member read limit.";
            }
        );
    }

    private void LoadHashTable()
    {
        long invalidReferences = 0,
            ignored = 0,
            masked = 0,
            localized = 0;
        long width = ProbeGroupWidth;
        ProbeGroup? group = null;
        long groupStart = -1;
        long lastEmptySlot = -1;
        VisitTable(
            Header.EffectiveHashTableOffset,
            Header.EffectiveHashTableEntries,
            MpqCrypto.Hash("(hash table)"u8, 3),
            (slot, data) =>
            {
                // An empty slot stops probes within its own group.
                long start = (slot / width) * width;
                if (start != groupStart)
                {
                    groupStart = start;
                    group = null;
                    lastEmptySlot = -1;
                }
                uint index = Word(data, 12);
                if (index == uint.MaxValue)
                {
                    lastEmptySlot = slot;
                    if (group != null)
                        group.LastEmpty = slot;
                    return;
                }
                if (index == uint.MaxValue - 1)
                    return;
                if ((index & ~IndexMask) != 0)
                    masked++;
                index &= IndexMask;
                if (index >= Header.EffectiveBlockTableEntries)
                {
                    invalidReferences++;
                    return;
                }
                if (
                    !blocks.TryGetValue(index, out var member)
                    || member.Offset >= length
                    || (malformed && member.Size >= 0x80000000)
                )
                {
                    ignored++;
                    return;
                }

                var hash = new MpqHash(Word(data), Word(data, 4), HalfWord(data, 8), data[10], slot);
                if (warcraftMap && (hash.Locale != 0 || hash.Platform != 0))
                    localized++;
                group ??= new ProbeGroup { LastEmpty = lastEmptySlot };
                member.AddHash(hash);
                IndexHash(member, hash, lastEmptySlot, group);
            }
        );

        // Slots the file has no room for can hold nothing, so a probe stops there.
        if (group != null && Header.EffectiveHashTableEntries < groupStart + width)
            group.LastEmpty = groupStart + width - 1;

        if (ignored != 0)
            Note(MpqNoteCode.HashEntryIgnored, $"Ignored {ignored} references to invalid block entries.");
        if (masked != 0)
            Note(MpqNoteCode.BlockIndexMasked, $"Masked the high block index bits on {masked} hash entries.");
        if (localized != 0)
            Note(MpqNoteCode.NonNeutralHash, $"Found {localized} non-neutral Warcraft locale or platform entries.");

        if (invalidReferences != 0)
            Note(MpqNoteCode.HashBlockOutOfRange, $"{invalidReferences} hash entries refer past the block table.");
        foreach (MpqMember member in members)
        {
            if (member.Hashes.Count == 0)
                Note(MpqNoteCode.UnreferencedBlock, "No hash entry references this block.", member.BlockIndex);
        }
    }
}
