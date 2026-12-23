using System.Collections.Immutable;

namespace Wc3.SimpleApi;

internal sealed record CefBuildLayout(string Sha256, long FileLength, int ImageSize)
{
    public static readonly CefBuildLayout Blizzard83 = new(
        "bc35f37e4f69a854869c03a7c52ed0c740e482f177521d0973af22a635d44a8e",
        123167232,
        124907520
    );

    public CefContextLayout Context { get; init; } = new();
    public CefV8Layout V8 { get; init; } = new();
    public BlinkNodeLayout Node { get; init; } = new();
    public BlinkViewportLayout Viewport { get; init; } = new();
    public WarcraftMenuLayout Menu { get; init; } = new();
}

internal sealed record CefContextLayout
{
    public uint DescriptorPointerRva { get; init; } = 0x70d0aa0;
    public uint DescriptorRva { get; init; } = 0x70d0aa8;
    public uint TlsIndexRva { get; init; } = 0x7048534;
    public int DescriptorSize { get; init; } = 8;
    public int Generation { get; init; } = 4;

    public uint TebSlots { get; init; } = 0x1480;
    public uint TebExpansion { get; init; } = 0x1780;
    public uint InlineSlots { get; init; } = 64u;
    public uint EntryStride { get; init; } = 16u;
    public int EntrySize { get; init; } = 12;
    public int EntryGeneration { get; init; } = 8;

    public uint ContextHead { get; init; } = 0x99d0;
    public uint UndefinedRoot { get; init; } = 0xa0;
    public int ContextSize { get; init; } = 0x424;
    public int EncodedLength { get; init; } = 526;
    public int GlobalObject { get; init; } = 0x10;
    public int NextContext { get; init; } = 0x420;
}

internal sealed record BlinkNodeLayout
{
    public uint WrapperHandle { get; init; } = 8;
    public uint Flags { get; init; } = 16;
    public uint Parent { get; init; } = 24;
    public uint PreviousSibling { get; init; } = 40;
    public uint NextSibling { get; init; } = 48;
    public uint LayoutData { get; init; } = 56;
    public uint FirstChild { get; init; } = 64;
    public uint LastChild { get; init; } = 72;

    public int WrapperSize { get; init; } = 28;
    public int NativeNode { get; init; } = 20;
    public uint HasChildren { get; init; } = 2u;
    public uint HasRareData { get; init; } = 1u;
}

internal sealed record BlinkViewportLayout
{
    public uint RareNodeData { get; init; } = 8;
    public uint LayoutObject { get; init; } = 8;
    public uint LayoutNode { get; init; } = 48;
    public uint Frame { get; init; } = 128;
    public uint LayerHandle { get; init; } = 104;

    public uint LayerLayout { get; init; } = 24;
    public int LayerSampleSize { get; init; } = 64;
    public int ParentInSample { get; init; } = 8;
    public int BoxInSample { get; init; } = 48;
    public uint LayerScrollArea { get; init; } = 112;

    public uint AreaLayer { get; init; } = 72;
    public uint AreaSelf { get; init; } = 112;
    public uint ScrollY { get; init; } = 148;
    public float LayoutUnitsPerPixel { get; init; } = 64f;
}

internal sealed record WarcraftMenuLayout
{
    public ImmutableArray<int> MenuContainer { get; init; } = [1, 2, 1, 0];
    public ImmutableArray<int> LobbyList { get; init; } = [0, 0, 0, 0, 4, 0, 0, 0, 1];
    public ImmutableArray<int> LobbyOptions { get; init; } = [0, 0, 0, 1, 2, 2, 0];
    public ImmutableArray<int> CreateList { get; init; } = [0, 0, 0, 0, 4, 0, 0, 2, 0];
    public ImmutableArray<int> CreateScroller { get; init; } = [0, 0, 0];
    public ImmutableArray<int> RoomGrid { get; init; } = [0, 0, 0, 0];
    public int RoomHeader { get; init; } = 4;
    public ImmutableArray<int> RoomScroller { get; init; } = [6, 0, 0, 0];
    public int LobbyNameColumn { get; init; } = 1;
    public int LobbyPingColumn { get; init; } = 4;
    public int CreateEmblemColumn { get; init; } = 0;
    public int CreateLabelColumn { get; init; } = 1;

    public string LobbyListClass { get; init; } = "MatchesGamesListings-List";
    public string CreateListClass { get; init; } = "MapList-GameListings-Container";
    public string CreateScrollerClass { get; init; } = "MapList-GameListingsGrid-InnerContainer";
    public string CreateRowIdPrefix { get; init; } = "MapItem-";
    public string FileRowClass { get; init; } = "CreateGameMenu-MapItem";
    public string FolderRowClass { get; init; } = "CreateGameMenu-FolderItem";
    public string BackRowClass { get; init; } = "CreateGameMenu-BackDirectoryItem";
}
