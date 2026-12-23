using System.Buffers.Binary;

namespace Wc3.Mpq;

/// <summary>A read-only MPQ v1 archive backed by a seekable stream.</summary>
public sealed partial class MpqArchive : IDisposable
{
    private const int MetadataBlockLimit = 8192;
    private const int MetadataHashEntryLimit = 131_072; // 2 MiB of 16-byte hash slots.

    private readonly Stream stream;
    private readonly bool leaveOpen;
    private readonly MpqLimits limits;
    private readonly long length;
    private readonly bool metadataOnly;
    private readonly CancellationToken cancellation;
    private readonly List<MpqNote> notes = [];
    private readonly List<MpqMember> members = [];
    private readonly Dictionary<uint, MpqMember> blocks = [];
    private bool disposed;
    private bool exceedsExpansionLimit;
    private long remainingProbeBytes;
    internal IReadOnlyList<MpqMember> DumpMembers { get; private set; }
    internal Dictionary<string, int> SkippedReasons { get; } = [];

    private MpqArchive(
        Stream stream,
        bool leaveOpen,
        MpqLimits limits,
        IEnumerable<string>? knownNames,
        bool metadataOnly = false,
        CancellationToken cancellation = default
    )
    {
        this.stream = stream;
        this.leaveOpen = leaveOpen;
        this.limits = limits;
        remainingProbeBytes = limits.TotalBytes;
        this.metadataOnly = metadataOnly;
        this.cancellation = cancellation;
        if (!stream.CanRead || !stream.CanSeek)
            throw new MpqFormatException("MPQ input must be readable and seekable.");

        length = stream.Length;
        if (length > limits.TotalBytes)
            throw new MpqLimitException("Archive file exceeds TotalBytes.");

        Header = LocateHeader();
        Members = members.AsReadOnly();
        DumpMembers = Members;
        Notes = notes.AsReadOnly();
        if (
            metadataOnly
            && (
                Header.DeclaredHashTableEntries > MetadataHashEntryLimit
                || Header.DeclaredBlockTableEntries > MetadataBlockLimit
            )
        )
            throw new MpqLimitException("Map metadata table budget exceeded.");
        LoadBlockTable();
        LoadHashTable();
        if (metadataOnly)
        {
            Unreferenced = [];
            return;
        }
        Unreferenced = FindUnreferenced();
        if (exceedsExpansionLimit && !limits.ScanMembersOnExpansionLimit)
        {
            // Protected archives can declare overlapping blocks totalling terabytes. Resolve
            // the script names directly, including shadow and localized copies, before reading data.
            DumpMembers = SelectScriptsWithinBudget(knownNames);
            return;
        }
        LoadNames(knownNames);
        if (exceedsExpansionLimit)
        {
            DumpMembers = SelectMembersWithinBudget();
            return;
        }
        foreach (MpqMember member in members)
            RecoverKeyIfPossible(member);
    }

    private void RecoverKeyIfPossible(MpqMember member)
    {
        if (
            member.IsEncrypted
            && member.Key is null
            && member.BlockReason is null
            && TryRecoverKey(member, out uint key)
        )
        {
            member.Key = key;
            member.KeyRecovered = true;
            Note(MpqNoteCode.KeyRecovered, "Recovered the unnamed member's encryption key.", member.BlockIndex);
        }
    }

