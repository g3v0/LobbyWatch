using System.Text;
using System.Text.Unicode;

namespace Wc3.Mpq;

public sealed partial class MpqArchive
{
    private static readonly string[] MapScriptNames =
    [
        "war3map.j",
        "war3map.lua",
        @"scripts\war3map.j",
        @"scripts\war3map.lua",
    ];
    private static readonly string[] FixedNames = ["(listfile)", "(attributes)", "(signature)", .. MapScriptNames];

    private sealed class ProbeGroup
    {
        internal long LastEmpty;
    }

    private readonly record struct Reference(MpqMember Member, MpqHash Hash, long PreviousEmpty, ProbeGroup Group)
    {
        // A probe can reach the slot only within its group and before the next empty slot.
        internal long? ProbeDistance(long start, long groupStart, long width)
        {
            long slot = Hash.SlotIndex;
            if (slot < groupStart || slot >= groupStart + width)
                return null;
            long distance = (slot - start + width) % width;
            long empty = PreviousEmpty >= 0 ? PreviousEmpty : Group.LastEmpty;
            if (empty >= 0 && distance >= (slot - empty + width) % width)
                return null;
            return distance;
        }
    }

    private readonly Dictionary<(uint, uint), List<Reference>> nameIndex = [];
    private readonly HashSet<(uint, uint)> notedDuplicates = [];

    // The game uses the declared count even if the physical hash table is shorter.
    private long ProbeSlotCount => Header.DeclaredHashTableEntries & IndexMask;

    // Warcraft masks slot indices, so a non-power-of-two count splits the table
    // into probe groups whose width is the lowest set bit in the count.
    private long ProbeGroupWidth => warcraftMap ? ProbeSlotCount & -ProbeSlotCount : ProbeSlotCount;

    private void IndexHash(MpqMember member, MpqHash hash, long lastEmptySlot, ProbeGroup group)
    {
        var pair = (hash.HashA, hash.HashB);
        if (!nameIndex.TryGetValue(pair, out var entries))
        {
            entries = [];
            nameIndex.Add(pair, entries);
        }
        entries.Add(new Reference(member, hash, lastEmptySlot, group));
    }

