namespace Wc3.SimpleApi;

internal abstract partial class WarcraftReaderLayouts
{
    internal abstract LegionScoreboardLayout Scoreboard { get; }
}

internal sealed partial class Warcraft24371Layouts
{
    internal override LegionScoreboardLayout Scoreboard { get; } = new();
}

internal sealed record LegionScoreboardLayout
{
    public uint RegistryRva { get; init; } = 0x2f288e0;
    public int RegistrySize { get; init; } = 20;
    public int RegistryMask { get; init; } = 16;
    public int BucketSize { get; init; } = 24;
    public int BucketHead { get; init; } = 16;
    public int LinkBias { get; init; } = 8;

    public uint ContextFrames { get; init; } = 0x60;
    public uint BoardNameKey { get; init; } = 0x0682c99c;
    public uint FrameName { get; init; } = 0x28;
    public uint FrameBoard { get; init; } = 0x30;

    public uint BoardVTableRva { get; init; } = 0x27f1e40;
    public uint BoardTable { get; init; } = 0x300;
    public int TableHeaderSize { get; init; } = 16;
    public int RowCount { get; init; } = 8;
    public int ColumnCount { get; init; } = 12;
    public uint FirstRow { get; init; } = 0x4d0;

    public uint RowLink { get; init; } = 8;
    public int RowLinkSize { get; init; } = 16;
    public int RowObject { get; init; } = 8;
    public uint RowVTableRva { get; init; } = 0x27f1788;
    public uint RowCells { get; init; } = 0x90;
    public int CellArraySize { get; init; } = 16;
    public int CellCount { get; init; } = 8;
    public uint CellStride { get; init; } = 72;

    public uint TitleOwner { get; init; } = 0x290;
    public uint TitleVTableRva { get; init; } = 0x27c0a88;
    public uint TitleBoard { get; init; } = 0x58;
    public uint TitleWrapper { get; init; } = 0xc0;
    public uint TextObject { get; init; } = 0x10;
    public uint TextBytes { get; init; } = 0x38;
}
