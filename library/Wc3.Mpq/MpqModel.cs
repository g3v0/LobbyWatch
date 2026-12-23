namespace Wc3.Mpq;

/// <summary>Resource limits for a single archive.</summary>
public sealed record MpqLimits
{
    public long MemberBytes { get; init; } = 64L * 1024 * 1024;
    public long TotalBytes { get; init; } = 2_000_000_000;
    public int Members { get; init; } = 65_536;
    public bool ScanScriptsOnExpansionLimit { get; init; }
    public bool ScanMembersOnExpansionLimit { get; init; }
}

/// <summary>The v1 header and the table ranges available in the stream.
/// All table offsets are relative to ArchiveOffset.</summary>
public sealed record MpqHeader(
    long ArchiveOffset,
    uint DeclaredHeaderSize,
    uint DeclaredArchiveSize,
    long EffectiveArchiveSize,
    ushort FormatVersion,
    int SectorSize,
    uint DeclaredHashTableOffset,
    long EffectiveHashTableOffset,
    uint DeclaredHashTableEntries,
    long EffectiveHashTableEntries,
    uint DeclaredBlockTableOffset,
    long EffectiveBlockTableOffset,
    uint DeclaredBlockTableEntries,
    long EffectiveBlockTableEntries,
    bool HasHm3wHeader
);

/// <summary>Effective v1 block flags after map-specific masking.</summary>
[Flags]
public enum MpqFileFlags : uint
{
    Imploded = 0x00000100,
    Compressed = 0x00000200,
    Encrypted = 0x00010000,
    KeyAdjusted = 0x00020000,
    PatchFile = 0x00100000,
    SingleUnit = 0x01000000,
    DeleteMarker = 0x02000000,
    SectorChecksums = 0x04000000,
    Signature = 0x10000000,
    Exists = 0x80000000,
}

/// <summary>A hash table reference to an existing block.</summary>
public readonly record struct MpqHash(uint HashA, uint HashB, ushort Locale, ushort Platform, long SlotIndex);

/// <summary>An existing MPQ block. Offset is absolute in the containing stream.</summary>
public sealed class MpqMember
{
    private readonly List<MpqHash> hashes = [];

    internal MpqMember(uint blockIndex, long offset, uint packedSize, uint size, MpqFileFlags flags)
    {
        BlockIndex = blockIndex;
        Offset = offset;
        PackedSize = packedSize;
        Size = size;
        Flags = flags;
        Hashes = hashes.AsReadOnly();
    }

    public uint BlockIndex { get; }
    public string? Name { get; internal set; }
    public long Offset { get; }
    public uint PackedSize { get; }
    public uint Size { get; }
    public MpqFileFlags Flags { get; }
    public IReadOnlyList<MpqHash> Hashes { get; }

    /// <summary>The current decryption key was inferred from this block's data.</summary>
    public bool KeyRecovered { get; internal set; }
    public bool IsEncrypted => Flags.HasFlag(MpqFileFlags.Encrypted);
    public bool IsReadable => NotReadableReason is null;
    public string? NotReadableReason =>
        BlockReason ?? (IsEncrypted && Key is null ? "The file encryption key is unknown." : null);

    internal string? BlockReason { get; set; }
    internal uint? Key { get; set; }

    internal void AddHash(MpqHash hash) => hashes.Add(hash);
}

/// <summary>Identifies an observation about an archive.</summary>
public enum MpqNoteCode
{
    HeaderCandidateSkipped,
    ArchiveSizeMismatch,
    FormatVersionIgnored,
    HashTableClamped,
    BlockTableClamped,
    HashBlockOutOfRange,
    BlockOutOfFile,
    UnknownFlags,
    UnreferencedBlock,
    DuplicateName,
    NoListfile,
    ListfileIncomplete,
    SectorTableInvalid,
    HeaderSizeIgnored,
    SectorHighByteIgnored,
    TablePositionWrapped,
    TablePositionUnusual,
    TableCountMasked,
    UserDataIgnored,
    BlockIndexMasked,
    BlockFlagsMasked,
    HashEntryIgnored,
    NonNeutralHash,
    SectorTableAdjusted,
    KeyRecovered,
    OverlappingBlocks,
}

/// <summary>A structured observation, optionally associated with one block.</summary>
public sealed record MpqNote(MpqNoteCode Code, string Message, uint? BlockIndex = null);

/// <summary>Base class for MPQ parsing, resource and decoding failures.</summary>
public abstract class MpqException(string message, Exception? inner = null) : Exception(message, inner) { }

/// <summary>The input does not contain a usable MPQ archive.</summary>
public sealed class MpqFormatException(string message, Exception? inner = null) : MpqException(message, inner) { }

/// <summary>The archive or member exceeds a resource limit.</summary>
public sealed class MpqLimitException(string message) : MpqException(message) { }

/// <summary>The requested member cannot be decoded.</summary>
public sealed class MpqReadException(string message, Exception? inner = null) : MpqException(message, inner) { }

/// <summary>A packed chunk requires a codec that the reader does not implement.</summary>
public sealed class MpqUnsupportedException(string codec) : MpqException($"Unsupported MPQ codec: {codec}.")
{
    public string Codec { get; } = codec;
}