    public void AddNames(IEnumerable<string> names)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        foreach (string name in names)
            Find(name);
    }

    public MpqMember? Find(string name) => LookupName(name, null);

    private MpqMember? LookupName(string name, List<MpqMember>? candidates)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        if (name.All(c => c <= 0x7F))
            return Resolve(name, Encoding.ASCII.GetBytes(name), candidates: candidates);

        MpqMember? latin = null;
        if (name.All(c => c <= 0xFF))
            latin = Resolve(name, Encoding.Latin1.GetBytes(name), candidates: candidates);
        MpqMember? utf8 = Resolve(name, Encoding.UTF8.GetBytes(name), candidates: candidates);
        return latin ?? utf8;
    }

    /// <summary>Returns distinct reachable name matches, including localized alternatives.</summary>
    public IReadOnlyList<MpqMember> ScriptCandidates(string name)
    {
        var result = new List<MpqMember>();
        // Across encodings, Find may skip an entirely non-neutral Latin-1 group.
        if (LookupName(name, result) is MpqMember best)
            result.Insert(0, best);
        return result.Distinct().ToArray();
    }

    private IReadOnlyList<MpqMember> SelectScriptsWithinBudget(IEnumerable<string>? knownNames)
    {
        var names = MapScriptNames
            .Concat(knownNames ?? [])
            .Where(name => Path.GetExtension(name).ToLowerInvariant() is ".j" or ".lua" or ".ai" or ".wct")
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var groups = names.Select(ScriptCandidates).Where(group => group.Count != 0).ToArray();
        // Give each name's first candidate a chance before spending the budget on alternatives.
        var selected = new HashSet<MpqMember>();
        long remaining = limits.TotalBytes;
        foreach (var member in groups.Select(g => g[0]).Concat(groups.SelectMany(g => g)))
            if (member.Size <= limits.MemberBytes && member.Size <= remaining && selected.Add(member))
                remaining -= member.Size;
        foreach (var member in members)
            if (!selected.Contains(member))
                member.BlockReason ??= "Skipped because the archive exceeds the expansion limit.";
        return members.Where(selected.Contains).ToArray();
    }

    private MpqMember? Resolve(
        string? name,
        ReadOnlySpan<byte> bytes,
        HashSet<(uint, uint, uint)>? tried = null,
        List<MpqMember>? candidates = null,
        ushort locale = 0
    )
    {
        var pair = (A: MpqCrypto.Hash(bytes, 1), B: MpqCrypto.Hash(bytes, 2));
        if (!nameIndex.TryGetValue(pair, out var entries))
            return null;

        long count = ProbeSlotCount;
        uint slotHash = MpqCrypto.Hash(bytes, 0);
        if (tried is not null && !tried.Add((pair.A, pair.B, slotHash)))
            return null;
        long start = warcraftMap || (count & (count - 1)) == 0 ? slotHash & (count - 1) : slotHash % count;
        long width = ProbeGroupWidth;
        long groupStart = start / width * width;
        List<(MpqMember Member, bool Neutral, long Rank)>? ranked = candidates == null ? null : [];
        int slash = bytes.LastIndexOfAny((byte)'/', (byte)'\\');
        uint baseKey = MpqCrypto.Hash(bytes[(slash + 1)..], 3);
        MpqMember? best = null;
        MpqMember? first = null;
        bool bestNeutral = false;
        long bestDistance = count;
        foreach (Reference entry in entries)
        {
            if (entry.ProbeDistance(start, groupStart, width) is not long distance)
                continue;

            // Decode a listfile line for display only after its original bytes match.
            name ??= Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : Encoding.Latin1.GetString(bytes);
            MpqMember member = entry.Member;
            if (member.Name is null)
            {
                member.Name = name;
                if (member.IsEncrypted)
                {
                    member.KeyRecovered = false;
                    uint relative = (uint)(member.Offset - Header.ArchiveOffset);
                    member.Key = member.Flags.HasFlag(MpqFileFlags.KeyAdjusted)
                        ? unchecked((baseKey + relative) ^ member.Size)
                        : baseKey;
                }
            }
            first ??= member;
            if (first != member && notedDuplicates.Add(pair))
                Note(MpqNoteCode.DuplicateName, $"Multiple blocks answer to {name}.");

            bool neutral = entry.Hash.Locale == locale && entry.Hash.Platform == 0;
            // GetHashEntryLocale(0) retains the LAST neutral match on Warcraft maps.
            long rank = warcraftMap && neutral ? -distance : distance;
            ranked?.Add((member, neutral, rank));
            if (warcraftMap && !neutral)
                continue;
            if (best is null || (neutral && !bestNeutral) || (neutral == bestNeutral && rank < bestDistance))
            {
                best = member;
                bestNeutral = neutral;
                bestDistance = rank;
            }
        }
        if (ranked != null)
            candidates!.AddRange(ranked.OrderByDescending(e => e.Neutral).ThenBy(e => e.Rank).Select(e => e.Member));
        return best;
    }

    private void LoadNames(IEnumerable<string>? knownNames)
    {
        AddNames(FixedNames);
        if (knownNames is not null)
            AddNames(knownNames);

        MpqMember? listfile = Find("(listfile)");
        if (listfile is null)
        {
            Note(MpqNoteCode.NoListfile, "No block answers to (listfile).");
            return;
        }

        const int maxBytes = 4 * 1024 * 1024;
        try
        {
            byte[] prefix = ReadMember(listfile, maxBytes);
            int count = prefix.Length;
            if (listfile.Size > count)
            {
                Note(MpqNoteCode.ListfileIncomplete, "Parsed the first 4 MiB of the listfile.", listfile.BlockIndex);
                // Never bind a name from a line cut in half by the byte limit.
                count = prefix.AsSpan().LastIndexOfAny((byte)'\r', (byte)'\n', (byte)';') + 1;
            }
            ParseListfile(prefix.AsSpan(0, count), 4L * limits.Members);
        }
        catch (MpqException ex)
        {
            Note(MpqNoteCode.ListfileIncomplete, $"Could not read (listfile): {ex.Message}", listfile.BlockIndex);
            return;
        }
        if (members.Any(member => member.Name is null))
            Note(MpqNoteCode.ListfileIncomplete, "Some blocks have no known name.");
    }

    private void ParseListfile(ReadOnlySpan<byte> bytes, long lineLimit)
    {
        // Repeated lines in a hostile listfile need only one scan of a matching hash group.
        var tried = new HashSet<(uint, uint, uint)>();
        for (long line = 0; !bytes.IsEmpty; line++)
        {
            if (line >= lineLimit)
            {
                Note(MpqNoteCode.ListfileIncomplete, "Listfile line limit reached.");
                return;
            }
            int end = bytes.IndexOfAny((byte)'\r', (byte)'\n', (byte)';');
            ReadOnlySpan<byte> raw = end < 0 ? bytes : bytes[..end];
            if (!raw.IsEmpty)
                Resolve(null, raw, tried);
            if (end < 0)
                break;
            int next = end + 1;
            if (bytes[end] == '\r' && next < bytes.Length && bytes[next] == '\n')
                next++;
            bytes = bytes[next..];
        }
    }
}
