namespace Wc3.Mpq;

public sealed partial class MpqArchive
{
    /// <summary>Reads an absolute file range, subject to the per-read resource limit.</summary>
    public byte[] ReadRaw(long offset, int length)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (length < 0 || offset < 0 || offset > this.length - length)
            throw new MpqReadException("Raw range extends outside the stream.");
        if (length > limits.MemberBytes || length > Array.MaxLength)
            throw new MpqLimitException("Raw range exceeds the member read limit.");
        byte[] bytes = new byte[length];
        try
        {
            lock (readLock)
                ReadAt(offset, bytes);
        }
        catch (IOException ex)
        {
            throw new MpqReadException("Could not read the raw range.", ex);
        }
        return bytes;
    }

    // A lying packed size can leave the last sector in the adjacent unused
    // bytes. Bound this tolerance by the next known extent and physical EOF.
    private long GapFollowing(long offset)
    {
        int low = 0,
            high = Unreferenced.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (Unreferenced[middle].Offset < offset)
                low = middle + 1;
            else
                high = middle;
        }
        return low < Unreferenced.Count && Unreferenced[low].Offset == offset ? Unreferenced[low].Length : 0;
    }

    private IReadOnlyList<(long Offset, long Length)> FindUnreferenced()
    {
        var used = new List<(long Start, long End, MpqMember? Member)>();
        void Cover(long start, long size, MpqMember? member = null)
        {
            long end = Math.Min(length, start + size);
            if (end > start)
                used.Add((start, end, member));
        }

        long archive = Header.ArchiveOffset;
        if (Header.HasHm3wHeader)
            Cover(0, 512);
        Cover(archive, 32);
        Cover(archive + Header.EffectiveHashTableOffset, EntryBytes * Header.EffectiveHashTableEntries);
        Cover(archive + Header.EffectiveBlockTableOffset, EntryBytes * Header.EffectiveBlockTableEntries);
        foreach (var member in members)
            Cover(member.Offset, member.PackedSize, member);

        used.Sort((a, b) => a.Start.CompareTo(b.Start));
        var gaps = new List<(long Offset, long Length)>();
        var overlapping = new HashSet<uint>();
        void NoteOverlap(MpqMember member)
        {
            if (overlapping.Add(member.BlockIndex))
                Note(MpqNoteCode.OverlappingBlocks, "Packed range overlaps another block.", member.BlockIndex);
        }

        long end = 0,
            blockEnd = 0;
        MpqMember? furthestBlock = null;
        foreach (var range in used)
        {
            if (range.Member != null)
            {
                if (range.Start < blockEnd)
                {
                    NoteOverlap(furthestBlock!);
                    NoteOverlap(range.Member);
                }
                if (range.End > blockEnd)
                {
                    blockEnd = range.End;
                    furthestBlock = range.Member;
                }
            }
            if (range.Start > end)
                gaps.Add((end, range.Start - end));
            end = Math.Max(end, range.End);
        }
        if (end < length)
            gaps.Add((end, length - end));
        return gaps.AsReadOnly();
    }
}