    private List<MpqMember> SelectMembersWithinBudget()
    {
        var selected = new List<MpqMember>();
        var starts = new HashSet<long>();
        var alternatives = new List<MpqMember>();
        long remaining = limits.TotalBytes;

        void Skip(MpqMember member, string reason)
        {
            SkippedReasons[reason] = SkippedReasons.GetValueOrDefault(reason) + 1;
            member.BlockReason ??= reason;
        }

        void Reserve(MpqMember member)
        {
            if (member.Size > remaining)
                Skip(member, "Scan byte budget exhausted");
            else
            {
                remaining -= member.Size;
                selected.Add(member);
            }
        }

        var scripts = members
            .Where(m =>
                m.Name is string name && Path.GetExtension(name).ToLowerInvariant() is ".j" or ".lua" or ".ai" or ".wct"
            )
            .ToHashSet();
        var primaryScripts = scripts
            .Select(m => m.Name!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => ScriptCandidates(name).FirstOrDefault())
            .ToHashSet();
        int Priority(MpqMember member) =>
            primaryScripts.Contains(member) ? 0
            : scripts.Contains(member) ? 1
            : member.Name is not null ? 2
            : 3;

        // A flood of shadows must not crowd out the first candidate for each script name.
        // Equal offsets can use different keys or lengths; retain alternate interpretations.
        foreach (var member in members.OrderBy(Priority))
        {
            if (member.Size > limits.MemberBytes || member.Size > Array.MaxLength)
            {
                Skip(member, "Above per-member byte limit");
                continue;
            }
            RecoverKeyIfPossible(member);
            if (
                member.IsReadable
                && !member.KeyRecovered
                && member.Size > 0
                && !member.Flags.HasFlag(MpqFileFlags.SingleUnit)
                && (member.Flags & (MpqFileFlags.Compressed | MpqFileFlags.Imploded)) != 0
            )
            {
                long sectors = (member.Size - 1L) / Header.SectorSize + 1;
                if (ReserveTableProbe(member, sectors))
                {
                    try
                    {
                        ReadSectorTable(member, sectors, member.Key);
                    }
                    catch (MpqReadException)
                    { /* ReadSectorTable recorded the block reason. */
                    }
                }
            }
            if (member.NotReadableReason is string reason)
            {
                if (member.Name is null)
                    Skip(member, reason);
                else
                    selected.Add(member); // Keep a diagnostic for known names; no body follows.
                continue;
            }
            if (starts.Add(member.Offset) || member.Name is not null)
                Reserve(member);
            else
                alternatives.Add(member);
        }
        foreach (var member in alternatives)
            Reserve(member);
        return selected;
    }

    /// <summary>Sorted disjoint physical ranges outside the MPQ metadata and declared packed blocks.</summary>
    public IReadOnlyList<(long Offset, long Length)> Unreferenced { get; }
    public MpqHeader Header { get; }
    public IReadOnlyList<MpqMember> Members { get; }
    public IReadOnlyList<MpqNote> Notes { get; }

    private static MpqArchive OpenMetadata(Stream file, int memberBytes, CancellationToken token) =>
        new(
            file,
            leaveOpen: true,
            new MpqLimits { MemberBytes = memberBytes, Members = MetadataBlockLimit },
            knownNames: null,
            metadataOnly: true,
            cancellation: token
        );

    public static MpqArchive Open(string path, MpqLimits? limits = null, IEnumerable<string>? knownNames = null)
    {
        return Open(File.OpenRead(path), false, limits, knownNames);
    }

    public static MpqArchive Open(
        Stream seekableStream,
        bool leaveOpen = false,
        MpqLimits? limits = null,
        IEnumerable<string>? knownNames = null
    )
    {
        ArgumentNullException.ThrowIfNull(seekableStream);
        try
        {
            return new MpqArchive(seekableStream, leaveOpen, limits ?? new MpqLimits(), knownNames);
        }
        catch (Exception ex)
        {
            if (!leaveOpen)
                seekableStream.Dispose();
            if (ex is IOException or InvalidDataException or OverflowException)
                throw new MpqFormatException("Could not read MPQ metadata.", ex);
            throw;
        }
    }

    public void Dispose()
    {
        if (!disposed && !leaveOpen)
            stream.Dispose();
        disposed = true;
    }

    private void Note(MpqNoteCode code, string message, uint? blockIndex = null)
    {
        notes.Add(new MpqNote(code, message, blockIndex));
    }

    private void ReadAt(long offset, Span<byte> destination)
    {
        if (offset < 0 || offset > length - destination.Length)
            throw new EndOfStreamException("Requested range is outside the MPQ stream.");
        stream.Position = offset;
        stream.ReadExactly(destination);
    }

    private static uint Word(ReadOnlySpan<byte> bytes, int index = 0) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[index..]);

    private static ushort HalfWord(ReadOnlySpan<byte> bytes, int index) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes[index..]);
}
